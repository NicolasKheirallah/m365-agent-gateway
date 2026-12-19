# API Capabilities: Work IQ, Copilot APIs, and Microsoft Graph

**Research date:** 2026-12-18 (all sources accessed this date)
**Scope:** read-only gateway research; no application code changed.
**Method:** web search was attempted first but the configured search provider returned HTTP 402. Discovery therefore used the public Microsoft Learn search API and direct fetches of primary Microsoft documentation, NuGet, npm, and official GitHub repositories. Claims below are documentation facts, not tenant test results.

## Status taxonomy

- **Documented and supported**: stated without a preview warning in the cited current documentation.
- **Preview**: explicitly marked preview, beta, or prerelease in the cited documentation.
- **Tenant-dependent**: availability/consent/policy depends on the customer tenant.
- **Unverified**: not confirmed by a primary source or not tested; no endpoint or scope is inferred.
- **Unsupported**: explicitly stated as unsupported.

## Executive findings

1. Work IQ is a real, documented Microsoft API family with **MCP, A2A, and REST** protocols; it is not a synonym for Microsoft Graph or for the older Copilot APIs. [S1][S2]
2. The stable auth boundary is **delegated Microsoft Entra user identity**. OBO is supported; application-only auth is not. [S2]
3. Work IQ MCP exposes generic entity tools, not one tool per Graph resource, and uses **relative resource paths**. [S3][S4]
4. “Resources” in the Work IQ docs means **resource paths and entity operations**, not a verified MCP `resources/list` or `resources/read` capability. Do not implement an MCP Resources surface on that assumption. [S3][S4]
5. The older Copilot Retrieval API and Chat API remain documented but have separate licensing and feature limits; new development is directed toward Work IQ. [S15][S16][S17][S18]
6. Graph remains the right direct API for typed, low-latency user/file/mail/calendar/Teams/Planner operations; Work IQ is a higher-level, metered, AI/grounding layer with different constraints. [S1][S2][S19-S50]

## 1. Work IQ API surface

### 1.1 Protocols and entry points

| Protocol | Documented entry point | Status | Notes |
|---|---|---|---|
| Remote MCP | `https://workiq.svc.cloud.microsoft/mcp` | Documented and supported; individual tools vary | OAuth protected-resource metadata advertised by the live MCP endpoint: `https://workiq.svc.cloud.microsoft/.well-known/oauth-protected-resource/mcp` (base path without `/mcp` returned HTTP `400` in a 2026-12-19 unauthenticated probe). [S5][S18] |
| Local MCP | `workiq mcp` over stdio, installed through npm `@microsoft/workiq` | Documented and supported; CLI GA June 16, 2026 | User runs on Windows, Linux, macOS, or WSL with browser support; EULA acceptance required. [S14] |
| A2A | `https://workiq.svc.cloud.microsoft/a2a/` | Documented and supported; versions 1.0 and 0.3 | JSON-RPC envelope; `A2A-Version` selects 1.0, omitted defaults to 0.3. A2A REST binding is not documented as available. [S9][S10] |
| REST | `https://workiq.svc.cloud.microsoft/rest/...` | Documented and supported for conversational endpoints | Stable paths and `/rest/beta/...` paths are both shown; `/beta` is subject to change and not supported for production. [S11][S12][S13] |

**Verified request shapes**

- REST: `POST /rest/conversations` with `{}` creates a conversation; `POST /rest/conversations/{conversationId}/chat` sends synchronously; `POST /rest/conversations/{conversationId}/chatOverStream` returns SSE (`text/event-stream`). Chat body: required `message` and `locationHint`; optional `additionalContext` and `contextualResources`. `/rest/beta/...` mirrors these paths. [S12][S13]
- A2A: `POST https://workiq.svc.cloud.microsoft/a2a/` with JSON-RPC methods `SendMessage`, `SendStreamingMessage`, `GetTask`, `CancelTask`, `SubscribeToTask`; body examples and task state names are version-specific. Agent Card discovery: `GET /a2a/.well-known/agent-card.json` and `/a2a/{agent-id}/.well-known/agent-card.json`. [S9]
- MCP: JSON-RPC `tools/list` and `tools/call` against the remote endpoint; tool-specific schemas come from `tools/list`. [S4][S5]

### 1.2 MCP tools actually documented

The MCP overview groups tools into entity, Copilot, and schema categories. The tool reference enumerates **12 tools**, although the Work IQ overview separately says “10 generic tools”; treat the live `tools/list` response as authoritative and do not hard-code the prose count. [S1][S3][S4]

| Category | Tools and parameters (verified from the tool reference) | Status / guardrail |
|---|---|---|
| Entity reads | `fetch` (`entityUrls[]`, optional `query`), `fetch_blob` (`path`, optional `format`) | `fetch` maps M365 paths to Graph endpoints; default injected `$top=25`, maximum 100; chat messages are capped at 10 per request; `$skip` and `$skiptoken` are blocked. [S4] |
| Entity writes/actions | `create_entity` (`parentUrl`, JSON-string `jsonBody`), `update_entity` (`entityUrl`, JSON-string `jsonBody`), `delete_entity` (`entityUrl`), `do_action` (`actionUrl`, optional JSON-string `jsonBody`) | Mutation operations are blocked by default by tenant policy; admins may enable supported scenarios. [S4][S6] |
| Functions | `call_function` (`functionUrl`, optional JSON object/string `jsonBody`) | For Graph functions such as `/me/calendarView` or connector reads. The reference example mistakenly uses `parentUrl`; use the parameter table name, then confirm with `tools/list`. [S4] |
| Copilot ask | `ask` (`question`, optional `agentId`, `fileUrls[]`, `conversationId`, `timeZone`) | Returns `response` and `conversationId` as a JSON string in MCP `text` content. Omitted `agentId` means built-in Microsoft 365 Copilot. [S4] |
| Copilot retrieve | `retrieve` (`query`, optional `agentId`, `strategy`, `capabilities[]`) | **Preview**. Returns cited Markdown plus metadata. Read `structuredContent["application/vnd.ms-workiq.retrieval"].results`; MCP `content` may be empty. [S4][S5] |
| Agent discovery | `list_agents` (no parameters) | Returns `agentId`, `name`, `provider`; built-in Microsoft 365 Copilot is always included. [S4] |
| Schema discovery | `search_paths` (`filter`), `get_schema` (`operationType`, one of `operationIds` or `path`, optional `format`) | Graph paths and schemas are **v1.0 only** currently; connector paths are available only when connected in Copilot Chat. [S4] |

### 1.3 Resource paths and “resources”

- Allowed Graph path prefixes by default: `/me/`, `/users/`, `/sites/`. Blocked default segments: `/authentication/`, `/servicePrincipals/`; the effective list is tenant-policy dependent. [S4]
- `fetch`, `create_entity`, `update_entity`, `delete_entity`, and `do_action` accept relative paths; the tool is the verb. [S3][S4]
- No Work IQ MCP **resource primitive** (`resources/list`, `resources/read`, subscription to MCP resources) is documented in the pages reviewed. I did not test the endpoint. Label an MCP Resources requirement **Unverified** and validate with a live `resources/list` probe before design. [S3][S4]
- `get_schema` and `search_paths` are runtime discovery tools, not a static schema guarantee. Tool schemas and availability can evolve; bind from `tools/list`/`tools/call` responses at runtime. [S4][S5]

### 1.4 Ask and retrieve behavior

- `ask` is natural-language invocation of Copilot or an agent; answers may include Copilot Connector content connected in Copilot Chat. It is a synthesized answer, not a deterministic record fetch. [S4]
- `retrieve` searches data the signed-in user can access; default strategy is `grounding`; `copilot` adds connected enterprise sources available to Copilot. [S4][S5]
- Verified capability names: `People`, `Meetings`, `OneDriveAndSharePoint`, `Email`, `TeamsMessages`, `GraphConnectors`. `GraphConnectors` requires `strategy: "copilot"`. Dataverse and Power BI are roadmap, not supported retrieval sources. A `Dataverse` name exists in the schema but is not currently supported. [S4][S5]
- Capability scoping fields shown in examples include `items_by_url`, `shared_mailbox`, `connections[].connection_id`, and `additional_search_terms`. Do not generalize these into unshown fields; fetch the live schema. [S5]
- A non-default `agentId` must not be combined with a non-empty `capabilities` array. [S4][S5]
- Retrieve response fields per result can include `id`, `markdown`, `resourceId`, `webUrl`, `entityUrl`, `entityType`, `driveId`, `itemId`, `contentProtection`, `resourceMetadata`, `sensitivityLabel`, and `relevanceScore`. Treat missing/unrecognized `contentProtection` as **not an allow decision**. [S5]
- Do not parse grounding Markdown for stable fields: use the structured metadata in the same result; re-check authorization when following a returned URL or `entityUrl`. [S5]
- Failure signal: MCP `isError: true` or `stoppedReason: "error"` (or `"cancelled"`). An HTTP 200 only means the MCP response was delivered; a downstream 429 can arrive as a tool error. The server performs no automatic retries. [S4][S5]

### 1.5 Authentication, permissions, and policy

- Work IQ uses Microsoft Entra ID **delegated** authentication in the signed-in user context. OBO is supported. Application-only auth is not supported. [S2]
- App ID URI: `api://workiq.svc.cloud.microsoft`. [S7]
- Delegated permissions enumerated in the permissions reference: `api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask`, `api://workiq.svc.cloud.microsoft/WorkIQ.Read`, and `api://workiq.svc.cloud.microsoft/WorkIQ.Act`; all three require admin consent. [S7]
- `WorkIQAgent.Ask` is the permission used by the REST Chat endpoints and the MCP `retrieve` prerequisites; A2A quickstart uses the same scope. [S5][S10][S12][S13]
- The MCP overview says “four broad OAuth permissions,” but the permissions reference lists three. No fourth scope is inferred here. **Unverified / documentation inconsistency**; resolve with the tenant's Entra permission listing. [S3][S7]
- Work IQ MCP adds a tenant-level Rego-based policy layer. Policy is **not** a substitute for Entra auth, OAuth scopes, or user resource permissions; policy denial is a governance decision, not a transient error. [S6]
- The initial MCP policy-control surface is tenant-wide on/off in the Microsoft 365 admin center; per-user, per-app, per-agent, and scenario templates are not part of the initial surface. Mutation is disallowed by default. [S6]
- Work IQ REST does not support action or content-generation skills such as creating files, sending mail, or scheduling meetings; it returns text only and has no long-running tasks. [S11]


**Live supplemental probe (2026-12-19):** authenticated `POST https://workiq.svc.cloud.microsoft/mcp` with a delegated `WorkIQAgent.Ask` token succeeded for protocol `2025-11-25` as server `WorkIQ`; protocol `2026-07-28` was rejected with `-32022` and supported versions `2024-11-05`, `2025-03-26`, `2025-06-18`, `2025-11-25`. `tools/list` returned the 12 tools `ask`, `call_function`, `create_entity`, `delete_entity`, `do_action`, `fetch`, `fetch_blob`, `get_schema`, `list_agents`, `retrieve`, `search_paths`, `update_entity`. Protected-resource metadata is at `/.well-known/oauth-protected-resource/mcp`. No `tools/call` or billing action was sent; see [LIVE_VALIDATION.md](../LIVE_VALIDATION.md).
## 2. Older Microsoft 365 Copilot APIs (still relevant)

| API | Verified endpoint / capability | Permission and status | Key limit |
|---|---|---|---|
| Retrieval API | Microsoft Graph REST `https://graph.microsoft.com/v1.0/copilot/retrieval`; sources SharePoint, OneDrive, Copilot connectors | Delegated only; `Files.Read.All` + `Sites.Read.All` for SharePoint/OneDrive, `ExternalItem.Read.All` for connectors. Licensing: M365 Copilot add-on, or pay-as-you-go preview for tenant-level sources only. [S16] | Query ≤1,500 chars; one `dataSource` at a time; max 25 results; ≤200 requests/user/hour; invalid KQL `filterExpression` runs successfully with **no scoping**. [S16] |
| Chat API (preview) | Graph REST `/v1.0/copilot` and `/beta/copilot`; create a conversation then send chat synchronously or via SSE | Preview; M365 Copilot add-on required; textual answers only; no actions or content-generation skills. [S15][S17] | Long-running tasks can gateway-timeout; web grounding is on by default and toggled per turn; no Graph Explorer streaming. [S17] |
| Work IQ migration | `retrieve` via MCP replaces the older retrieval workflow for agentic grounding | Work IQ uses `WorkIQAgent.Ask`; migration is not an endpoint substitution because response shape and integration model differ. [S18] | Work IQ MCP tools are described as “planned to become available over REST in November 2026”; no current REST retrieve endpoint was found on 2026-12-18. Treat REST tools as **Unverified / not yet documented**. [S18] |

**Official client libraries for the older Copilot APIs:** the “Microsoft 365 Copilot APIs client libraries” are documented as **Preview**, with C#, TypeScript, and Python libraries under the `microsoft/Agents-M365Copilot` repository and included as a module in the Microsoft 365 Agents SDK. The .NET v1.0 package is `Microsoft.Agents.M365Copilot` (NuGet 1.13.0 observed; v1.0 model plus dependency `Microsoft.Agents.M365Copilot.Core`), with a separate beta package. The documentation's `dotnet add package` snippet says `Microsoft.Agent.M365Copilot`, but that package id was not found; the published NuGet id is `Microsoft.Agents.M365Copilot`. These libraries are for the older Copilot APIs, **not Work IQ**, and the docs say not to use preview libraries in production. [S53][S54] The package README's sample uses `Azure.Identity` device-code flow to call Retrieval; a web gateway should use a delegated token provider suitable for its BFF, not copy that device-code flow. [S54]

## 3. Microsoft Graph capability matrix

All paths below are relative to `https://graph.microsoft.com/v1.0`; v1.0 is the GA endpoint family. Least-privilege values are the first/least column in the cited API page; access is still trimmed by the user's own permissions. [S19-S52]

| Capability | Documented request | Least-privileged permission (delegated / application) | Verified constraints and status |
|---|---|---|---|
| Signed-in user profile | `GET /me`; `GET /users/{id \| userPrincipalName}` | `User.Read` / `User.Read.All` | `/me` requires delegated auth and does not support application permissions. Default response is a limited property set; use `$select`. [S19] |
| Organization info | `GET /organization/{organizationId}` | `User.Read` gives only `id`, `displayName`, `verifiedDomains`; full properties need `Organization.Read.All` / `Organization.Read.All` | Returns a one-object collection; `$select` supported. Don't treat `User.Read` as sufficient for tenant metadata. [S20] |
| Search SharePoint sites | `GET /sites?search={query}` | `Sites.Read.All` / `Sites.Read.All` | Free-text search; only `createdDateTime` sorting. `Sites.Selected` app permission is not supported for this method. [S22] |
| Enumerate all sites | `GET /sites` or `GET /sites?$filter=siteCollection/root ne null` | Delegated: **not supported**; application: `Sites.Read.All` | Do not use as a delegated gateway discovery call. Use site search instead. [S23] |
| Get site | `GET /sites/{site-id}`; `GET /sites/{hostname}:/{server-relative-path}`; `GET /sites/root` | `Sites.Read.All` / `Sites.Read.All` | Cross-geo access may fail unless the user has at least Limited access to the target geo's root site collection. [S21] |
| Discover lists | `GET /sites/{site-id}/lists` | `Sites.Read.All` / `Sites.Read.All` | System lists are hidden unless `system` is included in `$select`; collections page. [S25] |
| Discover document libraries / drives | `GET /sites/{siteId}/drives`; `GET /me/drives` | `Files.Read` delegated / `Files.Read.All` application | `$select`, `$expand`, `$top`, `$orderby`, `$skipToken` supported; site drives still honor user file access. [S24] |
| OneDrive file search | `GET /me/drive/root/search(q='{text}')`; `GET /me/drive/search(q='{text}')`; `/drives/{drive-id}/root/search(...)` | `Files.Read` delegated / `Files.Read.All` application | Searches filename, metadata, and content; search method returns paged collection (`@odata.nextLink`). Drive-level search can include shared items and `remoteItem`; root search is scoped to that drive hierarchy. [S27] |
| Drive item metadata | `GET /me/drive/items/{item-id}`; `GET /sites/{site-id}/drive/items/{item-id}`; `GET /drives/{drive-id}/items/{item-id}` | `Files.Read` / `Files.Read.All` | Returns metadata, not file content; `$select`/`$expand` supported; SharePoint Embedded needs `FileStorageContainer.Selected` plus container-type permissions. [S28] |
| Calendar events | `GET /me/calendar/events`; `GET /me/calendar/calendarView?startDateTime={ISO}&endDateTime={ISO}` | `Calendars.ReadBasic` (body/attachments/extensions excluded) / same; use `Calendars.Read` when body is needed | `calendarView` requires both time parameters; `$top` 1–1000; returns `@odata.nextLink`; `createdDateTime`/`lastModifiedDateTime` cannot be `$select`ed. [S29][S30][S51] |
| Mail metadata/list | `GET /me/messages`; `GET /users/{id}/messages` | `Mail.ReadBasic` / `Mail.ReadBasic.All` | `Mail.ReadBasic` excludes `body`, `previewBody`, `attachments`, and extended properties. Default page 10, `$top` 1–1000; bodies are returned only as HTML by default. Use `Prefer: outlook.body-content-type: text` if text is required. [S31][S51] |
| Mail text search | `GET /me/messages?$search="..."` | `Mail.Read` for message content/search; `$search` returns up to 1,000 results | Without a property, searches `from`, `subject`, `body`; KQL property syntax supported (e.g. `from:`, `subject:`, `received:`). Results are sorted by sent date and capped at 1,000; not an exhaustive mailbox export. [S32][S51] |
| Teams discovery | `GET /me/joinedTeams`; `GET /teams/{team-id}/channels`; `GET /me/chats` | `Team.ReadBasic.All` / `Team.ReadBasic.All`; `Channel.ReadBasic.All` / `ChannelSettings.Read.Group` (RSC); `Chat.ReadBasic` / `Chat.ReadBasic.All` | `joinedTeams` has no OData query support and returns only `id`, `displayName`, `description`, `isArchived`, `tenantId` populated. `channels` hides private/shared channels the user cannot see; `chats` `$top` max 50 and `$expand=members` returns at most 25. [S38][S39][S41] |
| Teams channel messages | `GET /teams/{team-id}/channels/{channel-id}/messages` | `ChannelMessage.Read.All` / `ChannelMessage.Read.Group` via RSC (approval/permission setup not tested) | Only `$top` (default 20, max 50) and `$expand=replies` are supported; other OData query parameters are not currently supported. [S40] |
| Planner | `GET /me/planner/tasks`; `GET /planner/plans/{plan-id}/tasks`; `GET /planner/plans/{plan-id}/buckets`; `GET /planner/plans` | `Tasks.Read` / `Tasks.Read.All` | `GET /planner/plans` requires an `owner` filter. Planner APIs are not available in China (21Vianet). [S42-S45] |
| Change notifications | `POST /subscriptions`; renew via `PATCH /subscriptions/{id}`; lifecycle events via `lifecycleNotificationUrl` | Read permission for the subscribed resource; varies by resource and delegated/application type | Endpoint validation is mandatory. Duplicate subscription returns 409. Subscription lifetimes and quotas vary by resource. [S46-S48] |

### 3.1 Graph search rules that affect gateway queries

- `POST /search/query` is the Microsoft Search API; it accepts only **one `searchRequest` at a time** despite a collection-shaped body. Supported entity types include `driveItem`, `list`, `listItem`, `site`, `message`, `event`, and Teams `chatMessage`; supported combinations are restricted. [S33][S35]
- `searchRequest.size` is documented as max **1000** on the overview page but max **500** on the resource page; the default is 25. Use a conservative page size and enforce your own cap; record the discrepancy as **Unverified**. [S35][S36]
- File/KQL examples include `filetype:`, `path:`, `isDocument=true`, and date predicates. `includeHiddenContent` works only in delegated scenarios, not application permissions. Site-level custom search schemas are not supported. [S34]
- `$search` on **directory objects** (users/groups) is an advanced query: send `ConsistencyLevel: eventual`; `$count=true` is also required except when using `$search` alone. Advanced queries do not support `$expand`, and are not available in Azure AD B2C tenants. [S32][S37]
- The documents reviewed for `POST /search/query` do **not** list a `ConsistencyLevel` header requirement. Do not add that header on the assumption it is mandatory; verify against the live response. [S33][S35]
- `$search` on messages is not the same as `/search/query`; its KQL syntax and 1,000-result cap are documented separately. [S32]

### 3.2 Graph throttling and pagination facts

- Throttled Graph requests return **429** with `Retry-After` where provided; honor it, otherwise use exponential backoff with jitter. SDKs implement retry handlers, but batch sub-requests are not automatically retried. [S49][S50]
- Outlook limits apply per app ID + mailbox: **10,000 requests per 10 minutes**, **4 concurrent requests**, and **150 MB upload per 5 minutes**. [S49]
- Teams limits are evaluated independently per app, per app per tenant, per resource, and per user (rps, burst + sustained). Examples from the table: `GET /teams/{id}/channels/{id}/messages` = 20 rps per app per tenant, 1 rps per channel; `GET /me/chats` = 20 rps per app per tenant, 1 rps per user. [S49]
- Files/SharePoint throttling is documented separately by SharePoint guidance and linked from the Graph limits page; there is no single numeric table on the Graph page. [S49]
- Planner service limits: “Service limits for Planner aren't available.” [S49]
- Use `@odata.nextLink` as an opaque URL for Graph collection paging; do not extract or construct `$skip`/`$skiptoken` values. [S31]

## 4. Gateway implications (evidence-backed)

- Prefer a **BFF** in ASP.NET Core so the browser never holds a Work IQ token; the BFF authenticates the user to its own API and uses a confidential-client OBO flow for Work IQ. This is exactly the server-side pattern described by the Work IQ A2A quickstart. [S10]
- A Work IQ token must be for `api://workiq.svc.cloud.microsoft` (scope `WorkIQAgent.Ask` for the tested/documented read path). A Microsoft Graph token cannot be substituted; the two resources are distinct. [S7][S10]
- Keep Graph delegated permissions resource-specific and minimal; where a Graph method is application-only (e.g. `GET /sites`), do not silently switch to app-only for a delegated user gateway. [S23]
- Do not build write/action tools in the first slice: Work IQ blocks mutations by default and the REST surface does not support actions. [S6][S11]
- Treat Work IQ `retrieve` output as untrusted model-facing content with citations; use structured metadata for links/audit and enforce your own output filtering. [S5]

## Residual unknowns (API surface)

- Whether the live Work IQ MCP endpoint implements MCP `resources/*` or only tools.
- Which Work IQ OAuth permission gates each MCP entity tool, and what the “fourth” broad permission is.
- Whether the planned Work IQ tools-over-REST endpoint exists or will ship; current docs are forward-looking.
- Exact Work IQ MCP protocol revision, transport behavior, and OAuth client-registration requirements beyond the protected-resource metadata URL.
- Exact `searchRequest.size` maximum (500 vs. 1000) and whether `/search/query` requires a consistency header in practice.
- Exact least-privilege behavior for `GET /sites/{site-id}/drives` across shared sites versus the permission table's generic `Files.Read`.
- Whether the Teams application permission `ChannelMessage.Read.Group` is usable for the target tenant's RSC/approval setup; not tested.
- Planner plan discovery beyond `/planner/plans` owner-filter and assigned-task listing.

## Sources (all accessed 2026-12-18)

- **S1** Work IQ overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/
- **S2** Work IQ API overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/api-overview
- **S3** Work IQ MCP overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/overview
- **S4** Work IQ MCP tool reference: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/tool-reference
- **S5** Use the retrieve tool: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/retrieve
- **S6** Policy governance for Work IQ MCP: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/policy-governance-mcp
- **S7** Work IQ API permissions: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/permissions
- **S8** Enable your tenant for Work IQ: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/enable-work-iq
- **S9** Work IQ A2A overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/a2a/overview
- **S10** Work IQ A2A quickstart: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/a2a/quickstart
- **S11** Work IQ REST overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/overview
- **S12** Work IQ REST create conversation: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/copilotroot-post-conversations
- **S13** Work IQ REST chat/streamed chat: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/copilotconversation-chat and https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/copilotconversation-chatoverstream
- **S14** Microsoft Work IQ CLI: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/cli
- **S15** Microsoft 365 Copilot APIs overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/copilot-apis-overview
- **S16** Copilot Retrieval API overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/retrieval/overview
- **S17** Copilot Chat API overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/chat/overview
- **S18** Migrate agentic retrieval workflows: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/migrate-retrieval-api
- **S19** Graph get user: https://learn.microsoft.com/en-us/graph/api/user-get?view=graph-rest-1.0
- **S20** Graph get organization: https://learn.microsoft.com/en-us/graph/api/organization-get?view=graph-rest-1.0
- **S21** Graph get site: https://learn.microsoft.com/en-us/graph/api/site-get?view=graph-rest-1.0
- **S22** Graph search sites: https://learn.microsoft.com/en-us/graph/api/site-search?view=graph-rest-1.0
- **S23** Graph list sites: https://learn.microsoft.com/en-us/graph/api/site-list?view=graph-rest-1.0
- **S24** Graph list drives: https://learn.microsoft.com/en-us/graph/api/drive-list?view=graph-rest-1.0
- **S25** Graph lists in a site: https://learn.microsoft.com/en-us/graph/api/list-list?view=graph-rest-1.0
- **S26** Graph SharePoint resources: https://learn.microsoft.com/en-us/graph/api/resources/sharepoint?view=graph-rest-1.0
- **S27** Graph search DriveItems: https://learn.microsoft.com/en-us/graph/api/driveitem-search?view=graph-rest-1.0
- **S28** Graph get driveItem: https://learn.microsoft.com/en-us/graph/api/driveitem-get?view=graph-rest-1.0
- **S29** Graph list calendar events: https://learn.microsoft.com/en-us/graph/api/calendar-list-events?view=graph-rest-1.0
- **S30** Graph list calendarView: https://learn.microsoft.com/en-us/graph/api/calendar-list-calendarview?view=graph-rest-1.0
- **S31** Graph list messages: https://learn.microsoft.com/en-us/graph/api/user-list-messages?view=graph-rest-1.0
- **S32** Graph `$search` query parameter: https://learn.microsoft.com/en-us/graph/search-query-parameter
- **S33** Graph searchEntity query: https://learn.microsoft.com/en-us/graph/api/search-query?view=graph-rest-1.0
- **S34** Graph search SharePoint/OneDrive content: https://learn.microsoft.com/en-us/graph/search-concept-files
- **S35** Graph Search API overview: https://learn.microsoft.com/en-us/graph/api/resources/search-api-overview?view=graph-rest-1.0
- **S36** Graph searchRequest resource: https://learn.microsoft.com/en-us/graph/api/resources/searchrequest?view=graph-rest-1.0
- **S37** Graph advanced queries: https://learn.microsoft.com/en-us/graph/aad-advanced-queries
- **S38** Graph list joinedTeams: https://learn.microsoft.com/en-us/graph/api/user-list-joinedteams?view=graph-rest-1.0
- **S39** Graph list channels: https://learn.microsoft.com/en-us/graph/api/channel-list?view=graph-rest-1.0
- **S40** Graph list channel messages: https://learn.microsoft.com/en-us/graph/api/channel-list-messages?view=graph-rest-1.0
- **S41** Graph list chats: https://learn.microsoft.com/en-us/graph/api/chat-list?view=graph-rest-1.0
- **S42** Graph Planner user tasks: https://learn.microsoft.com/en-us/graph/api/planneruser-list-tasks?view=graph-rest-1.0
- **S43** Graph Planner plan tasks: https://learn.microsoft.com/en-us/graph/api/plannerplan-list-tasks?view=graph-rest-1.0
- **S44** Graph Planner plan buckets: https://learn.microsoft.com/en-us/graph/api/plannerplan-list-buckets?view=graph-rest-1.0
- **S45** Graph Planner list plans: https://learn.microsoft.com/en-us/graph/api/planner-list-plans?view=graph-rest-1.0
- **S46** Graph change notifications overview: https://learn.microsoft.com/en-us/graph/change-notifications-overview
- **S47** Graph create subscription: https://learn.microsoft.com/en-us/graph/api/subscription-post-subscriptions?view=graph-rest-1.0
- **S48** Graph lifecycle notifications: https://learn.microsoft.com/en-us/graph/change-notifications-lifecycle-events
- **S49** Graph service-specific throttling limits: https://learn.microsoft.com/en-us/graph/throttling-limits
- **S50** Graph throttling guidance: https://learn.microsoft.com/en-us/graph/throttling
- **S51** Graph permissions reference: https://learn.microsoft.com/en-us/graph/permissions-reference
- **S52** Microsoft Graph v1.0 endpoint reference: https://learn.microsoft.com/en-us/graph/api/overview
- **S53** Microsoft 365 Copilot APIs client libraries (Preview): https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/sdks/api-libraries
- **S54** NuGet `Microsoft.Agents.M365Copilot` 1.13.0: https://www.nuget.org/packages/Microsoft.Agents.M365Copilot
