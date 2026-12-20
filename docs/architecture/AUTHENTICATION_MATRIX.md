# Authentication and authorization matrix

**Date:** 2026-12-19. Permissions and consent defaults come from
[docs/research/MICROSOFT_PERMISSIONS.md](../research/MICROSOFT_PERMISSIONS.md) and
[WORK_IQ_LIMITATIONS.md](../research/WORK_IQ_LIMITATIONS.md) (sources accessed 2026-12-18; not
re-fetched for this audit). "Admin consent" shows the Microsoft default; tenant consent policy can
require admin consent for any delegated permission.

## Identity modes

The gateway uses exactly one mode per connection and **never substitutes one for another**.

| Mode | Gateway name | Caller proves | Gateway obtains | Acts as | Microsoft flow | Status |
|---|---|---|---|---|---|---|
| A | `delegated` | Opaque `m365dlg_` session created by the user’s own Entra sign-in to the gateway | Access/refresh token for the gateway’s connection app, held encrypted server-side | Signed-in user | Authorization code + PKCE (`form_post`) | Shipped, live core validated |
| B | `onBehalfOf` | Entra access token for the gateway API (`aud` = gateway, `azp` = registered agent client) | OBO token for Graph | Signed-in user (through the calling client) | On-Behalf-Of | Shipped, live core validated |
| C | `application` | Gateway agent key | App-only token | The connection application | Client credentials (secret, certificate, assertion file, managed identity) | Shipped; managed identity live-unverified |
| Mock | `mockDelegated` | Gateway agent key | Nothing | Synthetic user | None | Shipped (demo only) |
| Work IQ | `workIqDelegated` (enum exists) | Mode A session or Mode B token | Work IQ delegated token | Signed-in user | OBO or auth code, delegated only | **Not implemented** |

### Unsupported combinations (by design)

| Combination | Why refused | Where enforced |
|---|---|---|
| Agent key on an OBO, delegated or Work IQ connection | A key proves the agent, not a user; would silently become app-like access | `GatewayAuthenticationHandler.AuthenticateAgentKeyAsync` |
| Entra user token on an application connection | Would upgrade a user to application identity | `ToolExecutionPipeline` stage 2 |
| Failed OBO → retry with app token | Silent privilege change | No code path exists; tested by `Failed_obo_exchange_fails_closed_without_application_fallback_and_agent_key_cannot_downgrade_obo` |
| Application mode for `/me` tools (profile, mail, calendar, send) | `/me` needs a signed-in user; app mail send is mailbox-wide | Tool `RequiredApplicationPermissions` empty → `no_permission_contract` |
| Work IQ application-only | Work IQ documents delegated scopes only | Not implemented; AGW-WONT-003 |
| Admin token used on `/mcp` | Admin is not an agent | `AgentOnly` policy, pipeline stage 1 |
| Managed identity for OBO or Mode A | Managed identity cannot perform OBO in MSAL for this setup | `MsalClientApplicationFactory` throws `credential_kind_not_supported_for_msal` |

## Service and operation matrix

Legend: **A/B/C** modes above. "Approval" = gateway human approval. "Policy" lists the controls the
gateway must enforce beyond the tool allowlist.

### Shipped tools

| Service | Tool | Graph operation | Modes | Delegated | Application | Admin consent (deleg / app) | Tenant / licensing | Maturity | Policy requirements | Approval |
|---|---|---|---|---|---|---|---|---|---|---|
| User | `m365_user_profile` | `GET /me` | A, B | `User.Read` | Unsupported | No / — | Any licensed user | v1.0 GA | Tool allow | No |
| OneDrive | `m365_search_files` | `GET /me/drive/root/search(q=)` | A, B | `Files.Read` | Unsupported | No / — | OneDrive provisioned | v1.0 GA | Tool allow; note OneDrive-only scope | No |
| SharePoint/OneDrive | `m365_search_sharepoint_files` | `POST /search/query` (`driveItem`) | A, B | `Files.Read.All` | Unsupported | No / — | SharePoint or OneDrive content the user can open | v1.0 (not live-verified) | Tool allow; metadata only | No |
| OneDrive/SharePoint | `m365_get_file_metadata` | `GET /drives/{id}/items/{id}` | A, B, C | `Files.Read` | `Files.Read.All` | No / Yes | — | v1.0 GA | `drive_id` resource prefix | No |
| SharePoint | `m365_list_sites` | `GET /sites?search=` | A, B, C | `Sites.Read.All` | `Sites.Read.All` | No / Yes | Sites.Selected **not supported** | v1.0 GA | Requires query | No |
| SharePoint | `m365_get_site` | `GET /sites/{id}` | A, B, C | `Sites.Read.All` | `Sites.Read.All` | No / Yes | Cross-geo caveats | v1.0 GA | `site_id` prefix | No |
| SharePoint | `m365_list_drives` | `GET /sites/{id}/drives` | A, B, C | `Files.Read` | `Files.Read.All` | No / Yes | — | v1.0 GA | `site_id` prefix | No |
| Outlook calendar | `m365_list_calendar_events` | `GET /me/calendarView` | A, B | `Calendars.ReadBasic` | Unsupported in gateway | No / — | Exchange Online mailbox | v1.0 GA | ≤ 90-day range | No |
| Outlook mail | `m365_list_mail_metadata` | `GET /me/messages` | A, B | `Mail.ReadBasic` | Unsupported in gateway | No / — | Exchange Online mailbox | v1.0 GA | Tool allow | No |
| Outlook mail | `m365_get_message_metadata` | `GET /me/messages/{id}` | A, B | `Mail.ReadBasic` | Unsupported in gateway | No / — | Exchange Online mailbox | v1.0 GA | `message_id` prefix | No |
| Outlook mail | `m365_send_email` | `POST /me/sendMail` | A, B | `Mail.Send` | **Refused** | No / — | Exchange Online mailbox | v1.0 GA | **Needs recipient constraints (AGW-TOOL-003)** | **Always** |
| Teams | `m365_post_teams_message` | `POST /teams/{id}/channels/{id}/messages` | A, B | `ChannelMessage.Send` | **Refused** (app posting is migration-only) | No / — | Teams licence; user is channel member | v1.0 GA | `team_id` prefix | **Always** |

### Proposed tools

| Service | Proposed tool (ID) | Operation | Modes | Delegated | Application | Admin consent | Maturity | Policy | Approval |
|---|---|---|---|---|---|---|---|---|---|
| Directory | People lookup (AGW-GRAPH-006, `m365_find_people`) | `GET /users` with `$search` on `displayName` (ConsistencyLevel eventual) | A, B | `User.ReadBasic.All` | Not offered | No / — | v1.0 GA | Result cap of 25 per page | No |
| Teams | Joined teams and channels (AGW-TMO-004) | `GET /me/joinedTeams`, `GET /teams/{id}/channels` | A, B | `Team.ReadBasic.All`, `Channel.ReadBasic.All` | Not offered | No / — | v1.0 GA | — | No |
| Outlook | Create draft (AGW-TMO-003) | `POST /me/messages` | A, B | `Mail.ReadWrite` | Not offered | No / — | v1.0 GA | Recipient constraints | Policy-selectable (requester confirmation) |
| Outlook | Free/busy (AGW-TMO-005) | `POST /me/calendar/getSchedule` | A, B | `Calendars.ReadBasic` | Not offered | No / — | v1.0 GA | 14-day window, 10 addresses | No |
| Outlook | Meeting time suggestions (AGW-TMO-005) | `POST /me/findMeetingTimes` | A, B | `Calendars.Read.Shared` | Not offered | No / — | v1.0 GA | 14-day window, 10 attendees | No |
| Outlook | Create meeting (AGW-TMO-006) | `POST /me/events` | A, B | `Calendars.ReadWrite` | Not offered | No / — | v1.0 GA | Attendee domain constraints | Always |
| Planner | Read tasks (AGW-GRAPH-007) | `GET /me/planner/tasks` | A, B | `Tasks.Read` | Not offered | No / — | v1.0 GA (not in 21Vianet) | — | No |
| SharePoint | Lists and items (AGW-SPO-004) | `GET /sites/{id}/lists/{id}/items` | A, B, C | `Sites.Read.All` | `Sites.Read.All` or `Sites.Selected` | No / Yes | v1.0 GA | Site allowlist | No |
| SharePoint | Sites.Selected connection (AGW-SPO-003) | per-site operations | C | — | `Sites.Selected` + per-site grant | — / Yes | v1.0 GA; search unsupported | Configured site set | No |
| Search | Microsoft Search files (AGW-GRAPH-004) | `POST /search/query` (driveItem) | A, B | Expected `Files.Read.All` / `Sites.Read.All` (**verify**) | Not offered | No / — | v1.0 GA | Result cap | No |
| Files | File text retrieval (AGW-SPO-005) | `GET /drives/{id}/items/{id}/content` | A, B | `Files.Read` / `Files.Read.All` | Deferred | No / — | v1.0 GA | Size cap, label check, extension allowlist | Policy-selectable |
| Work IQ | `ask` (AGW-WIQ-001) | Work IQ remote MCP | A, B (delegated only) | `WorkIQAgent.Ask` | **Unsupported** | **Yes** | GA (June 2026) | Reviewed allowlist, untrusted output | Policy-selectable |
| Work IQ | Entity reads (AGW-WIQ-001) | Work IQ MCP fetch tools | A, B | `WorkIQ.Read` | **Unsupported** | **Yes** | GA | Per-entity allowlist | No |
| Work IQ | `retrieve` (AGW-WIQ-004) | Work IQ MCP | A, B | `WorkIQ.Read` (verify) | **Unsupported** | **Yes** | **Preview** | Preview flag | No |
| Work IQ | Actions (`WorkIQ.Act`) | Work IQ MCP | — | `WorkIQ.Act` | — | Yes | GA | — | **Not planned** until write constraints exist |

Work IQ also requires one-time tenant enablement and Microsoft 365 Copilot licensing or
pay-as-you-go setup (WORK_IQ_LIMITATIONS.md §2). These are prerequisites the gateway detects
(AGW-WIQ-002); it never assumes them.

## Gateway-side authentication

| Surface | Accepted credentials | Required claims / checks | Proposed change |
|---|---|---|---|
| `/mcp` | Agent key; Mode A session; Entra user token (Mode B) | Key hash active; session active and bound; JWT sig/iss/aud/tid/azp/scp | PRM + challenges (AGW-AUTH-003); key expiry (AGW-AUTH-005); Origin (AGW-MCP-002) |
| `/api/admin/*` | Bootstrap key; Entra token with `Gateway.Administrator` | Role from any allowed tenant | Home tenant + RBAC (AGW-AUTH-001, AGW-SEC-001); console MSAL sign-in (AGW-AUTH-017) |
| `/oauth/delegated/*` | Anonymous + Entra redirect | One-time state, PKCE, tenant match | Per-agent assignment (AGW-AUTH-007) |
| `/health/*` | Anonymous | — | Keep anonymous; no sensitive detail |

## Multi-tenant and guest rules

| Case | Rule |
|---|---|
| Gateway API app registration | **Single-tenant by default.** Multi-tenant only for Mode B agents in other tenants, and only with AGW-AUTH-001 in place |
| Connection per tenant | One connection = one tenant ID; agents bind to one connection |
| Guest (B2B) user in resource tenant | Token `tid` is the resource tenant; `oid` is the guest object there. Treat as a normal user of that tenant; policy can exclude guests once AGW-POL-008 supports `acct`/`idtyp` conditions (AGW-AUTH-019) |
| Cross-tenant admin | Refused (AGW-AUTH-001) |
| National clouds | Refused until AGW-AUTH-011 lands |
