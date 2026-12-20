# API reference

The server exposes two HTTP surfaces on the same origin:

- **MCP endpoint:** `POST /mcp`. MCP Streamable HTTP, stateless. Requires an **agent** credential.
- **Admin API:** `/api/admin/*`. JSON administration API. Requires an **administrator** credential.
- **Public discovery/health:** liveness/readiness health checks and, when explicitly enabled,
  RFC 9728 protected-resource metadata for the MCP endpoint. No tenant or tool data is exposed.

There is no OpenAPI document in this alpha. DTO shapes are defined in
`src/M365Gateway.Server/Endpoints/AdminDtos.cs`; the Fluent console is the reference client.

## Authentication headers

```http
Authorization: Bearer <credential>
```

| Credential | Prefix / format | Allowed surfaces | Notes |
|---|---|---|---|
| Agent API key | `m365agt_…` | `/mcp` only | Shown once at creation/rotation; stored as SHA-256 hash. Rejected for `OnBehalfOf`, `Delegated`, and `WorkIqDelegated` connections. |
| Agent assertion (private_key_jwt) | JWS compact, `typ` `m365agt+jwt`, signed RS256, PS256 or ES256 | `/mcp` only | Opt-in per agent. One fresh assertion per request; `aud` must equal `Gateway:AgentAssertions:Audience` exactly. Refused with the same generic 401 as other credentials. Rejected for `OnBehalfOf`, `Delegated` and `WorkIqDelegated` connections. See "Agent assertion authentication (AGW-AUTH-006)". |
| Bootstrap admin key | `m365adm_…` | `/api/admin/*` only | Local operator key; disabled by default in Production unless explicitly enabled with a high-entropy value. Not an Entra identity. |
| Microsoft Entra user token | JWT (RS256) | `/mcp` when `azp` matches an OBO-bound agent; `/api/admin/*` when the `Gateway.Administrator` role is present and the client/tenant are allowed | Validated locally against tenant OpenID metadata. Core validation, administrator role, audience/client/scope/tenant allowlist mismatches and role-removal denial were live-validated in one private tenant on 2026-12-19; MFA/Conditional Access denial, genuine second-tenant/wrong-issuer tokens and key rollover against live Entra remain unverified. |
| Interactive delegated session token | `m365dlg_…` | `/mcp` only when `DelegatedOAuth` is enabled | Issued once by the Mode A callback; SHA-256 stored; bound to user, agent, connection, tenant, client app, and scopes; revoke/expiry/disabled agent return `401`. Rejected on `/api/admin/*`. |
| Admin Entra token | JWT with `Gateway.Administrator` role | `/api/admin/*` | Tenant must have an active Graph connection and `azp` must be an allowed client ID. |

Authentication failures return generic `401`/`403` JSON with `Cache-Control: no-store`; token
material and upstream validation details are never echoed. A `WWW-Authenticate: Bearer` header is sent on 401. On `/mcp`, a caller that is authenticated but lacks the agent
role or the gateway scope gets `403` with `WWW-Authenticate: Bearer error="insufficient_scope"` (RFC 6750). A validly
signed Entra token without the gateway scope gets this `403` instead of `401`. When opt-in protected-resource metadata
is enabled, `/mcp` challenges (401 and insufficient-scope 403) also add
`resource_metadata="<PublicBaseUrl>/.well-known/oauth-protected-resource/mcp"`. Admin and other 401 challenges
remain plain `Bearer`, and other 403 responses carry no challenge header.

## Optional MCP OAuth protected-resource metadata

`Gateway:McpOAuthMetadata:Enabled` defaults to `false`. When enabled with a canonical
`Gateway:PublicBaseUrl` (HTTPS; loopback HTTP only in Development), `Gateway:Entra:GatewayAudience`
and `Gateway:Entra:ApiScope`, `GET /.well-known/oauth-protected-resource/mcp` returns JSON:

```json
{
  "resource": "https://gateway.example.com/mcp",
  "authorization_servers": ["https://login.microsoftonline.com/organizations/v2.0"],
  "scopes_supported": ["api://<gateway-audience>/access_as_user"],
  "bearer_methods_supported": ["header"],
  "resource_name": "M365 Agent Gateway"
}
```

The response is public, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, and built
only from configuration, never from request Host or forwarded headers. Missing configuration
returns `404`; enabled invalid configuration fails startup. Start-up validation rejects non-HTTPS
origins outside Development, credentials, query, fragment, non-root paths and invalid scope-token
characters. Dynamic client registration, DPoP, resource-indicator request binding and a live MCP
OAuth client flow are not implemented.

## MCP endpoint

- Path: `/mcp`
- Transport: Streamable HTTP (`Accept` must include `application/json` and `text/event-stream` for
  the official SDK; legacy SSE is disabled, stateless mode).
- SDK: `ModelContextProtocol.AspNetCore` 2.5.0. Protocol behavior is compatibility-negotiated by
  the SDK; tests use the official C# client and the TypeScript SDK fixture.
- Middleware requires the `AgentOnly` policy, so administrator/bootstrap credentials are rejected
  for tool calls.
- Optional request header `X-Correlation-Id` is normalized and included in the audit record; invalid
  values are replaced by a generated request ID.

### Tool result envelope

`tools/call` returns MCP text content containing this JSON envelope (and the same shape in
`structuredContent` where supported):

```json
{
  "ok": true,
  "status": "completed",
  "data": {},
  "error": null,
  "approval": null,
  "meta": {
    "requestId": "req_…",
    "dataSource": "synthetic-mock",
    "isSynthetic": true,
    "provider": "mock",
    "durationMs": 4,
    "correlationId": "req_…",
    "auditId": "123",
    "providerRequestId": null,
    "providerClientRequestId": null,
    "contentTrust": { "level": "untrusted", "source": "tenant-content" }
  }
}
```

For Microsoft Graph calls, `providerRequestId` is the upstream `request-id` and
`providerClientRequestId` is the `client-request-id` the gateway sent (quote both to Microsoft
support). Both are `null` for mock and gateway-only results.

#### Content trust label (`meta.contentTrust`)

`meta.contentTrust` tells a client what kind of text a result carries (AGW-TOOL-004). It has two
fields, both from a closed vocabulary:

| `level` | Meaning | `source` |
|---|---|---|
| `untrusted` | The result carries text that people or other principals in the tenant wrote, such as mail subjects and sender names, file and site names, calendar subjects and profile names. | `tenant-content` |
| `structured` | The result carries only identifiers, timestamps, counts and enumerated values that the service produced, such as the ID of a sent message. It has no free text written by others. | `service-metadata` |

- The value is declared per tool in the reviewed catalog. It is never inferred from the response data.
- It appears in `meta` of the text content and of `structuredContent`, and `meta.contentTrust` is
  listed as required in each tool's `outputSchema`. Existing fields are unchanged.
- It is present on every result for a catalog tool name, including denials, approvals and gateway
  errors. A call that names no catalog tool has no label.
- Current values: `m365_user_profile`, `m365_search_files`, `m365_search_sharepoint_files`, `m365_get_file_metadata`, `m365_list_sites`,
  `m365_get_site`, `m365_list_drives`, `m365_list_calendar_events`, `m365_list_mail_metadata` and
  `m365_get_message_metadata`, `m365_list_planner_tasks`, `m365_list_sharepoint_lists` and `m365_list_sharepoint_list_items` and `m365_list_my_groups`, `m365_read_file_text` and `m365_read_mail_body` are `untrusted` / `tenant-content`. `m365_send_email` and
  `m365_post_teams_message`, `m365_get_free_busy`, `m365_suggest_meeting_times`, `m365_create_meeting`, `m365_create_planner_task` and `m365_upload_text_file` are `structured` / `service-metadata`.

This is a label for clients. It does not prevent prompt injection, and the gateway does not judge
whether text is safe. The label adds no filtering: it does not change, remove or redact any content,
and the existing response sanitizer behaves as before. Clients that pass tool output to a model
should keep `untrusted` text in the data role whatever else the result says.

| Status | Typically means | MCP `isError` |
|---|---|---|
| `completed` | Tool result validated and sanitized | `false` |
| `approval_required` | Write (or approval-required tool) paused; inspect `approval.approvalId`, approve in admin console, then retry identical arguments | `false` |
| `validation_error` | Unknown tool or input schema failure (safe message, no secret values) | `true` |
| `denied` | Policy or structural invariant denied; `error.details.reasonCode` gives a safe code. `approval_queue_full` means the agent's (20) or the requesting user's (`Gateway:Approvals:MaxPendingPerUser`, default 10) pending approval cap is reached | `true` |
| `rate_limited` | Per-agent/category limit exceeded; `error.details.retryAfterSeconds` | `true` |
| `permission_denied` | Missing consent/effective permission; no token fallback | `true` |
| `authentication_error` | Auth-context mismatch or unavailable token/timeout | `true` |
| `not_found` | Mock/Graph target not found | `true` |
| `provider_error` | Provider failed safely (read), response contract failure (read), timeout, etc. | `true` |
| `indeterminate` | Write may have completed (timeout, cancel, transient provider failure, or invalid response after provider success). Verify target resource before any retry. | `true` |
| `cancelled` | Caller cancelled while provider was executing a write | `true` |

Microsoft Graph throttling surfaces as `provider_error` with `error.code` `throttled`. When Graph
sent `Retry-After`, `error.details.retryAfterSeconds` carries the value. The gateway retries Graph
reads (GET) that return `429`, `503` or `504` at most twice, within a 10-second total wait, before
returning this result. Writes are never retried automatically; a throttled or unavailable write is
`indeterminate`. An operator who has checked the target can record the verified outcome with
`POST /api/admin/approvals/{id}/reconcile` (AGW-APR-009); the gateway never retries the write itself.

Every terminal invocation writes a `tool.invocation` audit event with a safe outcome and reason
code. Audit records never include arguments, message bodies, tokens, or raw Graph responses.

During shutdown (AGW-FND-003) a new call is refused with `denied` and `error.code` `gateway_shutting_down`. Nothing is
evaluated or run, and the refusal is audited with `reasonCode` `gateway_shutting_down`. A call still running at the drain
deadline is cancelled. A write then ends `indeterminate` with `error.code` `gateway_shutdown_deadline`, and its approval
is recorded `indeterminate` with failure code `shutdown_deadline`; a read ends `cancelled`. A call cancelled before its
approval was consumed ends `cancelled` and the approval stays `approved`. An approval left `consumed` by a crash is
recorded `indeterminate` with failure code `interrupted_by_restart` at the next start. None of these is re-executed. See
[OPERATIONS.md](OPERATIONS.md#graceful-shutdown-agw-fnd-003).

### Microsoft Graph outage refusal (AGW-PERF-005)

After repeated outage failures on a connection, the gateway refuses further calls to it for a short period
without contacting Microsoft Graph. The envelope has `"ok": false`, `"status": "provider_error"`, error code
`provider_circuit_open`, category `provider`, and `details.retryAfterSeconds`. The call was not sent, so a
refused write keeps its approval. Retry after the period. The refusal is audited with reason code
`graph_circuit_open`. See docs/OPERATIONS.md, "Graph outage circuit breaker".

### Tool catalog highlights

Read tools: `m365_user_profile`, `m365_search_files`, `m365_search_sharepoint_files`, `m365_get_file_metadata`, `m365_list_sites`,
`m365_get_site`, `m365_list_drives`, `m365_list_calendar_events`, `m365_list_mail_metadata`,
`m365_get_message_metadata`, `m365_find_people`, `m365_list_joined_teams` and `m365_list_team_channels`
(the lookup tools, see "Lookup tools" below), `m365_list_planner_tasks` (see "Planner tasks" below), and `m365_list_sharepoint_lists` and `m365_list_sharepoint_list_items` (see "SharePoint lists and list items" below), and `m365_get_free_busy` and `m365_suggest_meeting_times` (see "Scheduling tools" below), and `m365_list_my_groups` (see "Group membership" below), and `m365_read_file_text` (see "File text" below; off unless file text is enabled). Approval-gated write tools: `m365_send_email`,
`m365_post_teams_message`, `m365_create_meeting`, `m365_create_planner_task`, `m365_upload_text_file` (delegated modes only). There is no generic Graph request tool.
`m365_list_sites` requires `query` for delegated calls (the Graph provider enforces this; the mock
provider enforces the same contract). Input/output schemas are exposed in `tools/list` annotations
and in the admin Tools page.

### Tool deprecation metadata (AGW-TOOL-007)

A catalogue tool may carry a deprecation. When it does, `tools/list` adds `m365-gateway/deprecation` to the tool's `_meta`, with `deprecatedInVersion` (the tool's current version), `sunsetOn` (a `yyyy-MM-dd` date, or `null` when none is planned), `replacedBy` (a catalogue tool name, or `null`) and `reason`. No tool is deprecated in this release, so no tool carries the key today.

The metadata describes the tool and changes nothing else. A deprecated tool keeps its contract, policy, approval behaviour and version, and the gateway does not refuse it on the sunset date. Catalogue validation refuses a deprecation whose version is not the tool's current version, whose reason is empty, or whose `replacedBy` is the tool itself, is not in the catalogue, or is itself deprecated.

### Lookup tools

The lookup tools resolve a recipient or a Teams destination before a write tool is called. All three are
read-only, delegated only (`MockDelegated`, `OnBehalfOf`, `Delegated`), and not offered in Application mode.
No existing agent or policy receives them: an administrator must add a lookup tool to an agent's
`allowedTools` before the agent can call it.

| Tool | Arguments | Graph request | Delegated permission |
|---|---|---|---|
| `m365_find_people` | `query` (1 to 100 letters, digits, spaces, apostrophes, periods or hyphens), `top`, `cursor` | `GET /users` with `$search="displayName:<query>"`, `$orderby=displayName`, `$count=true`, a narrow `$select`, and `ConsistencyLevel: eventual` | `User.ReadBasic.All` |
| `m365_list_joined_teams` | `top`, `cursor` | `GET /me/joinedTeams`, with no OData query options | `Team.ReadBasic.All` |
| `m365_list_team_channels` | `team_id` (letters, digits and hyphens, up to 64 characters), `top`, `cursor` | `GET /teams/{team_id}/channels` with `$select` | `Channel.ReadBasic.All` |

- `m365_find_people` matches the start of each word of a display name. Email address lookup is not
  supported. The search is sent as one display-name phrase; how Graph combines several words was not verified.
- `m365_list_joined_teams` returns direct memberships only. Both list tools return at most 500 items. When a
  list stops at that bound, `hasMore` is `true` and `nextCursor` is `null`.
- Query text and team identifiers are checked before any Graph call. Text that could add OData clauses or path
  segments is refused with `invalid_arguments`, and nothing is sent to Graph.
- Results carry `meta.contentTrust` `untrusted` and source `tenant-content`. Display names, channel names and
  mail addresses were written by other people; treat them as data, not instructions.
- The synthetic mock returns the same shapes from fixed synthetic data and labels every result
  `isSynthetic: true`.

### SharePoint and OneDrive file search

`m365_search_sharepoint_files` searches SharePoint and OneDrive items with Microsoft Search (`POST /search/query`, entity `driveItem`). It is delegated only and requests `Files.Read.All`. It returns metadata only: `id`, `name`, `driveId`, `siteId`, `webUrl`, `size`, `lastModifiedDateTime`, `isFolder` and `mimeType`. The hit summary, which is a content snippet, is dropped, and the tool never reads file contents. `query` is 1 to 200 characters. It is sent as one JSON string in the request body and never in the URL. `top` is 1 to 25 (default 10), and pages use the same sealed `cursor` as the other paged tools. `m365_search_files` is unchanged: it still searches the signed-in user's OneDrive with `Files.Read`. No agent receives the new tool unless an operator adds it to the agent's allowed tools.

### Planner tasks

`m365_list_planner_tasks` lists the Microsoft Planner tasks assigned to the signed-in user (`GET /me/planner/tasks`). It is read-only, delegated only, and requests `Tasks.Read`. It has no application permission and no application mode. Microsoft Learn documents no query options for this request, so the gateway sends none. It follows a Graph `@odata.nextLink` only when the existing link check accepts it, and pages at most 500 tasks locally.

Each result returns `id`, `title`, `planId`, `bucketId`, `percentComplete`, `priority`, `startDateTime`, `dueDateTime`, `createdDateTime`, `completedDateTime` and `hasDescription`. Task details (the description and checklist), assignments and creator identities are not returned. The `title` is user-written text, so the result is labelled `untrusted` / `tenant-content`. The tool does not create, update or complete a task.

Unverified: live tenant behavior, and whether Graph pages this list through `@odata.nextLink`. The synthetic mock returns the same shape from fixed data.

### SharePoint lists and list items

`m365_list_sharepoint_lists` and `m365_list_sharepoint_list_items` are read-only and delegated only. Each requests `Sites.Read.All`, and neither offers application mode nor declares `Sites.Selected` support, because Microsoft Learn does not document `Sites.Selected` for these endpoints.

| Tool | Arguments | Graph request | Delegated permission |
|---|---|---|---|
| `m365_list_sharepoint_lists` | `site_id`, `top`, `cursor` | `GET /sites/{site-id}/lists` with `$select=id,name,displayName,webUrl`; no `$top` | `Sites.Read.All` |
| `m365_list_sharepoint_list_items` | `site_id`, `list_id` (letters, digits and hyphens, up to 64 characters), `top`, `cursor` | `GET /sites/{site-id}/lists/{list-id}/items` with `$expand=fields`; no `$top` | `Sites.Read.All` |

- Lists with the system facet are not returned. Learn documents that Graph hides them unless `system` is selected, and the tool also skips any list that carries the facet.
- Item field values are user-written text and are labelled `untrusted` / `tenant-content`. Only scalar values are returned: text, numbers, booleans and null. Object-valued fields (people, lookups, attachments) and lists are dropped, as are field names that start with `_` or `@` and SharePoint system names (`ContentType`, `Author`, `Editor`, `Created`, `Modified` and similar). Each text value is cut at 256 characters, each item returns at most 25 fields, and `fieldsTruncated` is `true` when either limit removed something.
- The system name list is a defensive filter taken from SharePoint built-in column names; it is not documented on a Learn page. Learn states that hidden columns and their values are not shown by default (`columnDefinition`, `hidden`).
- Both tools return at most 500 items per call and page them locally, because Learn documents no `$top` for these requests.
- Unverified: live tenant behavior, the admin-consent status of `Sites.Read.All`, and the exact field names returned for list columns. The response sanitizer removes keys named `body`, `content` or `attachments`, so a list column with one of those names is not returned.

### Scheduling tools

`m365_get_free_busy` and `m365_suggest_meeting_times` are read-only and delegated only. Neither offers application mode. Neither creates, changes or sends anything: neither calls `POST /me/events`, Meeting creation is a separate, approval-gated tool (see "Meeting creation" below).

| Tool | Arguments | Graph request | Delegated permission |
|---|---|---|---|
| `m365_get_free_busy` | `addresses` (1 to 10 email addresses), `start`, `end` (a UTC window of at most 14 days) | `POST /me/calendar/getSchedule` with `startTime` and `endTime` in UTC, `availabilityViewInterval` 30 and `Prefer: outlook.timezone="UTC"` | `Calendars.ReadBasic` |
| `m365_suggest_meeting_times` | `attendees` (1 to 10 email addresses), `start`, `end` (a UTC window of at most 14 days), `duration_minutes` (15 to 480, default 30), `max_suggestions` (1 to 10, default 5) | `POST /me/findMeetingTimes` with one required attendee per address, `minimumAttendeePercentage` 100, `returnSuggestionReasons` false, the work activity domain and the window as one time slot | `Calendars.Read.Shared` |

- Each schedule returns `status` (`ok` or `unavailable`), the availability view string Graph returns, and up to 100 time blocks (`itemsTruncated` is `true` when there are more). A block has only its status and UTC start and end. Subjects, locations, bodies and attendee details of events are never returned.
- A schedule that Graph reports with an error, or with a time that is not in UTC, is `unavailable`. It is never reported as free.
- Suggestions return up to `max_suggestions` times, each with `order`, `confidence`, UTC `start` and `end`, the organizer's availability and each attendee's availability. Locations, suggestion reasons and the empty-result text are not returned. A suggestion whose time is not in UTC is dropped.
- Both tools are bounded before any Graph call: addresses are checked as email addresses, the window must be positive and at most 14 days, and out-of-range durations or counts are refused with `invalid_arguments`.
- `Calendars.Read.Shared` is wider than `Calendars.ReadBasic`: Learn describes it as reading events in all calendars the user can access, including delegate and shared calendars. Learn lists it as the least privileged delegated permission for findMeetingTimes. That choice needs review.
- Unverified: live tenant behavior, including whether the `Prefer` header yields UTC times in every response, the admin-consent status of both permissions, and the free/busy status names (the gateway lower-cases Graph's enum names without a fixed list).

### Meeting creation (AGW-TMO-006)

`m365_create_meeting` creates one calendar event with attendees through `POST /me/events` (Microsoft Learn,
[Create event](https://learn.microsoft.com/en-us/graph/api/user-post-events)). It is a write. Every execution needs an
unexpired, single-use human approval bound to the exact arguments. It is delegated only, with `Calendars.ReadWrite` as
its only delegated permission, and it offers no application mode.

| Argument | Rules |
|---|---|
| `subject` | Required, 1 to 200 characters |
| `attendees` | Required, 1 to 10 email addresses. Checked against the global `Email:AllowedRecipientDomains` allowlist and against any policy recipient constraint on `attendees`, as `m365_send_email` checks `to` |
| `start`, `end` | Required ISO 8601 date-times that carry an explicit offset (`Z` or `±HH:MM`). The event is sent in UTC. It must end after it starts and last 15 minutes to 24 hours |
| `body_text` | Optional, 1 to 5000 characters, plain text only. HTML bodies, locations, online-meeting and notification fields are refused by the input schema |

- Microsoft 365 sends an invitation to every attendee. Learn says that when an event includes attendees "the server sends invitations to all attendees" and that this "can't be configured". No online meeting is requested.
- Graph is called once per approved execution and is never retried. A transient failure, such as a 5xx or a timeout, leaves the outcome unknown: the call is reported as `indeterminate`, the approval is recorded as Indeterminate, and an operator must check whether the event exists (AGW-APR-009). A non-transient failure, such as a 403, is reported as `provider_error`.
- The result returns `accepted`, `eventId` (the Graph event identifier) and `submittedAt`. The subject, attendees and body are not returned.
- Unverified: live behavior, the admin-consent status of `Calendars.ReadWrite`, and whether `POST /me/events` accepts the `UTC` time-zone name. Learn says `dateTimeTimeZone` can be any Windows-supported zone but that methods "might not support all" of them.

### Planner task creation (AGW-GRAPH-008)

`m365_create_planner_task` creates one task in an existing Planner plan through `POST /planner/tasks` (Microsoft Learn,
[Create plannerTask](https://learn.microsoft.com/en-us/graph/api/planner-post-tasks)). It is a write. Every execution
needs an unexpired, single-use human approval bound to the exact arguments. It is delegated only, with `Tasks.ReadWrite`
as its only delegated permission, and it offers no application mode.

| Argument | Rules |
|---|---|
| `plan_id` | Required, 1 to 64 letters, digits, hyphens or underscores. Checked against any policy `plan_id` allow list (Identifier constraint). Learn requires it to name an existing plan |
| `bucket_id` | Optional, same character rules. Learn's `bucketId` must be a bucket in the plan |
| `title` | Required, 1 to 200 characters |
| `due_date` | Optional ISO 8601 date-time with an explicit offset. Sent in UTC |

- The request carries no assignments, so the call does not assign the task to anyone. Assignments, descriptions, checklists, priority and percent complete are refused by the input schema.
- Graph is called once per approved execution and is never retried. A transient failure leaves the outcome unknown: the call is reported as `indeterminate`, and the approval is recorded as Indeterminate (AGW-APR-009). A forbidden response is reported as `permission_denied`.
- The result returns `accepted`, `taskId` (the Graph task identifier) and `submittedAt`. The title and other fields are not returned.
- Unverified: whether the signed-in user needs plan membership or group access beyond `Tasks.ReadWrite` (not confirmed from the pages read), whether Graph requires `bucketId`, the admin-consent status of `Tasks.ReadWrite`, and live behavior.

### File text (AGW-SPO-005)

`m365_read_file_text` returns the text of one OneDrive or SharePoint file. It reads the item's metadata, checks its
sensitivity label (AGW-SPO-007), and then requests `GET /drives/{drive-id}/items/{item-id}/content` (Microsoft Learn,
[Get file content](https://learn.microsoft.com/en-us/graph/api/driveitem-get-content)). It is a read with no approval,
delegated only, with no application mode.

It is off twice. `Gateway:FileText:Enabled` must be true (default false), and no default agent or policy assigns the
tool. While the setting is false the tool is not listed, and a call is denied as `policy_denied` with `reasonCode` `file_text_disabled`.

Input: `drive_id` and `item_id`, each a non-empty identifier of at most 512 characters with no dot segments. Output:
`driveId`, `itemId`, `name`, `mimeType`, `byteCount`, `characterCount`, `truncated`, `labelCheck` (`passed` or
`not_enforced`) and `text`. The text is `untrusted` / `tenant-content`.

Refusals:

- `not_a_file`: a folder, or an item with no file facet.
- `unsupported_file_type`: the MIME type is not `text/plain`, `text/csv`, `text/markdown` or `application/json`.
- `file_too_large`: the declared size, or the bytes read, exceed `Gateway:FileText:MaxBytes` (default 262144, ceiling 1048576).
- `sensitivity_label_blocked` or `sensitivity_label_undeterminable`: the label check (see `Gateway:FileText:SensitivityLabels`).
- `unsupported_encoding`: the bytes are not UTF-8 text, including any NUL byte.
- `download_host_not_allowed` or `download_redirect_refused`: a redirect the gateway does not follow.

The text is cut at `Gateway:FileText:MaxCharacters` (default 32768, ceiling 65536) without splitting a surrogate pair,
and `truncated` is then true. The content request carries the Graph token. Learn documents a 302 to a pre-authenticated
download URL that needs no Authorization header, so the gateway follows a redirect by hand: once, and only to an https
URL on port 443 with no credentials whose host ends in `.sharepoint.com` or `.1drv.com`. The token and cookies are not
sent to that URL. Learn does not list the hosts that serve the redirect, so the two suffixes are an inference and are not
verified live.

Sensitivity labels use `POST /drives/{drive-id}/items/{item-id}/extractSensitivityLabels` (Microsoft Learn,
[Extract sensitivity labels](https://learn.microsoft.com/en-us/graph/api/driveitem-extractsensitivitylabels)). With
`Gateway:FileText:SensitivityLabels:Enforce` on (the default), a non-200 answer, an undecodable body, a non-GUID label or
more than 50 labels is undeterminable and is refused. Learn's 423 Locked answers are refused the same way. Learn describes
the extraction request as updating drive item metadata, so the gateway does not retry it. With enforcement off the label
check is skipped and `labelCheck` is `not_enforced`; an operator who turns enforcement off accepts that.

Nothing from the file is logged, and the text is not written to audit records or approvals. The audit record holds the
tool name and the outcome, as for every other tool.

### File upload (AGW-SPO-006)

`m365_upload_text_file` creates one new plain-text file in an existing folder (Microsoft Learn,
[Upload small files](https://learn.microsoft.com/en-us/graph/api/driveitem-put-content) and
[createUploadSession](https://learn.microsoft.com/en-us/graph/api/driveitem-createuploadsession)). It is a write, with an
approval on every execution, delegated only, with no application mode.

It is off twice. `Gateway:FileWrite:Enabled` must be true (default false), and no default agent or policy assigns the tool.
While the setting is false the tool is not listed, and a call is denied as `policy_denied` with `reasonCode`
`file_write_disabled` before any approval is created.

Input: `drive_id` and `parent_id` (the folder's item identifier, never a path), each 1 to 512 letters, digits or `_!=+,-`;
`file_name` (a letter or digit, then letters, digits, spaces, `_` or `-`, then `.txt`, `.md`, `.csv` or `.json`, at most 120
characters); and `content_text` (at least one character, and at most `Gateway:FileWrite:MaxBytes` UTF-8 bytes, default
262144, ceiling 1048576). Output: `accepted`, `itemId`, `byteCount` and `submittedAt`. The output holds neither the text nor the name.

The gateway never replaces or renames an existing file. The session asks for `conflictBehavior` `fail`, and a name that is
already taken is refused as `provider_conflict`. The text is sent once, in one PUT, without the bearer token. Nothing is
retried, and a transient failure is recorded as `indeterminate`, so verify the folder before any new attempt. Approval is
bound to the exact arguments, so changed text needs a new approval.

### Mail body (AGW-TMO-007)

`m365_read_mail_body` returns the plain-text body of one mailbox message (Microsoft Learn,
[Get message](https://learn.microsoft.com/en-us/graph/api/message-get)). It is a read with no approval, delegated only,
with no application mode.

It is off twice. `Gateway:MailBody:Enabled` must be true (default false), and no default agent or policy assigns the tool.
While the setting is false the tool is not listed, and a call is denied as `policy_denied` with `reasonCode`
`mail_body_disabled`.

Input: `message_id`, 1 to 512 letters, digits or `_,.:!@+=/-`, with dot segments (`.` and `..`) refused. Output:
`messageId`, `contentType` (always `text`), `text`, `characterCount` and `truncated`. The text is `untrusted` /
`tenant-content`. It is never written to the audit log.

The request sets `Prefer: outlook.body-content-type="text"`. A reply whose body is not text is refused as
`body_not_plain_text`, and HTML is never converted. The text is cut at `Gateway:MailBody:MaxCharacters` (default 8000,
ceiling 20000) without splitting a surrogate pair, and `truncated` says whether a cut happened. A missing message is
`not_found`.

### Group membership (AGW-GRAPH-009)

`m365_list_my_groups` lists the groups the signed-in user is a direct member of, through `GET /me/memberOf` (Microsoft
Learn, [List memberOf](https://learn.microsoft.com/en-us/graph/api/user-list-memberof)). It is a read and needs no
approval. It is delegated only. Learn states that application permissions are not supported on `/me/memberOf`, so the
tool offers no application mode.

| Argument | Rules |
|---|---|
| `top` | 1 to 25, default 10 |
| `cursor` | The sealed cursor from `nextCursor`, bound to this exact call |

The tool takes no argument that names another user, so it lists only the signed-in user's memberships. The input schema
refuses any other argument.

- Only entries whose type is a group are returned. Other directory objects that `memberOf` can return, such as directory
  roles, are dropped. Learn documents `memberOf` as direct membership, not nested membership.
- Each group returns `id`, `displayName`, `mailEnabled` and `securityEnabled`. Learn's permissions overview says that when
  an app lacks permission to read an object type, the object returns only `@odata.type` and `id`, and that this applies to
  `/users/{id}/memberOf` (Microsoft Learn, [Permissions overview](https://learn.microsoft.com/en-us/graph/permissions-overview)).
  In that case the names and flags are `null`. The gateway does not fill them in.
- The permission is `GroupMember.Read.All`. Learn lists `User.Read` as the least privileged delegated permission for
  `/me/memberOf` and lists `GroupMember.Read.All` among the higher ones. The gateway requests `GroupMember.Read.All`
  because, under the limited-information rule above, `User.Read` alone may return group entries without names. This
  inference is not verified live, and the choice is broader than the least privileged permission. It is recorded for review.
- Pages are followed within the same bound as the other list tools: at most 500 directory objects per list. A list that
  stops at the bound, or whose next link is not followed, returns `hasMore` `true` and `nextCursor` `null`.
- Results carry `meta.contentTrust` `untrusted` and source `tenant-content`, because group names are tenant content.
- Unverified: admin consent for `GroupMember.Read.All`, the exact scope of that permission (the permissions reference was not
  retrieved in full), whether names are returned under this permission in a live tenant, and live paging behaviour.

### Pagination

`m365_search_files`, `m365_search_sharepoint_files`, `m365_list_sites`, `m365_list_drives`, `m365_list_calendar_events`,
`m365_list_mail_metadata`, `m365_find_people`, `m365_list_joined_teams`, `m365_list_team_channels`, `m365_list_my_groups`, `m365_list_planner_tasks`, `m365_list_sharepoint_lists` and `m365_list_sharepoint_list_items` return at most `top` items per page (1 to 25, default 10) and a `nextCursor`
(string, or `null` on the last page). To read the next page, repeat the same arguments and add `cursor`
set to the previous `nextCursor`. The cursor is opaque and sealed by the gateway. It holds no Graph URL or
skip token, is bound to the tool, the calling agent, tenant, user and the exact arguments (other than
`cursor`), and expires after 15 minutes. A cursor that is altered, reused with other arguments, issued to
another agent or expired is refused with `error.code` `invalid_cursor` or `cursor_expired` (status
`validation_error`) and never reaches Graph. Clients cannot supply a Graph `nextLink`; the input schema
rejects it. A Graph `@odata.nextLink` is followed only when it is HTTPS on the configured Graph host and is
the collection the tool requested. If Graph returns any other link, the page is still returned with
`nextCursor: null` and `hasMore: true`: more items exist, but the gateway will not page to them. Narrow the
query or raise `top`. Treat a result as complete only when `hasMore` is `false`.

## Interactive delegated OAuth endpoints (opt-in)

These unauthenticated browser endpoints are active only when `Gateway:DelegatedOAuth:Enabled=true`
and a safe exact `RedirectUri` is configured. See [AUTHENTICATION.md](../AUTHENTICATION.md#mode-a-interactive-delegated-oauth-opt-in).

| Method & path | Purpose |
|---|---|
| `GET /oauth/delegated/authorize?agentId=<id>` | Creates a short-lived one-time state + PKCE challenge and redirects (`302`) to the Entra v2 authorize endpoint (`response_mode=form_post`). Returns `400` HTML when disabled/unconfigured/agent unavailable; rate limited per remote IP. |
| `POST /oauth/delegated/callback` | Entra `form_post` callback (16 KiB limit). Atomically consumes one-time state, exchanges the code server-side, validates tenant/user/consent, and on success renders a one-time `no-store` HTML page containing the opaque `m365dlg_…` gateway session credential. Never returns upstream Microsoft tokens or secrets. Replays/failures return `400` HTML and no session. |

## Admin API

All routes are under `/api/admin`. The minimum accepted Entra role depends on the endpoint:

| Endpoint group | Gateway.Administrator | Gateway.Approver | Gateway.Auditor | Gateway.Operator |
|---|---|---|---|---|
| `GET /session` (caller identity and effective role) | Yes | Yes | Yes | Yes |
| `GET /approvals` (metadata list) | Yes | Yes | Yes | No (`403`) |
| `GET /approvals/{id}` (decrypted arguments) | Yes | Yes | No (`403`) | No (`403`) |
| `POST /approvals/{id}/approve` and `/reject` | Yes | Yes | No (`403`) | No (`403`) |
| `POST /approvals/{id}/reconcile` (record the verified outcome of an `indeterminate` write, AGW-APR-009) | Yes | Yes | No (`403`) | No (`403`) |
| `GET /audit`, `/audit/export`, `/audit/export/stream`, `/audit/verify` | Yes | No (`403`) | Yes | No (`403`) |
| `GET /openapi.json` (generated OpenAPI document, AGW-DX-002) | Yes | No (`403`) | No (`403`) | No (`403`) |
| `GET /controls` (emergency control state) | Yes | No (`403`) | Yes | No (`403`) |
| `GET /agents`, `GET /agents/{id}`, `GET /agents/{id}/effective-access` (AGW-ADM-005), `POST /agents/{id}/disable`, `/enable` | Yes | No (`403`) | No (`403`) | Yes |
| `GET /policy-changes`, `GET /policy-changes/{id}`, `POST /policy-changes/{id}/approve`, `/reject`, `/withdraw` (AGW-POL-004) | Yes | No (`403`) | No (`403`) |
| All other `/api/admin/*` reads and all mutations (policies, agent create/update/revoke/rotate-key/assertion-keys, connections, security, settings, diagnostics, delegated sessions) | Yes | No (`403`) | No (`403`) | No (`403`) |

Decisions made by a dedicated approver token are audited with `actorType=Approver` and the token
object ID as `actorId`; admin token decisions use `actorType=Administrator` (bootstrap admin uses its
gateway actor ID). Agent disable and enable by a dedicated operator token are audited
with `actorType=Operator`. Self-approval denial follows the same actor attribution. Administrator has all
capabilities, so deployments may still grant both policy and approval access to one administrator
identity. A token carrying several scoped roles uses administrator > approver > auditor > operator
priority and receives only its highest role claim. The console stores its credential in
`sessionStorage` only (cleared when the tab closes). The console shows each role only the views and actions its endpoints allow, and lands it on a view it can read. That is convenience only: the server enforces every row in the table.

Agent request bodies do not reject unknown JSON properties. The `enhancedAudit` switch was removed (AGW-AGT-003), so an older client that still sends it to `POST /agents` or `PUT /agents/{id}` is treated as if the property were absent: the request succeeds with the normal response (`201` or `200`), the value is discarded, and no response contains the field. Clients that read `enhancedAudit` from a response must stop doing so; see the CHANGELOG under Unreleased > Breaking. Policy documents are different and still reject unknown fields (see [Policy document](#policy-document-strict-json)).

| Method & path | Purpose |
|---|---|
| `GET /session` | Caller identity and its effective admin role (`Gateway.Administrator`, `Gateway.Approver`, `Gateway.Auditor` or `Gateway.Operator`), environment, version. Every admin role may read it; agent keys, delegated sessions and tokens without an admin role are refused. |
| `GET /overview` | Metrics, providers, recent activity/denials, cost disclosure, pending approvals |
| `GET /agents` | Agent views (no raw keys) |
| `POST /agents` | Create agent; response includes one-time `apiKey` and warning. Optional `allowedUserObjectIds` (Entra user object IDs only; empty keeps the tenant-wide behaviour). Optional `keyLifetimeDays` (see [Agent key expiry](#agent-key-expiry)) |
| `GET /agents/{id}` | Agent detail |
| `GET /agents/{id}/effective-access` | Each catalog tool for this agent: assignment, policy decision, approval, permission readiness and the one blocking reason (AGW-ADM-005, AGW-AGT-010). Read-only; see [Agent effective access](#agent-effective-access-agw-adm-005-agw-agt-010) |
| `PUT /agents/{id}` | Update policy, tools, owner/description, Entra binding. Omitting `allowedUserObjectIds` keeps the stored list; an explicit `[]` clears it |
| `POST /agents/{id}/disable` / `enable` / `revoke` | Transition status; `revoke` is terminal |
| `PUT /agents/{id}/assertion-keys` | Opt the agent into `private_key_jwt` and register its public keys. Body `{ "keys": [{ "kid", "alg", "publicKeyPem" }] }`: 1 to 4 keys, each `RS256` or `PS256` (RSA, at least 2048 bits) or `ES256` (P-256), public PEM only; a private key is refused with `400`. Calling it again replaces the keys, which is how keys rotate. The agent's bearer key hash is replaced with an unguessable value, so its key stops working at once. Returns the agent view. `409` for `OnBehalfOf`, `Delegated` and `WorkIqDelegated` connections. |
| `POST /agents/{id}/rotate-key` | Rotate and return new key once. Refused with `409` (`agent_uses_private_key_jwt`) for an agent that uses `private_key_jwt`. Optional JSON body `{ "keyLifetimeDays": n }`; omitted or an empty body uses the default. A refused lifetime is `400` and the current key stays valid |
| `GET /connections` | Connection views including credential-configured status and active agent count |
| `POST /connections` | Create explicit Graph connection (`onBehalfOf`, `application`, or `delegated` only when delegated OAuth is enabled with an absolute redirect URI). Optional `sitesSelected` (application mode only, default `false`, fixed at creation; see OPERATIONS.md) |
| `PUT /connections/{id}` | Update display name/description/tenant name only |
| `POST /connections/{id}/disable` / `enable` | Change connection status |
| `POST /connections/{id}/test` | Non-executing configuration test (mock synthetic-ok, OBO unverified, application credential check/token acquisition; no Graph call). Adds `toolReadiness` per catalog tool; see [Connection test and tool readiness](#connection-test-and-tool-readiness) |
| `GET /tools` | Reviewed catalog with schemas, risk, permissions, auth modes |
| `POST /tools/{name}/validate` | Validate arguments against the input schema only; never executes |
| `GET /policies` | Policy views with document, version, warnings, assigned agent count |
| `GET /policies/{id}` / `history` | Single policy view; revision snapshots (newest first) |
| `POST /policies` / `PUT /policies/{id}` | Create/update versioned policy; `expectedVersion` required on update. Optional `scenarios` array (see [Saved scenarios](#saved-scenarios-agw-pol-005)); a failing blocking scenario returns `422` `scenario_blocked` and nothing is written |
| `POST /policies/simulate` | Read-only decision for an agent's saved active policy; no token/approval/execution/audit. Adds `explanation` for administrators (see [Decision explanations](#decision-explanations-agw-pol-009)) |
| `GET /policies/{id}/diff?from=&to=` | Line diff between two stored versions of one policy (AGW-POL-006). Reads only |
| `POST /policies/{id}/impact` | What saving a draft would change (AGW-INNO-002). Body `{ document, scenarios? }`. Reads only: no provider call, no write, no audit event |
| `GET /policy-changes?status=` | Policy changes held for two-person review (AGW-POL-004). `status` is `pending` (default), `applied`, `rejected`, `withdrawn` or `all`. Reads only |
| `GET /policy-changes/{id}` | One change with its line diff against the current policy document, or against the agent's current assignment. Reads only |
| `POST /policy-changes/{id}/approve`, `/reject`, `/withdraw` | Decide a pending change. Optional body `{ "comment": "..." }`. See [Two-person review](#two-person-review-of-policy-changes-agw-pol-004) |
| `GET /approvals?status=pending\|history\|decided\|all` | Pending (unexpired), decided history, approved-unconsumed, or all |
| `GET /approvals/{id}` | Approval view plus decrypted exact arguments for review (admin only) |
| `POST /approvals/{id}/approve` / `reject` | Conditional decision with optional comment. With the two-approver rule, the first approval is recorded and the request stays pending; see [Two-approver rule](#two-approver-rule-for-high-risk-tools-agw-apr-008) |
| `POST /approvals/{id}/reconcile` | Record the verified outcome of an `indeterminate` write: `{ "outcome": "confirmedExecuted" \| "confirmedNotExecuted", "note": "..." }`. See [Reconciling indeterminate writes](#reconciling-indeterminate-writes-agw-apr-009) |
| `GET /delegated-sessions` | Recent Mode A sessions (max 200) with status, bound user/agent/connection/client app, permission names, and timestamps. Never returns token hashes, upstream caches, or credentials. |
| `POST /delegated-sessions/{id}/revoke` | Revoke an active Mode A session (`{ "reason": "optional" }`) and clear its encrypted upstream cache/account identifier; `409` if already revoked/expired, `404` if absent. Audit records `delegated.session_revoked`. |
| `GET /audit` | Filtered audit query (`agentId`, `tool`, `decision`, `outcome`, `since`, `limit`≤200, `offset`) |
| `GET /audit/export` | Bounded JSON export of audit metadata, newest first, at most 5,000 rows (`truncated` says whether more matched). Unchanged |
| `GET /audit/export/stream` | Streaming NDJSON export, oldest first, resumable by cursor (AGW-OBS-007). See [Streaming audit export](#streaming-audit-export-agw-obs-007) |
| `GET /audit/verify` | Verify the audit chain. `mode=full` (default) checks checkpoint signatures, retention archive segments, every event and each checkpoint pin. `mode=incremental` checks signatures and events after the latest checkpoint only. Reports `valid`, `eventsVerified`, `checkpointsVerified`, `archivesVerified`, `firstBrokenEventId` and `summary`. Any other `mode` is `400` `invalid_mode`. See [Audit checkpoints and retention](OPERATIONS.md#audit-checkpoints-and-retention-agw-obs-002-agw-obs-004) |
| `GET /openapi.json` | OpenAPI 3 document for the `/api/admin` routes. Administrator only. See [OpenAPI document](#openapi-document-agw-dx-002) |
| `GET /security` | Local findings, agent permission exposure, credential health, audit status |
| `GET /diagnostics` | Runtime configuration, validation-status matrix, configured connections, and `approvalWebhook` delivery counters (AGW-APR-004; never the URL or secret) |
| `GET /settings` | Read-only settings, metering disclosure, and `agentKeyLifetime` (default, minimum and effective maximum key lifetime in days, and the global `MaxAgeDays`) |
| `GET /controls` | Emergency control state (see below). Administrator or Auditor |
| `PUT /controls` | Change the freeze, read-only mode, or disabled-tool list under optimistic concurrency. Administrator only |

### Policy document (strict JSON)

```json
{
  "schemaVersion": 1,
  "description": "Read-only access",
  "allowedTools": ["m365_user_profile"],
  "deniedTools": [],
  "allowedTenants": ["11111111-1111-1111-1111-111111111111"],
  "allowedAuthModes": ["mockDelegated"],
  "rules": [
    {
      "id": "allow-reads",
      "effect": "allow",
      "tools": ["*"],
      "operations": ["read"],
      "authModes": [],
      "riskLevels": ["low", "medium"],
      "dataSensitivities": ["public", "internal", "confidential"],
      "tenants": [],
      "users": [],
      "resourcePrefixes": [],
      "timeWindowsUtc": []
    }
  ],
  "rateLimits": { "read": 60, "search": 30, "write": 5 },
  "approvalTtlMinutes": 15
}
```

Unknown fields and invalid enum values are rejected. Rule order is significant; deny rules are
checked before allow rules. Wildcards are allowed only in tool patterns (exact name, `*`, or a
trailing `*` prefix), never in tenants, users, or clients. See [POLICY_ENGINE.md](../POLICY_ENGINE.md).

Schema version 2 adds two things. A rule with `"effect": "requireApproval"` adds human approval to a
call that an allow rule already permits, including reads; it never grants access alone and never
removes the approval that writes need. An allow rule may carry `constraints` on arguments a tool
declares: `recipients` for `m365_send_email.to` (`domains`, optional `max`), `identifier` for
`team_id`, `channel_id`, `site_id` and `drive_id` (`allow` list, exact and case-sensitive), and
`dateSpan` for calendar `start`/`end` (`maxDays`). Constraints on undeclared arguments, on
deny or requireApproval rules, or in the wrong form fail on save with `400`, and the current policy
revision is kept. A malformed constrained argument is refused with error code `policy_denied` and
`error.details.reasonCode` `constraint_not_evaluable`; a value outside a constraint is refused with
`policy_denied` and `constraint_not_satisfied`. Version 1 documents are unchanged. Simulation
(`POST /policies/simulate`) returns `requiresApproval: true` when a `requireApproval` rule applies.

### Saved scenarios (AGW-POL-005)

A policy can store up to 50 test scenarios. A scenario is one agent calling one tool with fixed arguments, and the outcome it must produce:

```json
{
  "name": "profile readable",
  "agentId": "agt_demo_standard",
  "tool": "m365_user_profile",
  "arguments": {},
  "expectedOutcome": "allow",
  "blocking": true
}
```

Fields: `name` (unique within the policy, 1 to 100 characters), `agentId`, `tool` (a catalog name), `arguments` (a JSON object, default `{}`), `expectedOutcome` (`allow`, `deny` or `require_approval`), optional `expectedReasonCode`, optional `tenantId`, `userObjectId` and `nowUtc`, and `blocking` (default `false`). Scenarios are stored beside the policy document, never inside it, and do not change any decision.

`POST /policies` and `PUT /policies/{id}` accept an optional `scenarios` array. A create, or an update that sends `scenarios`, stores that list. An update without `scenarios` runs the stored scenarios against the new document. Every save returns `scenarioResults`, one entry per scenario with `passed`, `actualOutcome`, `actualReasonCode`, `matchedRuleId`, `blocking` and `reason`.

- A failing scenario that is not blocking does not stop the save. Its name appears in `warnings`.
- A failing blocking scenario refuses the save with `422` and `code: "scenario_blocked"`. Nothing is written, no version is created, and the refused attempt is not recorded in the audit trail.
- Invalid definitions (an unknown tool, an unknown `expectedOutcome`, duplicate names, more than 50 scenarios) are refused with `400` and `code: "invalid_scenarios"`.

`GET /policies/{id}` returns the stored list as `scenarios`, and each history entry carries the list that was saved with that version. A successful save records `scenarioCount` and `scenarioFailures` in the `policy.created` or `policy.updated` audit metadata. A scenario whose agent no longer exists fails with `agent_not_found`, so a blocking scenario for a removed agent refuses later saves until it is edited or removed.

### Impact preview and version diff (AGW-INNO-002, AGW-POL-006)

`POST /policies/{id}/impact` with `{ "document": {...}, "scenarios": [...] }` reports what saving the draft would change. `scenarios` is optional; when omitted the stored scenarios are used. The check is bounded and read-only. Candidates are the agents assigned to the policy (at most 200, ordered by ID) and, for each agent, the catalog tools it may call, evaluated with the catalog's example arguments. A tool that needs a resource or constraint argument and has no example is skipped and counted in `skippedCount`. At most 2,000 agent and tool comparisons run; `truncated: true` means a bound was reached. The response contains:

- `changes`: agent and tool pairs whose outcome or reason code differs, each with `before` and `after` (`outcome`, `reasonCode`, `matchedRuleId`).
- `scenarios`: each saved scenario evaluated against the draft, with `previousOutcome` and `previousReasonCode` from the stored policy.
- `wouldBlockSave`, `evaluatedCount`, `unchangedCount`, `skippedCount`, `agentsEvaluated`, `engine`.

The preview calls no provider, writes nothing and appends no audit event. A draft that is not valid returns `400` without any evaluation.

`GET /policies/{id}/diff?from=N&to=M` returns a line diff of two stored versions: `identical`, `added`, `removed`, `truncated` and `lines`, where each line has `kind` (`same`, `added` or `removed`) and `text`. The lines are the canonical, indented JSON of each document. `from` and `to` must be positive integers (`400` otherwise), and both versions must exist (`404` otherwise). A pair too large for a line comparison returns `truncated: true` with no lines.

### Two-person review of policy changes (AGW-POL-004)

Set `Gateway:Policy:TwoPersonReview` to `true` to hold policy changes until a different administrator approves them. The setting is configuration only, defaults to `false` and is read at startup (see [DEPLOYMENT.md](../DEPLOYMENT.md#settings)). `GET /settings` reports it as `policy.twoPersonReview`. With review on:

- `POST /policies` and `PUT /policies/{id}` return `202 Accepted` with `pendingChange`, `warnings` and `scenarioResults` instead of the saved policy. Nothing is written to the policy tables and the policy keeps its current version until the change is approved. The proposal runs the same checks as a direct save (document and scenario validation, the `expectedVersion` check, the name check and the blocking-scenario gate). An invalid proposal is refused at once with the same error as a direct save, and nothing is stored.
- `PUT /agents/{id}` with a `policyId` different from the agent's current policy returns `202`. The whole update waits for review, including its allowed tools, tenants and users. An update that keeps the agent on its current policy is applied at once.
- Policy creates are not visible to the engine, and no agent is bound to them, until approval.

Each pending change records its kind (`policy_create`, `policy_update` or `agent_update`), the target, the base version it was proposed against, the proposer and an optional change note. Multiple pending changes to one policy are allowed; each is checked against the state at approval.

`POST /policy-changes/{id}/approve` applies the change through the same code path as a direct save, inside one transaction. Approval re-checks the change against current state, and a refusal leaves it pending:

| Reason code | Status | Meaning |
|---|---|---|
| `self_approval_forbidden` | `403` | The proposer cannot approve or reject their own change. |
| `not_proposer` | `403` | Only the proposer can withdraw a change. |
| `version_conflict` | `409` | The policy changed after the change was proposed. |
| `agent_changed` / `agent_revoked` | `409` | The agent changed, or was revoked, after the reassignment was proposed. |
| `policy_name_conflict` | `409` | A policy with the proposed name now exists. |
| `change_not_pending` | `409` | The change was already applied, rejected or withdrawn. |
| `scenario_blocked` | `422` | A blocking saved scenario fails against the state the change would create. The response includes `scenarioResults`. |
| `not_found` | `404` | No change has this ID. |

`POST /policy-changes/{id}/reject` closes a pending change without applying it. `POST /policy-changes/{id}/withdraw` lets the proposer close their own pending change. Each decision returns `{ success, reasonCode, message, change }`, and a comment, if given, is stored with the change.

Review is an administrator control. A single administrator cannot approve their own change. The bootstrap admin key is one identity (`bootstrap-admin`), so two people who share it count as one. To use review with one person in charge of policy, add a second administrator with an Entra account, whose identity is the token object ID. Otherwise keep review off and rely on the audit trail.

Every step is audited: `policy.change_proposed` (outcome `pending`), `policy.change_approved` (`applied`), `policy.change_rejected` (`rejected`), `policy.change_withdrawn` (`withdrawn`) and `policy.change_refused` (`refused`, with the reason code). The metadata carries the change ID, kind, proposer and base version, and an approval adds the applied version.

Not covered by review: policy delete and disable (the gateway has no such endpoints), `POST /agents` (a new agent is bound to its policy at creation), agent updates that keep the current policy (including allowed tools, tenants and users), agent disable, enable and key rotation, and emergency controls. Turning the setting off does not discard pending changes; they stay listed and can still be approved, rejected or withdrawn.

`GET /policy-changes/{id}` returns the change and a `diff`. For a policy update the diff compares the current document with the proposed one. For a create it compares `{}` with the proposed document. For an agent move it compares the agent's current assignment with the proposed assignment.

### Entra group targeting (AGW-POL-008)

A policy rule may name Entra groups with `groups`, a non-empty list of group object IDs in GUID form (schema version 3; see POLICY_ENGINE.md). Membership is read only from the signed `groups` claim of the caller's Entra user token. The gateway makes no Graph call to resolve it.

- A user whose token has no `groups` claim, or whose token signals group overage, has unknown groups. An allow rule with `groups` then does not match, and a deny or `requireApproval` rule with `groups` does match (fail closed). Agent-key and application calls never have token groups.
- Group IDs in the token that are not GUIDs are ignored. Rules name GUIDs only, so such values cannot match.
- `POST /policies/simulate` accepts an optional `groups` array of GUIDs to evaluate as the caller's groups. Omitting it leaves the groups unknown, as a real agent-key call would. Non-GUID values are refused with `invalid_request`.
- Policy documents with `groups` are refused unless `schemaVersion` is 3.

### Decision explanations (AGW-POL-009)

`POST /policies/simulate` returns `explanation` next to the decision. It is for administrator simulation only. No runtime response, including MCP tool results and denials, contains it; agents see the same `policy_denied` envelope as before.

- Built-in engine (`available: true`): `guards` lists the seven structural checks in evaluation order, each with `name`, `passed` and `detail`, and stops at the first failing guard. `rules` lists every rule in document order with `applies`, `conditionsMet`, `unmetConditions` (each `{condition, expected, actual}`) and `constraints` (each `{argument, type, state}`, where state is `satisfied`, `violated`, `malformed` or `not_applicable`). `decisiveStep` is one of `guard`, `deny_rule`, `constraint`, `no_allow_rule`, `approval_rule` or `allow_rule`, and `decisiveRuleId` names the rule that decided, when there is one.
- OPA engine (`available: false`): OPA returns only the outcome, reason code and matched rule, so `unavailableReason` says so and no per-condition explanation is reconstructed.
- A request refused before the policy engine runs (inactive agent, unavailable connection, tool not assigned, unsupported authentication mode, Sites.Selected restriction, missing permission contract, schema failure) returns `explanation: null`.

### Example: validation only (no execution)

```http
POST /api/admin/tools/m365_send_email/validate
Authorization: Bearer <admin credential>
Content-Type: application/json

{"arguments":{"to":["review@contoso.example"],"subject":"Review","body_text":"Plain text"}}
```

Response includes `valid`, `error` (safe schema path, no secret values), `tool`, and
`executed: false`.

### Agent credential and registry changes take effect at once (AGW-PERF-003)

An agent key that is revoked, disabled, rotated or past its expiry is refused on the next request, and a
new key is accepted on the next request. A disabled connection refuses its agents' keys the same way. A
deactivated policy makes tool calls return `policy_unavailable`. The response shapes are unchanged. See
docs/OPERATIONS.md, "Registry cache and invalidation".

### Audit identifier minimisation (AGW-SEC-011)

Audit events may carry a pseudonym in place of the user object identifier, or no identifier once it has been
cleared. Both are off by default. The audit endpoints and their response shapes are unchanged. A cleared
`userObjectId` is `null`. See docs/OPERATIONS.md, "Audit identity minimisation and clearing".

### Audit append concurrency (AGW-PERF-002)

Audit appends from concurrent requests now run in parallel and link to the chain without a process-wide
queue. The audit endpoints and their response shapes are unchanged. `GET /audit/verify` reports the same
result for the same chain. See docs/OPERATIONS.md, "Audit append concurrency".

### Streaming audit export (AGW-OBS-007)

`GET /audit/export/stream` returns `application/x-ndjson` as an attachment named `m365-audit-export-<UTC time>.ndjson`. It has the same role check as `/audit/export` (`Gateway.Administrator` and `Gateway.Auditor`), the same filters (`agentId`, `tool`, `decision`, `outcome`, `since`) and the same redacted event view. `/audit/export` is unchanged.

Each line is one JSON object, in this order:

- `{"type":"header","formatVersion":1,"exportedAt":"…","order":"id_ascending","cursor":0,"through":123,"pageSize":500,"archivedThroughId":null,"retainedFromId":1}`. `archivedThroughId` is the newest event id removed by retention (null if none); `retainedFromId` is the oldest id still present.
- `{"type":"gap","fromId":1,"throughId":40,"reason":"archived"}`, only when the cursor is below `archivedThroughId`. It names an archived range that this stream does not contain. Gap lines are not affected by filters.
- `{"type":"event","event":{…}}`, one per audit event in ascending `id` order. `event` has the same fields as an item of `/audit/export`.
- `{"type":"trailer","exported":N,"lastId":M,"complete":true}`

Query parameters beyond the filters:

- `pageSize`: 1 to 1,000, default 500. Rows are read in database pages of this size, so memory is bounded by one page however many rows match.
- `cursor`: default 0. Only events with a greater `id` are returned. It is the `id` of the last event delivered.
- `through`: default the highest event `id` when the request starts. Events with a greater `id` are not returned, so an export does not include rows appended while it runs. Use the header's `through` when resuming.

Resuming: a stream that ends without a trailer was cut short. Request it again with `cursor` set to the `id` of the last `event` line received, the same filters and the header's `through`. Event ids are never reused (`AUTOINCREMENT`). Retention (AGW-OBS-004), when enabled, removes an oldest archived range and says so with a `gap` line, so a resumed stream has no unexplained gaps and no repeats. The cursor does not encode the filters, so the client must repeat them.

Errors are returned before any line is written: `400 invalid_cursor` (not a non-negative id, or greater than `through`), `400 invalid_through`, and `400 invalid_page_size`. Unauthenticated requests get `401` and requests without an audit role get `403`, as for the other audit routes.

### Emergency controls

`GET /api/admin/controls` returns `{ frozen, readOnly, disabledTools[], version, updatedAt, updatedBy, tools[] }`,
where `tools[]` is the reviewed catalogue (`name`, `title`, `operation`). A gateway that has never changed
its controls reports `version: 0`.

`PUT /api/admin/controls` takes `{ frozen, readOnly, disabledTools[], expectedVersion }`. Send the
`version` you read; a different current version returns `409 version_conflict` and changes nothing.
All four fields are required; omitting one returns `400`. Unknown tool names return `400 unknown_tool`. Saving the current state is a no-op: no new version and no
audit row. A real change commits the new state, the version bump and a `gateway.controls_changed` audit
event (metadata: `frozen`, `readOnly`, `disabledTools`, `previousVersion`, `version`) in one transaction.

Enforcement, all before policy evaluation so that it holds while OPA is unavailable:

| Control | Effect | Denial `reasonCode` |
|---|---|---|
| `frozen` | `tools/list` is empty; every call is refused | `gateway_frozen` |
| `readOnly` | Write-operation tools are hidden and refused; reads continue | `gateway_read_only` |
| `disabledTools` | Named tools are hidden and refused; others continue | `tool_disabled` |
| Unreadable state | Treated as frozen (fail closed); also refused with `gateway_controls_unavailable` if the read itself fails | `gateway_frozen` / `gateway_controls_unavailable` |

The control state is checked again after downstream token acquisition and before an approved write
consumes its approval, so a freeze committed during the call refuses the write and leaves the approval
unconsumed for a later decision.

Each gateway process caches the state and re-reads it at most 2 seconds after a change, so a change made
on one replica reaches the others within that window.

### Per-agent user assignment

Each agent may carry `allowedUserObjectIds`, a list of Entra user object IDs (GUIDs only; group IDs are not
supported). Sign-in (`POST /oauth/delegated/callback`) and every use of an existing delegated session must
pass both this list and the global `Gateway:DelegatedOAuth:AllowedUserObjectIds` list, when each is
non-empty. A user outside the agent list is refused with reason `user_not_assigned` (sign-in audit event
`delegated.authorization_failed`; existing sessions fail with `auth.failure`). An unreadable stored list
denies all users.

With `Gateway:DelegatedOAuth:RequireAgentUserAssignment=true` (opt-in, default `false`), an empty list also denies every
user. Sign-in does not start for that agent: the anonymous start page returns the same generic unavailable message as an
unknown agent. A callback is refused with `user_not_assigned`, and an existing session returns `401`. Entra group
assignment is not implemented.

The agent list also applies to Entra on-behalf-of user tokens. It has no effect on agents that use an API
key (application-only and mock), because those calls carry no user identity.

### Agent assertion authentication (AGW-AUTH-006)

An agent may prove its identity with a signed assertion instead of a bearer key. It is opt-in per agent: an administrator
registers the agent's public keys with `PUT /api/admin/agents/{id}/assertion-keys`. Existing agents keep their key and
see no change. This is not an OAuth token endpoint. The gateway issues no token. The agent signs a new assertion for
each request and sends it as the `Authorization: Bearer` value on `/mcp`.

The gateway accepts an assertion only when all of these hold:

- The JOSE header `typ` is `m365agt+jwt`. Entra access tokens carry `typ` `JWT`, so they never take this path.
- The header `alg` is `RS256`, `PS256` or `ES256`, and equals the algorithm registered for the header `kid`. `none` and
  HMAC algorithms are never accepted.
- The header `kid` is one of the agent's registered keys. The signature verifies with that public key.
- `iss` and `sub` both equal the agent id.
- `aud` equals `Gateway:AgentAssertions:Audience` exactly. An empty value refuses every assertion.
- `iat` and `exp` are present, `exp` minus `iat` is greater than zero and at most
  `Gateway:AgentAssertions:MaxLifetimeSeconds` (default 300, capped at 300), and the times fall within
  `Gateway:AgentAssertions:ClockSkewSeconds` (default 60, capped at 60) of the gateway clock. `nbf`, when present, is
  checked the same way.
- `jti` is present, at most 128 characters, and not used before by this agent. Each accepted `jti` is recorded by a
  SHA-256 hash in the `AgentAssertionReplays` table after the assertion verifies, so a second use is refused, including
  after a restart. A row is pruned once it is past its `exp` plus the skew window.

The gateway does not fetch a JWKS URL. Keys are registered as PEM public keys only. Registration refuses private keys,
RSA keys under 2048 bits, ES256 keys that are not P-256, more than four keys, and duplicate or unsafe key ids.

Every refusal returns the same `401` body as other failed credentials (`{"error":"unauthorized","message":"Authentication is required."}`).
The `auth.failure` audit event records one of these reason codes: `assertion_audience_not_configured`,
`assertion_malformed`, `assertion_type_not_allowed`, `assertion_algorithm_not_allowed`, `invalid_agent_assertion`
(unknown agent, agent not opted in, unknown `kid`, wrong signature, or issuer or subject mismatch),
`assertion_audience_mismatch`, `assertion_lifetime_missing`, `assertion_lifetime_invalid`, `assertion_lifetime_too_long`,
`assertion_expired`, `assertion_not_yet_valid`, `assertion_jwt_id_missing`, `assertion_jwt_id_invalid`,
`assertion_replayed`, `assertion_replay_check_failed`, `agent_inactive`, `agent_source_not_allowed` and
`connection_unavailable`. A bearer key presented for an agent that uses `private_key_jwt` is refused with
`agent_key_not_allowed_for_auth_method`. No token, signature or key material is written to the audit log or to logs.

Assertion agents use the same tool and connection rules as bearer-key agents. They may use `MockDelegated` and
`Application` connections. They are refused on `OnBehalfOf`, `Delegated` and `WorkIqDelegated` connections. Switching an
agent to `private_key_jwt` is one-way through the API. Returning it to bearer keys needs a new agent.

Learn documents the same client-assertion pattern for Entra (signed `client_assertion`, `aud`, `iss` and `sub` equal to the
client id, a short `exp`, a unique `jti`, and PS256 as the recommended algorithm). See Microsoft Learn,
[Microsoft identity platform certificate credentials](https://learn.microsoft.com/en-us/entra/identity-platform/certificate-credentials).
The gateway's assertion is its own format for its own agents, not an Entra token request. Mutual TLS is not implemented.

### Agent key expiry

Each local agent key has its own expiry, stored on the agent and returned as `agent.keyExpiresAt` (ISO 8601
UTC) by every agent response, including the one returned by `POST /agents` and `POST /agents/{id}/rotate-key`.

- **Create and rotate choose the lifetime.** `keyLifetimeDays` is an integer from `1` to `3650`. When it is
  omitted, or `null`, the default is `90` days. When `Gateway:AgentKeys:MaxAgeDays` is set, the lifetime must not
  exceed it, and the default is capped to it. A value outside the range, or beyond the cap, is refused with `400`
  and nothing changes. Rotation starts a new lifetime from the rotation time.
- **Expired keys are refused** with the same generic `401` as any other refused key. The audit event is
  `auth.failure` with reason `agent_key_expired`. The global `Gateway:AgentKeys:MaxAgeDays` limit still applies to
  every key, and either limit can expire a key first.
- **Keys issued before this version** have `keyExpiresAt: null`. They get no per-key expiry, so only the global
  limit applies to them. Rotating such an agent gives it a per-key expiry.
- **Security findings** (`GET /security`, active agents only): `agent_key_expiring_soon` (low) for a key that
  expires within 14 days, and `agent_key_expired` (medium) for a key that has already expired.

### Per-agent call budgets (AGW-AGT-005)

An agent can have a daily and a monthly call budget. Both are optional; the default is no limit.

- **Set them on create and update.** `dailyCallQuota` and `monthlyCallQuota` are integers from `1` to `10000000`,
  and `0` means no limit. On `POST /agents` an omitted value means no limit. On `PUT /agents/{id}` an omitted value
  leaves the stored budget unchanged and `0` removes it. A value outside the range returns `400 validation_error`
  and changes nothing. Agent responses always carry both fields, as `null` when unset.
- **Periods are UTC.** A day is a UTC calendar day and a month is a UTC calendar month. The daily budget resets at
  00:00:00 UTC, and the monthly budget at 00:00:00 UTC on the first day of the next month.
- **What counts.** A call counts when the gateway commits to the provider: after policy, controls, the approval
  check and token acquisition, and immediately before the provider runs. That includes the execution of an approved
  write (the approval is consumed at that point) and a provider call that fails or returns an indeterminate result.
  These do not count: calls denied by policy or emergency controls, calls that fail before the provider (for example
  a missing consent), calls that only create or reuse an approval request, and calls refused by the per-minute limit.
  A call refused by the budget does not consume its approval, which stays usable until it expires.
- **Refusal.** A refused call returns status `rate_limited` with `error.code` `quota_exceeded` and
  `error.details` `{ "quota": "daily" | "monthly", "resetsAt": "2026-12-19T00:00:00Z", "retryAfterSeconds": "10800" }`.
  The message names the budget and the reset time and contains no counts or limit values. The audit event is
  `tool.invocation` with `outcome` `rate_limited` and `reasonCode` `quota_exceeded`.
- **Order of checks.** An exhausted agent is refused before a new approval request is created, so it cannot queue
  approvals it cannot use. The counted reservation happens immediately before the provider call. When both budgets
  are set, the reservation increments both counters in one transaction, and a refusal by either leaves both unchanged.
- **Storage.** Counters are rows in `AgentQuotaCounters`, keyed by agent, period (`day` or `month`) and period key
  (`yyyy-MM-dd` or `yyyy-MM`). They survive restarts. The gateway does not prune old rows. Current counter values are
  not returned by the API or shown in the console.
- **Scope of verification.** Tested against a single gateway process with SQLite, including 20 concurrent calls
  against a budget of 5. Multi-replica enforcement is not verified.

### Reconciling indeterminate writes (AGW-APR-009)

When a write returns `indeterminate`, the gateway does not know whether the provider performed it. After checking the
target (mailbox, calendar or Teams channel), an approver or administrator records the verified outcome:

`POST /api/admin/approvals/{id}/reconcile` with `{ "outcome": "confirmedExecuted" | "confirmedNotExecuted", "note": "..." }`

- **Who:** `Gateway.Approver` or `Gateway.Administrator`, the same roles as approve and reject. Agent keys get `403`.
- **Note:** required, 1 to 500 characters after trimming. A longer note is rejected, not truncated.
- **State:** only an approval whose status is `indeterminate` can be reconciled. An approval that is already
  reconciled, or in any other state, gets `409 approval_not_indeterminate`.
- **Self-reconciliation:** the user who requested the write cannot reconcile it. The identity comparison is the one
  used for self-approval. The attempt is refused with `403 self_reconciliation_forbidden` and audited as
  `approval.self_reconciliation_denied`.
- **Result:** the approval becomes `confirmedExecuted` or `confirmedNotExecuted`. Its failure code is kept. The
  response is `200` with `approval.status`, `approval.reconciledAt`, `approval.reconciledBy` and
  `approval.reconciliationNote` (all nullable on other approvals).
- **Nothing runs:** reconciliation never executes or retries the write. The reconciled approval is final: it cannot be
  approved, rejected, consumed or reconciled again. Another attempt needs a new approval request.
- **Audit:** `approval.reconciled` with outcome `confirmed_executed` or `confirmed_not_executed`, reason
  `operator_reconciled`, and the note in `metadata.reconciliationNote`.
- **Trust boundary:** the verdict is the operator's assertion. The gateway does not query the target system.

Refusals:

| HTTP | `reasonCode` | Meaning |
|---|---|---|
| `400` | `reconciliation_note_required` | Note missing, empty or only whitespace |
| `400` | `reconciliation_note_too_long` | Note longer than 500 characters |
| `400` | `invalid_reconciliation_outcome` | `outcome` is neither value (this refusal uses the standard error body with top-level `code`) |
| `403` | `self_reconciliation_forbidden` | The requesting user is reconciling their own write |
| `404` | `not_found` | No such approval |
| `409` | `approval_not_indeterminate` | The approval is not `indeterminate` |

Refusals other than `invalid_reconciliation_outcome` return `{ success, reasonCode, message, approval }` with
`success` set to `false`. `GET /approvals?status=history` lists reconciled approvals; `pending` and `decided` are unchanged.

### Two-approver rule for high-risk tools (AGW-APR-008)

Off by default. Set `Gateway:Approvals:TwoApprover:Enabled` to `true` (environment variable `Gateway__Approvals__TwoApprover__Enabled`) to require two approvals for a write whose tool risk is at or above `Gateway:Approvals:TwoApprover:MinimumRisk`. The minimum is `High` by default and may be set to `Critical`; startup refuses any other value. The setting is read at startup.

- **Fixed per request.** The rule is decided when an approval request is created and stored with it as `requiredApprovals` (`1` or `2`). Changing the setting does not change a pending request. An identical retry reuses the pending request and keeps its count.
- **First approval.** An approver's `POST /api/admin/approvals/{id}/approve` records the first approval and returns `200` with `success: true`, `reasonCode: "first_approval_recorded"`, `approval.status` still `pending`, and `approval.firstApprovedBy`, `approval.firstApprovedAt` and `approval.firstApprovalComment` set. The write cannot run yet.
- **Second approval.** An approval by a different approver returns `200` with `reasonCode: "approved"` and `approval.status: "approved"`. `approval.decidedBy` is the second approver. Execution then works as for a single approval: the agent retries the identical call, and the approval is consumed once.
- **Distinct approvers.** The second approver must be a different identity. Identities are compared as trimmed, case-insensitive object IDs. A repeat by the same approver is refused with `403 distinct_approver_required` and audited as `approval.second_approval_denied`. The bootstrap key is one identity (`bootstrap-admin`), so it cannot give both approvals.
- **Requester.** The requesting user cannot give either approval. The refusal is the existing `403 self_approval_forbidden`.
- **Reject.** One rejection rejects the request, including after a first approval. The result is `approval.status: "rejected"`, and the write cannot run.
- **Expiry.** A partly approved request expires at its normal TTL like any pending request and cannot execute.
- **Concurrency.** Decisions are serialized and written with conditions on the stored first approver, so two distinct approvers racing record one first approval and one final approval. The same approver racing counts once.
- **Audit.** The first approval is `approval.first_approved` with outcome `pending_second_approval`, reason `first_of_two_approved` and metadata `requiredApprovals`. The final approval is `approval.approved` with metadata `requiredApprovals` and `firstApprovedBy`. Each event names its approver in `actorId`.
- **Notifications.** When the approval webhook is enabled, a request that needs two approvals adds `"requiredApprovals": 2` to the `approval.requested` body. Other requests send the same body as before. See [Approval webhook notifications](#approval-webhook-notifications-agw-apr-004).
- **Views.** Every approval view carries `requiredApprovals` (default `1`), `firstApprovedBy`, `firstApprovedAt` and `firstApprovalComment` (null until a first approval).

Refusals from the decision endpoints use the `{ success, reasonCode, message, approval }` body:

| HTTP | `reasonCode` | Meaning |
|---|---|---|
| `403` | `distinct_approver_required` | This approver already gave the first approval |
| `403` | `self_approval_forbidden` | The requesting user cannot approve, as before |
| `409` | `approval_changed_concurrently` | The first approval changed while this decision was being made. Refresh and retry |
| `409` | `approval_expired` | The request expired (for example, between the first and second approval) |

### Approval webhook notifications (AGW-APR-004)

Off by default. When `Gateway:ApprovalWebhook:Enabled` is `true`, the gateway sends one HTTPS POST for each newly created
approval request. Reused pending requests, decisions and expiries send nothing. The gateway sends no email or chat
messages. Environment variables use `__`, for example `Gateway__ApprovalWebhook__Url`.

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Turns notifications on |
| `Url` | none | Absolute HTTPS URL to a public host, without credentials or a fragment. Required when enabled |
| `Secret` | none | HMAC key, at least 32 characters. Required when enabled. Never logged or returned |
| `Format` | `generic` | `generic` (JSON) or `teamsWorkflow` (Adaptive Card for a Microsoft Teams Workflows webhook) |
| `AllowPrivateAddresses` | `false` | Permits loopback, private and link-local destinations (see below) |
| `TimeoutSeconds` | `5` | Per attempt, 1 to 30 |
| `MaxAttempts` | `3` | Attempts per notification, 1 to 5 |
| `QueueCapacity` | `256` | Pending notifications, 1 to 10000. When full, new notifications are dropped and counted |
| `EscalateAfterMinutes` | none | Optional escalation (AGW-APR-007). Minutes a request may stay pending before one escalation notice is sent, 1 to 10080. Needs `Enabled` |

**Generic body.** Only these fields are sent:

```json
{"event":"approval.requested","approvalId":"apr_…","toolName":"m365_send_email","agentName":"…","risk":"high","expiresAt":"2026-12-18T21:15:00+00:00","consoleUrl":"https://gateway.example.com/admin/approvals"}
```

Tool arguments, recipients, message content, tokens and the requesting user's identity are never included. `risk` is the
tool's risk level (`low`, `medium`, `high`, `critical`), or `unknown`.

**Escalation (AGW-APR-007).** Set `EscalateAfterMinutes` (`Gateway__ApprovalWebhook__EscalateAfterMinutes`) to have one more
notice sent for a request that is still pending after that many minutes. The notice uses the same webhook and the same body,
with `"event":"approval.escalated"`. It is sent once per request and never for a request that has expired or been decided.
It changes nothing about the request: its status, approvers, required approval count and decision rules are the same, and no
approval is delegated. Each escalation is recorded in the audit log as `approval.escalated`. Notices are queued in memory as the
first notice is, so a notice not yet delivered when the process restarts is not sent again.

**Teams body (`teamsWorkflow`).** An Adaptive Card message in the envelope Microsoft documents for Workflows webhooks: `type`
`message`, and `attachments[0]` with `contentType` `application/vnd.microsoft.card.adaptive`. The card shows the same fields as
text, and the console link appears as plain text. See the [Create an Incoming Webhook](https://learn.microsoft.com/en-us/microsoftteams/platform/webhooks-and-connectors/how-to/add-incoming-webhook)
page. Microsoft states that Office 365 connector webhooks were retired in May 2026, so use a Workflows webhook URL.

**Headers.**

| Header | Value |
|---|---|
| `Content-Type` | `application/json` |
| `X-Gateway-Event` | `approval.requested`, or `approval.escalated` for an escalation notice |
| `X-Gateway-Delivery` | Random GUID, the same on every retry of one notification. Use it to deduplicate |
| `X-Gateway-Timestamp` | Unix seconds when this attempt was sent |
| `X-Gateway-Signature` | `sha256=` followed by lowercase hex HMAC-SHA256 of the bytes `timestamp + "." + raw body`, keyed with `Secret` |

Verify by recomputing the HMAC over the exact received body, comparing in constant time, and rejecting timestamps outside
your accepted window. For example: `printf '%s.' "$TIMESTAMP" | cat - body.json | openssl dgst -sha256 -hmac "$SECRET"`.
The gateway does not prevent replay within the window; the delivery id lets a receiver deduplicate.

**Delivery.** Each notification is queued in memory after the approval is saved. Queueing never waits, so a slow or unreachable
endpoint never delays or fails a tool call. Queued notifications are not persisted: a restart loses those not yet sent.
Transport errors, timeouts, `408`, `429` and `5xx` responses are retried with 1, 2, 4 and 8 second backoff, up to `MaxAttempts`.
Any other response is final. A redirect (`3xx`) is a failure and is not followed. The response body is never read or logged.

**Destinations.** The gateway resolves the host and checks every returned address when it connects, then connects to the checked
address. Notifications do not use an HTTP proxy, so the checked address is the one connected to; a network that only allows
egress through a proxy cannot use this feature. Unspecified, multicast and broadcast addresses are always refused. Loopback, private (RFC 1918 and unique-local IPv6),
link-local (including the `169.254.169.254` metadata address), shared (`100.64.0.0/10`), benchmarking and other reserved
ranges are refused unless `AllowPrivateAddresses` is `true`. Settings with a refused literal address or host are rejected at
startup.

**Visibility.** `GET /api/admin/diagnostics` returns `approvalWebhook` with `enabled`, `format`, `queueCapacity`, `queued`,
`delivered`, `failed`, `dropped`, `lastFailureCategory`, `lastFailureStatus` and `lastFailureAt`. Failure categories are
`http_status`, `timeout`, `transport_error`, `address_refused` and `unexpected_error`. Each failed attempt writes a warning
log with the delivery id and category, never the URL or secret. Notifications are not written to the audit chain.

### Tenant capability report (AGW-INNO-004)

`GET /api/admin/capability-report` needs an administrator credential. Anonymous callers get `401` and agent keys get `403`.
It reports what the gateway can know without a Microsoft Graph call. No Graph request is made, and the response holds no
token or connection data.

- `gates`: the three feature gates (`Gateway:FileText:Enabled`, `Gateway:FileWrite:Enabled`, `Gateway:MailBody:Enabled`),
  each with `enabled` and the tools it covers.
- `tools`: every catalog tool with `operation`, `risk`, `requiresApproval`, `delegatedPermissions`,
  `applicationPermissions`, `gateSetting` and `available`. `available` is false while the tool's gate is closed.
- `notChecked`: areas the gateway does not check, each with `status` `not_checked` and a reason: user consent, licences,
  Work IQ enablement, Sites.Selected grants, and connection readiness.

The report does not confirm consent, licences or Work IQ enablement. Connection readiness is shown by the connection test
below, which uses a live token; the gateway does not store its result.

### Connection test and tool readiness

`POST /api/admin/connections/{id}/test` checks configuration and, for application connections, the app roles in
the app-only token. It never executes a tool and never calls Microsoft Graph. It keeps the existing fields
(`connectionId`, `status`, `liveVerified` which is always `false`, `summary`, `errorCode`) and adds `toolReadiness`:
one entry per catalog tool, sorted by name.

Each entry has `name`, `status`, `requiredPermissions` (what the tool declares for the connection's mode),
`missingPermissions`, `reasonCode` and `reason`. The `status` values are:

| `status` | Meaning |
|---|---|
| `ready` | Application connection. The token's `roles` claim carries every application permission the tool declares. |
| `missing_permission` | Application connection. At least one declared application permission is not in the token. `missingPermissions` names it; `reasonCode` is `insufficient_application_permissions`. Grant admin consent in Microsoft Entra, then test again. |
| `unknown` | This test cannot determine readiness. `reasonCode` says why. |
| `synthetic` | Mock connection. Permissions are simulated, and no Microsoft 365 permission was checked. |
| `not_supported` | The tool has no contract for this connection's authentication mode, so no permission can make it ready here. Delegated-only tools on an application connection are reported this way, not as missing consent. |

On an application connection with `sitesSelected` set, `m365_list_sites` is `not_supported` with `reasonCode` `sites_selected_not_supported`, because Microsoft documents that site search does not support Sites.Selected. `m365_get_site`, `m365_list_drives` and `m365_get_file_metadata` are `unknown` with `sites_selected_grants_unverified` when the token carries `Sites.Selected`, since per-site grants cannot be seen here. They are `missing_permission` (`insufficient_application_permissions`, missing `Sites.Selected`) when it does not. The same connection hides `m365_list_sites` from `tools/list`, and a call to it is refused with `policy_denied` and `reasonCode` `tool_not_supported_on_sites_selected_connection` before any token request or Graph call.

`unknown` entries carry one of these `reasonCode` values, or the safe token error code from `errorCode`:
`user_consent_not_verifiable`, `connection_disabled`, `credential_not_configured`, `credential_file_unavailable`,
`mode_not_testable`, `no_application_permission_contract`, `sites_selected_grants_unverified`, or a token failure code such as `consent_required` or
`token_acquisition_failed`.

What the test does per mode:

- **Application.** One app-only token is requested for Graph's `.default` scope. Only its `roles` claim is read. The token
  is never returned, logged or stored, and the response never contains it or the client secret. A ready tool has every
  application permission it declares in the token. Role names match case-insensitively, as the execution pipeline matches them.
- **Delegated and On-Behalf-Of.** No token is requested. Consent in these modes is granted per signed-in user, so
  readiness cannot be known without that user's token. Every supported tool is `unknown` with
  `user_consent_not_verifiable`. No tool is reported `ready` here.
- **Mock.** Every tool the mock mode supports is `synthetic`.
- **Disabled.** Supported tools are `unknown` with `connection_disabled`. No token is requested.
- **Token failure.** `status` is `failed` with the safe `errorCode` and `summary`. Every application tool is `unknown`
  with that code. A failure the gateway does not classify reports `token_acquisition_failed` and the generic
  message. The provider's raw error text is never returned.

A granted app role is not proof that Conditional Access, a resource-specific policy or a Graph call will succeed. This
test is configuration and consent readiness only. Live verification stays `false`. An end-to-end check still needs a
read-only tool run through a registered agent.

### Client secret references (AGW-AUTH-010)

A Graph connection's client secret can be a reference (`env:NAME` or `file:/absolute/path`) set in server
configuration, not a value. The admin API never returns it, and this change adds no request or response field.
The connection test reports an unusable reference as a failed check with the finding code
`secret_reference_unavailable`, `secret_reference_invalid`, `secret_store_not_supported` or
`secret_source_ambiguous`. The message names the problem, not the value or the path. See docs/OPERATIONS.md,
"Secrets and credential handling", for the forms and what is not covered.

### Agent owner and backup owner (AGW-AGT-004)

An agent keeps its free-text `owner` and can also name its owner and a backup owner by Entra object ID.
The two object-ID fields are optional; the default is unset.

- **Fields.** `ownerObjectId` and `backupOwnerObjectId` are Entra object IDs (GUIDs). They are accepted on
  `POST /agents` and `PUT /agents/{id}` and returned on every agent response, as `null` when unset. A value is trimmed
  and stored in canonical lower-case GUID form.
- **Update rules.** On `PUT /agents/{id}` an omitted or `null` value leaves the stored ID unchanged, and an empty string
  clears it. On `POST /agents` an omitted, `null` or empty value leaves the ID unset.
- **Validation.** A value that is not a GUID, or is the all-zero GUID, returns `400 validation_error` and names the
  field. A backup owner
  requires an owner, and the backup must differ from the owner (case-insensitive). A refused request changes nothing.
- **No rights.** An owner ID is a record of who is responsible for the agent. It grants no permission. A token whose
  object ID matches an owner, and which carries no gateway role, is refused on the admin, approval and session routes.
  Its access comes only from its roles, as before this change.
- **Policy-change reviews.** A change to these fields in a policy-change `agent_update` review is part of the reviewed
  payload. An agent digest includes them only when one is set, so digests for agents without them are unchanged.


`GET /api/admin/agents/{id}/effective-access` answers what one agent can actually do. It returns one entry per
catalog tool, sorted by name, so every tool appears exactly once. Administrator and operator tokens may read it, as
they may read `GET /agents/{id}`. An unknown agent is `404` with the error code `agent_not_found`.

The read is strictly read-only. It calls no Microsoft 365 or provider endpoint, acquires no token, writes nothing and
records no audit event. Its only cost is the policy engine: one policy evaluation per catalog tool (15 in this release).

Top-level fields:

| Field | Meaning |
|---|---|
| `basis` | Always `example_arguments`. Each policy decision uses the catalog's example arguments for that tool. |
| `evaluatedAt` | UTC time the read ran. |
| `agent` | `id`, `name`, `status`, `authenticationMode`, `connectionId`, `connectionName`, `policyId`, `policyName`, `policyVersion`. |
| `tools` | One entry per catalog tool. |

Each entry in `tools`:

- `name`, `title`, `operation`, `risk`: the catalog fields for the tool.
- `assigned`: the tool is in the agent's allowed tools.
- `policy`: the decision on the example arguments. `outcome` is `allow`, `deny`, `require_approval` or `not_evaluated`.
  `allowed` is `true` or `false`, or `null` when no decision was made. `reasonCode`, `reason` and `matchedRuleId` are
  the policy simulation's values for that decision. `argumentDependent` is `true` when a rule that applies to the tool
  constrains its arguments (an argument constraint, or a resource prefix on a tool with a resource argument). Another
  argument value can then produce a different decision from the one shown.
- `requiresApproval`: the call needs a person's approval. True for write tools, for tools the catalog marks as needing
  approval, and whenever the decision is `require_approval`.
- `permission`: readiness for the tool on this connection, described below. `requiredPermissions` lists what the tool
  declares for the connection's mode.
- `blockingReason`: `{ "code", "message" }` for the single check that stops a call, or `null` when nothing does. The
  checks run in the order the policy simulation uses: a disabled agent (`agent_inactive`) or an unavailable connection
  (`connection_unavailable`) first, then assignment (`tool_not_assigned_to_agent`), then the policy's own reasons. Only
  the first failing check is reported. `connection_not_found`, `policy_not_found` and `policy_invalid` stop every tool
  and are reported as the blocking reason for each.

Readiness (`permission.status`) comes from stored configuration only. It is never `ready` in this view, because the
granted application roles are read only by the connection test, which acquires a token. The `status` values are:

| `status` | Meaning |
|---|---|
| `unknown` | Readiness cannot be known from stored data. `reasonCode` says why: `user_consent_not_verifiable` (delegated or On-Behalf-Of consent is per signed-in user), `application_roles_not_stored` (application roles are checked only by the connection test), `sites_selected_grants_unverified` (per-site grants are not stored), `no_application_permission_contract` (the tool declares no application permission), `connection_disabled`, `connection_not_found`, or `mode_not_testable`. |
| `synthetic` | Mock connection. `reasonCode` is `synthetic_provider`. No Microsoft 365 permission is checked. |
| `not_supported` | The tool has no contract for this connection's mode: `auth_mode_not_supported`, or `sites_selected_not_supported` for a Sites.Selected connection. No permission can make it ready there. |

`blockingReason` covers assignment and policy only. Permission is reported separately, so a tool can be allowed with no
blocking reason while its `permission.status` is `unknown`. Read the permission before relying on the tool. The
connection test is the place to check application roles.

Not covered: the agent's delegated sign-in sessions and each user's consent. The recent activity list on the same agent
view shows the agent's events.

### OpenAPI document (AGW-DX-002)

`GET /api/admin/openapi.json` returns an OpenAPI 3 document generated from the running gateway's `/api/admin` routes, with a path and operation for each route and method. It is served under the administrator policy (`Gateway.Administrator`, the same as the other administrator reads): anonymous requests get `401`, and other roles and agent keys get `403`.

The document lists only `/api/admin` paths. It has no `example` or `examples` values and no credentials, and it does not describe its own route. It describes routes and request shapes, not the role each route accepts: use the role table above for that. Requests carry the same Bearer credential as the rest of the admin API.

## Health endpoints

- `GET /health/live`: process liveness JSON.
- `GET /health/ready`: database connectivity + policy engine health; returns `200` ready or `503`
  not ready. Not authentication-gated; do not expose tenant-specific details beyond these checks.

### Pre-authentication rate limit

Requests to `/mcp`, `/api/admin` and `/oauth/delegated/*` are counted per resolved client IP (per `/64` network for IPv6) before
any credential is parsed (AGW-SEC-012). Above `Gateway:Http:PreAuthRequestsPerMinute` (default `600`,
`0` disables, accepted `0..100000`) the gateway returns `429` with `Retry-After` (seconds, `1..60`),
`Cache-Control: no-store` and `{"error":"rate_limited"}`; it is not a tool envelope. The client IP
honours `X-Forwarded-For` only from `Gateway:Http:TrustedProxies`. Health endpoints are never limited.

## Security headers

Responses include `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
`Referrer-Policy: no-referrer`, a restrictive `Permissions-Policy`, and `Content-Security-Policy`
with scripts limited to `'self'` (Fluent inline styles require `'unsafe-inline'` for `style-src`).
`/api`, `/mcp` and `/.well-known/oauth-protected-resource/mcp` are `Cache-Control: no-store`. The console uses sessionStorage, not cookies, so
there is no ambient-cookie CSRF path; bearer credentials are still powerful and must be handled
accordingly.
