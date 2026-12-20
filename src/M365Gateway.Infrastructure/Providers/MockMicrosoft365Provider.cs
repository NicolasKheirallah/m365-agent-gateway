using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// Deterministic synthetic Microsoft 365 data for local development and tests. It performs no
/// network calls, sends no messages, and every result is labelled synthetic in the response metadata.
/// </summary>
public sealed class MockMicrosoft365Provider(TimeProvider timeProvider, PaginationCursorService cursors, IOptions<GatewaySettings>? settings = null) : IMicrosoft365Provider
{
    public const string Id = "mock";
    public string ProviderId => Id;
    public string DataSource => "synthetic-mock";
    public bool IsSynthetic => true;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<ProviderResult> ExecuteAsync(
        IdentityContext identity,
        JsonElement arguments,
        DownstreamCredential? credential,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (identity.AuthenticationMode != AuthenticationMode.MockDelegated)
        {
            throw new ProviderException("mock_requires_synthetic_mode", "The mock provider only accepts synthetic delegated mode.");
        }
        if (identity.TenantId.StartsWith("invalid", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderException("tenant_not_supported", "The mock provider does not recognize this tenant.");
        }

        var now = timeProvider.GetUtcNow();
        var dataset = MockData.Build(identity.TenantId, now);
        if (!string.Equals(identity.UserObjectId, dataset.User.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderException("identity_mismatch", "The resolved identity does not match the synthetic tenant user.");
        }

        MaybeThrowInjectedFault(identity.Operation);

        var data = identity.Operation switch
        {
            "m365_user_profile" => Profile(dataset, identity),
            "m365_search_files" => SearchFiles(dataset, identity, arguments),
            "m365_search_sharepoint_files" => SearchFiles(dataset, identity, arguments),
            "m365_get_file_metadata" => GetFileMetadata(dataset, arguments),
            "m365_list_sites" => ListSites(dataset, identity, arguments),
            "m365_get_site" => GetSite(dataset, arguments),
            "m365_list_drives" => ListDrives(dataset, identity, arguments),
            "m365_list_calendar_events" => ListCalendarEvents(dataset, identity, arguments, now),
            "m365_list_mail_metadata" => ListMailMetadata(dataset, identity, arguments),
            "m365_get_message_metadata" => GetMessageMetadata(dataset, arguments),
            "m365_send_email" => SendEmail(arguments, now),
            "m365_post_teams_message" => PostTeamsMessage(arguments, now),
            "m365_find_people" => FindPeople(dataset, identity, arguments),
            "m365_list_joined_teams" => ListJoinedTeams(dataset, identity, arguments),
            "m365_list_team_channels" => ListTeamChannels(dataset, identity, arguments),
            "m365_list_planner_tasks" => ListPlannerTasks(dataset, identity, arguments),
            "m365_list_sharepoint_lists" => ListSharePointLists(dataset, identity, arguments),
            "m365_list_sharepoint_list_items" => ListSharePointListItems(dataset, identity, arguments),
            "m365_get_free_busy" => GetFreeBusy(identity, arguments),
            "m365_suggest_meeting_times" => SuggestMeetingTimes(identity, arguments),
            "m365_create_meeting" => CreateMeeting(arguments, now),
            "m365_create_planner_task" => CreatePlannerTask(arguments, now),
            "m365_list_my_groups" => ListMyGroups(identity, arguments),
            "m365_read_file_text" => ReadFileText(dataset, arguments),
            "m365_upload_text_file" => UploadTextFile(arguments, now),
            "m365_read_mail_body" => ReadMailBody(dataset, arguments),
            "m365_list_file_versions" => ListFileVersions(arguments, now),
            "m365_create_mail_draft" => CreateMailDraft(arguments, now),
            "m365_list_chat_messages" => ListChatMessages(arguments, now),
            _ => throw new ProviderException("unsupported_operation", "The mock provider does not implement this operation."),
        };

        return Task.FromResult(new ProviderResult(data, DataSource, IsSynthetic: true));
    }

    private void MaybeThrowInjectedFault(string operation)
    {
        var faults = settings?.Value.MockFaults;
        if (faults is null || !faults.Enabled || faults.ToolFaults.Count == 0) return;
        if (!faults.ToolFaults.TryGetValue(operation, out var mode) && !faults.ToolFaults.TryGetValue("*", out mode))
        {
            return;
        }
        switch (mode?.Trim().ToLowerInvariant())
        {
            case "403":
                throw new ProviderException("permission_denied", "Injected synthetic 403 permission_denied fault.");
            case "404":
                throw new ProviderException("not_found", "Injected synthetic 404 not_found fault.");
            case "429":
                throw new ProviderException("throttled", "Injected synthetic 429 throttled fault.", transient: true);
            case "timeout":
                throw new ProviderException("provider_timeout", "Injected synthetic timeout fault.", transient: true);
            case "indeterminate":
                throw new ProviderException("provider_unavailable", "Injected synthetic indeterminate fault.", transient: true);
        }
    }

    public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderHealth(
            ProviderHealthStatus.Healthy,
            "Synthetic mock provider is ready. No Microsoft 365 calls are made and no live validation is implied.",
            timeProvider.GetUtcNow(),
            LiveVerified: false));

    private static JsonElement Profile(MockData.Dataset data, IdentityContext identity) =>
        ToElement(new
        {
            id = data.User.Id,
            displayName = data.User.DisplayName,
            userPrincipalName = data.User.UserPrincipalName,
            mail = data.User.Mail,
            jobTitle = data.User.JobTitle,
            officeLocation = data.User.OfficeLocation,
            tenantId = identity.TenantId,
        });

    /// <summary>
    /// Returns one page of <paramref name="matches"/> and, when more remain, a gateway cursor for the next page.
    /// The offset lives only inside the sealed cursor, bound to this caller, tool and arguments.
    /// </summary>
    private (T[] Page, string? NextCursor) Page<T>(IdentityContext identity, JsonElement args, IReadOnlyList<T> matches, int top)
    {
        var offset = 0;
        if (args.TryGetProperty(PaginationCursorService.ArgumentName, out var value))
        {
            var continuation = value.ValueKind == JsonValueKind.String
                ? cursors.Open(value.GetString()!, PaginationBinding.For(identity, args))
                : throw new ProviderException("invalid_cursor", "The pagination cursor is not valid for this request.");
            if (!int.TryParse(continuation, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset < 0)
            {
                throw new ProviderException("invalid_cursor", "The pagination cursor is not valid for this request.");
            }
        }

        var page = matches.Skip(offset).Take(top).ToArray();
        var next = offset + page.Length < matches.Count
            ? cursors.Seal(PaginationBinding.For(identity, args), (offset + page.Length).ToString(CultureInfo.InvariantCulture))
            : null;
        return (page, next);
    }

    private JsonElement FindPeople(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var query = LookupArguments.DirectoryQueryText(args);
        var top = LookupArguments.Top(args);
        // Every word of the query must start a word of the display name, which is the matching the live search is documented for.
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = MockData.People(data)
            .Where(p => terms.All(term => p.DisplayName.Split(' ').Any(word => word.StartsWith(term, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(p => p.DisplayName, StringComparer.Ordinal)
            .ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var people = page.Select(p => new { id = p.Id, displayName = p.DisplayName, mail = p.Mail, userPrincipalName = p.UserPrincipalName }).ToArray();
        return ToElement(new { count = people.Length, people, nextCursor, hasMore = nextCursor is not null });
    }

    // AGW-GRAPH-009 synthetic group memberships. Names are fictional and carry no tenant data.
    private static readonly (string Id, string DisplayName, bool MailEnabled, bool SecurityEnabled)[] SyntheticGroups =
    [
        ("mock-group-0001", "Synthetic Project Alpha", true, false),
        ("mock-group-0002", "Synthetic Engineering Forum", true, true),
        ("mock-group-0003", "Synthetic Field Operations", false, true),
    ];

    private JsonElement ListMyGroups(IdentityContext identity, JsonElement args)
    {
        var top = LookupArguments.Top(args);
        var (page, nextCursor) = Page(identity, args, SyntheticGroups, top);
        var groups = page.Select(g => new { id = g.Id, displayName = g.DisplayName, mailEnabled = g.MailEnabled, securityEnabled = g.SecurityEnabled }).ToArray();
        return ToElement(new { count = groups.Length, groups, nextCursor, hasMore = nextCursor is not null });
    }

    private JsonElement ListJoinedTeams(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var top = LookupArguments.Top(args);
        var (page, nextCursor) = Page(identity, args, MockData.Teams(data), top);
        var teams = page.Select(t => new { id = t.Id, displayName = t.DisplayName, isArchived = t.IsArchived }).ToArray();
        return ToElement(new { count = teams.Length, teams, nextCursor, hasMore = nextCursor is not null });
    }

    private JsonElement ListTeamChannels(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var teamId = LookupArguments.TeamId(args);
        var top = LookupArguments.Top(args);
        var team = MockData.Teams(data).FirstOrDefault(t => string.Equals(t.Id, teamId, StringComparison.Ordinal)) ?? throw NotFound();
        var (page, nextCursor) = Page(identity, args, team.Channels, top);
        var channels = page.Select(c => new { id = c.Id, displayName = c.DisplayName, membershipType = c.MembershipType, isArchived = c.IsArchived }).ToArray();
        return ToElement(new { count = channels.Length, channels, nextCursor, hasMore = nextCursor is not null });
    }

    /// <summary>
    /// AGW-TMO-005. Synthetic availability: one busy hour at 09:00 UTC on the first day of the window, when it fits.
    /// Every address gets the same block, which is enough to exercise the output contract.
    /// </summary>
    private JsonElement GetFreeBusy(IdentityContext identity, JsonElement args)
    {
        var addresses = SchedulingArguments.Addresses(args, "addresses");
        var (start, end) = SchedulingArguments.Window(args);
        var block = new DateTimeOffset(start.UtcDateTime.Date.AddHours(9), TimeSpan.Zero);
        var fits = block >= start && block.AddHours(1) <= end;
        var schedules = addresses.Select(address =>
        {
            object[] items = fits ? new object[] { new { status = "busy", start = IsoUtc(block), end = IsoUtc(block.AddHours(1)) } } : Array.Empty<object>();
            return new { address, status = "ok", availabilityView = (string?)null, items, itemsTruncated = false };
        }).ToArray();
        return ToElement(new { count = schedules.Length, schedules });
    }

    /// <summary>
    /// AGW-TMO-005. Synthetic suggestions at 15:00 UTC on the first and second days of the window, when they fit. The
    /// response has the same shape as the Graph path and carries no locations or reasons.
    /// </summary>
    private JsonElement SuggestMeetingTimes(IdentityContext identity, JsonElement args)
    {
        var attendees = SchedulingArguments.Addresses(args, "attendees");
        var (start, end) = SchedulingArguments.Window(args);
        var duration = SchedulingArguments.BoundedInt(args, "duration_minutes", 30, 15, 480);
        var maxSuggestions = SchedulingArguments.BoundedInt(args, "max_suggestions", 5, 1, 10);
        var suggestions = new[] { 0, 1 }
            .Select(day => new DateTimeOffset(start.UtcDateTime.Date.AddDays(day).AddHours(15), TimeSpan.Zero))
            .Where(candidate => candidate >= start && candidate.AddMinutes(duration) <= end)
            .Take(maxSuggestions)
            .Select((candidate, index) => (object)new
            {
                order = index + 1,
                confidence = 80.0,
                start = IsoUtc(candidate),
                end = IsoUtc(candidate.AddMinutes(duration)),
                organizerAvailability = "free",
                attendeeAvailability = attendees.Select(address => new { address, availability = "free" }).ToArray(),
            })
            .ToArray();
        return ToElement(new { count = suggestions.Length, hasSuggestions = suggestions.Length > 0, suggestions });
    }

    private static string IsoUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH':'mm':'ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>AGW-SPO-004. Synthetic SharePoint lists for one site, paged like the Graph provider.</summary>
    private JsonElement ListSharePointLists(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var siteId = RequiredString(args, "site_id");
        var top = OptionalTop(args, 10);
        var matches = MockData.SharePointLists(data, siteId).OrderBy(l => l.Id, StringComparer.Ordinal).ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var lists = page.Select(l => new { id = l.Id, name = l.Name, displayName = l.DisplayName, webUrl = l.WebUrl }).ToArray();
        return ToElement(new { count = lists.Length, lists, nextCursor, hasMore = nextCursor is not null });
    }

    /// <summary>AGW-SPO-004. Synthetic list items, projected with the same rules as the Graph provider.</summary>
    private JsonElement ListSharePointListItems(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var siteId = RequiredString(args, "site_id");
        var listId = RequiredString(args, "list_id");
        var top = OptionalTop(args, 10);
        var matches = MockData.SharePointListItems(data, siteId, listId).OrderBy(i => i.Id, StringComparer.Ordinal).ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var items = page.Select(i =>
        {
            var (fields, truncated) = ListItemFields.Project(i.Fields);
            return (object)new
            {
                id = i.Id,
                webUrl = i.WebUrl,
                createdDateTime = i.CreatedDateTime.ToString("O"),
                lastModifiedDateTime = i.LastModifiedDateTime.ToString("O"),
                fieldsTruncated = truncated,
                fields,
            };
        }).ToArray();
        return ToElement(new { count = items.Length, items, nextCursor, hasMore = nextCursor is not null });
    }

    /// <summary>AGW-GRAPH-007. Synthetic Planner tasks, paged like the Graph provider, with only the declared fields.</summary>
    private JsonElement ListPlannerTasks(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var top = OptionalTop(args, 10);
        var matches = MockData.PlannerTasks(data).OrderBy(t => t.Id, StringComparer.Ordinal).ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var tasks = page.Select(PlannerTaskSummary).ToArray();
        return ToElement(new { count = tasks.Length, tasks, nextCursor, hasMore = nextCursor is not null });
    }

    private static object PlannerTaskSummary(MockData.MockPlannerTask t) => new
    {
        id = t.Id,
        title = t.Title,
        planId = t.PlanId,
        bucketId = t.BucketId,
        percentComplete = t.PercentComplete,
        priority = t.Priority,
        startDateTime = t.StartDateTime?.ToString("O"),
        dueDateTime = t.DueDateTime?.ToString("O"),
        createdDateTime = t.CreatedDateTime.ToString("O"),
        completedDateTime = t.CompletedDateTime?.ToString("O"),
        hasDescription = t.HasDescription,
    };

    private JsonElement SearchFiles(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var query = RequiredString(args, "query").Trim();
        if (query.Length is < 1 or > 200) throw Invalid("query must be 1-200 characters.");
        var top = OptionalTop(args, 10);
        var matches = data.Files
            .Where(f => f.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        f.Keywords.Any(k => k.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var results = page.Select(FileSummary).ToArray();
        return ToElement(new { query, count = results.Length, results, nextCursor, hasMore = nextCursor is not null });
    }

    /// <summary>
    /// The one synthetic plain-text file for AGW-SPO-005. It is kept out of the search dataset so no existing list or
    /// count changes. Every other item is refused the way the Graph provider refuses it: a folder as not_a_file, and
    /// anything else as unsupported_file_type, since the dataset holds no plain-text file.
    /// </summary>
    internal const string SyntheticTextItemId = "file-synthetic-notes";
    private const string SyntheticText = "Synthetic file text for the gateway tests. Nothing here came from a real tenant.";

    private static JsonElement ReadFileText(MockData.Dataset data, JsonElement args)
    {
        var driveId = RequiredString(args, "drive_id");
        var itemId = RequiredString(args, "item_id");
        var drive = data.Drives.FirstOrDefault(d => string.Equals(d.Id, driveId, StringComparison.Ordinal)) ?? throw NotFound();
        if (string.Equals(itemId, SyntheticTextItemId, StringComparison.Ordinal))
        {
            return ToElement(new
            {
                driveId = drive.Id,
                itemId,
                name = "Synthetic notes.txt",
                mimeType = "text/plain",
                byteCount = System.Text.Encoding.UTF8.GetByteCount(SyntheticText),
                characterCount = SyntheticText.Length,
                truncated = false,
                labelCheck = "not_enforced",
                text = SyntheticText,
            });
        }
        var file = data.Files.FirstOrDefault(f => string.Equals(f.DriveId, drive.Id, StringComparison.Ordinal) &&
                                                  string.Equals(f.Id, itemId, StringComparison.Ordinal))
            ?? throw NotFound();
        if (file.IsFolder)
        {
            throw new ProviderException("not_a_file", "Only files can be read as text. This item is a folder or another kind of item.");
        }
        throw new ProviderException("unsupported_file_type", "Only plain-text files can be read: text/plain, text/csv, text/markdown or application/json.");
    }

    private static JsonElement GetFileMetadata(MockData.Dataset data, JsonElement args)
    {
        var driveId = RequiredString(args, "drive_id");
        var itemId = RequiredString(args, "item_id");
        var drive = data.Drives.FirstOrDefault(d => string.Equals(d.Id, driveId, StringComparison.Ordinal))
            ?? throw NotFound();
        var file = data.Files.FirstOrDefault(f => string.Equals(f.DriveId, drive.Id, StringComparison.Ordinal) &&
                                                  string.Equals(f.Id, itemId, StringComparison.Ordinal))
            ?? throw NotFound();
        return ToElement(FileMetadata(file));
    }

    private JsonElement ListSites(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var query = OptionalString(args, "query");
        if (query is { Length: > 200 }) throw Invalid("query must be at most 200 characters.");
        if (string.IsNullOrWhiteSpace(query))
        {
            throw Invalid("query is required for delegated site discovery; unfiltered site enumeration is application-only.");
        }
        var top = OptionalTop(args, 10);
        var matches = data.Sites
            .Where(s => string.IsNullOrWhiteSpace(query) ||
                        s.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        (s.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(s => s.DisplayName, StringComparer.Ordinal)
            .ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var sites = page.Select(SiteSummary).ToArray();
        return ToElement(new { query = string.IsNullOrWhiteSpace(query) ? null : query, count = sites.Length, sites, nextCursor, hasMore = nextCursor is not null });
    }

    private static JsonElement GetSite(MockData.Dataset data, JsonElement args)
    {
        var siteId = RequiredString(args, "site_id");
        var site = data.Sites.FirstOrDefault(s => string.Equals(s.Id, siteId, StringComparison.Ordinal)) ?? throw NotFound();
        return ToElement(SiteSummary(site));
    }

    private JsonElement ListDrives(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var siteId = RequiredString(args, "site_id");
        var top = OptionalTop(args, 10);
        _ = data.Sites.FirstOrDefault(s => string.Equals(s.Id, siteId, StringComparison.Ordinal)) ?? throw NotFound();
        var matches = data.Drives
            .Where(d => string.Equals(d.SiteId, siteId, StringComparison.Ordinal))
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var drives = page.Select(d => new { id = d.Id, name = d.Name, driveType = d.DriveType, webUrl = d.WebUrl, owner = d.Owner }).ToArray();
        return ToElement(new { siteId, count = drives.Length, drives, nextCursor, hasMore = nextCursor is not null });
    }

    private JsonElement ListCalendarEvents(MockData.Dataset data, IdentityContext identity, JsonElement args, DateTimeOffset now)
    {
        var start = ParseUtc(RequiredString(args, "start"), "start");
        var end = ParseUtc(RequiredString(args, "end"), "end");
        ValidateRange(start, end);
        var top = OptionalTop(args, 10);
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var matches = new[]
        {
            new MockEvent($"evt-{data.Prefix}-allhands", "Monthly all-hands", day.AddDays(1).AddHours(9), day.AddDays(1).AddHours(10), "Online", true, "Alex Wilber"),
            new MockEvent($"evt-{data.Prefix}-finance-review", "Finance close review", day.AddDays(2).AddHours(13), day.AddDays(2).AddHours(14).AddMinutes(30), "Room 4.12", false, "Megan Bowen"),
            new MockEvent($"evt-{data.Prefix}-vendor-sync", "Vendor sync", day.AddDays(3).AddHours(15), day.AddDays(3).AddHours(15).AddMinutes(45), "Online", true, "Lena Kovacs"),
        }
        .Where(e => e.Start < end && e.End > start)
        .OrderBy(e => e.Start)
        .ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var events = page.Select(e => new
        {
            id = e.Id,
            subject = e.Subject,
            start = e.Start.ToString("O"),
            end = e.End.ToString("O"),
            isAllDay = false,
            isCancelled = false,
            isOnlineMeeting = e.IsOnline,
            location = e.Location,
            organizerName = e.Organizer,
        })
        .ToArray();
        return ToElement(new
        {
            start = start.ToString("O"),
            end = end.ToString("O"),
            count = events.Length,
            events,
            nextCursor,
            hasMore = nextCursor is not null,
        });
    }

    private JsonElement ListMailMetadata(MockData.Dataset data, IdentityContext identity, JsonElement args)
    {
        var top = OptionalTop(args, 10);
        var unreadOnly = OptionalBool(args, "unread_only", false);
        var matches = data.Messages
            .Where(m => !unreadOnly || !m.IsRead)
            .OrderByDescending(m => m.ReceivedDateTime)
            .ToArray();
        var (page, nextCursor) = Page(identity, args, matches, top);
        var messages = page.Select(MailMetadata).ToArray();
        return ToElement(new { count = messages.Length, messages, nextCursor, hasMore = nextCursor is not null });
    }

    private static JsonElement GetMessageMetadata(MockData.Dataset data, JsonElement args)
    {
        var id = RequiredString(args, "message_id");
        var message = data.Messages.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal)) ?? throw NotFound();
        return ToElement(MailMetadata(message));
    }

    /// <summary>The synthetic plain-text body that the mock returns for every known message (AGW-TMO-007).</summary>
    private const string SyntheticMailBodyText = "Synthetic plain-text body for the gateway tests.";

    private static JsonElement ReadMailBody(MockData.Dataset data, JsonElement args)
    {
        var id = RequiredString(args, "message_id");
        _ = data.Messages.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal)) ?? throw NotFound();
        var (text, truncated) = BoundedText.CutAtCharacters(SyntheticMailBodyText, new MailBodySettings().MaxCharacters);
        return ToElement(new { messageId = id, contentType = "text", text, characterCount = text.Length, truncated });
    }

    private static JsonElement SendEmail(JsonElement args, DateTimeOffset now)
    {
        if (!args.TryGetProperty("to", out var to) || to.ValueKind != JsonValueKind.Array) throw Invalid("to must be an array.");
        var recipients = to.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray();
        if (recipients.Length is < 1 or > 5 || recipients.Any(r => r.Length is < 3 or > 254)) throw Invalid("to must contain 1-5 valid email addresses.");
        var subject = RequiredString(args, "subject");
        var body = RequiredString(args, "body_text");
        if (subject.Length is < 1 or > 200) throw Invalid("subject must be 1-200 characters.");
        if (body.Length is < 1 or > 5000) throw Invalid("body_text must be 1-5000 characters.");
        return ToElement(new
        {
            accepted = true,
            messageId = "mock-mail-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
            submittedAt = now.ToString("O"),
        });
    }

    /// <summary>AGW-TMO-006. Validates exactly as the Graph provider does, then returns a synthetic event identifier. Nothing is created.</summary>
    private static JsonElement CreateMeeting(JsonElement args, DateTimeOffset now)
    {
        _ = MeetingArguments.Subject(args);
        _ = MeetingArguments.Attendees(args);
        _ = MeetingArguments.Window(args);
        _ = MeetingArguments.BodyText(args);
        return ToElement(new
        {
            accepted = true,
            eventId = "mock-event-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
            submittedAt = now.ToString("O"),
        });
    }

    /// <summary>AGW-SPO-006. Applies the same argument rules as the Graph provider and returns a synthetic identifier.</summary>
    private static JsonElement UploadTextFile(JsonElement args, DateTimeOffset now)
    {
        _ = FileUploadArguments.DriveId(args);
        _ = FileUploadArguments.ParentId(args);
        _ = FileUploadArguments.Name(args);
        var text = FileUploadArguments.ContentText(args, new FileWriteSettings().MaxBytes);
        return ToElement(new
        {
            accepted = true,
            itemId = "mock-file-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
            byteCount = Encoding.UTF8.GetByteCount(text),
            submittedAt = now.ToString("O"),
        });
    }

    private static JsonElement CreatePlannerTask(JsonElement args, DateTimeOffset now)
    {
        _ = PlannerTaskArguments.PlanId(args);
        _ = PlannerTaskArguments.OptionalBucketId(args);
        _ = PlannerTaskArguments.Title(args);
        _ = ArgumentTimes.OptionalOffsetUtc(args, "due_date");
        return ToElement(new
        {
            accepted = true,
            taskId = "mock-planner-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
            submittedAt = now.ToString("O"),
        });
    }

    private static JsonElement PostTeamsMessage(JsonElement args, DateTimeOffset now)
    {
        var teamId = RequiredString(args, "team_id");
        var channelId = RequiredString(args, "channel_id");
        var text = RequiredString(args, "message_text");
        if (teamId.Length > 128 || channelId.Length > 256) throw Invalid("Invalid Teams channel identifier.");
        if (text.Length is < 1 or > 4000) throw Invalid("message_text must be 1-4000 characters.");
        return ToElement(new
        {
            accepted = true,
            messageId = "mock-teams-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
            submittedAt = now.ToString("O"),
        });
    }

    private static object FileSummary(MockData.MockFile f) => new
    {
        id = f.Id,
        name = f.Name,
        driveId = f.DriveId,
        siteId = f.SiteId,
        webUrl = f.WebUrl,
        size = f.Size,
        lastModifiedDateTime = f.LastModifiedDateTime.ToString("O"),
        isFolder = f.IsFolder,
        mimeType = f.MimeType,
    };

    private static object FileMetadata(MockData.MockFile f) => new
    {
        id = f.Id,
        name = f.Name,
        driveId = f.DriveId,
        siteId = f.SiteId,
        webUrl = f.WebUrl,
        size = f.Size,
        lastModifiedDateTime = f.LastModifiedDateTime.ToString("O"),
        createdDateTime = f.CreatedDateTime.ToString("O"),
        isFolder = f.IsFolder,
        mimeType = f.MimeType,
        createdBy = f.CreatedBy,
        modifiedBy = f.ModifiedBy,
    };

    private static object SiteSummary(MockData.MockSite s) => new
    {
        id = s.Id,
        name = s.Name,
        displayName = s.DisplayName,
        webUrl = s.WebUrl,
        description = s.Description,
    };

    private static object MailMetadata(MockData.MockMessage m) => new
    {
        id = m.Id,
        subject = m.Subject,
        senderName = m.SenderName,
        senderAddress = m.SenderAddress,
        receivedDateTime = m.ReceivedDateTime.ToString("O"),
        isRead = m.IsRead,
        importance = m.Importance,
        hasAttachments = m.HasAttachments,
        conversationId = m.ConversationId,
    };

    private static JsonElement ListFileVersions(JsonElement arguments, DateTimeOffset now)
    {
        var itemId = RequiredString(arguments, "item_id");
        var top = OptionalTop(arguments, 10);
        var versions = new[]
        {
            new { id = "2.0", lastModifiedDateTime = now.AddHours(-2).ToString("O"), size = (long?)42100, modifiedBy = (string?)"Alex Rivera (Synthetic)" },
            new { id = "1.0", lastModifiedDateTime = now.AddDays(-1).ToString("O"), size = (long?)39800, modifiedBy = (string?)"Jordan Lee (Synthetic)" },
        }.Take(top).ToArray();
        return ToElement(new { itemId, versions });
    }

    private static JsonElement CreateMailDraft(JsonElement arguments, DateTimeOffset now)
    {
        _ = RequiredString(arguments, "subject");
        _ = RequiredString(arguments, "body");
        var draftId = $"draft_{Guid.NewGuid():N}";
        return ToElement(new
        {
            id = draftId,
            isDraft = true,
            webLink = (string?)$"https://outlook.office.com/mail/drafts/id/{draftId}",
            createdDateTime = now.ToString("O"),
        });
    }

    private static JsonElement ListChatMessages(JsonElement arguments, DateTimeOffset now)
    {
        var chatId = RequiredString(arguments, "chat_id");
        var top = OptionalTop(arguments, 10);
        var messages = new[]
        {
            new { id = "msg-synthetic-2", createdDateTime = now.AddMinutes(-12).ToString("O"), from = (string?)"Alex Rivera (Synthetic)", bodyPreview = "Shared the updated Q4 checklist in SharePoint." },
            new { id = "msg-synthetic-1", createdDateTime = now.AddHours(-1).ToString("O"), from = (string?)"Jordan Lee (Synthetic)", bodyPreview = "Ready for review before Friday." },
        }.Take(top).ToArray();
        return ToElement(new { chatId, messages });
    }

    private static JsonElement ToElement(object value) => JsonSerializer.SerializeToElement(value, JsonOptions);

    private static string RequiredString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} is required.");
        }
        return value.GetString() ?? throw Invalid($"{name} is required.");
    }

    private static string? OptionalString(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int OptionalTop(JsonElement args, int defaultValue)
    {
        if (!args.TryGetProperty("top", out var value)) return defaultValue;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var top) || top is < 1 or > 25)
        {
            throw Invalid("top must be an integer between 1 and 25.");
        }
        return top;
    }

    private static bool OptionalBool(JsonElement args, string name, bool defaultValue)
    {
        if (!args.TryGetProperty(name, out var value)) return defaultValue;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid($"{name} must be a boolean."),
        };
    }

    private static DateTimeOffset ParseUtc(string value, string name)
    {
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            throw Invalid($"{name} must be an ISO-8601 date-time.");
        }
        return parsed;
    }

    private static void ValidateRange(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start) throw Invalid("end must be after start.");
        if (end - start > TimeSpan.FromDays(90)) throw Invalid("The requested time range must not exceed 90 days.");
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);
    private static ProviderException NotFound() => new("not_found", "The requested resource was not found.");

    private sealed record MockEvent(string Id, string Subject, DateTimeOffset Start, DateTimeOffset End, string Location, bool IsOnline, string Organizer);
}
