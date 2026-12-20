using System.Net;

namespace M365Gateway.Tests.TestSupport;

/// <summary>
/// One recorded call: the Graph replies the provider receives, in order, and the requests it must send for them.
/// </summary>
public sealed record GraphRecording(ScriptedGraphStep[] Steps, string[] ExpectedRequests);

/// <summary>
/// Recorded Microsoft Graph exchanges for every Graph-backed catalogue tool (AGW-TOOL-008). The bodies follow the
/// documented Microsoft Graph v1.0 resource shapes and use synthetic identifiers only. They were written from those
/// documented shapes, not captured from a live tenant, so they check the provider's parsing and output contract offline
/// and say nothing about live Graph behaviour. Each request is listed as the method and path the provider must send.
/// </summary>
public static class GraphRecordings
{
    private const string Finance = "site-contoso-finance";
    private const string FinanceDrive = "drv-contoso-finance";
    private const string Team = "44444444-4444-4444-4444-444444444444";
    private const string Channel = "19%3Ageneral%40thread.tacv2";
    private const string TasksList = "9d1a0c3e-1111-4a4b-9a10-000000000001";

    public static IReadOnlyCollection<string> Names => Recordings.Keys.ToArray();

    public static GraphRecording For(string toolName) =>
        Recordings.TryGetValue(toolName, out var recording)
            ? recording
            : throw new KeyNotFoundException($"No recorded Graph exchange exists for '{toolName}'.");

    private static ScriptedGraphStep Ok(string body) => new(HttpStatusCode.OK, body, null, null);

    private static ScriptedGraphStep Created(string body) => new(HttpStatusCode.Created, body, null, null);

    /// <summary>Graph answers sendMail with 202 Accepted and no content.</summary>
    private static ScriptedGraphStep Accepted() => new(HttpStatusCode.Accepted, string.Empty, null, null);

    private static ScriptedGraphStep Found(string location) => new(HttpStatusCode.Found, string.Empty, null, null, location);

    private static GraphRecording Recording(ScriptedGraphStep[] steps, params string[] requests) => new(steps, requests);

    private static readonly Dictionary<string, GraphRecording> Recordings = new(StringComparer.Ordinal)
    {
        ["m365_user_profile"] = Recording(
            [Ok("""{"id":"user-contract-0001","displayName":"Synthetic Adele Vance","mail":"adele.vance@contoso.example","userPrincipalName":"adele.vance@contoso.example","jobTitle":"Synthetic Product Manager","department":"Synthetic Marketing","officeLocation":"Synthetic Building 1"}""")],
            "GET /v1.0/me"),

        ["m365_search_files"] = Recording(
            [Ok("""{"value":[{"id":"file-budget-fy26","name":"Synthetic budget FY26.xlsx","webUrl":"https://contoso.sharepoint.com/sites/finance/Shared%20Documents/budget.xlsx","size":20480,"lastModifiedDateTime":"2026-12-10T09:00:00Z","file":{"mimeType":"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"},"parentReference":{"driveId":"drv-contoso-finance","path":"/drives/drv-contoso-finance/root:"}}]}""")],
            "GET /v1.0/me/drive/root/search(q='quarterly')"),

        ["m365_search_sharepoint_files"] = Recording(
            [Ok("""{"value":[{"searchTerms":["quarterly"],"hitsContainers":[{"total":1,"moreResultsAvailable":false,"hits":[{"hitId":"1","rank":1,"summary":"Synthetic quarterly review","resource":{"id":"file-budget-fy26","name":"Synthetic budget FY26.xlsx","webUrl":"https://contoso.sharepoint.com/sites/finance/budget.xlsx","size":20480,"lastModifiedDateTime":"2026-12-10T09:00:00Z","parentReference":{"driveId":"drv-contoso-finance"}}}]}]}]}""")],
            "POST /v1.0/search/query"),

        ["m365_get_file_metadata"] = Recording(
            [Ok("""{"id":"file-budget-fy26","name":"Synthetic budget FY26.xlsx","webUrl":"https://contoso.sharepoint.com/sites/finance/Shared%20Documents/budget.xlsx","size":20480,"lastModifiedDateTime":"2026-12-10T09:00:00Z","file":{"mimeType":"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"},"parentReference":{"driveId":"drv-contoso-finance"}}""")],
            "GET /v1.0/drives/drv-contoso-finance/items/file-budget-fy26"),

        ["m365_list_sites"] = Recording(
            [Ok("""{"value":[{"id":"site-contoso-finance","displayName":"Synthetic Finance","name":"finance","webUrl":"https://contoso.sharepoint.com/sites/finance","createdDateTime":"2026-01-01T00:00:00Z","lastModifiedDateTime":"2026-12-01T00:00:00Z"}]}""")],
            "GET /v1.0/sites"),

        ["m365_get_site"] = Recording(
            [Ok("""{"id":"site-contoso-finance","displayName":"Synthetic Finance","name":"finance","webUrl":"https://contoso.sharepoint.com/sites/finance","createdDateTime":"2026-01-01T00:00:00Z","lastModifiedDateTime":"2026-12-01T00:00:00Z"}""")],
            $"GET /v1.0/sites/{Finance}"),

        ["m365_list_drives"] = Recording(
            [Ok("""{"value":[{"id":"drv-contoso-finance","name":"Documents","driveType":"documentLibrary","webUrl":"https://contoso.sharepoint.com/sites/finance/Shared%20Documents","createdDateTime":"2026-01-01T00:00:00Z","lastModifiedDateTime":"2026-12-01T00:00:00Z"}]}""")],
            $"GET /v1.0/sites/{Finance}/drives"),

        ["m365_list_calendar_events"] = Recording(
            [Ok("""{"value":[{"id":"evt-synthetic-1","subject":"Synthetic planning review","start":{"dateTime":"2026-12-21T09:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-21T09:30:00.0000000","timeZone":"UTC"},"isAllDay":false,"isCancelled":false,"showAs":"busy","location":{"displayName":"Synthetic room"},"organizer":{"emailAddress":{"name":"Adele Vance","address":"adele.vance@contoso.example"}},"webLink":"https://outlook.office.com/calendar/item/evt-synthetic-1"}]}""")],
            "GET /v1.0/me/calendarView"),

        ["m365_list_mail_metadata"] = Recording(
            [Ok("""{"value":[{"id":"msg-welcome-001","subject":"Synthetic welcome","receivedDateTime":"2026-12-10T08:00:00Z","isRead":false,"hasAttachments":false,"conversationId":"conv-synthetic-1","from":{"emailAddress":{"name":"Synthetic Sender","address":"sender@contoso.example"}},"webLink":"https://outlook.office.com/mail/msg-welcome-001"}]}""")],
            "GET /v1.0/me/messages"),

        ["m365_get_message_metadata"] = Recording(
            [Ok("""{"id":"msg-welcome-001","subject":"Synthetic welcome","receivedDateTime":"2026-12-10T08:00:00Z","isRead":false,"hasAttachments":false,"conversationId":"conv-synthetic-1","from":{"emailAddress":{"name":"Synthetic Sender","address":"sender@contoso.example"}}}""")],
            "GET /v1.0/me/messages/msg-welcome-001"),

        ["m365_send_email"] = Recording(
            [Accepted()],
            "POST /v1.0/me/sendMail"),

        ["m365_post_teams_message"] = Recording(
            [Created("""{"id":"1700000000001","createdDateTime":"2026-12-10T08:00:00Z","webUrl":"https://teams.microsoft.com/l/message/synthetic"}""")],
            $"POST /v1.0/teams/{Team}/channels/{Channel}/messages"),

        ["m365_find_people"] = Recording(
            [Ok("""{"value":[{"id":"user-contract-0001","displayName":"Synthetic Alex Wilber","mail":"alex.wilber@contoso.example","userPrincipalName":"alex.wilber@contoso.example"}]}""")],
            "GET /v1.0/users"),

        ["m365_list_joined_teams"] = Recording(
            [Ok("""{"value":[{"id":"44444444-4444-4444-4444-444444444444","displayName":"Synthetic Finance Team","description":"Synthetic team","visibility":"private"}]}""")],
            "GET /v1.0/me/joinedTeams"),

        ["m365_list_team_channels"] = Recording(
            [Ok("""{"value":[{"id":"19:general@thread.tacv2","displayName":"General","description":"Synthetic channel","membershipType":"standard","webUrl":"https://teams.microsoft.com/l/channel/synthetic"}]}""")],
            $"GET /v1.0/teams/{Team}/channels"),

        ["m365_list_planner_tasks"] = Recording(
            [Ok("""{"value":[{"id":"task-synthetic-1","title":"Synthetic follow-up","planId":"plan-synthetic-1","bucketId":"bucket-synthetic-1","percentComplete":0,"createdDateTime":"2026-12-01T00:00:00Z","dueDateTime":"2027-01-30T17:00:00Z","completedDateTime":null}]}""")],
            "GET /v1.0/me/planner/tasks"),

        ["m365_list_sharepoint_lists"] = Recording(
            [Ok("""{"value":[{"id":"9d1a0c3e-1111-4a4b-9a10-000000000001","name":"Synthetic Tasks","displayName":"Synthetic Tasks","webUrl":"https://contoso.sharepoint.com/sites/finance/Lists/Tasks","createdDateTime":"2026-01-01T00:00:00Z","lastModifiedDateTime":"2026-12-01T00:00:00Z","list":{"template":"genericList","hidden":false}}]}""")],
            $"GET /v1.0/sites/{Finance}/lists"),

        ["m365_list_sharepoint_list_items"] = Recording(
            [Ok("""{"value":[{"id":"1","createdDateTime":"2026-12-01T00:00:00Z","lastModifiedDateTime":"2026-12-02T00:00:00Z","webUrl":"https://contoso.sharepoint.com/sites/finance/Lists/Tasks/1","fields":{"id":"1","Title":"Synthetic item"}}]}""")],
            $"GET /v1.0/sites/{Finance}/lists/{TasksList}/items"),

        ["m365_get_free_busy"] = Recording(
            [Ok("""{"value":[{"scheduleId":"alex@contoso.example","availabilityView":"0","scheduleItems":[{"status":"free","start":{"dateTime":"2026-12-21T00:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-22T00:00:00.0000000","timeZone":"UTC"}}]}]}""")],
            "POST /v1.0/me/calendar/getSchedule"),

        ["m365_suggest_meeting_times"] = Recording(
            [Ok("""{"meetingTimeSuggestions":[{"confidence":100.0,"organizerAvailability":"free","attendeeAvailability":[{"attendee":{"emailAddress":{"address":"alex@contoso.example"}},"availability":"free"}],"meetingTimeSlot":{"start":{"dateTime":"2026-12-21T09:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-21T09:30:00.0000000","timeZone":"UTC"}}}],"emptySuggestionsReason":""}""")],
            "POST /v1.0/me/findMeetingTimes"),

        ["m365_create_meeting"] = Recording(
            [Created("""{"id":"evt-synthetic-2","subject":"Synthetic planning meeting","start":{"dateTime":"2027-01-10T09:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2027-01-10T09:30:00.0000000","timeZone":"UTC"},"webLink":"https://outlook.office.com/calendar/item/evt-synthetic-2","onlineMeeting":{"joinUrl":"https://teams.microsoft.com/l/meetup-join/synthetic"}}""")],
            "POST /v1.0/me/events"),

        ["m365_create_planner_task"] = Recording(
            [Created("""{"id":"task-synthetic-2","title":"Synthetic follow-up task","planId":"plan-synthetic-1","bucketId":"bucket-synthetic-1","dueDateTime":"2027-01-30T17:00:00Z","createdDateTime":"2026-12-10T08:00:00Z"}""")],
            "POST /v1.0/planner/tasks"),

        ["m365_list_my_groups"] = Recording(
            [Ok("""{"value":[{"@odata.type":"#microsoft.graph.group","id":"mock-group-0001","displayName":"Synthetic Project Alpha","mailEnabled":true,"securityEnabled":false}]}""")],
            "GET /v1.0/me/memberOf"),

        ["m365_read_file_text"] = Recording(
            [
                Ok("""{"id":"file-notes-fy26","name":"Synthetic notes.txt","size":27,"file":{"mimeType":"text/plain"},"parentReference":{"driveId":"drv-contoso-finance"}}"""),
                // Sensitivity labels are enforced by default, so the label check runs before the download. No label is assigned.
                Ok("""{"value":{"labels":[]}}"""),
                Found("https://contoso.sharepoint.com/sites/finance/_layouts/download.aspx?synthetic=1"),
                Ok("Synthetic quarterly notes. No real content."),
            ],
            $"GET /v1.0/drives/{FinanceDrive}/items/file-notes-fy26",
            $"POST /v1.0/drives/{FinanceDrive}/items/file-notes-fy26/extractSensitivityLabels",
            $"GET /v1.0/drives/{FinanceDrive}/items/file-notes-fy26/content",
            "GET /sites/finance/_layouts/download.aspx"),

        ["m365_upload_text_file"] = Recording(
            [
                Ok("""{"uploadUrl":"https://contoso.sharepoint.com/sites/finance/_api/upload/synthetic-session"}"""),
                Created("""{"id":"file-synthetic-new","name":"synthetic-notes.txt"}"""),
            ],
            "POST /v1.0/drives/drv-synthetic-1/items/fld-synthetic-1:/synthetic-notes.txt:/createUploadSession",
            "PUT /sites/finance/_api/upload/synthetic-session"),

        ["m365_read_mail_body"] = Recording(
            [Ok("""{"id":"msg-welcome-001","body":{"contentType":"text","content":"Synthetic welcome body. No real content."}}""")],
            "GET /v1.0/me/messages/msg-welcome-001"),

        ["m365_list_file_versions"] = Recording(
            [Ok("""{"value":[{"id":"2.0","lastModifiedDateTime":"2026-12-10T09:00:00Z","size":20480,"lastModifiedBy":{"user":{"displayName":"Synthetic Adele Vance"}}}]}""")],
            "GET /v1.0/me/drive/items/file-001/versions"),

        ["m365_create_mail_draft"] = Recording(
            [Created("""{"id":"draft-synthetic-1","isDraft":true,"webLink":"https://outlook.office.com/mail/drafts/id/draft-synthetic-1","createdDateTime":"2026-12-20T12:00:00Z"}""")],
            "POST /v1.0/me/messages"),

        ["m365_list_chat_messages"] = Recording(
            [Ok("""{"value":[{"id":"chat-msg-1","createdDateTime":"2026-12-20T11:45:00Z","from":{"user":{"displayName":"Synthetic Adele Vance"}},"body":{"content":"Synthetic chat preview"}}]}""")],
            "GET /v1.0/me/chats/19%3Ademo-chat%40thread.v2/messages"),
    };
}
