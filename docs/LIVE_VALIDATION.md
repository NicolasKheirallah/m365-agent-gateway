# Live tenant validation — Mode A delegated OAuth (2026-12-19)

**Scope:** one operator-authorized, private Microsoft 365 test tenant, one dedicated ephemeral
Microsoft Entra app registration, one Global Administrator account already signed in to Chrome.
This supplemental live run sits beside the deterministic offline suite in [GATES.md](../GATES.md).
It validates the **real browser → Entra → gateway → Microsoft Graph** path for Mode A; it does
not prove production readiness or live-validate OBO, application permissions, Work IQ, other
tenants, or every tool. No credential value, authorization code, state, PKCE verifier, session
token, upstream token, encrypted cache, mailbox content, or personal tenant identifier is
reproduced here.

## Environment and isolation

- **When:** 2026-12-19, 00:04–00:09 UTC (Europe/Stockholm 01:04–01:09).
- **Gateway:** Release build from commit `8e64d4a` on local Kestrel (`Development` environment,
  loopback HTTP port 5095), isolated temporary `/tmp` SQLite data directory with migrations and a
  fresh Data Protection key ring. This was not a production deployment, ingress, or container.
- **Identity plane:** live Microsoft Entra ID and Microsoft Graph over TLS, private test tenant
  `.onmicrosoft.com` only. The browser used the operator's existing `Avarante` Chrome profile;
  already signed-in Global Administrator selected the account and granted user consent.
- **Dedicated app:** created only for this run with one tenant audience, one loopback callback
  (`http://127.0.0.1:5095/oauth/delegated/callback`), Microsoft Graph delegated scopes declared
  as `User.Read`, `Sites.Read.All`, `Files.Read`, `Calendars.ReadBasic`, `Mail.ReadBasic`,
  `Mail.Send`, and `ChannelMessage.Send`, plus an ephemeral client secret stored only in a mode
  `0600` temp file and imported as server environment configuration. The app was **deleted after
  the run**; no other tenant app registration or user was modified.
- **Gateway configuration:** Mode A OAuth opt-in enabled with that exact callback, 30-minute
  session TTL, built-in policy engine, one `Delegated` Graph connection, one policy and one active
  agent. No mock/application/OBO fallback route was configured for this agent.
- **Data:** one synthetic self-addressed email was sent to the signed-in administrator; all other
  Graph operations were reads. No existing mailbox, file, site, or calendar content was modified.

## Sanitized observations

| Step | Request / action | Observed result |
|---|---|---|
| 1. Authorize redirect | `GET /oauth/delegated/authorize?agentId=…` | HTTP `302`, `cache-control: no-store`, `referrer-policy: no-referrer`; redirect to tenant's `/oauth2/v2.0/authorize` with `response_type=code`, `response_mode=form_post`, exact loopback callback, `prompt=select_account`, PKCE `code_challenge_method=S256`; scopes limited to the six policy-needed Graph permissions plus `openid profile offline_access` (the declared-but-unassigned Teams scope was **not requested**) |
| 2. Live consent and callback | Existing admin clicked through Entra consent and Entra `form_post` callback | Entra listed only the six Graph permissions plus sign-in/profile/offline-access; callback returned the gateway's one-time HTML page (`Delegated session issued`) over loopback; page contained `m365dlg_…` once; session record created and active |
| 3. Session metadata | `GET /api/admin/delegated-sessions` | One active session bound to the dedicated app/connection/agent/tenant; granted scopes exactly `Calendars.ReadBasic`, `Files.Read`, `Mail.ReadBasic`, `Mail.Send`, `Sites.Read.All`, `User.Read`; admin view exposed no token, cache, or hash fields |
| 4. Real MSAL exchange and encrypted cache | First live Graph calls | Real authorization-code redemption and silent acquisition succeeded; session row held a non-empty Data-Protection-encrypted cache (16,176 bytes) and MSAL account identifier, with no plaintext `AccessToken`/`RefreshToken` markers; authorization request row consumed exactly once |
| 5. MCP discovery | Official TypeScript MCP SDK `listTools` with the gateway session | Returned exactly the six assigned policy-supported tools; no synthetic/mock team write or unassigned tool appeared |
| 6. Live Graph reads | `m365_user_profile`, `m365_list_sites` (query, top 5), `m365_search_files` (query, top 3), `m365_list_calendar_events` (2026-12-18…26, top 5), `m365_list_mail_metadata` (top 5) | Every envelope `status=completed`, `ok=true`, `isError=false`; profile returned signed-in account fields; sites returned 5 summaries, file search 3 metadata results, calendar 0 events, mail 5 metadata summaries. Only counts/shapes were logged; mailbox/calendar content was not reproduced |
| 7. Silent refresh and concurrency | Four simultaneous MCP calls on separate clients/transports (profile, sites, file search, mail) using the same gateway session | All four `completed`/`ok=true` with no auth/refresh errors; session `lastRefreshedAt` advanced after live requests, confirming real MSAL silent refresh persisted through the singleton per-session lock |
| 8. Approval gate | First `m365_send_email` to the signed-in administrator only (subject marker `M365 Agent Gateway live validation 2026-12-19`) | `status=approval_required`, `ok=false`, pending approval ID; no provider write before approval |
| 9. Human approval and real Graph write | Admin `POST /api/admin/approvals/{id}/approve` then exact tool retry | Approval HTTP `200`; retry `status=completed`, `ok=true`, keys `accepted`, `messageId`, `submittedAt`; exactly one synthetic self-addressed message sent. A follow-up `m365_list_mail_metadata` (top 25) found the test subject present. Approval transitioned to completed with `approval.requested`/`approval.approved`/`approval.completed` audit events |
| 10. Immediate revocation | `POST /api/admin/delegated-sessions/{id}/revoke` with reason, then old bearer to `/mcp` | Revoke HTTP `200` with `success=true` and returned session `status=revoked`, timestamps/actor/reason, no secret fields; next `/mcp` request HTTP `401`; database cache length and account identifier immediately cleared while metadata remained; revoked session audit carried agent/tenant/user attribution and correlation ID |
| 11. Audit and secret-boundary checks | `GET /api/admin/audit/verify`; read-only DB checks | Chain `valid=true`; delegated events `authorization_requested`, `session_issued`, `session_revoked` all present with correlation IDs; no JWT/session/admin-key markers in delegated audit metadata; no plaintext upstream-token markers in session cache storage |
| 12. Cleanup | Delete dedicated app via Microsoft Graph; stop gateway; remove temp files/window | App delete HTTP `204`; Graph query confirmed zero remaining app registrations and zero service principals for its client ID; zone-limited test gateway stopped and port closed; temp env/token/scripts/data removed; test browser window closed; gateway session already revoked. The one synthetic self-addressed email remains in the test mailbox and is safe to delete |

## What this establishes — and what it does not

**Live-validated on 2026-12-19:** Mode A authorization-code + PKCE + `form_post` browser flow;
real Entra tenant/account consent with least-privilege requested scopes; one-time gateway session
issuance and redacted admin listing; real MSAL code exchange and encrypted user-cache storage;
silent refresh and concurrency serialization; delegated Graph reads for profile, site discovery,
file search, calendar view, and mail metadata; approval-gated Graph `Mail.Send`; immediate
revocation rejection and encrypted-cache scrub; hash-chain verification and secret redaction.

**Not live-validated by this run (stays unverified):** OBO exchange and gateway Entra JWT
validation for OBO agents; application-permission / client-credential Graph flows and app roles;
Conditional Access, MFA challenge/denial, and consent-refusal flows; wrong-tenant/cross-tenant or
incomplete-consent rejection (fixture-tested only); real-time session expiry sweep (fixture-tested
only); multi-replica/distributed refresh or rate limiting; reverse-proxy/ingress trusted-header
behavior; Docker/Compose/Kubernetes/CI execution; Teams chat write or the other Graph tools; Work IQ;
non-Entra LLM/MCP clients; and long-running/soak/load behavior. Run a fresh credentialed validation
for each deployment, tenant, and client before production use. Overall readiness remains
**not production-ready**; see [QUALITY_SCORECARD.md](../QUALITY_SCORECARD.md) and
[GATES.md](../GATES.md).
