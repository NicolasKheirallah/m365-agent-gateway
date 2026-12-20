using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;
using Microsoft.Graph;
using Microsoft.Graph.Me.SendMail;
using Microsoft.Graph.Search.Query;
using Microsoft.Graph.Me.Calendar.GetSchedule;
using Microsoft.Graph.Me.FindMeetingTimes;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// Live Microsoft Graph provider using the official Graph SDK and typed, metadata-only DTOs.
/// No raw Graph path is accepted from callers. The provider is compile-time integrated but has
/// not been live-verified without tenant credentials; UI, API, and audit responses must say so.
/// </summary>
public sealed class GraphMicrosoft365Provider : IMicrosoft365Provider
{
    public const string Id = "graph";
    private readonly TimeProvider timeProvider;
    private readonly ILogger<GraphMicrosoft365Provider> logger;
    private readonly HttpMessageHandler transport;
    private readonly GraphRetryPolicy retryPolicy;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly PaginationCursorService cursors;
    private readonly FileTextSettings fileText;
    private readonly FileWriteSettings fileWrite;
    private readonly MailBodySettings mailBody;

    /// <remarks>
    /// The handler never follows redirects, so a bearer token is not forwarded to a redirect target, and it keeps no
    /// cookies, so a cookie set by one download host is not sent to another (AGW-SPO-005).
    /// </remarks>
    public GraphMicrosoft365Provider(
        TimeProvider timeProvider,
        ILogger<GraphMicrosoft365Provider> logger,
        PaginationCursorService cursors,
        IOptions<GatewaySettings>? settings = null)
        : this(timeProvider, logger, cursors, new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) }, GraphRetryPolicy.Default, (duration, token) => Task.Delay(duration, token), settings?.Value.FileText, settings?.Value.FileWrite, settings?.Value.MailBody)
    {
    }

    /// <summary>
    /// Test seam: <paramref name="transport"/> is the innermost handler, so tests can script Graph
    /// responses without network access. Production always uses the public constructor.
    /// </summary>
    internal GraphMicrosoft365Provider(
        TimeProvider timeProvider,
        ILogger<GraphMicrosoft365Provider> logger,
        PaginationCursorService cursors,
        HttpMessageHandler transport,
        GraphRetryPolicy retryPolicy,
        Func<TimeSpan, CancellationToken, Task> delay,
        FileTextSettings? fileText = null,
        FileWriteSettings? fileWrite = null,
        MailBodySettings? mailBody = null)
    {
        this.timeProvider = timeProvider;
        this.logger = logger;
        this.cursors = cursors;
        this.transport = transport;
        this.retryPolicy = retryPolicy;
        this.delay = delay;
        this.fileText = fileText ?? new FileTextSettings();
        this.fileWrite = fileWrite ?? new FileWriteSettings();
        this.mailBody = mailBody ?? new MailBodySettings();
    }

    public string ProviderId => Id;
    public string DataSource => "microsoft-graph";
    public bool IsSynthetic => false;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    // Token acquisition currently requests only the global graph.microsoft.com resource scope.
    // Refuse sovereign Graph hosts until their matching authority and token resource are
    // configured and tested together; accepting them here would mismatch resource and token.
    private static readonly string[] AllowedGraphHosts =
    [
        "graph.microsoft.com",
    ];

    private static readonly string[] CalendarSelect =
        ["id", "subject", "start", "end", "isAllDay", "isCancelled", "isOnlineMeeting", "location", "organizer"];
    private static readonly string[] MailSelect =
        ["id", "subject", "sender", "receivedDateTime", "isRead", "importance", "hasAttachments", "conversationId"];
    private static readonly string[] SiteSelect = ["id", "name", "displayName", "webUrl", "description"];
    private static readonly string[] DriveSelect = ["id", "name", "driveType", "webUrl", "owner"];
    private static readonly string[] ListSelect = ["id", "name", "displayName", "webUrl"];
    private static readonly string[] UserSelect = ["id", "displayName", "mail", "userPrincipalName"];
    private static readonly string[] ChannelSelect = ["id", "displayName", "membershipType", "isArchived"];

    // Bounds for the lookups that Graph cannot page with $top (joinedTeams) and that are therefore listed whole,
    // then paged locally with sealed offsets. A list that stops at either bound reports hasMore without a cursor.
    private const int MaxLookupItems = 500;
    private const int MaxLookupGraphPages = 10;
    private const string LocalOffsetPrefix = "offset:";
    private static readonly string[] FileSelect =
        ["id", "name", "size", "lastModifiedDateTime", "createdDateTime", "webUrl", "file", "folder", "parentReference", "sharepointIds", "createdBy", "lastModifiedBy"];

    public async Task<ProviderResult> ExecuteAsync(
        IdentityContext identity,
        JsonElement arguments,
        DownstreamCredential? credential,
        CancellationToken cancellationToken)
    {
        if (credential is null || string.IsNullOrWhiteSpace(credential.AccessToken))
        {
            throw new ProviderException("missing_downstream_credential", "A downstream Microsoft Graph token is required.");
        }

        var (baseUrl, host) = ValidateBaseUrl(identity.DownstreamBaseUrl);
        // The transport disables redirects, so a bearer token is never forwarded to a redirect target.
        var trace = new GraphCallTrace();
        var retryHandler = new GraphReadRetryHandler(retryPolicy, timeProvider, delay, trace) { InnerHandler = transport };
        using var http = new HttpClient(retryHandler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        var graph = CreateClient(http, baseUrl, host, credential.AccessToken);
        var retryInvoker = new HttpMessageInvoker(retryHandler, disposeHandler: false);

        try
        {
            var data = identity.Operation switch
            {
                "m365_user_profile" => await GetProfileAsync(graph, identity.TenantId, cancellationToken),
                "m365_search_files" => await SearchFilesAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_search_sharepoint_files" => await SearchSharePointFilesAsync(graph, identity, arguments, cancellationToken),
                "m365_get_file_metadata" => await GetFileMetadataAsync(graph, arguments, cancellationToken),
                "m365_list_sites" => await ListSitesAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_get_site" => await GetSiteAsync(graph, arguments, cancellationToken),
                "m365_list_drives" => await ListDrivesAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_list_calendar_events" => await ListCalendarEventsAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_list_mail_metadata" => await ListMailMetadataAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_get_message_metadata" => await GetMessageMetadataAsync(graph, arguments, cancellationToken),
                "m365_send_email" => await SendEmailAsync(graph, arguments, cancellationToken),
                "m365_post_teams_message" => await PostTeamsMessageAsync(graph, arguments, cancellationToken),
                "m365_find_people" => await FindPeopleAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_list_joined_teams" => await ListJoinedTeamsAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_list_team_channels" => await ListTeamChannelsAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_list_planner_tasks" => await ListPlannerTasksAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_list_sharepoint_lists" => await ListSharePointListsAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_list_sharepoint_list_items" => await ListSharePointListItemsAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_get_free_busy" => await GetFreeBusyAsync(graph, baseUrl, arguments, cancellationToken),
                "m365_suggest_meeting_times" => await SuggestMeetingTimesAsync(graph, arguments, cancellationToken),
                "m365_create_meeting" => await CreateMeetingAsync(graph, arguments, cancellationToken),
                "m365_create_planner_task" => await CreatePlannerTaskAsync(graph, arguments, cancellationToken),
                "m365_list_my_groups" => await ListMyGroupsAsync(graph, identity, baseUrl, arguments, cancellationToken),
                "m365_read_file_text" => await ReadFileTextAsync(graph, retryInvoker, baseUrl, credential.AccessToken, arguments, cancellationToken),
                "m365_upload_text_file" => await UploadTextFileAsync(retryInvoker, baseUrl, credential.AccessToken, arguments, cancellationToken),
                "m365_read_mail_body" => await ReadMailBodyAsync(retryInvoker, baseUrl, credential.AccessToken, arguments, cancellationToken),
                "m365_list_file_versions" => await ListFileVersionsAsync(retryInvoker, baseUrl, credential.AccessToken, arguments, cancellationToken),
                "m365_create_mail_draft" => await CreateMailDraftAsync(retryInvoker, baseUrl, credential.AccessToken, arguments, cancellationToken),
                "m365_list_chat_messages" => await ListChatMessagesAsync(retryInvoker, baseUrl, credential.AccessToken, arguments, cancellationToken),
                _ => throw new ProviderException("unsupported_operation", "The Graph provider does not implement this operation."),
            };
            return new ProviderResult(data, DataSource, IsSynthetic: false, CallTrace: trace.Snapshot());
        }
        catch (ProviderException ex)
        {
            throw Failure(ex, trace);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Microsoft Graph request failed with status {StatusCode} for operation {Operation} (Graph request-id {GraphRequestId}).",
                ex.ResponseStatusCode, identity.Operation, trace.RequestId ?? "none");
            throw Failure(MapGraphError(ex.ResponseStatusCode, ExtractGraphErrorCode(ex)), trace);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Microsoft Graph network failure ({ErrorType}) for operation {Operation}.", ex.GetType().Name, identity.Operation);
            throw Failure(new ProviderException("provider_unavailable", "Microsoft Graph could not be reached.", transient: true), trace);
        }
        catch (JsonException)
        {
            logger.LogWarning("Microsoft Graph returned a malformed response for operation {Operation}.", identity.Operation);
            throw Failure(new ProviderException("invalid_provider_response", "Microsoft Graph returned an unexpected response."), trace);
        }
    }

    public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderHealth(
            ProviderHealthStatus.Unverified,
            "Graph provider is configured. This health check does not perform a live Microsoft Graph call; run connectivity diagnostics with a signed-in identity.",
            timeProvider.GetUtcNow(),
            LiveVerified: false));

    private static GraphServiceClient CreateClient(HttpClient http, string baseUrl, string host, string accessToken)
    {
        var tokenProvider = new StaticAccessTokenProvider(accessToken, host);
        var authProvider = new BaseBearerTokenAuthenticationProvider(tokenProvider);
        return new GraphServiceClient(http, authProvider, baseUrl);
    }

    private static async Task<JsonElement> GetProfileAsync(GraphServiceClient graph, string tenantId, CancellationToken ct)
    {
        var me = await graph.Me.GetAsync(cfg =>
        {
            cfg.QueryParameters.Select = ["id", "displayName", "userPrincipalName", "mail", "jobTitle", "officeLocation"];
        }, ct);
        if (me is null) throw new ProviderException("not_found", "The signed-in user profile was not returned.");
        return ToElement(new
        {
            id = me.Id ?? string.Empty,
            displayName = me.DisplayName ?? string.Empty,
            userPrincipalName = me.UserPrincipalName ?? string.Empty,
            mail = me.Mail,
            jobTitle = me.JobTitle,
            officeLocation = me.OfficeLocation,
            tenantId,
        });
    }

    private async Task<JsonElement> SearchFilesAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var query = RequiredString(args, "query").Trim();
        if (query.Length is < 1 or > 200) throw Invalid("query must be 1-200 characters.");
        var top = OptionalTop(args, 10);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/me/drive/root/search(";
        var continuation = ContinuationFor(identity, args, graphBase, expectedPath);
        var escaped = Uri.EscapeDataString(query.Replace("'", "''", StringComparison.Ordinal));
        var select = string.Join(",", FileSelect.Select(Uri.EscapeDataString));
        var url = continuation ?? $"{baseUrl}/me/drive/root/search(q='{escaped}')?$top={top}&$select={select}";
        var response = await graph.RequestAdapter.SendAsync(PageRequest(url), DriveItemCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: ct);
        var files = response?.Value ?? [];
        var results = files.Select(FileSummary).ToArray();
        return ToElement(new { query, count = results.Length, results, nextCursor = CursorFor(identity, args, response?.OdataNextLink, graphBase, expectedPath), hasMore = response?.OdataNextLink is not null });
    }

    /// <summary>
    /// AGW-GRAPH-004. Microsoft Search over SharePoint and OneDrive driveItems through <c>POST /search/query</c>. The
    /// search runs as the signed-in user, so Graph returns only items that user can open. The query text is sent as
    /// one JSON string in the body and never in the URL. Output is metadata only: the hit summary is a content snippet,
    /// so it is dropped, and no file content is read.
    /// </summary>
    private async Task<JsonElement> SearchSharePointFilesAsync(GraphServiceClient graph, IdentityContext identity, JsonElement args, CancellationToken ct)
    {
        var query = RequiredString(args, "query").Trim();
        if (query.Length is < 1 or > 200) throw Invalid("query must be 1-200 characters.");
        var top = OptionalTop(args, 10);
        var from = LocalOffsetFor(identity, args);
        var response = await graph.Search.Query.PostAsQueryPostResponseAsync(new QueryPostRequestBody
        {
            Requests =
            [
                new SearchRequest
                {
                    EntityTypes = [EntityType.DriveItem],
                    Query = new SearchQuery { QueryString = query },
                    From = from,
                    Size = top,
                },
            ],
        }, cancellationToken: ct);
        var containers = (response?.Value ?? []).SelectMany(r => r.HitsContainers ?? []).ToArray();
        var hits = containers.SelectMany(c => c.Hits ?? []).ToArray();
        var results = hits.Select(h => h.Resource).OfType<DriveItem>().Select(FileSummary).ToArray();
        // The next offset counts every hit Graph returned, so a page of hits without a driveItem still advances.
        // A "more results" flag with no hits yields no cursor, so a client cannot loop on an empty page.
        var moreAvailable = containers.Any(c => c.MoreResultsAvailable == true);
        var nextCursor = moreAvailable && hits.Length > 0 ? SealOffset(identity, args, from + hits.Length) : null;
        return ToElement(new { query, count = results.Length, results, nextCursor, hasMore = nextCursor is not null });
    }

    private static async Task<JsonElement> GetFileMetadataAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var driveId = RequiredPathId(args, "drive_id");
        var itemId = RequiredPathId(args, "item_id");
        var item = await graph.Drives[driveId].Items[itemId].GetAsync(cfg => cfg.QueryParameters.Select = FileSelect, ct);
        if (item is null) throw new ProviderException("not_found", "The requested resource was not found.");
        return ToElement(FileMetadata(item));
    }

    private async Task<JsonElement> ListSitesAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var query = OptionalString(args, "query");
        if (query is { Length: > 200 }) throw Invalid("query must be at most 200 characters.");
        var top = OptionalTop(args, 10);
        var isApplication = identity.AuthenticationMode == Core.Auth.AuthenticationMode.Application;
        if (string.IsNullOrWhiteSpace(query) && !isApplication)
        {
            throw Invalid("query is required for delegated site discovery; unfiltered site enumeration is application-only.");
        }

        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/sites";
        var continuation = ContinuationFor(identity, args, graphBase, expectedPath);
        var response = continuation is null
            ? await graph.Sites.GetAsync(cfg =>
            {
                cfg.QueryParameters.Search = string.IsNullOrWhiteSpace(query) ? null : query;
                cfg.QueryParameters.Top = top;
                cfg.QueryParameters.Select = SiteSelect;
            }, ct)
            : await graph.RequestAdapter.SendAsync(PageRequest(continuation), SiteCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: ct);
        var sites = (response?.Value ?? []).Select(SiteSummary).ToArray();
        return ToElement(new
        {
            query = string.IsNullOrWhiteSpace(query) ? null : query,
            count = sites.Length,
            sites,
            nextCursor = CursorFor(identity, args, response?.OdataNextLink, graphBase, expectedPath),
            hasMore = response?.OdataNextLink is not null,
        });
    }

    private static async Task<JsonElement> GetSiteAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var siteId = RequiredPathId(args, "site_id");
        var site = await graph.Sites[siteId].GetAsync(cfg => cfg.QueryParameters.Select = SiteSelect, ct);
        if (site is null) throw new ProviderException("not_found", "The requested resource was not found.");
        return ToElement(SiteSummary(site));
    }

    private async Task<JsonElement> ListDrivesAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var siteId = RequiredPathId(args, "site_id");
        var top = OptionalTop(args, 10);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/sites/" + siteId + "/drives";
        var continuation = ContinuationFor(identity, args, graphBase, expectedPath);
        var response = continuation is null
            ? await graph.Sites[siteId].Drives.GetAsync(cfg =>
            {
                cfg.QueryParameters.Top = top;
                cfg.QueryParameters.Select = DriveSelect;
            }, ct)
            : await graph.RequestAdapter.SendAsync(PageRequest(continuation), DriveCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: ct);
        var drives = (response?.Value ?? []).Select(d => new
        {
            id = d.Id ?? string.Empty,
            name = d.Name ?? string.Empty,
            driveType = d.DriveType?.ToString() ?? string.Empty,
            webUrl = d.WebUrl,
            owner = d.Owner?.User?.DisplayName,
        }).ToArray();
        return ToElement(new { siteId, count = drives.Length, drives, nextCursor = CursorFor(identity, args, response?.OdataNextLink, graphBase, expectedPath), hasMore = response?.OdataNextLink is not null });
    }

    private async Task<JsonElement> ListCalendarEventsAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var start = ParseUtc(RequiredString(args, "start"), "start");
        var end = ParseUtc(RequiredString(args, "end"), "end");
        ValidateRange(start, end);
        var top = OptionalTop(args, 10);
        const string utcPreference = "outlook.timezone=\"UTC\"";
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/me/calendarView";
        var continuation = ContinuationFor(identity, args, graphBase, expectedPath);
        var response = continuation is null
            ? await graph.Me.CalendarView.GetAsync(cfg =>
            {
                cfg.QueryParameters.StartDateTime = start.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
                cfg.QueryParameters.EndDateTime = end.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
                cfg.QueryParameters.Top = top;
                cfg.QueryParameters.Select = CalendarSelect;
                cfg.QueryParameters.Orderby = ["start/dateTime"];
                cfg.Headers.Add("Prefer", utcPreference);
            }, ct)
            : await graph.RequestAdapter.SendAsync(PageRequest(continuation, utcPreference), EventCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: ct);
        var events = (response?.Value ?? []).Select(e => new
        {
            id = e.Id ?? string.Empty,
            subject = e.Subject,
            start = e.Start?.DateTime ?? string.Empty,
            end = e.End?.DateTime ?? string.Empty,
            isAllDay = e.IsAllDay ?? false,
            isCancelled = e.IsCancelled ?? false,
            isOnlineMeeting = e.IsOnlineMeeting ?? false,
            location = e.Location?.DisplayName,
            organizerName = e.Organizer?.EmailAddress?.Name,
        }).ToArray();
        return ToElement(new
        {
            start = start.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            end = end.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            count = events.Length,
            events,
            nextCursor = CursorFor(identity, args, response?.OdataNextLink, graphBase, expectedPath),
            hasMore = response?.OdataNextLink is not null,
        });
    }

    private async Task<JsonElement> ListMailMetadataAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var top = OptionalTop(args, 10);
        var unreadOnly = OptionalBool(args, "unread_only", false);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/me/messages";
        var continuation = ContinuationFor(identity, args, graphBase, expectedPath);
        var response = continuation is null
            ? await graph.Me.Messages.GetAsync(cfg =>
            {
                cfg.QueryParameters.Top = top;
                cfg.QueryParameters.Select = MailSelect;
                cfg.QueryParameters.Orderby = ["receivedDateTime desc"];
                cfg.QueryParameters.Filter = unreadOnly ? "isRead eq false" : null;
            }, ct)
            : await graph.RequestAdapter.SendAsync(PageRequest(continuation), MessageCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: ct);
        var messages = (response?.Value ?? []).Select(MailMetadata).ToArray();
        return ToElement(new { count = messages.Length, messages, nextCursor = CursorFor(identity, args, response?.OdataNextLink, graphBase, expectedPath), hasMore = response?.OdataNextLink is not null });
    }

    private static async Task<JsonElement> GetMessageMetadataAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var messageId = RequiredPathId(args, "message_id");
        var message = await graph.Me.Messages[messageId].GetAsync(cfg => cfg.QueryParameters.Select = MailSelect, ct);
        if (message is null) throw new ProviderException("not_found", "The requested resource was not found.");
        return ToElement(MailMetadata(message));
    }

    private static async Task<JsonElement> SendEmailAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var to = RequiredStringArray(args, "to");
        if (to.Count is < 1 or > 5 || to.Any(r => r.Length is < 3 or > 254)) throw Invalid("to must contain 1-5 valid email addresses.");
        var subject = RequiredString(args, "subject");
        var body = RequiredString(args, "body_text");
        if (subject.Length is < 1 or > 200) throw Invalid("subject must be 1-200 characters.");
        if (body.Length is < 1 or > 5000) throw Invalid("body_text must be 1-5000 characters.");

        var requestBody = new SendMailPostRequestBody
        {
            Message = new Message
            {
                Subject = subject,
                Body = new ItemBody { ContentType = BodyType.Text, Content = body },
                ToRecipients = to.Select(address => new Recipient
                {
                    EmailAddress = new EmailAddress { Address = address },
                }).ToList(),
            },
            SaveToSentItems = true,
        };
        await graph.Me.SendMail.PostAsync(requestBody, cancellationToken: ct);
        var now = DateTimeOffset.UtcNow;
        return ToElement(new { accepted = true, messageId = (string?)null, submittedAt = now.ToString("O", CultureInfo.InvariantCulture) });
    }

    private static async Task<JsonElement> PostTeamsMessageAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var teamId = RequiredPathId(args, "team_id");
        var channelId = RequiredPathId(args, "channel_id");
        var text = RequiredString(args, "message_text");
        if (text.Length is < 1 or > 4000) throw Invalid("message_text must be 1-4000 characters.");
        var created = await graph.Teams[teamId].Channels[channelId].Messages.PostAsync(new ChatMessage
        {
            Body = new ItemBody { ContentType = BodyType.Text, Content = text },
        }, cancellationToken: ct);
        var now = DateTimeOffset.UtcNow;
        return ToElement(new { accepted = true, messageId = created?.Id, submittedAt = now.ToString("O", CultureInfo.InvariantCulture) });
    }

    /// <summary>
    /// AGW-TMO-006. One <c>POST /me/events</c>, sent once and never retried. Microsoft 365 sends an invitation to every
    /// attendee; no online meeting is requested. Times are sent in UTC with the zone named, and the body is plain text.
    /// </summary>
    private static async Task<JsonElement> CreateMeetingAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var subject = MeetingArguments.Subject(args);
        var attendees = MeetingArguments.Attendees(args);
        var (start, end) = MeetingArguments.Window(args);
        var body = MeetingArguments.BodyText(args);
        var created = await graph.Me.Events.PostAsync(new Event
        {
            Subject = subject,
            Body = body is null ? null : new ItemBody { ContentType = BodyType.Text, Content = body },
            Start = UtcTime(start),
            End = UtcTime(end),
            Attendees = attendees.Select(address => new Attendee
            {
                EmailAddress = new EmailAddress { Address = address },
                Type = AttendeeType.Required,
            }).ToList(),
        }, cancellationToken: ct);
        var now = DateTimeOffset.UtcNow;
        return ToElement(new { accepted = true, eventId = created?.Id, submittedAt = now.ToString("O", CultureInfo.InvariantCulture) });
    }

    private static async Task<JsonElement> CreatePlannerTaskAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var planId = PlannerTaskArguments.PlanId(args);
        var bucketId = PlannerTaskArguments.OptionalBucketId(args);
        var title = PlannerTaskArguments.Title(args);
        var dueDate = ArgumentTimes.OptionalOffsetUtc(args, "due_date");
        // The task is created with no assignments, so no assignee is notified by this call.
        var created = await graph.Planner.Tasks.PostAsync(new PlannerTask
        {
            PlanId = planId,
            BucketId = bucketId,
            Title = title,
            DueDateTime = dueDate,
        }, cancellationToken: ct);
        var now = DateTimeOffset.UtcNow;
        return ToElement(new { accepted = true, taskId = created?.Id, submittedAt = now.ToString("O", CultureInfo.InvariantCulture) });
    }

    private async Task<JsonElement> FindPeopleAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var query = LookupArguments.DirectoryQueryText(args);
        var top = LookupArguments.Top(args);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/users";
        var continuation = ContinuationFor(identity, args, graphBase, expectedPath);
        var response = continuation is null
            ? await graph.Users.GetAsync(cfg =>
            {
                // $search on directory objects requires the eventual consistency header. The quoted displayName form is the documented one.
                cfg.Headers.Add("ConsistencyLevel", "eventual");
                cfg.QueryParameters.Search = "\"displayName:" + query + "\"";
                cfg.QueryParameters.Count = true;
                cfg.QueryParameters.Orderby = ["displayName"];
                cfg.QueryParameters.Top = top;
                cfg.QueryParameters.Select = UserSelect;
            }, ct)
            : await graph.RequestAdapter.SendAsync(PageRequest(continuation, consistencyLevel: "eventual"), UserCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: ct);
        var people = (response?.Value ?? []).Select(u => new
        {
            id = u.Id ?? string.Empty,
            displayName = u.DisplayName ?? string.Empty,
            mail = u.Mail,
            userPrincipalName = u.UserPrincipalName,
        }).ToArray();
        return ToElement(new
        {
            count = people.Length,
            people,
            nextCursor = CursorFor(identity, args, response?.OdataNextLink, graphBase, expectedPath),
            hasMore = response?.OdataNextLink is not null,
        });
    }

    private async Task<JsonElement> ListMyGroupsAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var top = LookupArguments.Top(args);
        var offset = LocalOffsetFor(identity, args);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/me/memberOf";
        // memberOf is direct membership only and takes no query options here, so the pages are followed without $select,
        // $top or $filter. Only entries whose type is a group are kept; other directory objects are dropped.
        var (objects, incomplete) = await CollectAsync<DirectoryObject, DirectoryObjectCollectionResponse>(
            token => graph.Me.MemberOf.GetAsync(cancellationToken: token),
            (url, token) => graph.RequestAdapter.SendAsync(PageRequest(url), DirectoryObjectCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: token),
            response => response.Value ?? new List<DirectoryObject>(),
            response => response.OdataNextLink,
            graphBase,
            expectedPath,
            ct);
        var groups = objects.OfType<Group>().ToList();
        var page = groups.Skip(offset).Take(top).Select(g => new
        {
            id = g.Id ?? string.Empty,
            // Graph may return only the identifier and type for groups the app cannot read. Those names stay null.
            displayName = g.DisplayName,
            mailEnabled = g.MailEnabled,
            securityEnabled = g.SecurityEnabled,
        }).ToArray();
        var nextOffset = offset + page.Length;
        return ToElement(new
        {
            count = page.Length,
            groups = page,
            nextCursor = nextOffset < groups.Count ? SealOffset(identity, args, nextOffset) : null,
            hasMore = nextOffset < groups.Count || incomplete,
        });
    }

    private async Task<JsonElement> ListJoinedTeamsAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var top = LookupArguments.Top(args);
        var offset = LocalOffsetFor(identity, args);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/me/joinedTeams";
        // joinedTeams takes no OData query options, so the pages are followed without $select or $top.
        var (teams, incomplete) = await CollectAsync<Team, TeamCollectionResponse>(
            token => graph.Me.JoinedTeams.GetAsync(cancellationToken: token),
            (url, token) => graph.RequestAdapter.SendAsync(PageRequest(url), TeamCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: token),
            response => response.Value ?? new List<Team>(),
            response => response.OdataNextLink,
            graphBase,
            expectedPath,
            ct);
        var page = teams.Skip(offset).Take(top).Select(t => new
        {
            id = t.Id ?? string.Empty,
            displayName = t.DisplayName ?? string.Empty,
            isArchived = t.IsArchived ?? false,
        }).ToArray();
        var nextOffset = offset + page.Length;
        return ToElement(new
        {
            count = page.Length,
            teams = page,
            nextCursor = nextOffset < teams.Count ? SealOffset(identity, args, nextOffset) : null,
            hasMore = nextOffset < teams.Count || incomplete,
        });
    }

    private async Task<JsonElement> ListTeamChannelsAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var teamId = LookupArguments.TeamId(args);
        var top = LookupArguments.Top(args);
        var offset = LocalOffsetFor(identity, args);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/teams/" + teamId + "/channels";
        var (channels, incomplete) = await CollectAsync<Channel, ChannelCollectionResponse>(
            token => graph.Teams[teamId].Channels.GetAsync(cfg => cfg.QueryParameters.Select = ChannelSelect, token),
            (url, token) => graph.RequestAdapter.SendAsync(PageRequest(url), ChannelCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: token),
            response => response.Value ?? new List<Channel>(),
            response => response.OdataNextLink,
            graphBase,
            expectedPath,
            ct);
        var page = channels.Skip(offset).Take(top).Select(c => new
        {
            id = c.Id ?? string.Empty,
            displayName = c.DisplayName ?? string.Empty,
            membershipType = c.MembershipType?.ToString()?.ToLowerInvariant(),
            isArchived = c.IsArchived ?? false,
        }).ToArray();
        var nextOffset = offset + page.Length;
        return ToElement(new
        {
            count = page.Length,
            channels = page,
            nextCursor = nextOffset < channels.Count ? SealOffset(identity, args, nextOffset) : null,
            hasMore = nextOffset < channels.Count || incomplete,
        });
    }

    /// <summary>Most time blocks returned for one schedule. A longer schedule is returned with <c>itemsTruncated</c> set.</summary>
    private const int MaxBlocksPerSchedule = 100;

    /// <summary>Most characters of the availability view returned. Two weeks at 30-minute intervals is 672 characters.</summary>
    private const int MaxAvailabilityViewLength = 1000;

    /// <summary>Asks Graph for times in UTC, so every returned time can be read without a time zone conversion.</summary>
    private const string UtcPreference = "outlook.timezone=\"UTC\"";

    /// <summary>
    /// AGW-TMO-005. Availability through <c>POST /me/calendar/getSchedule</c>, which Learn lists for least privileged
    /// delegated <c>Calendars.ReadBasic</c>. Only each block's status and UTC start and end leave the provider; subjects
    /// and locations are never copied. A schedule that Graph reports as failed, or with a time that is not in UTC, is
    /// returned as <c>unavailable</c>, never as free time.
    /// </summary>
    private static async Task<JsonElement> GetFreeBusyAsync(GraphServiceClient graph, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var addresses = SchedulingArguments.Addresses(args, "addresses");
        var (start, end) = SchedulingArguments.Window(args);
        // The body is written here with Learn's camelCase names. The generated request body serializes these
        // properties in PascalCase, which Learn does not document for getSchedule.
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schedules = addresses,
            startTime = new { dateTime = UtcText(start), timeZone = "UTC" },
            endTime = new { dateTime = UtcText(end), timeZone = "UTC" },
            availabilityViewInterval = 30,
        });
        var request = new RequestInformation
        {
            HttpMethod = Method.POST,
            URI = new Uri(baseUrl.TrimEnd('/') + "/me/calendar/getSchedule"),
        };
        request.Headers.Add("Prefer", UtcPreference);
        request.SetStreamContent(new MemoryStream(json), "application/json");
        var response = await graph.RequestAdapter.SendAsync(request, GetSchedulePostResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: ct);
        var schedules = (response?.Value ?? []).Select(FreeBusySchedule).ToArray();
        return ToElement(new { count = schedules.Length, schedules });
    }

    private static object FreeBusySchedule(ScheduleInformation info)
    {
        var address = info.ScheduleId ?? string.Empty;
        if (info.Error is not null) return UnavailableSchedule(address);

        var blocks = new List<(string Status, DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var item in info.ScheduleItems ?? [])
        {
            if (!TryUtc(item.Start, out var start) || !TryUtc(item.End, out var end)) return UnavailableSchedule(address);
            blocks.Add((item.Status is { } status ? FreeBusyName(status) : "unknown", start, end));
        }

        var view = info.AvailabilityView;
        return new
        {
            address,
            status = "ok",
            availabilityView = view is null ? null : view[..Math.Min(view.Length, MaxAvailabilityViewLength)],
            items = blocks.Take(MaxBlocksPerSchedule).Select(b => new { status = b.Status, start = IsoUtc(b.Start), end = IsoUtc(b.End) }).ToArray(),
            itemsTruncated = blocks.Count > MaxBlocksPerSchedule,
        };
    }

    private static object UnavailableSchedule(string address) => new
    {
        address,
        status = "unavailable",
        availabilityView = (string?)null,
        items = Array.Empty<object>(),
        itemsTruncated = false,
    };

    /// <summary>
    /// AGW-TMO-005. Suggested times through <c>POST /me/findMeetingTimes</c>, which Learn lists for least privileged
    /// delegated <c>Calendars.Read.Shared</c> and no application permission. The request asks only for suggested times, so
    /// no event is created. Locations, suggestion reasons and the empty-result text are not returned. A suggestion whose
    /// time is not in UTC is dropped rather than guessed.
    /// </summary>
    private static async Task<JsonElement> SuggestMeetingTimesAsync(GraphServiceClient graph, JsonElement args, CancellationToken ct)
    {
        var attendees = SchedulingArguments.Addresses(args, "attendees");
        var (start, end) = SchedulingArguments.Window(args);
        var durationMinutes = SchedulingArguments.BoundedInt(args, "duration_minutes", 30, 15, 480);
        var maxSuggestions = SchedulingArguments.BoundedInt(args, "max_suggestions", 5, 1, 10);
        var body = new FindMeetingTimesPostRequestBody
        {
            Attendees = attendees.Select(address => new AttendeeBase
            {
                Type = AttendeeType.Required,
                EmailAddress = new EmailAddress { Address = address },
            }).ToList(),
            MeetingDuration = TimeSpan.FromMinutes(durationMinutes),
            MaxCandidates = maxSuggestions,
            MinimumAttendeePercentage = 100,
            ReturnSuggestionReasons = false,
            TimeConstraint = new TimeConstraint
            {
                ActivityDomain = ActivityDomain.Work,
                TimeSlots = [new TimeSlot { Start = UtcTime(start), End = UtcTime(end) }],
            },
        };
        var result = await graph.Me.FindMeetingTimes.PostAsync(body, cfg => cfg.Headers.Add("Prefer", UtcPreference), cancellationToken: ct);

        var suggestions = new List<object>();
        foreach (var suggestion in result?.MeetingTimeSuggestions ?? [])
        {
            if (suggestions.Count == maxSuggestions) break;
            var slot = suggestion.MeetingTimeSlot;
            if (slot is null || !TryUtc(slot.Start, out var slotStart) || !TryUtc(slot.End, out var slotEnd)) continue;
            suggestions.Add(new
            {
                order = suggestion.Order,
                confidence = suggestion.Confidence,
                start = IsoUtc(slotStart),
                end = IsoUtc(slotEnd),
                organizerAvailability = suggestion.OrganizerAvailability is { } organizer ? FreeBusyName(organizer) : null,
                attendeeAvailability = (suggestion.AttendeeAvailability ?? []).Select(a => new
                {
                    address = a.Attendee?.EmailAddress?.Address ?? string.Empty,
                    availability = a.Availability is { } availability ? FreeBusyName(availability) : null,
                }).ToArray(),
            });
        }
        return ToElement(new { count = suggestions.Count, hasSuggestions = suggestions.Count > 0, suggestions });
    }

    private static DateTimeTimeZone UtcTime(DateTimeOffset value) => new()
    {
        DateTime = UtcText(value),
        TimeZone = "UTC",
    };

    private static string UtcText(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Reads a Graph date-time that is explicitly in UTC. Any other zone, or a missing one, is not trusted.</summary>
    private static bool TryUtc(DateTimeTimeZone? value, out DateTimeOffset result)
    {
        result = default;
        return value?.DateTime is { } text
            && string.Equals(value.TimeZone, "UTC", StringComparison.OrdinalIgnoreCase)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out result);
    }

    private static string IsoUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Graph's free/busy enum as a camel-cased name, so <c>WorkingElsewhere</c> becomes <c>workingElsewhere</c>.</summary>
    private static string FreeBusyName(FreeBusyStatus status)
    {
        var name = status.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>
    /// AGW-SPO-004. Lists of one site through <c>GET /sites/{site-id}/lists</c>, with a narrow <c>$select</c> and no
    /// <c>$top</c>, since Learn documents no <c>$top</c> for this request. Pages are followed and then paged locally.
    /// Lists with the system facet are excluded: Graph hides them unless <c>system</c> is selected, and the filter here is a second check.
    /// </summary>
    private async Task<JsonElement> ListSharePointListsAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var siteId = RequiredPathId(args, "site_id");
        var top = OptionalTop(args, 10);
        var offset = LocalOffsetFor(identity, args);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/sites/" + siteId + "/lists";
        var (lists, incomplete) = await CollectAsync<Microsoft.Graph.Models.List, ListCollectionResponse>(
            token => graph.Sites[siteId].Lists.GetAsync(cfg => cfg.QueryParameters.Select = ListSelect, token),
            (url, token) => graph.RequestAdapter.SendAsync(PageRequest(url), ListCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: token),
            response => response.Value ?? new List<Microsoft.Graph.Models.List>(),
            response => response.OdataNextLink,
            graphBase,
            expectedPath,
            ct);
        var visible = lists.Where(l => l.System is null).ToList();
        var page = visible.Skip(offset).Take(top).Select(l => new
        {
            id = l.Id ?? string.Empty,
            name = l.Name,
            displayName = l.DisplayName,
            webUrl = l.WebUrl,
        }).ToArray();
        var nextOffset = offset + page.Length;
        return ToElement(new
        {
            count = page.Length,
            lists = page,
            nextCursor = nextOffset < visible.Count ? SealOffset(identity, args, nextOffset) : null,
            hasMore = nextOffset < visible.Count || incomplete,
        });
    }

    /// <summary>
    /// AGW-SPO-004. Items of one list through <c>GET /sites/{site-id}/lists/{list-id}/items</c> with <c>$expand=fields</c>,
    /// which Learn documents, and no <c>$top</c>. Pages are followed and then paged locally. Only the item identifiers,
    /// dates and the projected field values leave the provider (see <see cref="ListItemFields"/>).
    /// </summary>
    private async Task<JsonElement> ListSharePointListItemsAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var siteId = RequiredPathId(args, "site_id");
        var listId = RequiredPathId(args, "list_id");
        var top = OptionalTop(args, 10);
        var offset = LocalOffsetFor(identity, args);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/sites/" + siteId + "/lists/" + listId + "/items";
        var (items, incomplete) = await CollectAsync<ListItem, ListItemCollectionResponse>(
            token => graph.Sites[siteId].Lists[listId].Items.GetAsync(cfg => cfg.QueryParameters.Expand = ["fields"], token),
            (url, token) => graph.RequestAdapter.SendAsync(PageRequest(url), ListItemCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: token),
            response => response.Value ?? new List<ListItem>(),
            response => response.OdataNextLink,
            graphBase,
            expectedPath,
            ct);
        var page = items.Skip(offset).Take(top).Select(ListItemSummary).ToArray();
        var nextOffset = offset + page.Length;
        return ToElement(new
        {
            count = page.Length,
            items = page,
            nextCursor = nextOffset < items.Count ? SealOffset(identity, args, nextOffset) : null,
            hasMore = nextOffset < items.Count || incomplete,
        });
    }

    private static object ListItemSummary(ListItem item)
    {
        var (fields, truncated) = ListItemFields.Project(item.Fields?.AdditionalData ?? new Dictionary<string, object>());
        return new
        {
            id = item.Id ?? string.Empty,
            webUrl = item.WebUrl,
            createdDateTime = item.CreatedDateTime?.ToString("O", CultureInfo.InvariantCulture),
            lastModifiedDateTime = item.LastModifiedDateTime?.ToString("O", CultureInfo.InvariantCulture),
            fieldsTruncated = truncated,
            fields,
        };
    }

    /// <summary>
    /// AGW-GRAPH-007. Tasks assigned to the signed-in user through <c>GET /me/planner/tasks</c>, which Learn documents
    /// with no query options, so the pages are followed without any and then paged locally with sealed offsets. Only
    /// identifiers, the title, progress, priority and dates leave the provider: task details, assignments and creator
    /// identities are not requested into the output.
    /// </summary>
    private async Task<JsonElement> ListPlannerTasksAsync(GraphServiceClient graph, IdentityContext identity, string baseUrl, JsonElement args, CancellationToken ct)
    {
        var top = OptionalTop(args, 10);
        var offset = LocalOffsetFor(identity, args);
        var graphBase = new Uri(baseUrl);
        var expectedPath = graphBase.AbsolutePath.TrimEnd('/') + "/me/planner/tasks";
        var (tasks, incomplete) = await CollectAsync<PlannerTask, PlannerTaskCollectionResponse>(
            token => graph.Me.Planner.Tasks.GetAsync(cancellationToken: token),
            (url, token) => graph.RequestAdapter.SendAsync(PageRequest(url), PlannerTaskCollectionResponse.CreateFromDiscriminatorValue, errorMapping: null, cancellationToken: token),
            response => response.Value ?? new List<PlannerTask>(),
            response => response.OdataNextLink,
            graphBase,
            expectedPath,
            ct);
        var page = tasks.Skip(offset).Take(top).Select(PlannerTaskSummary).ToArray();
        var nextOffset = offset + page.Length;
        return ToElement(new
        {
            count = page.Length,
            tasks = page,
            nextCursor = nextOffset < tasks.Count ? SealOffset(identity, args, nextOffset) : null,
            hasMore = nextOffset < tasks.Count || incomplete,
        });
    }

    /// <summary>
    /// Follows Graph next links, each validated against the expected collection, until the list ends or a bound is reached.
    /// Returns at most <see cref="MaxLookupItems"/> items; the flag is true when more items exist than were returned.
    /// </summary>
    private async Task<(List<T> Items, bool Incomplete)> CollectAsync<T, TResponse>(
        Func<CancellationToken, Task<TResponse?>> firstPage,
        Func<string, CancellationToken, Task<TResponse?>> nextPage,
        Func<TResponse, IEnumerable<T>> itemsOf,
        Func<TResponse, string?> nextLinkOf,
        Uri graphBase,
        string expectedPath,
        CancellationToken ct)
        where TResponse : class
    {
        var items = new List<T>();
        var pages = 1;
        var response = await firstPage(ct);
        while (true)
        {
            if (response is not null) items.AddRange(itemsOf(response));
            var next = response is null ? null : nextLinkOf(response);
            if (items.Count >= MaxLookupItems)
            {
                return (items.Take(MaxLookupItems).ToList(), items.Count > MaxLookupItems || next is not null);
            }
            if (next is null) return (items, false);
            if (pages >= MaxLookupGraphPages || !FollowableLink(next, graphBase, expectedPath)) return (items, true);
            response = await nextPage(next, ct);
            pages++;
        }
    }

    private bool FollowableLink(string nextLink, Uri graphBase, string expectedPath)
    {
        try
        {
            _ = GraphPageLinks.Accept(nextLink, graphBase, expectedPath);
            return true;
        }
        catch (ProviderException)
        {
            logger.LogWarning("Microsoft Graph returned a paging link the gateway does not follow; the list is returned as incomplete.");
            return false;
        }
    }

    /// <summary>The position of a local page, read from a cursor sealed by this gateway. Zero when the call has no cursor.</summary>
    private int LocalOffsetFor(IdentityContext identity, JsonElement args)
    {
        if (!args.TryGetProperty(PaginationCursorService.ArgumentName, out var value)) return 0;
        if (value.ValueKind != JsonValueKind.String) throw new ProviderException("invalid_cursor", "The pagination cursor is not valid for this request.");
        var opened = cursors.Open(value.GetString()!, PaginationBinding.For(identity, args));
        if (!opened.StartsWith(LocalOffsetPrefix, StringComparison.Ordinal)
            || !int.TryParse(opened.AsSpan(LocalOffsetPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
            || offset < 0)
        {
            throw new ProviderException("invalid_cursor", "The pagination cursor is not valid for this request.");
        }
        return offset;
    }

    private string? SealOffset(IdentityContext identity, JsonElement args, int offset)
    {
        var cursor = cursors.Seal(PaginationBinding.For(identity, args), LocalOffsetPrefix + offset.ToString(CultureInfo.InvariantCulture));
        return cursor.Length <= PaginationCursorService.MaxCursorLength ? cursor : null;
    }

    private static object FileSummary(DriveItem item) => new
    {
        id = item.Id ?? string.Empty,
        name = item.Name ?? string.Empty,
        driveId = item.ParentReference?.DriveId ?? string.Empty,
        siteId = item.SharepointIds?.SiteId ?? item.ParentReference?.SiteId,
        webUrl = item.WebUrl,
        size = item.Size,
        lastModifiedDateTime = item.LastModifiedDateTime?.ToString("O", CultureInfo.InvariantCulture),
        isFolder = item.Folder is not null,
        mimeType = item.File?.MimeType,
    };

    private static object FileMetadata(DriveItem item) => new
    {
        id = item.Id ?? string.Empty,
        name = item.Name ?? string.Empty,
        driveId = item.ParentReference?.DriveId ?? string.Empty,
        siteId = item.SharepointIds?.SiteId ?? item.ParentReference?.SiteId,
        webUrl = item.WebUrl,
        size = item.Size,
        lastModifiedDateTime = item.LastModifiedDateTime?.ToString("O", CultureInfo.InvariantCulture),
        createdDateTime = item.CreatedDateTime?.ToString("O", CultureInfo.InvariantCulture),
        isFolder = item.Folder is not null,
        mimeType = item.File?.MimeType,
        createdBy = item.CreatedBy?.User?.DisplayName,
        modifiedBy = item.LastModifiedBy?.User?.DisplayName,
    };

    private static object SiteSummary(Site site) => new
    {
        id = site.Id ?? string.Empty,
        name = site.Name ?? string.Empty,
        displayName = site.DisplayName ?? site.Name ?? string.Empty,
        webUrl = site.WebUrl,
        description = site.Description,
    };

    private static object MailMetadata(Message message) => new
    {
        id = message.Id ?? string.Empty,
        subject = message.Subject,
        senderName = message.Sender?.EmailAddress?.Name ?? message.From?.EmailAddress?.Name,
        senderAddress = message.Sender?.EmailAddress?.Address ?? message.From?.EmailAddress?.Address,
        receivedDateTime = message.ReceivedDateTime?.ToString("O", CultureInfo.InvariantCulture),
        isRead = message.IsRead ?? false,
        importance = message.Importance?.ToString()?.ToLowerInvariant(),
        hasAttachments = message.HasAttachments ?? false,
        conversationId = message.ConversationId,
    };

    private static object PlannerTaskSummary(PlannerTask task) => new
    {
        id = task.Id ?? string.Empty,
        title = task.Title,
        planId = task.PlanId,
        bucketId = task.BucketId,
        percentComplete = task.PercentComplete,
        priority = task.Priority,
        startDateTime = task.StartDateTime?.ToString("O", CultureInfo.InvariantCulture),
        dueDateTime = task.DueDateTime?.ToString("O", CultureInfo.InvariantCulture),
        createdDateTime = task.CreatedDateTime?.ToString("O", CultureInfo.InvariantCulture),
        completedDateTime = task.CompletedDateTime?.ToString("O", CultureInfo.InvariantCulture),
        hasDescription = task.HasDescription ?? false,
    };

    /// <summary>
    /// The Graph URL to request for a list call. Null on the first page. On later pages the cursor is opened
    /// (authentic, unexpired, bound to this caller and arguments) and its link is validated again before use.
    /// </summary>
    private string? ContinuationFor(IdentityContext identity, JsonElement args, Uri graphBase, string expectedPath)
    {
        if (!args.TryGetProperty(PaginationCursorService.ArgumentName, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) throw new ProviderException("invalid_cursor", "The pagination cursor is not valid for this request.");
        var continuation = cursors.Open(value.GetString()!, PaginationBinding.For(identity, args));
        _ = GraphPageLinks.Accept(continuation, graphBase, expectedPath);
        return continuation;
    }

    /// <summary>
    /// Seals the validated next link of this page into a cursor. Null when Graph reports no further page, and
    /// also when its link is not one the gateway will follow: the page itself is still good, so it is returned
    /// with hasMore=true instead of failing the call.
    /// </summary>
    private string? CursorFor(IdentityContext identity, JsonElement args, string? nextLink, Uri graphBase, string expectedPath)
    {
        if (nextLink is null) return null;
        try
        {
            _ = GraphPageLinks.Accept(nextLink, graphBase, expectedPath);
        }
        catch (ProviderException)
        {
            logger.LogWarning("Microsoft Graph returned a paging link the gateway does not follow for operation {Operation}; returning this page without a cursor.", identity.Operation);
            return null;
        }
        var cursor = cursors.Seal(PaginationBinding.For(identity, args), nextLink);
        return cursor.Length <= PaginationCursorService.MaxCursorLength ? cursor : null;
    }

    private static RequestInformation PageRequest(string url, string? prefer = null, string? consistencyLevel = null)
    {
        var request = new RequestInformation { HttpMethod = Method.GET, URI = new Uri(url) };
        if (prefer is not null) request.Headers.Add("Prefer", prefer);
        if (consistencyLevel is not null) request.Headers.Add("ConsistencyLevel", consistencyLevel);
        return request;
    }

    private static (string BaseUrl, string Host) ValidateBaseUrl(string? configured)
    {
        var baseUrl = (configured ?? "https://graph.microsoft.com/v1.0").TrimEnd('/');
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !AllowedGraphHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase) ||
            !string.Equals(uri.AbsolutePath.TrimEnd('/'), "/v1.0", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ProviderException("provider_configuration_error", "The Microsoft Graph endpoint is not an approved HTTPS v1.0 endpoint.");
        }
        return (baseUrl, uri.Host);
    }

    /// <summary>Re-issues a failure with the call's support identifiers and Retry-After attached. Only the safe message is kept.</summary>
    private static ProviderException Failure(ProviderException error, GraphCallTrace trace) =>
        new(error.Code, error.SafeMessage, error.Transient)
        {
            RetryAfterSeconds = trace.RetryAfterSeconds,
            CallTrace = trace.Snapshot(),
        };

    /// <summary>The only MIME types a file-text read accepts (AGW-SPO-005). A file with no MIME type is refused.</summary>
    private static readonly string[] FileTextMimeTypes = ["text/plain", "text/csv", "text/markdown", "application/json"];

    /// <summary>
    /// Host suffixes a file download may redirect to (AGW-SPO-005). Learn documents the 302 target only as a
    /// pre-authenticated URL and does not list the hosts that serve it; the example it shows is a 1drv.com host, and the
    /// SharePoint suffix is an inference. Neither is verified live.
    /// </summary>
    private static readonly string[] FileTextDownloadHostSuffixes = [".sharepoint.com", ".1drv.com"];

    /// <summary>
    /// AGW-SPO-005. Reads one plain-text file. The item is checked for kind, type and declared size, then the sensitivity
    /// label is checked (AGW-SPO-007), and only then is the content requested. The content is streamed under the byte cap
    /// and the text is returned cut at the character cap. Nothing is logged and no content is stored.
    /// </summary>
    private async Task<JsonElement> ReadFileTextAsync(
        GraphServiceClient graph,
        HttpMessageInvoker graphInvoker,
        string baseUrl,
        string accessToken,
        JsonElement args,
        CancellationToken ct)
    {
        var driveId = RequiredPathId(args, "drive_id");
        var itemId = RequiredPathId(args, "item_id");
        var item = await graph.Drives[driveId].Items[itemId].GetAsync(cfg => cfg.QueryParameters.Select = FileSelect, ct);
        if (item is null) throw new ProviderException("not_found", "The requested resource was not found.");
        if (item.File is null) throw new ProviderException("not_a_file", "Only files can be read as text. This item is a folder or another kind of item.");
        var mimeType = NormalizeMimeType(item.File.MimeType);
        if (mimeType is null || !FileTextMimeTypes.Contains(mimeType, StringComparer.Ordinal))
        {
            throw new ProviderException("unsupported_file_type", "Only plain-text files can be read: text/plain, text/csv, text/markdown or application/json.");
        }
        if (item.Size is { } declaredSize && declaredSize > fileText.MaxBytes)
        {
            throw new ProviderException("file_too_large", "The file is larger than the gateway's byte limit, so it was not read.");
        }

        var labelCheck = await SensitivityLabelGate.EnforceAsync(
            fileText.SensitivityLabels,
            token => SensitivityLabelReader.ReadAsync(graphInvoker, new Uri(baseUrl, UriKind.Absolute), driveId, itemId, accessToken, token),
            ct);

        var bytes = await DownloadFileAsync(graphInvoker, new Uri(baseUrl, UriKind.Absolute), driveId, itemId, accessToken, ct);
        var (text, truncated) = DecodePlainText(bytes, fileText.MaxCharacters);
        return ToElement(new
        {
            driveId,
            itemId,
            name = item.Name ?? string.Empty,
            mimeType,
            byteCount = bytes.Length,
            characterCount = text.Length,
            truncated,
            labelCheck,
            text,
        });
    }

    /// <summary>
    /// Requests <c>GET /content</c> with the Graph token. Learn documents a 302 to a pre-authenticated URL, which is
    /// followed by hand: the target must pass <see cref="DownloadTarget"/>, is requested without the token and without
    /// cookies, and may redirect no further.
    /// </summary>
    private async Task<byte[]> DownloadFileAsync(
        HttpMessageInvoker graphInvoker,
        Uri graphBase,
        string driveId,
        string itemId,
        string accessToken,
        CancellationToken ct)
    {
        var url = new Uri(
            $"{graphBase.AbsoluteUri.TrimEnd('/')}/drives/{Uri.EscapeDataString(driveId)}/items/{Uri.EscapeDataString(itemId)}/content",
            UriKind.Absolute);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var first = await graphInvoker.SendAsync(request, ct);
        if (!IsRedirect(first.StatusCode))
        {
            return await ReadContentAsync(first, ct);
        }

        var target = DownloadTarget(first.Headers.Location);
        using var download = new HttpRequestMessage(HttpMethod.Get, target);
        using var unauthenticated = new HttpMessageInvoker(transport, disposeHandler: false);
        using var second = await unauthenticated.SendAsync(download, ct);
        if (IsRedirect(second.StatusCode))
        {
            throw new ProviderException("download_redirect_refused", "The file download redirected again, so it was not followed.");
        }
        return await ReadContentAsync(second, ct);
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>Accepts only an absolute https URL on port 443 with no credentials and an allow-listed host.</summary>
    private static Uri DownloadTarget(Uri? location)
    {
        if (!IsAllowedTransferTarget(location))
        {
            throw new ProviderException("download_host_not_allowed", "The file download redirected to a location the gateway does not follow.");
        }
        return location!;
    }

    /// <summary>
    /// The rule shared by file downloads and upload sessions (AGW-SPO-005, AGW-SPO-006): absolute https, port 443, no
    /// credentials, and a host that ends in an allow-listed suffix. Learn does not list these hosts, so the suffixes are inferred.
    /// </summary>
    private static bool IsAllowedTransferTarget(Uri? location)
    {
        if (location is null || !location.IsAbsoluteUri || location.Scheme != Uri.UriSchemeHttps || location.Port != 443 || location.UserInfo.Length > 0)
        {
            return false;
        }
        var host = location.DnsSafeHost.ToLowerInvariant();
        return FileTextDownloadHostSuffixes.Any(suffix => host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.Ordinal));
    }

    /// <summary>
    /// AGW-SPO-006. Creates one new text file. The session is created with <c>conflictBehavior: fail</c>, so an existing
    /// name is never replaced or renamed. The whole text is then sent in one PUT to the session URL, which is requested
    /// without the bearer token, without cookies and without redirects. Nothing is retried. A failure after the session
    /// exists is reported as transient, so the pipeline records the write as indeterminate.
    /// </summary>
    private async Task<JsonElement> UploadTextFileAsync(
        HttpMessageInvoker graphInvoker,
        string baseUrl,
        string accessToken,
        JsonElement args,
        CancellationToken ct)
    {
        var driveId = FileUploadArguments.DriveId(args);
        var parentId = FileUploadArguments.ParentId(args);
        var fileName = FileUploadArguments.Name(args);
        var text = FileUploadArguments.ContentText(args, fileWrite.MaxBytes);
        var bytes = Encoding.UTF8.GetBytes(text);

        var sessionUrl = new Uri(
            $"{baseUrl.TrimEnd('/')}/drives/{Uri.EscapeDataString(driveId)}/items/{Uri.EscapeDataString(parentId)}:/{Uri.EscapeDataString(fileName)}:/createUploadSession",
            UriKind.Absolute);
        var sessionBody = JsonSerializer.Serialize(new
        {
            item = new Dictionary<string, string>
            {
                ["@microsoft.graph.conflictBehavior"] = "fail",
                ["name"] = fileName,
            },
        });
        using var session = new HttpRequestMessage(HttpMethod.Post, sessionUrl)
        {
            Content = new StringContent(sessionBody, Encoding.UTF8, "application/json"),
        };
        session.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var sessionResponse = await graphInvoker.SendAsync(session, ct);
        if (sessionResponse.StatusCode != HttpStatusCode.OK)
        {
            throw MapGraphError((int)sessionResponse.StatusCode);
        }
        var target = UploadTarget(ReadUploadUrl(await sessionResponse.Content.ReadAsStringAsync(ct)));

        using var put = new HttpRequestMessage(HttpMethod.Put, target) { Content = new ByteArrayContent(bytes) };
        put.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, bytes.Length - 1, bytes.Length);
        using var unauthenticated = new HttpMessageInvoker(transport, disposeHandler: false);
        using var response = await unauthenticated.SendAsync(put, ct);
        if (IsRedirect(response.StatusCode))
        {
            throw new ProviderException("upload_redirect_refused", "The upload redirected, so it was not followed. The outcome is unknown.", transient: true);
        }
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            throw new ProviderException("upload_incomplete", "The upload was not completed. The outcome is unknown.", transient: true);
        }
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
        {
            throw MapGraphError((int)response.StatusCode);
        }
        var itemId = ReadCreatedItemId(await response.Content.ReadAsStringAsync(ct));
        return ToElement(new
        {
            accepted = true,
            itemId,
            byteCount = bytes.Length,
            submittedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        });
    }

    private static string ReadUploadUrl(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("uploadUrl", out var value) &&
            value.ValueKind == JsonValueKind.String &&
            value.GetString() is { Length: > 0 } uploadUrl)
        {
            return uploadUrl;
        }
        throw new ProviderException("invalid_provider_response", "Microsoft Graph did not return an upload session.");
    }

    /// <summary>The session URL must pass the same transfer rule as a download. Nothing is sent to any other location.</summary>
    private static Uri UploadTarget(string uploadUrl)
    {
        if (!Uri.TryCreate(uploadUrl, UriKind.Absolute, out var target) || !IsAllowedTransferTarget(target))
        {
            throw new ProviderException("upload_host_not_allowed", "The upload session is not at a location the gateway uses, so the text was not sent.");
        }
        return target;
    }

    private static string ReadCreatedItemId(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("id", out var value) &&
            value.ValueKind == JsonValueKind.String &&
            value.GetString() is { Length: > 0 and <= 512 } id)
        {
            return id;
        }
        throw new ProviderException("invalid_provider_response", "Microsoft Graph did not return the created file.");
    }

    private async Task<byte[]> ReadContentAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode != HttpStatusCode.OK) throw MapGraphError((int)response.StatusCode);
        var bytes = await SensitivityLabelReader.ReadBoundedAsync(response.Content, fileText.MaxBytes, ct);
        return bytes ?? throw new ProviderException("file_too_large", "The file is larger than the gateway's byte limit, so it was not read.");
    }

    /// <summary>
    /// Strict UTF-8 with an optional byte order mark removed. A NUL byte means the bytes are not plain UTF-8 text (for
    /// example UTF-16), so they are refused. The text is cut at <paramref name="maxCharacters"/> and never splits a
    /// surrogate pair.
    /// </summary>
    private static (string Text, bool Truncated) DecodePlainText(byte[] bytes, int maxCharacters)
    {
        var content = bytes.AsSpan();
        if (content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF)
        {
            content = content[3..];
        }
        if (content.Contains((byte)0))
        {
            throw new ProviderException("unsupported_encoding", "The file is not UTF-8 text.");
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            throw new ProviderException("unsupported_encoding", "The file is not UTF-8 text.");
        }

        return BoundedText.CutAtCharacters(text, maxCharacters);
    }

    private static string? NormalizeMimeType(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Split(';')[0].Trim().ToLowerInvariant();

    internal static string? ExtractGraphErrorCode(ApiException ex)
    {
        if (ex is Microsoft.Graph.Models.ODataErrors.ODataError odata && odata.Error is not null)
        {
            if (odata.Error.InnerError?.AdditionalData is not null &&
                odata.Error.InnerError.AdditionalData.TryGetValue("code", out var innerObj) &&
                innerObj is string innerCode && !string.IsNullOrWhiteSpace(innerCode))
            {
                return innerCode.Trim();
            }
            if (!string.IsNullOrWhiteSpace(odata.Error.Code)) return odata.Error.Code.Trim();
        }
        return null;
    }

    internal static ProviderException MapGraphError(int? statusCode, string? graphErrorCode = null)
    {
        if (!string.IsNullOrWhiteSpace(graphErrorCode))
        {
            var mapped = graphErrorCode.Trim() switch
            {
                "Authorization_RequestDenied" or "AccessDenied" or "ErrorAccessDenied" or "accessDenied" =>
                    new ProviderException("permission_denied", "Microsoft Graph denied access to this resource."),
                "ItemNotFound" or "ErrorItemNotFound" or "ResourceNotFound" or "itemNotFound" or "ErrorInvalidUser" =>
                    new ProviderException("not_found", "The requested resource was not found."),
                "InvalidAuthenticationToken" or "TokenExpired" or "unauthenticated" =>
                    new ProviderException("downstream_authentication_failed", "Microsoft Graph rejected the downstream credential."),
                "TooManyRequests" or "ActivityLimitReached" or "activityLimitReached" or "ApplicationThrottled" =>
                    new ProviderException("throttled", "Microsoft Graph throttled the request. Retry later; writes are never retried automatically.", transient: true),
                "MailboxNotEnabledForRESTAPI" or "MailboxNotSupportedForRESTAPI" =>
                    new ProviderException("mailbox_not_enabled", "The target mailbox is not enabled for Microsoft Graph REST access."),
                "ErrorInvalidIdMalformed" or "invalidRequest" or "BadRequest" =>
                    new ProviderException("invalid_arguments", "Microsoft Graph rejected the request as invalid."),
                "NameAlreadyExists" or "nameAlreadyExists" =>
                    new ProviderException("provider_conflict", "Microsoft Graph reported a conflict with an existing resource."),
                _ => null,
            };
            if (mapped is not null) return mapped;
        }
        return statusCode switch
        {
            400 or 422 => new ProviderException("invalid_arguments", "Microsoft Graph rejected the request as invalid."),
            401 => new ProviderException("downstream_authentication_failed", "Microsoft Graph rejected the downstream credential."),
            403 => new ProviderException("permission_denied", "Microsoft Graph denied access to this resource."),
            404 => new ProviderException("not_found", "The requested resource was not found."),
            408 => new ProviderException("provider_timeout", "Microsoft Graph timed out.", transient: true),
            409 => new ProviderException("provider_conflict", "Microsoft Graph reported a conflict."),
            429 => new ProviderException("throttled", "Microsoft Graph throttled the request. Retry later; writes are never retried automatically.", transient: true),
            >= 500 => new ProviderException("provider_unavailable", "Microsoft Graph is temporarily unavailable.", transient: true),
            _ => new ProviderException("provider_error", "Microsoft Graph could not complete the operation."),
        };
    }

    private static JsonElement ToElement(object value) => JsonSerializer.SerializeToElement(value, JsonOptions);

    /// <summary>
    /// AGW-TMO-007. Reads one message body as plain text: <c>GET /me/messages/{id}</c> with
    /// <c>Prefer: outlook.body-content-type="text"</c>. A reply whose body is not text is refused and never converted. The
    /// text is cut at the configured character cap. Delegated <c>Mail.ReadBasic</c> (Microsoft Learn, message-get).
    /// </summary>
    private async Task<JsonElement> ReadMailBodyAsync(
        HttpMessageInvoker graphInvoker,
        string baseUrl,
        string accessToken,
        JsonElement args,
        CancellationToken ct)
    {
        var messageId = RequiredPathId(args, "message_id");
        if (messageId.Length == 0) throw Invalid("message_id is required.");
        var url = new Uri(
            $"{baseUrl.TrimEnd('/')}/me/messages/{Uri.EscapeDataString(messageId)}?$select=id,body",
            UriKind.Absolute);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.body-content-type=\"text\"");
        using var response = await graphInvoker.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw MapGraphError((int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("body", out var body)
            || body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("contentType", out var contentType)
            || !string.Equals(contentType.GetString(), "text", StringComparison.OrdinalIgnoreCase)
            || !body.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.String)
        {
            throw new ProviderException("body_not_plain_text", "The message body is not plain text, so it was not returned.");
        }

        var (text, truncated) = BoundedText.CutAtCharacters(content.GetString() ?? string.Empty, mailBody.MaxCharacters);
        return ToElement(new
        {
            messageId,
            contentType = "text",
            text,
            characterCount = text.Length,
            truncated,
        });
    }

    private static string RequiredString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} is required.");
        }
        return value.GetString() ?? throw Invalid($"{name} is required.");
    }

    // Kiota percent-encodes "/" in a path value but not dots, so "." or ".." would reach a different resource.
    private static string RequiredPathId(JsonElement args, string name)
    {
        var value = RequiredString(args, name);
        return value is "." or ".." ? throw Invalid($"{name} is not a valid identifier.") : value;
    }

    private static string? OptionalString(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<string> RequiredStringArray(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw Invalid($"{name} must be an array.");
        }
        return value.EnumerateArray().Select(e => e.GetString() ?? throw Invalid($"{name} must contain strings.")).ToList();
    }

    private static int OptionalTop(JsonElement args, int defaultValue)
    {
        if (!args.TryGetProperty("top", out var value)) return defaultValue;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var top) || top is < 1 or > 25) throw Invalid("top must be 1-25.");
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

    private static async Task<JsonElement> ListFileVersionsAsync(
        HttpMessageInvoker invoker,
        string baseUrl,
        string accessToken,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var itemId = RequiredPathId(arguments, "item_id");
        var driveId = OptionalString(arguments, "drive_id");
        var top = OptionalTop(arguments, 10);
        var path = string.IsNullOrWhiteSpace(driveId)
            ? $"{baseUrl}/me/drive/items/{Uri.EscapeDataString(itemId)}/versions?$top={top}"
            : $"{baseUrl}/drives/{Uri.EscapeDataString(driveId)}/items/{Uri.EscapeDataString(itemId)}/versions?$top={top}";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await invoker.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw MapGraphError((int)response.StatusCode);
        }
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var versions = new List<object>();
        if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in arr.EnumerateArray().Take(top))
            {
                string? modifiedBy = null;
                if (v.TryGetProperty("lastModifiedBy", out var lmb) && lmb.TryGetProperty("user", out var u) && u.TryGetProperty("displayName", out var dn))
                {
                    modifiedBy = dn.GetString();
                }
                versions.Add(new
                {
                    id = v.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
                    lastModifiedDateTime = v.TryGetProperty("lastModifiedDateTime", out var dtEl) ? dtEl.GetString() ?? "" : "",
                    size = v.TryGetProperty("size", out var szEl) && szEl.TryGetInt64(out var sz) ? (long?)sz : null,
                    modifiedBy,
                });
            }
        }
        return JsonSerializer.SerializeToElement(new { itemId, versions }, JsonOptions);
    }

    private static async Task<JsonElement> CreateMailDraftAsync(
        HttpMessageInvoker invoker,
        string baseUrl,
        string accessToken,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var recipients = RequiredStringArray(arguments, "to");
        var subject = RequiredString(arguments, "subject");
        var body = RequiredString(arguments, "body");
        var payload = new
        {
            subject,
            body = new { contentType = "Text", content = body },
            toRecipients = recipients.Select(address => new { emailAddress = new { address } }).ToArray(),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/me/messages")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await invoker.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw MapGraphError((int)response.StatusCode);
        }
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var root = doc.RootElement;
        return JsonSerializer.SerializeToElement(new
        {
            id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
            isDraft = !root.TryGetProperty("isDraft", out var draftEl) || draftEl.ValueKind != JsonValueKind.False,
            webLink = root.TryGetProperty("webLink", out var wlEl) ? wlEl.GetString() : null,
            createdDateTime = root.TryGetProperty("createdDateTime", out var dtEl) ? dtEl.GetString() ?? "" : "",
        }, JsonOptions);
    }

    private static async Task<JsonElement> ListChatMessagesAsync(
        HttpMessageInvoker invoker,
        string baseUrl,
        string accessToken,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var chatId = RequiredPathId(arguments, "chat_id");
        var top = OptionalTop(arguments, 10);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/me/chats/{Uri.EscapeDataString(chatId)}/messages?$top={top}");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await invoker.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw MapGraphError((int)response.StatusCode);
        }
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var messages = new List<object>();
        if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in arr.EnumerateArray().Take(top))
            {
                string? from = null;
                if (m.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.Object && f.TryGetProperty("user", out var u) && u.TryGetProperty("displayName", out var dn))
                {
                    from = dn.GetString();
                }
                var preview = "";
                if (m.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.Object && b.TryGetProperty("content", out var c))
                {
                    preview = c.GetString() ?? "";
                    if (preview.Length > 500) preview = preview[..500];
                }
                messages.Add(new
                {
                    id = m.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
                    createdDateTime = m.TryGetProperty("createdDateTime", out var dtEl) ? dtEl.GetString() ?? "" : "",
                    from,
                    bodyPreview = preview,
                });
            }
        }
        return JsonSerializer.SerializeToElement(new { chatId, messages }, JsonOptions);
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);

    private sealed class StaticAccessTokenProvider(string accessToken, string allowedHost) : IAccessTokenProvider
    {
        private readonly AllowedHostsValidator _validator = new([allowedHost]);
        public AllowedHostsValidator AllowedHostsValidator => _validator;

        public Task<string> GetAuthorizationTokenAsync(
            Uri uri,
            Dictionary<string, object>? additionalAuthenticationContext = null,
            CancellationToken cancellationToken = default)
        {
            if (!_validator.IsUrlHostValid(uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new ProviderException("downstream_host_not_allowed", "The downstream request host is not allowed.");
            }
            return Task.FromResult(accessToken);
        }
    }
}
