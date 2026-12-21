# Live tenant validation (2026-12-19)

**Scope:** one operator-authorized, private Microsoft 365 test tenant and one Global Administrator
account already signed in to Chrome. Fourteen sequential supplemental runs sit beside the deterministic
offline suite in [GATES.md](../GATES.md): first Mode A delegated OAuth, then Mode B (Entra JWT
validation + On-Behalf-Of) and Mode C (application permissions with a client secret), then a
second Mode A run for the remaining file/message metadata reads, then a Mode C run with a
**client certificate** credential, each with dedicated ephemeral apps.
They do not prove production readiness or live-validate Work IQ, other tenants, every tool, or
every denial path. No credential value, authorization code, state, PKCE verifier, session token,
access token, encrypted cache, mailbox content, or personal tenant identifier is reproduced here.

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

## What this establishes: and what it does not

**Live-validated on 2026-12-19:** Mode A authorization-code + PKCE + `form_post` browser flow;
real Entra tenant/account consent with least-privilege requested scopes; one-time gateway session
issuance and redacted admin listing; real MSAL code exchange and encrypted user-cache storage;
silent refresh and concurrency serialization; delegated Graph reads for profile, site discovery,
file search, calendar view, and mail metadata; approval-gated Graph `Mail.Send`; immediate
revocation rejection and encrypted-cache scrub; hash-chain verification and secret redaction.

**Not live-validated by the Mode A run (later covered in part by the second run below):** OBO
exchange and gateway Entra JWT validation for OBO agents; application-permission /
client-credential Graph flows and app roles; Conditional Access, MFA challenge/denial, and
consent-refusal flows; wrong-tenant/cross-tenant or
incomplete-consent rejection (fixture-tested only); real-time session expiry sweep (fixture-tested
only); multi-replica/distributed refresh or rate limiting; reverse-proxy/ingress trusted-header
behavior; Docker/Compose/Kubernetes/CI execution; Teams chat write or the other Graph tools; Work IQ;
non-Entra LLM/MCP clients; and long-running/soak/load behavior. Run a fresh credentialed validation
for each deployment, tenant, and client before production use. Overall readiness remains
**not production-ready**; see [QUALITY_SCORECARD.md](../QUALITY_SCORECARD.md) and
[GATES.md](../GATES.md).

## Second run: Mode B OBO and Mode C application permissions (2026-12-19, 00:18–00:26 UTC)

### Setup and isolation

- **Gateway:** local Release build from `a0a87c4` on loopback port 5098, fresh `/tmp` SQLite data
  directory, built-in policy engine. Mode A disabled for this run. Two isolated connections and
  two agents were created via the admin API: one `onBehalfOf` connection/agent and one
  `application` connection/agent.
- **Ephemeral Entra apps:** a dedicated API app exposed `access_as_user` at `api://<api-id>` with
  v2 access tokens, six delegated Graph scopes (`User.Read`, `Sites.Read.All`, `Files.Read`,
  `Calendars.ReadBasic`, `Mail.ReadBasic`, `Mail.Send`), and two application app roles
  (`Sites.Read.All`, `Files.Read.All`). A separate client app received a loopback callback and
  requested only `api://<api-id>/access_as_user` plus OIDC. Both apps had separate ephemeral
  client secrets, were admin-consented in the browser, and were **deleted after the run** (`204`;
  Graph queries confirmed zero remaining app registrations and service principals).
- **Configuration:** `Gateway:Entra:GatewayAudience` set to the API app's client-ID GUID,
  `ApiScope=access_as_user`, allowed calling client = the client app, allowed tenant = test tenant.
  Both connections were configured out of band with the API app's ephemeral credential.
  No secret, token, or authorization code was logged or committed; temp files were mode `0600`
  and removed afterward.

### Sanitized observations

| Step | Request / action | Observed result |
|---|---|---|
| 1. Real user token issuance | Local PKCE authorization-code flow in the Avarante Chrome profile; organization-wide consent | Admin consent completed for the API app; client authorization issued a real user access token. Decoded **claims only**: `aud` = API app client-ID GUID (not an `api://` URI), `azp` = client app ID, `scp` = `access_as_user`, `tid` = test tenant, `oid` = signed-in admin, refresh token present. Token stored only in a mode-`0600` temp file and never printed |
| 2. Audience finding | Configured gateway audience to the live token's `aud` | A v2 API access token's `aud` was the client-ID GUID; the prior docs example `api://<gateway-app-client-id>` would not match this app's v2 token. `GatewayAudience` must be the exact `aud` Entra issues for the API app (client-ID GUID for this v2 app). Authentication succeeded once configured to the real value; docs/examples corrected |
| 3. Gateway Entra validation live | `/mcp` with real user token | Gateway fetched live OpenID metadata/signing keys and validated RS256 signature, issuer, audience, lifetime, tenant, client, and API scope. Agent mapped to the active OBO agent with matching `entraClientId`; `tools/list` returned exactly the six policy-supported tools |
| 4. Live OBO reads | Five tools via the inbound user token | `m365_user_profile` completed with signed-in account fields; `m365_list_sites` (query, top 5) completed count 5; `m365_search_files` (query, top 3) completed count 3; `m365_list_calendar_events` completed count 0; `m365_list_mail_metadata` (top 5) completed count 5. Each call performed a real MSAL `AcquireTokenOnBehalfOf` exchange for only that tool's Graph permission; no fallback identity |
| 5. Negative/boundary checks | User token to admin API; tampered user token to `/mcp` | Valid user token on `/api/admin/overview` returned `403` (agent role cannot administer); user token with final character changed returned `401`; no JWT material persisted or present in audit metadata |
| 6. Approval-gated OBO write | `m365_send_email` to the signed-in administrator only, subject `M365 Agent Gateway OBO live validation 2026-12-19` | First call `approval_required` with pending approval; admin approve `200`; exact retry `completed`, keys `accepted`, `messageId`, `submittedAt`; follow-up mail metadata listing found the test subject present. One synthetic self-addressed email sent |
| 7. Mode C first attempt (defect found) | `m365_list_sites` with application-only agent API key | Returned `permission_denied`/`consent_required`; gateway log recorded MSAL `invalid_scope`. Root cause: client-credentials flow requested the individual permission `https://graph.microsoft.com/Sites.Read.All`; Entra requires the Graph resource `.default` scope for app-only tokens. This was a real production-blocking bug not caught by fake-provider tests |
| 8. Fix and rebuild | Use `https://graph.microsoft.com/.default` for client-credential and managed-identity requests; keep least privilege by validating granted app roles against each tool's application-permission contract; distinguish configuration errors (`invalid_scope`/`invalid_client`/`unauthorized_client`) from consent errors; move MSAL confidential-client apps/token caches to singleton `MsalClientApplicationFactory` so scoped request services share them | Added 2 Security unit tests (application scope is exactly `/.default`; factory is singleton and reuses one MSAL client per connection). Backend suite now 70 passed, Security 33 |
| 9. Live Mode C after fix | Application agent key → official TypeScript MCP SDK | `tools/list` returned exactly `m365_list_sites`, `m365_get_site`, `m365_list_drives`; `m365_list_sites` completed count 5; `m365_get_site` completed with metadata keys; `m365_list_drives` completed with drives array (count 0 for that site). App-only token carried granted app roles and no user identity |
| 10. Re-confirmation after cache refactor | Both agents rerun after restart on singleton-cache build | OBO five reads completed again; application `list_sites`/`get_site`/`list_drives` completed again. Before the final cache refactor, `/api/admin/audit/verify` was valid with 31 events, DB/data directory checks found no `eyJ` token-prefix marker, and no delegated sessions existed; the refactor reruns were read-only |
| 11. Cleanup | Delete both ephemeral apps via Graph; stop gateway and callback server; remove temp files/data; restore Chrome page | Both app deletes `204`; zero remaining apps/service principals for either client ID; listeners on test ports closed; temp app env, secrets, user/app tokens, callback script, and isolated data directory deleted. **Two synthetic self-addressed emails total** remain in the admin mailbox (Mode A subject `M365 Agent Gateway live validation 2026-12-19`, OBO subject `M365 Agent Gateway OBO live validation 2026-12-19`); both are safe to delete |

### What the second run establishes: and residual unverified areas

**Live-validated on 2026-12-19:** real Entra v2 user token validation (metadata, RS256 signature,
issuer, exact audience, lifetime, tenant, client, API scope); OBO agent mapping and MSAL
On-Behalf-Of exchange with no fallback; five delegated Graph reads and approval-gated Mail.Send
through OBO; application-only client-credential token acquisition using `.default` with app-role
checking; application Graph `list_sites`, `get_site`, `list_drives`; admin-role separation and
tampered-token rejection; audit integrity and absence of persisted bearer tokens.

**Still unverified live after the second run:** `m365_get_file_metadata`,
`m365_get_message_metadata`, `m365_post_teams_message`; Teams reads/writes; certificate,
client-assertion-file, and managed identity credential kinds; Gateway.Administrator Entra-role onboarding; MFA/Conditional Access
denial and expired/revoked-token behavior; cross-tenant/wrong-issuer rejection (fixture-tested);
multi-tenant/multi-node behavior; Work IQ; Docker/Compose/Kubernetes/CI; non-Entra/local-LLM
client compatibility. (The third run below subsequently covered the two metadata reads; Teams
write remains unverified.) Overall status remains **not production-ready**.

## Third run: remaining Graph read tools via Mode A (2026-12-19, 00:40–00:43 UTC)

### Setup

- **Gateway:** isolated local Release process from `a14845b` on loopback port 5096 with a fresh
  `/tmp` SQLite data directory, built-in policy engine, Mode A enabled. No other connections or
  agents were configured beyond the one connection, one policy, and one agent below.
- **Dedicated ephemeral app:** a single single-tenant app with one loopback Mode A callback and
  only two Graph delegated permissions in `requiredResourceAccess`: `Files.Read` and
  `Mail.ReadBasic`. An ephemeral client secret was held only in mode-`0600` temp configuration and
  the app was deleted after the run (`204`; zero remaining app/service principal).
- **Least-scope policy:** the assigned agent exposed only `m365_search_files`,
  `m365_get_file_metadata`, `m365_list_mail_metadata`, and `m365_get_message_metadata`, with a
  read-only `delegated` policy. No write tools were assigned or consented.

### Sanitized observations

| Step | Request / action | Observed result |
|---|---|---|
| 1. Authorize request | `GET /oauth/delegated/authorize` for the restricted agent | `302` with PKCE S256/`form_post`; requested scopes were exactly `Files.Read` and `Mail.ReadBasic` plus `openid profile offline_access` — no `Mail.Send`, no sites/files search-all scope, no Teams scope |
| 2. Entra consent and callback | Browser sign-in as the existing admin and consent | Consent page listed only “Read your files” (`Files.Read`), “Read user basic mail” (`Mail.ReadBasic`), basic profile, and offline access; callback issued a one-time `m365dlg_` session credential (captured privately, not reproduced) |
| 3. Session binding | `GET /api/admin/delegated-sessions` | One active Mode A session with granted scopes exactly `Files.Read` and `Mail.ReadBasic`; redacted admin view; `lastRefreshedAt` advanced after the MCP calls |
| 4. MCP discovery (official TypeScript SDK) | `tools/list` with the Mode A session | Returned exactly the four assigned read tools |
| 5. Live file metadata chain | `m365_search_files` (query `avarante`, top 5), then `m365_get_file_metadata` using the returned `driveId` and item `id` | Search completed `status=completed`, `ok=true`, count 5, result objects included `id`/`driveId`; `get_file_metadata` completed `completed` with metadata keys `id`, `name`, `driveId`, `siteId`, `webUrl`, `size`, `lastModifiedDateTime`, `createdDateTime`, `isFolder`, `mimeType`, `createdBy`, `modifiedBy`. No file names/URLs/contents reproduced |
| 6. Live message metadata chain | `m365_list_mail_metadata` (top 5), then `m365_get_message_metadata` using the first returned message `id` | Listing completed count 5; `get_message_metadata` completed `completed` with metadata keys `id`, `subject`, `senderName`, `senderAddress`, `receivedDateTime`, `isRead`, `importance`, `hasAttachments`, `conversationId`. No message content/subjects reproduced |
| 7. Revocation and audit | Admin revoke with reason; old bearer to `/mcp`; `/api/admin/audit/verify`; read-only DB checks | Revoke `200`; old session `401`; session cache length 0 and account identifier length 0 with `RevokedAt` set; audit chain valid with 10 events verified; zero `eyJ` markers in audit metadata |
| 8. Cleanup | Delete ephemeral app; stop gateway; delete temp env/token/script/data files; restore original Chrome page | App delete `204`; zero remaining app registrations/service principals; test listener closed; temp secret/token files and isolated DB removed. No write was executed in this run |

### Coverage after three runs

**Ten of the eleven catalog tools** have now been exercised live in Mode A, OBO, or application
mode: `m365_user_profile`, `m365_search_files`, `m365_get_file_metadata`, `m365_list_sites`,
`m365_get_site`, `m365_list_drives`, `m365_list_calendar_events`, `m365_list_mail_metadata`,
`m365_get_message_metadata`, and `m365_send_email`. Only **`m365_post_teams_message`** has not been
executed against a real Teams channel (fixture-tested only). CA/MFA/consent-denial and expiry paths,
credential kinds (ClientCertificate was subsequently covered by the fourth run below; ClientAssertionFile and ManagedIdentity remain), Gateway.Administrator Entra-role token
onboarding, other tenants, Work IQ, containers/cluster/CI runtime, and local-LLM host execution
remain live-unverified. Overall status remains **not production-ready**.

## Fourth run: Mode C application permissions with a client certificate (2026-12-19, 00:55–01:00 UTC)

### Setup

- **Ephemeral app:** one dedicated app with a locally generated self-signed X.509 RSA-2048
  certificate (public certificate uploaded to the app registration as an asymmetric verify key;
  private key and combined PEM held only under mode-`0700`/`0600` `/tmp` paths). Required Graph
  application permission was only `Sites.Read.All`; administrator consent through the real Entra
  `/adminconsent` page returned `admin_consent=True` and the app's service principal had exactly
  one Graph app-role assignment (`Sites.Read.All`). The app was deleted afterward (`204`; zero
  remaining app/service principal). The first consent attempt returned `AADSTS500113` because the
  test app had no reply address; a loopback reply address was added and consent then succeeded.
  That change fixed the test setup; it was not a gateway defect.
- **Gateway:** isolated local Release process from `fa51f14` on loopback port 5098, fresh `/tmp`
  SQLite data directory, built-in policy engine, one Application connection with
  `Kind=ClientCertificate` + `CertificatePath` (no client secret configured), and one
  application-mode agent exposing only `m365_list_sites`, `m365_get_site`, and `m365_list_drives`
  under a read-only `application` policy.

### Sanitized observations

| Step | Request / action | Observed result |
|---|---|---|
| 1. Certificate credential load | Gateway starts with the connection credential from environment path to the combined PEM | Ready; connection is Application mode with no client secret; gateway log level Warning produced no credential values |
| 2. MCP discovery | Official TypeScript SDK `tools/list` using the application agent key | Exactly the three assigned tools returned |
| 3. Live certificate-authenticated Graph reads | `m365_list_sites` (top 5) and `m365_get_site` for the first result | Both `completed`, `ok=true`, `isError=false`; list count 5 with `query`/`count`/`sites`; get returned `id`/`name`/`displayName`/`webUrl`/`description`. No site names/URLs reproduced |
| 4. Least-privilege app-role enforcement | `m365_list_drives` for the same site | Returned `permission_denied` / `insufficient_application_permissions` (`isError=true`) because the ephemeral app had no `Files.Read.All` app role; the gateway did not broaden scopes or bypass the tool's application-permission contract. This is a **negative authorization observation**, not a certificate failure |
| 5. Audit and persistence checks | `/api/admin/audit/verify`; read-only DB scan | Chain valid with 7 events (4 seed/config + 3 tool invocations including the denied call); zero `eyJ` JWT-prefix markers in audit metadata and data files; no delegated sessions or persisted application tokens |
| 6. Cleanup | Delete ephemeral app via Graph; stop gateway; remove certificate/private key/app env/agent key/isolated DB; restore Chrome page | App delete `204`; zero remaining apps/service principals for the app ID; loopback listener closed (consent callback job already exited); all `/tmp` directories removed. No write was attempted in this run |

### Coverage after four runs

Live-validated credential kinds now include **ClientSecret** (Mode A/B/C) and **ClientCertificate**
(Mode C application-only Graph access). `ClientAssertionFile` and `ManagedIdentity` remain
live-unverified (unit tests cover managed-identity claim binding; live certificate acquisition did
not fall back to secret or any other credential). Tool coverage remains ten of eleven; only
`m365_post_teams_message` is unexercised. CA/MFA/denial paths, other tenants, Gateway.Administrator
Entra-role onboarding, Work IQ, local-LLM hosts, and containers/cluster runtime remain
live-unverified. Overall status remains **not production-ready**.

## Fifth run: Mode C with ClientAssertionFile (2026-12-19, 01:09–01:14 UTC)

- **Setup:** dedicated ephemeral app with a locally generated self-signed X.509 signing
  certificate, loopback reply address, and required Graph application role `Sites.Read.All`.
  Admin consent returned `admin_consent=True`. A short-lived RS256 client assertion JWT
  (`aud` tenant token endpoint, `iss`/`sub` app ID, `jti`, `nbf`, `exp` +540s, `x5t` certificate
  thumbprint) was signed locally with the private key and stored only in mode-`0600` `/tmp`.
  Gateway ran isolated on loopback 5098 with a fresh DB and Application connection
  `Kind=ClientAssertionFile` + `ClientAssertionFile` path (no secret/certificate credential).
  The app was deleted afterward (`204`; zero residual app/service principal).
- **Observed:** official TypeScript MCP SDK `tools/list` returned exactly `m365_list_sites` and
  `m365_get_site`; both completed (`ok=true`, count 5 sites; site metadata keys `id`, `name`,
  `displayName`, `webUrl`, `description`). Audit chain valid with 6 events (4 config/seed + 2
  tool invocations), zero `eyJ` markers in audit/data files, no persisted tokens. Certificate,
  private key, assertion JWT, app/agent keys and isolated data removed; listeners closed; Chrome
  restored. No write attempted.
- **Coverage:** live credential kinds now include ClientSecret, ClientCertificate and
  **ClientAssertionFile**. Only **ManagedIdentity** remains live-unverified because no Azure
  managed-identity endpoint exists on this non-Azure workstation. Tool coverage remains ten of
  eleven (only `m365_post_teams_message` unexercised). Overall **not production-ready**.


## Sixth run: approval-gated Teams channel write via Mode A (2026-12-19, 01:27–01:35 UTC)

- **Setup:** dedicated ephemeral single app with one loopback Mode A callback and only the
  delegated `ChannelMessage.Send` permission (plus OIDC scopes). Gateway ran isolated on loopback
  5096 with fresh SQLite data, built-in policy engine, Mode A enabled, and one agent/policy
  exposing only `m365_post_teams_message` with a write policy requiring approval. Real Entra
  consent requested exactly `ChannelMessage.Send openid profile offline_access` and issued a
  one-time Mode A session.
- **Target:** an existing, clearly labeled private test team's General channel already visible to
  the operator (team/channel identifiers were held only in mode-`0600` `/tmp` files and are not
  reproduced here). The synthetic message text was: `M365 Agent Gateway live validation 2026-12-19
  — synthetic Teams channel write test. Safe to delete.`
- **Observed chain:** official TypeScript MCP SDK `tools/list` returned exactly
  `m365_post_teams_message`. First call returned `approval_required` with a pending approval bound
  to the exact tool/arguments; admin approval returned `200`; the exact retry returned
  `status=completed`, `ok=true`, `isError=false`, data keys `accepted`, `messageId`, `submittedAt`
  with a non-empty message ID. A separate delegated Graph read found the synthetic message in the
  channel. No duplicate write was attempted.
- **Integrity and cleanup:** audit chain valid with 11 events (`approval.requested`,
  `approval.approved`, `approval.completed`, two tool invocations, delegated issue/revoke, config);
  approval consumed; session revoked `200`, encrypted cache/account length zero, zero JWT markers
  in audit/data files and no persisted tokens. Ephemeral app deleted (`204`; zero remaining apps or
  service principals); gateway stopped; all temp secrets/headers/data/scripts removed; Chrome
  restored. A best-effort Graph DELETE of the test message returned `404 NotFound`; the single
  synthetic message remains in the private test channel and is safe for the operator to delete.
- **Coverage:** **all eleven reviewed catalog tools** have now been live-exercised at least once
  (Mode A, OBO, or application mode). Remaining limits are breadth, not a wholly unexercised tool:
  one channel message only (no replies/attachments/edits/deletes), other tenants, CA/MFA/consent
  denial, expiry sweep, managed identity, Work IQ, local-LLM hosts, and multi-node/runtime
  deployment remain live-unverified. Overall status remains **not production-ready**.


## Seventh run: live user consent denial via Mode A (2026-12-19, 01:41–01:45 UTC)

- **Setup:** dedicated ephemeral app with one loopback Mode A callback and only delegated
  `User.Read`; isolated gateway on loopback 5096 with fresh data, Mode A enabled, one agent/policy
  exposing only `m365_user_profile`. The real Entra authorization request was opened in the
  operator Chrome session; the consent prompt was declined with **Avbryt (Cancel)** rather than
  Accept. No credential was issued.
- **Observed:** gateway callback page rendered **“Delegated sign-in failed — Microsoft Entra
  sign-in was cancelled or denied. No delegated session was issued.”** Admin delegated-session
  list was empty; audit chain valid with 6 events including `delegated.authorization_requested`
  and `delegated.authorization_failed`; no session/credential persisted and zero `eyJ` markers in
  audit/data files.
- **Cleanup:** ephemeral app deleted (`204`; zero residual app/service principal); gateway stopped;
  all temporary app secret/config/agent/data removed; listener closed; Chrome restored. No session,
  token, email, or Teams message was created by this run.
- **Coverage:** user consent denial is now live-validated. MFA/Conditional Access challenge/denial,
  wrong-tenant/issuer tokens, real-time access-token expiry/revocation sweep, Gateway.Administrator
  Entra-role tokens, managed identity and other tenants remain live-unverified. Overall status
  remains **not production-ready**.


## Eighth run: five-minute live Mode A session expiry and cache scrub (2026-12-19, 01:51–01:59 UTC)

- **Setup:** dedicated ephemeral app with loopback callback and only delegated `User.Read`;
  isolated gateway on loopback 5096 with fresh data, Mode A enabled, `SessionTtlMinutes=5`
  (minimum allowed), one agent/policy exposing only `m365_user_profile`. Real Entra consent
  accepted; session issued after the browser prompt.
- **Observed before expiry:** `m365_user_profile` returned `completed`/`ok:true`; the SQLite
  session row held `ExpiresAt=CreatedAt+300s`, non-empty encrypted token cache (15,280 chars) and
  MSAL account identifier (73 chars), `RevokedAt=null`.
- **At expiry (01:57:56 UTC):** the same session token was rejected by `/mcp` with
  `401 unauthorized`; no provider call succeeded. Admin delegated-session view reported the row
  with status `expired`.
- **Background maintenance:** the hosted one-minute sweep scrubbed `ProtectedTokenCache` and
  `MsalAccountId` to zero by 01:58:37 UTC (43 s after expiry), leaving only audit/lifecycle
  metadata with `RevokedAt=null`. Audit chain verified 8 events (including issuance, one
  `tool.invocation`, and the `auth.failure` for expired-token rejection); zero `eyJ` markers in
  audit/data files.
- **Cleanup:** ephemeral app deleted (`204`; zero residual app/service principal); gateway
  stopped; temp app secret/config/agent/session/data removed; listener closed; Chrome restored.
  No email, Teams message, or other tenant side effect was created.
- **Coverage:** five-minute session expiry rejection and background encrypted-cache scrub are
  now live-validated. MFA/Conditional Access challenge/denial, wrong-tenant/issuer tokens,
  Gateway.Administrator Entra-role tokens, managed identity, other tenants and multi-node runtime
  remain live-unverified. Overall status remains **not production-ready**.


## Ninth run: one-minute live Mode A authorization-request expiry (2026-12-19, 02:00–02:02 UTC)

- **Setup:** dedicated ephemeral app with loopback callback and only delegated `User.Read`;
  isolated gateway on loopback 5096 with fresh data, Mode A enabled,
  `AuthorizationRequestTtlMinutes=1` (minimum allowed), one agent/policy exposing only
  `m365_user_profile`.
- **Observed:** real Entra authorization URL was generated and stored as a hashed state row with
  a protected PKCE verifier and `ExpiresAt=CreatedAt+60s`. The URL was opened only after the
  60-second request TTL had elapsed, the admin account was selected, and consent was accepted.
  Gateway callback rejected it with **“Delegated sign-in failed — The delegated sign-in request
  is invalid or has expired. Start a new sign-in.”**
- **State and audit:** admin delegated-session list was empty and `DelegatedSessions` count was
  zero; the expired authorization request remained unconsumed with `ConsumedAt=null` and no
  token exchange occurred. Audit chain verified 6 events including
  `delegated.authorization_requested` and `delegated.authorization_failed`; zero `eyJ` markers
  in audit/data files. Expired/abandoned authorization requests (with encrypted PKCE verifiers)
  are pruned after 24 hours when a later authorization request starts, as documented.
- **Cleanup:** ephemeral app deleted (`204`; zero residual app/service principal); gateway
  stopped; temp app secret/config/agent/data removed; listener closed; Chrome restored. No
  session, token, email, Teams message, or other tenant side effect was created.
- **Coverage:** one-minute authorization-request expiry rejection is now live-validated. Real
  MFA/Conditional Access challenge/denial, wrong-tenant/issuer tokens,
  Gateway.Administrator Entra-role tokens, managed identity, other tenants and multi-node
  runtime remain live-unverified. Overall status remains **not production-ready**.


## Tenth run: live maintenance scrub of expired authorization-request PKCE verifier (2026-12-19, 02:05–02:08 UTC)

This supplemental run re-exercised the updated one-minute maintenance worker from the prior
commit; it did not complete a browser/Entra consent exchange.

- **Setup:** dedicated ephemeral app (no secret needed), isolated gateway on loopback 5096 with
  fresh data, Mode A enabled, `AuthorizationRequestTtlMinutes=1`, one read-only agent/policy.
  A real `/oauth/delegated/authorize?agentId=…` request generated a hashed state row with a
  protected PKCE verifier; no browser was opened and no consent/code exchange occurred.
- **Observed before expiry:** authorization request stored with `ProtectedPkceVerifier` length
  **176 chars**, `ConsumedAt=null`, TTL 60 seconds; admin session list empty.
- **Observed after expiry:** within the next maintenance tick (confirmed at 02:07:40 UTC, about
  53 s after request expiry) the hosted worker cleared `ProtectedPkceVerifier` to **empty**
  (`length=0`) while retaining the request metadata row with `ConsumedAt=null`; `DelegatedSessions`
  remained zero. Audit chain verified **5 events**, including `delegated.authorization_requested`;
  zero `eyJ` markers in audit/data files.
- **Cleanup:** ephemeral app deleted (`204`; zero residual app/service principal); gateway stopped;
  temp config/agent/data removed; listener closed; Chrome restored. No session, token, consent,
  email, Teams message or other tenant side effect was created.
- **Coverage:** background clearing of expired authorization-request protected PKCE verifiers is
  now live-validated alongside the ninth-run expiry rejection and eighth-run session scrub. Real
  MFA/Conditional Access challenge/denial, wrong-tenant/issuer tokens, Gateway.Administrator
  Entra-role tokens, managed identity, other tenants and multi-node runtime remain
  live-unverified. Overall status remains **not production-ready**.


## Eleventh run: live atomic PKCE verifier scrub on denied state consumption (2026-12-19, 02:09–02:11 UTC)

Supplemental request/callback-only run validating the Round 42 consumption scrub; no browser,
Entra consent page, authorization code, or token exchange was involved.

- **Setup:** dedicated ephemeral app (no service principal or secret), isolated gateway on
  loopback 5096 with fresh data, Mode A enabled, one read-only agent/policy. Real
  `/oauth/delegated/authorize?agentId=…` request generated a hashed state row with a protected
  PKCE verifier.
- **Observed:** direct `POST /oauth/delegated/callback` with that real one-time state and
  `error=access_denied` returned HTTP `400` with the gateway page stating sign-in was cancelled or
  denied (no session issued). In SQLite the request row became `ConsumedAt` non-null and
  `ProtectedPkceVerifier` length **0** in the same consumption; zero `DelegatedSessions` rows.
  Audit chain verified **6 events**, including `delegated.authorization_requested` and
  `delegated.authorization_failed`; zero `eyJ` markers in audit/data files.
- **Cleanup:** ephemeral app deleted (`204`; no service principal was created; zero residual
  app); gateway stopped; temp config/agent/data removed; listener closed; Chrome restored. No
  session, token, email, Teams message or tenant side effect was created.
- **Coverage:** atomic clearing of the protected PKCE verifier when a state is consumed on a
  denied callback is now live-validated. Successful-code callback scrub is fixture-verified;
  maintenance scrub for unconsumed expired requests was live-validated in the tenth run. Real
  MFA/Conditional Access challenge-denial, wrong-tenant/issuer tokens, Gateway.Administrator
  Entra-role tokens, managed identity, other tenants and multi-node runtime remain
  live-unverified. Overall status remains **not production-ready**.


## Twelfth run: live successful Mode A consent with atomic consumed-verifier scrub and revocation (2026-12-19, 02:27–02:30 UTC)

- **Setup:** dedicated ephemeral app with loopback callback, delegated `User.Read` and a
  short-lived client secret; isolated gateway on loopback 5096 with fresh data, Mode A enabled,
  `SessionTtlMinutes=5`, `AuthorizationRequestTtlMinutes=10`; one agent/policy exposing only
  `m365_user_profile`.
- **Successful real consent:** operator accepted the real Entra consent prompt in Chrome; gateway
  issued one-time `m365dlg_` session. SQLite showed the authorization request with
  `ConsumedAt` non-null and `ProtectedPkceVerifier` length **0** (atomic consumption scrub) in
  the same successful exchange that created the session; session row contained encrypted
  token-cache (15,302 chars) and MSAL account id (73 chars), `RevokedAt=null`.
- **Tool use:** official TypeScript MCP SDK call `m365_user_profile` returned
  `completed`/`ok:true` with the delegated session; then admin revoke returned HTTP `200`, session
  cache/account id scrubbed to **0** with `RevokedAt` non-null and reason recorded; replay of the
  same session token by `/mcp` returned **401 unauthorized**.
- **Audit:** chain valid with **9 events**; zero `eyJ` markers in audit/data files.
- **Cleanup:** ephemeral app deleted (`204`; zero residual app/service principal); gateway
  stopped; temp app secret/config/agent/session data removed; listener closed; Chrome restored.
  No email, Teams message or other tenant side effect was created.
- **Coverage:** successful-code callback atomic verifier scrub is now live-validated, alongside
  the eleventh-run denied-callback scrub, tenth-run expired-request maintenance scrub, and
  eighth-run session expiry scrub. Real MFA/Conditional Access challenge/denial,
  wrong-tenant/issuer tokens, managed identity, other
  tenants and multi-node runtime remain live-unverified. Overall status remains
  **not production-ready**.

## Thirteenth run: live Gateway.Administrator Entra-role onboarding and role removal (2026-12-19, 09:09–09:13 UTC)

- **Setup:** dedicated ephemeral single-tenant API app and public client app, both deleted after
  the run. The API app exposed delegated scope `access_as_user` and a user app role
  `Gateway.Administrator`; Graph supplied a delegated permission grant and a role assignment to
  the signed-in administrator. The public client used loopback port 5099 and PKCE S256 with no
  client secret.
- **Browser authorization:** the existing `Avarante` Chrome profile completed authorization for
  the signed-in administrator without credentials entering the gateway. The one-time code was
  redeemed at the live Entra token endpoint. Decoded claims confirmed:
  `aud = <API-app-GUID>`, matching `tid`, `oid`, `azp`, `scp=access_as_user`, and
  `roles=["Gateway.Administrator"]`, with a 3675-second lifetime.
- **Gateway:** isolated local Release process on loopback 5097 with fresh `/tmp` SQLite data,
  built-in policy engine, bootstrap disabled, `Gateway:Entra:GatewayAudience` set to the exact API
  client-ID GUID, and the allowed tenant/client lists restricted to this ephemeral setup.
- **Positive admin path:** the live role-bearing token returned HTTP `200` with JSON from
  `GET /api/admin/overview` and `GET /api/admin/connections`; `POST /api/admin/connections`
  returned `201` with a `conn_…` identifier for a fixture connection, and the following list
  contained that fixture. Sending the same token to `/mcp` returned `403`, so administrator
  role tokens did not become agent credentials.
- **Role removal:** deleting the Entra app-role assignment returned `204`. One immediate refresh
  still returned a new access token with the old role claim while Entra propagated the change.
  After a short wait, a refreshed token had no `roles` claim. The same gateway process then
  returned HTTP `401` with `WWW-Authenticate: Bearer` for that token on both
  `/api/admin/overview` and `/mcp`, confirming that role enforcement used the validated token
  claims rather than cached authorization state.
- **Cleanup:** gateway stopped and port closed; delegated grant, both service principals and both
  applications deleted (`204` each; subsequent application reads returned `404`); temporary
  callback server, token/state/PKCE files and SQLite data removed; callback window closed. No
  email, Teams message, or tenant configuration change remained.
- **Coverage:** `Gateway.Administrator` Entra token validation, admin-role onboarding with
  bootstrap disabled, administrator/agent surface separation, and role-removal denial are now
  live-validated. MFA/Conditional Access challenge-denial, wrong-tenant/issuer tokens, managed
  identity, other tenants, Work IQ, broader Teams workflows and runtime deployment remain
  live-unverified. Overall status remains **not production-ready**.

### Supplemental negative probe: cross-resource Graph token

An Azure CLI-issued Microsoft Graph token was sent to an isolated gateway configured with the
token's tenant and client and with its audience and one of its scopes as the expected gateway
audience/scope. Both `/api/admin/overview` and `/mcp` returned `401` with `WWW-Authenticate:
Bearer`. The gateway logged `SecurityTokenInvalidSignatureException`, and its log contained no
JWT marker. The CLI token was issued for Microsoft Graph as a v1 token; it is not a gateway API
token and the gateway refused it. The temporary process and data directory were removed. This
does not replace a true wrong-tenant or wrong-issuer v2 token test, which remains unverified.

## Fourteenth run: live v2 token audience, client, scope and tenant-allowlist boundaries (2026-12-19, 09:15–09:20 UTC)

- **Setup:** fresh ephemeral API and public client apps in the same tenant with delegated scope
  `access_as_user` and user role `Gateway.Administrator`; both apps, grant, role assignment and
  service principals were removed afterward. Loopback PKCE used the Avarante Chrome profile and
  returned a v2 access token with claims matching the API app GUID audience, tenant, user,
  client, scope and role.
- **Isolation:** each case started a fresh Release gateway on loopback 5098 with its own temp
  SQLite data directory. No bootstrap key was configured. The valid token was sent to
  `GET /api/admin/overview` in each case.
- **Positive control:** correct audience, allowed client, scope `access_as_user` and allowed
  tenant returned HTTP `200`.
- **Boundary cases:** four separate fresh gateways each returned HTTP `401` with a generic
  authentication error when configured with one mismatch:
  - Different expected audience GUID while tenant, client and scope remained correct.
  - Different allowed client GUID while audience, tenant and scope remained correct.
  - Different expected scope while audience, client and tenant remained correct.
  - Different allowed tenant GUID while audience, client and scope remained correct.
- **Logging and cleanup:** gateway logs for all five cases contained no JWT marker. Each process
  was stopped, temp data removed, the callback tab closed, and both apps plus grant, role
  assignment and service principals deleted (`204`; subsequent app reads returned `404`). No
  email, Teams message or lasting tenant change remained.
- **Coverage:** live validation now includes v2 token acceptance plus single-claim mismatches
  for audience, client allowlist, scope and tenant allowlist. A token genuinely issued by a
  second tenant and a wrong-issuer token remain unverified because only one authorized tenant is
  available.

### Unauthenticated Work IQ endpoint probe

To check the Work IQ surface before deciding whether it fits a later gateway tool, an unauthenticated
`POST https://workiq.svc.cloud.microsoft/mcp` was sent on 2026-12-19. It returned HTTP `401` with
`WWW-Authenticate: Bearer` naming the Work IQ resource metadata URL
`https://workiq.svc.cloud.microsoft/.well-known/oauth-protected-resource/mcp`. Fetching that URL
returned JSON with resource `https://workiq.svc.cloud.microsoft/mcp`, authorization server
`https://login.microsoftonline.com/organizations/v2.0`, and supported scope
`fdcc1f02-fc51-4226-8753-f668596af7f7/WorkIQAgent.Ask`. The base metadata path without `/mcp`
returned HTTP `400`. The tenant has a Work IQ service principal with `WorkIQAgent.Ask`,
`WorkIQ.Read` and `WorkIQ.Act` scopes, but the Azure CLI client could not acquire a Work IQ token
(`AADSTS65002`). That unauthenticated probe sent no authenticated request. The follow-up below
acquired a delegated token and listed tools without calling any Work IQ tool.

**Follow-up authenticated discovery:** after the unauthenticated probe, a temporary public client
app was granted delegated `WorkIQAgent.Ask` for the tenant Work IQ service principal. The
Avarante Chrome profile completed loopback PKCE for `api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask`.
The issued token had `scp=WorkIQAgent.Ask` and audience equal to the Work IQ app ID GUID. No
client secret was used. With that token, `initialize` for protocol `2026-07-28` returned JSON-RPC
error `-32022` listing supported versions `2024-11-05`, `2025-03-26`, `2025-06-18` and
`2025-11-25`. Retrying `initialize` with `2025-11-25` returned HTTP `200` SSE, server name
`WorkIQ`, protocol `2025-11-25`, and capabilities `extensions`, `logging` and `tools`.
`tools/list` returned 12 tools, no pagination cursor: `ask`, `call_function`, `create_entity`,
`delete_entity`, `do_action`, `fetch`, `fetch_blob`, `get_schema`, `list_agents`, `retrieve`,
`search_paths` and `update_entity`. `ask` carried `destructiveHint=true`; `list_agents`,
`retrieve` and `fetch` carried `readOnlyHint=true`. No `tools/call`, content-generation request,
or Work IQ write was sent; billing usage was not observed. The client app, grant and service
principal were deleted (`204`; app lookup returned `404`), the callback tab closed at the prior
Copilot tab, and temp token/data files removed. The gateway still has no Work IQ tools; this
discovery only supplies verified input for a future provider design.

### Follow-up: explicit live rejection of a real Entra v1 token

On 2026-12-19 a fresh Azure CLI-issued Microsoft Graph access token was checked to carry
`ver=1.0` (without persisting it), then sent to an isolated Release gateway on loopback `5095`
configured with the token's tenant, CLI client, Graph audience and a Graph scope. Both
`GET /api/admin/overview` and unauthenticated-schema `POST /mcp` returned `401` with plain
`WWW-Authenticate: Bearer` and the generic authentication-required body. The temporary SQLite
audit table contained one `auth.failure` row with `reasonCode=token_version_unsupported`,
`outcome=rejected`, `errorCategory=entra-token`. Gateway log had no JWT marker and no
`SecurityTokenInvalidSignatureException`. The gateway process was stopped and temporary data
removed. No Microsoft tenant resource was changed. This confirms the local v1-version rejection
path with a real Entra token; MFA/Conditional Access, genuine second-tenant and wrong-issuer v2
tokens remain unverified.

## Fifteenth run: live Azure infrastructure validation (2026-12-20–21)

- **Scope:** ephemeral Azure resource group provisioned in an operator-authorized Pay-As-You-Go
  subscription (`swedencentral` and `northeurope`), exercising live Azure Key Vault secret
  resolution, live Azure Database for PostgreSQL Flexible Server (PostgreSQL 16 over TLS), live
  Azure Container Registry build from the repository `Dockerfile`, and live Azure Container Apps
  hosting over managed HTTPS. No secrets, connection strings, passwords, or tenant identifiers are
  reproduced here.
- **Azure Key Vault (`AzureKeyVaultSecretResolver`):** provisioned an RBAC-enabled Key Vault in
  `swedencentral`, assigned `Key Vault Secrets Officer` to the operator identity, stored a synthetic
  test secret, and resolved `kv:<vault>/<secret>` over HTTPS using `AzureCliCredential` via
  opt-in test `LiveAzureValidationTests` (skipped in offline CI unless `M365GW_LIVE_KV_REF` is set).
- **Azure Database for PostgreSQL 16 (`Npgsql.EntityFrameworkCore.PostgreSQL`):** provisioned a
  Flexible Server (`Standard_B1ms`, `northeurope`, TLS `SSL Mode=Require`). Initial schema creation
  exposed a real PostgreSQL defect in `GatewayDbContext`: the unquoted check constraint `"Id = 1"`
  folded to lowercase `id` in PostgreSQL (`42703: column "id" does not exist`). Fixed to ANSI
  double-quoted `"\"Id\" = 1"` (compatible with both SQLite and PostgreSQL). Re-running
  `LiveAzureValidationTests` against live Azure PostgreSQL 16 confirmed `EnsureCreatedAsync`,
  `AuditService.AppendAsync`, and hash-chain verification (`AuditService.VerifyChainAsync() == true`).
- **Azure Container Registry & Azure Container Apps:** built the repository `Dockerfile` remotely
  in ACR and deployed the resulting image to Azure Container Apps (`swedencentral`, managed TLS,
  system-assigned managed identity enabled). Verified live over HTTPS:
  - `GET /health/ready` → HTTP `200` (`database=ok`, `policyEngine=ok`)
  - `GET /admin/` → HTTP `200` (Admin Console SPA)
  - `GET /api/admin/security/posture` → HTTP `200` (`7` Zero Trust posture checks)
  - `GET /api/admin/diagnostics/mcp-selftest` → HTTP `200` (`allPassed=true`, `31` tools, `4` checks)
  - `GET /api/admin/audit/verify` → HTTP `200` (`valid=true`)
- **Cleanup:** the ephemeral resource group (`rg-m365gw-live-val`) and all contained resources
  (Key Vault, PostgreSQL Flexible Server, ACR, Container Apps Environment, Container App, and Log
  Analytics workspace) were deleted immediately after verification (`az group delete --yes`), and
  temporary local credential files were removed.
- **Coverage:** live Azure Key Vault secret resolution, live Azure PostgreSQL 16 schema + audit
  chain, and live Azure Container Apps container runtime are now validated. Multi-replica Redis
  soak testing, live Managed Identity Graph token exchange end-to-end, MFA/Conditional Access
  denial, and independent penetration testing remain live-unverified.
