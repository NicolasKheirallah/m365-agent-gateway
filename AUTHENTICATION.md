# Authentication and authorization

This document describes the implemented authentication paths and how to configure them. It is not a
substitute for Microsoft Entra documentation; see the dated research in
[AUTHENTICATION_MODELS.md](docs/research/AUTHENTICATION_MODELS.md). Modes B (**On-Behalf-Of**), C
(**Application**), and opt-in Mode A (**interactive delegated OAuth**, authorization code + PKCE)
are implemented and fixture-tested offline. Core flows of all three modes were also
live-validated on 2026-12-19 in one private test tenant ([sanitized report](docs/LIVE_VALIDATION.md)):
Mode A consent/code exchange/encrypted refresh/reads/self-email/revocation and restricted
Files.Read+Mail.ReadBasic metadata reads; Mode B real Entra user-token validation, OBO exchange,
five reads and approval-gated self-email; Mode C app-only `list_sites`/`get_site`/`list_drives`
with a client secret and `list_sites`/`get_site` with a **client certificate** (and a correctly
denied `list_drives` without `Files.Read.All`) and Mode A posting one approval-gated Teams channel message with only `ChannelMessage.Send`. All eleven tools are live-exercised.
Conditional Access/MFA challenge/denial paths (live user consent denial is validated), broader Teams workflows beyond one message,
managed-identity credential kind, Gateway.Administrator Entra tokens, and
other tenants remain **live-unverified**. **Not implemented:** Work IQ tools; that path fails
closed.

## Surface-to-credential matrix

| Credential | `/mcp` | `/api/admin/*` | Notes |
|---|---|---|---|
| Gateway agent API key (`m365agt_…`) | Yes — only connections in `MockDelegated` or `Application` mode | No (agent role only) | Revoked/disabled agents rejected; OBO connections reject agent keys |
| Bootstrap admin key (`m365adm_…`) | No (admin role only; `/mcp` requires `AgentOnly`) | Yes when enabled and key valid | Local operator credential, **not** an Entra identity |
| Entra user access token (RS256) | Yes — only when a unique active agent has `entraClientId == azp` on an active OBO Graph connection in the token tenant | Yes if `roles` contains `Gateway.Administrator` (and client/tenant allowed) | Client ID must be in `Gateway:Entra:AllowedClientIds`; admin role tokens are mapped to admin, never to an agent |
| Entra auditor access token (RS256) | No | No | `roles` containing exact `Gateway.Auditor` (and no administrator role) maps to read-only audit access: `GET /api/admin/audit`, `/audit/export`, `/audit/verify` and `/approvals` metadata only, plus `GET /api/admin/session` (own role) |
| Entra approver access token (RS256) | No | No | `roles` containing exact `Gateway.Approver` while not holding administrator or auditor priority maps to approval decisions only: `GET /approvals`, `GET /approvals/{id}` (decrypted arguments), `POST /approvals/{id}/approve` or `/reject`, plus `GET /api/admin/session` (own role) |
| Entra operator access token (RS256) | No | No | `roles` containing exact `Gateway.Operator` while not holding administrator, approver or auditor priority maps to agent state only: `GET /api/admin/agents`, `GET /agents/{id}`, `POST /agents/{id}/disable` or `/enable`; no create, update, revoke, rotate-key, policy, connection, approval, audit or security access; `GET /api/admin/session` (own role) is also allowed |
| `m365dlg_…` interactive delegated session token | Yes — only when `DelegatedOAuth.Enabled` and session is active, unexpired, unrevoked, bound to an active `Delegated` Graph connection/agent/policy | No (agent role only) | Issued once by `/oauth/delegated/callback`; only SHA-256 stored; revoked/expired/disabled agent fail `401`; never falls back to app-only or synthetic |

Authentication failures return generic `401 Unauthorized` JSON (`WWW-Authenticate: Bearer`) or
`403 Forbidden` and write a safe `auth.failure` audit event with a reason/category. Token material,
assertions, signatures, and upstream exception text are never logged or echoed. Policy authorization
still runs on every MCP call.

## Gateway agent API keys

- Generated as 32 random bytes (base64url) with prefix `m365agt_`; returned **once** at agent
  creation or rotation; only a SHA-256 hash and display prefix are stored.
- Agent keys authenticate the agent only for connections with mode `MockDelegated` (provider
  `mock`) or `Application` (provider `graph`). They are rejected on `OnBehalfOf`, `Delegated`, and
  `WorkIqDelegated` connections.
- Role is `Gateway.Agent`; keys cannot call `/api/admin`. A missing/unknown, disabled, or revoked
  agent fails. Key rotation invalidates the old key immediately; revocation is terminal.
- Keys are never accepted as substitutes for Entra identities or passed to Microsoft Graph.

Store agent keys in your MCP client's secret store. The Development seeder writes generated keys
for local convenience to `<DataDirectory>/dev-agent-key`, `dev-readonly-agent-key`, and
`dev-admin-key` with owner-only permissions; they are ignored by git and not logged.

## Bootstrap administrator key

- Prefix `m365adm_`, followed by at least 32 high-entropy characters; verified in constant time.
  Store only a hash in the authentication handler's audit identity; the key itself is configuration.
- `Gateway:Admin:BootstrapKey` supplies the key. In **Production**, it is only accepted when
  `Gateway:Admin:AllowBootstrapKey=true`; `appsettings.json` sets `false` by default. If the key is
  configured but `AllowBootstrapKey` is false, startup fails closed. If absent in Production, the
  bootstrap path is disabled.
- In non-Production local environments with no configured key, `BootstrapAdminProvider` can
  generate `<DataDirectory>/dev-admin-key` (0600) on first run. Never enable or copy that file into
  shared environments.
- The bootstrap admin is an operator for managing gateway records; it is **not** Microsoft Entra,
  is not an agent, and cannot call `/mcp`. Use Entra administrator role tokens for shared
  deployments once onboarding is complete. Two onboarding paths exist:
  - **Entra administrator onboarding (preferred):** add the tenant GUID and administrator client
    ID to `Gateway:Entra:AllowedTenants` / `AllowedClientIds`, configure audience and role, and
    deploy with no bootstrap key. A validated `Gateway.Administrator` token can register the first
    Graph connection. Allowed tenants alone grant no user/agent access: OBO mapping still needs a
    unique active agent bound to an active Graph connection.
  - **Bootstrap onboarding (local evaluation / break-glass):** enable bootstrap explicitly with a
    high-entropy key to register the first Graph connection and configure Entra; verify Entra
    administrator access works, then remove the bootstrap key, set `AllowBootstrapKey=false`, and
    restart. Security diagnostics flag active bootstrap access in Production as high severity.

  See [DEPLOYMENT.md](DEPLOYMENT.md#first-administrator-access-important).

## Entra access tokens

### Configuration

```json
{
  "Gateway": {
    "Entra": {
      "AuthorityHost": "https://login.microsoftonline.com",
      "GatewayAudience": "<exact-aud-issued-for-gateway-api>",
      "GatewayAudienceAliases": ["api://<gateway-api-app-id>"],
      "ApiScope": "access_as_user",
      "AllowedClientIds": ["<calling-client-app-id>"],
      "AllowedTenants": ["<onboarding-tenant-guid>"],
      "AdminTenantIds": ["<designated-admin-tenant-guid>"],
      "ClockSkewSeconds": 60
    },
    "McpOAuthMetadata": { "Enabled": false, "ResourceName": "M365 Agent Gateway" },
    "PublicBaseUrl": "https://gateway.example.com"
  }
}
```

Local agent-key lifetime: `Gateway__AgentKeys__MaxAgeDays` (`0..3650`; `0` disables expiry and is
refused at startup in Production). Key age is measured from `KeyRotatedAt` when present, otherwise `CreatedAt`;
an expired agent key returns `401`, audits `agent_key_expired`, and rotation issues a fresh key with
a new lifetime. Optional source restriction: `Gateway__AgentKeys__AllowedSourceCidrs__0...` lists IP addresses or
CIDR prefixes (IPv4 or IPv6) allowed to use local agent keys. Empty disables the filter; invalid
entries fail startup; resolved source IP comes from the trusted-proxy-aware resolver and matching
is fail-closed. An unmatched source returns generic `401` with audit reason
`agent_source_not_allowed`. Each agent key also has its own expiry (`keyLifetimeDays`, 1 to 3650 days, default 90,
never beyond `MaxAgeDays` when that is set; expiry is refused with reason `agent_key_expired`). Keys issued before
per-key expiry existed have none, so only `MaxAgeDays` applies to them. The source CIDR allowlist is global;
per-agent CIDRs are not implemented.
In Production, `/api/admin/security` reports low
`agent_key_source_restriction_disabled` while `AllowedSourceCidrs` is empty.

Environment form: `Gateway__Entra__GatewayAudience`,
`Gateway__Entra__GatewayAudienceAliases__0` (optional), `Gateway__Entra__AllowedClientIds__0`,
`Gateway__Entra__AllowedTenants__0`, `Gateway__Entra__AdminTenantIds__0` (required in Production),
`Gateway__Entra__ApiScope`, `Gateway__Entra__AuthorityHost`.

`AllowedTenants` is an **onboarding-only** administrator allowlist. It is honored only while the
database has no active Graph connection; after a tenant connection is active, a role-bearing
administrator token from another configured-but-inactive tenant is rejected. Configure
`AdminTenantIds` with the designated administrator tenant GUID(s) so role-bearing tokens from any
other tenant are rejected even when that tenant has an active connection. The pinned tenant does not
need a Graph connection of its own. Production refuses to
start without it. In other environments, when it is unset, all active connection tenants share the
global administrator surface.
`GatewayAudience` must equal the exact `aud` claim Entra issues. For a v2 API app (as exercised in
the 2026-12-19 live run) this was the API app's **client-ID GUID**, not `api://<client-id>`; a
v1/custom API audience can differ. Decode a test access token and configure the observed `aud` as
`GatewayAudience`. If tokens for the same API appear with both its client-ID GUID and its
`api://` App ID URI, keep the primary in `GatewayAudience` and list additional exact values in
`GatewayAudienceAliases`; unlisted audiences remain rejected. Decode a test access token instead
of assuming a format. Discovery metadata uses `GatewayAudience` to derive the advertised scope.

### Validation performed

`EntraTokenValidator` validates an incoming bearer JWT locally:

1. Token is readable, bounded (≤16 KiB), signed, and uses **RS256** only (unsigned, `none`, and
   HMAC/other algorithms are rejected).
2. Tenant (`tid`) is a GUID present in the active Graph connection tenants or the explicit
   `AllowedTenants` onboarding allowlist. Unregistered or non-GUID tenants are rejected
   **before** metadata is fetched. Allowed onboarding tenants do not authenticate non-admin users
   or agents without a matching active agent/connection registration.
3. OpenID Connect signing metadata is fetched from
   `{AuthorityHost}/{tid}/v2.0/.well-known/openid-configuration` and cached per tenant. Signature,
   issuer `{AuthorityHost}/{tid}/v2.0`, audience (`GatewayAudience`), not-before/expiry with
   configured clock skew are validated. An unknown signing key triggers one
   metadata refresh and one validation retry; forced refreshes are limited to one per tenant per
   30-second cooldown. Known-key invalid signatures do not refresh.
4. Client (`azp`/`appid`) must be in `AllowedClientIds`; scope claim `scp` must include
   `ApiScope`.
5. Subject is `oid` (or `sub` fallback); UPN/name are optional display claims.

If token validation is not configured (audience, tenant, or client list missing) or metadata
retrieval fails, the request is rejected; there is no development bypass. An Entra token carrying
Role priority is administrator, then approver, then auditor. The resulting principal carries only
the effective canonical scoped role claim/role set (administrators retain validated roles plus the
canonical administrator role); lower-priority scoped roles on the same token do not grant extra
views. `Gateway.Administrator` maps to the full admin principal. A token with exact `Gateway.Approver` (without administrator role) maps to an
approval-only principal: it can list approvals, read decrypted approval detail and approve/reject
actions, but cannot create/update policies, rotate keys, read audit/security/settings or use any
other admin route. A token with exact `Gateway.Auditor` (without administrator/approver role) maps
to a read-only audit principal allowed only to query/export/verify audit metadata and list approval
metadata (which excludes decrypted arguments); it cannot open decrypted approval detail, decide
approvals or access other admin views. A token with exact `Gateway.Operator` (without administrator,
approver or auditor role) maps to an agent-state principal: it can list and read agents and disable
or enable an agent, and nothing else beyond reading its own session. Every admin role may read
`GET /api/admin/session`, which returns the caller's own effective role. Agent keys, delegated sessions
and tokens without an admin role remain refused. All other mutations and all other
`/api/admin/*` routes still require `Gateway.Administrator`. Admin tenant pinning (`AdminTenantIds`)
applies to all four roles; approver/auditor/operator tokens from a different allowed tenant are
rejected `401`.
Approval decisions use the validated Entra object ID as actor identity and record `actorType=Approver` for dedicated approver tokens (or `Administrator` for admin tokens) in approval/self-denial audit events. Agent disable and enable by an operator token record `actorType=Operator`. The admin/approver/auditor/operator endpoint minimum-role matrix is maintained in [docs/API.md](docs/API.md). The administrator role name is configured by `Gateway:Admin:AdministratorRole` (default
`Gateway.Administrator`); validated administrator tokens are canonicalized to the gateway's
internal administrator role for authorization, independent of custom alias naming. Empty,
whitespace, surrounding-whitespace, or case-variant `Gateway.Agent`/`Gateway.Auditor`/`Gateway.Approver`/`Gateway.Operator`
values for `AdministratorRole` fail startup so scoped role tokens cannot be elevated by
misconfiguration. Auditors, approvers and operators always use fixed exact `Gateway.Auditor` /
`Gateway.Approver` / `Gateway.Operator` roles. Both token types still require allowed client and tenant validation; any
other valid user token is considered for OBO agent mapping.

### Restricting interactive delegated users

`Gateway:DelegatedOAuth:AllowedUserObjectIds__0`, `__1`, etc. is an optional **global** GUID
allowlist for Mode A interactive delegated sessions. Empty allows any validated user in the
connected tenant who completes consent. When nonempty, the callback compares the validated Entra
`oid` after code exchange and identity validation, before the consent-completeness check; a
nonmatching user receives `400` HTML with no gateway
session token or persisted session row and a `delegated.authorization_failed` audit with reason
`delegated_user_not_allowed`. Invalid GUID entries fail startup. Matching is GUID-normalized and
case-insensitive. Per-agent user lists are set on each agent (`allowedUserObjectIds`, see
[docs/API.md](docs/API.md#per-agent-user-assignment)). Sign-in and every use of an existing delegated session must pass
both lists when each is non-empty. Setting `Gateway:DelegatedOAuth:RequireAgentUserAssignment=true` (default `false`)
also refuses every Mode A agent whose per-agent list is empty: sign-in does not start, a callback is refused, and an
existing session returns a generic `401` with `user_not_assigned`. Entra group assignment is not implemented; it needs
a product decision and a live tenant. In Production,
`/api/admin/security` reports medium `delegated_user_allowlist_disabled` while Mode A is enabled
with an empty allowlist, and omits it once a valid GUID allowlist is configured. The same finding also names active Mode A agents whose per-agent list is empty. Existing Mode A sessions are re-checked against the allowlist on
every MCP authentication after restart; a session belonging to a now-disallowed user returns
generic `401` (`delegated_session_user_not_allowed` auth-failure audit) even before its own expiry,
so operators can revoke access by tightening the list. Mode B OBO agent mapping and admin role
tokens are unaffected.

### OBO agent mapping and exchange (Mode B)

- Create a Graph connection with `authenticationMode: "onBehalfOf"`, tenant ID, gateway client ID
  and no secret through the admin API. Configure its server-side client credential separately:
  `Gateway:ConnectionCredentials:<connectionId>` with `Kind=ClientSecret` (or
  `ClientCertificate`/`ClientAssertionFile` path) and the corresponding value. `ManagedIdentity`
  is **not** supported for OBO and fails as a configuration error.
- The connection's client ID is the gateway/API app registration; its credential is used by MSAL to
  perform `AcquireTokenOnBehalfOf`. `ManagedIdentity` is not supported for OBO.
- Create an agent bound to that connection with `entraClientId` set to the **calling client
  application ID (azp)**. The value is unique gateway-wide. The calling client must also be in
  `Gateway:Entra:AllowedClientIds` and have delegated permission to call the gateway scope.
- At request time, only a validated user token whose `tid`/`tenant` matches the connection/agent
  and whose `azp` matches the agent's `entraClientId` maps to the OBO agent. The pipeline rechecks
  the agent/connection/mode binding before evaluating policy.
- After policy/rate limit and approval gating, MSAL exchanges the incoming assertion for a Graph
  token for the tool's required delegated scopes. The effective granted scopes are checked against
  the contract; missing consent (`consent_required`) or insufficient effective permission fails.
  **No fallback to application or mock identity exists.**
- The incoming assertion is retained in memory on the verified principal only for this exchange;
  it is never returned to the client, written to audit, or logged.

Tenant-side prerequisites (not automated): app registrations, exposing the gateway API scope,
pre-authorizing the calling client, delegated Graph permissions with admin/user consent, and
allowing the client in `AllowedClientIds`. See [DEPLOYMENT.md](DEPLOYMENT.md#microsoft-entra-setup-checklist).

### Application connection (Mode C)

- Create a Graph connection with `authenticationMode: "application"`. Configure
  `Gateway:ConnectionCredentials:<connectionId>`:
  - `Kind=ClientSecret` + `ClientSecret`
  - `Kind=ClientCertificate` + `CertificatePath` (`.pem`/`.crt` or `.pfx/.p12`) and optional
    `CertificatePassword`. Credential health parses PEM/CRT (including password-encrypted keys)
    for expiry warnings; for PFX/P12 it checks file existence/read access only (and connection
    test delegates actual parsing/token acquisition to the runtime loader), avoiding importing
    private keys into the host key store during health inspection.
  - `Kind=ClientAssertionFile` + `ClientAssertionFile` (workload identity federation assertion).
    The file must contain a current compact-serialized signed assertion JWT for the tenant token
    endpoint (`aud`, `iss`/`sub` = app ID, short `exp`); the gateway re-reads it for each uncached
    token request and does **not** mint or rotate it itself. Run an external credential sidecar
    that refreshes the file before `exp` (Entra assertions are short-lived, typically ≤10 minutes).
    Security overview flags missing/unreadable assertions as high, expired as high, and within
    2 minutes of `exp` as medium. Connection test fails fast with these blocking findings before
    acquiring a token. Startup emits safe credential-health warnings for active Graph connections
    with file-backed credentials (code/severity/connection id/description, never paths, passwords
    or file contents); the Security page shows the full findings.
  - `Kind=ManagedIdentity` (+ optional `ManagedIdentityClientId`): Azure Managed Identity via
    `Azure.Identity`, handled outside MSAL. Managed identities are ambient to the Azure host, so
    the acquired Graph JWT must carry the configured connection tenant (`tid`) and the managed
    identity application/client ID (`appid` or `azp`); set the connection's `ClientId` (and, for a
    user-assigned identity, `ManagedIdentityClientId`) to that identity's client ID. A token for
    another tenant/client is rejected with `token_identity_mismatch`; it is never accepted merely
    because it is unexpired.
- Agents on this connection authenticate with **gateway agent API keys**. A valid Entra user token
  for an Application connection does not map to an agent; if any administrator role token is not
  involved, it is rejected by the authentication handler. The pipeline also refuses an Entra user
  principal on an Application connection. There is no silent user→application upgrade.

### Authentication-failure audit availability

Every rejected bearer authentication returns the same generic failure and increments bounded
authentication-failure telemetry. Durable `auth.failure` audit rows are throttled **per resolved
client to 5 per UTC minute and globally to 60 per UTC minute** (process-local), so an
unauthenticated caller cannot grow SQLite without bound or monopolize the audit writer. Failures
above the budget are counted in memory; the next persisted `auth.failure` event carries
`suppressedAuthenticationFailures` metadata. Persistent distributed throttling/external audit
sinks remain deployment work.
- After approval/policy and agent-key authentication, the service acquires an app-only Graph token
  for the tool's required application permissions and verifies the token's roles include the
  required app roles. Only four tools support Application mode:
  `m365_get_file_metadata`, `m365_list_sites`, `m365_get_site`, `m365_list_drives`. Write tools are
  delegated-only and never run app-only.
- Token acquisition requests Microsoft Graph's `/.default` scope (client-credential and managed
  identity flows require it); least privilege is enforced by checking the token's granted app roles
  against the tool's application-permission contract. Application (client-credential) tokens use MSAL's
  in-memory per-connection cache, shared process-wide via a singleton MSAL client factory. On-behalf-of
  tokens use one MSAL application per user assertion, held in a least-recently-used set bounded by
  `Gateway:Entra:OboMaxPartitions` (default 512, AGW-AUTH-008); an evicted entry costs one token exchange
  on its next use. No persistent distributed token cache. The credential is read on every token request, so
  a rotated secret or certificate applies without a restart (AGW-AUTH-009). A configured credential that
  cannot be read fails the request rather than falling back to the previous application.
- The Admin API `POST /connections/{id}/test` for Application connections checks credential
  presence and may acquire a token for `Sites.Read.All`; it **does not call Graph** and does not
  prove tenant app-role consent. OBO test is non-interactive and reports `unverified`.

## Explicitly not implemented

- **Work IQ delegated auth/tools:** no adapter, scopes, or endpoints.
- **MCP OAuth resource indicators / DPoP / dynamic client registration:** opt-in RFC 9728
  protected-resource metadata is implemented and offline-tested, but no live OAuth MCP client
  flow, dynamic client registration, resource-indicator binding or DPoP support exists yet.
- **Downstream token passthrough:** the gateway never accepts a Graph token from the agent. It
  exchanges its own credentials server-side.
- **Cross-tenant app-only allowlists:** Application connections use the configured tenant + server
  credential; choose tenant and app roles carefully.

### Live validation status (2026-12-19)

The core Mode B and Mode C paths were live-validated in one private tenant using ephemeral apps
that were deleted afterward: real Entra user-token signature/issuer/audience/tenant/client/scope
validation, OBO agent mapping and five delegated Graph reads plus an approval-gated self-email,
valid-user-token admin `403` and tampered-token `401`, and app-only client-credential calls for
`m365_list_sites`, `m365_get_site`, and `m365_list_drives`. This run exposed and fixed a real
app-only defect (individual permission scopes instead of `https://graph.microsoft.com/.default`).
A third restricted Mode A run validated `m365_search_files`, `m365_get_file_metadata`,
`m365_list_mail_metadata`, and `m365_get_message_metadata` with exactly `Files.Read` +
`Mail.ReadBasic`. A fourth run validated the **ClientCertificate** credential kind for app-only
`m365_list_sites`/`m365_get_site` with only `Sites.Read.All`; `m365_list_drives` was correctly
denied for missing `Files.Read.All`. A fifth run validated **ClientAssertionFile** with a
short-lived RS256 assertion for app-only `m365_list_sites`/`m365_get_site`. A sixth Mode A run posted
one approval-gated synthetic Teams channel message with only `ChannelMessage.Send`; a seventh
run cancelled real Entra consent and confirmed no session/credential was issued and the callback
denial was audited; an eighth run waited out a five-minute session TTL (expired token rejected
`401`, background sweep scrubbed encrypted cache/account id), and a ninth run completed consent
after a one-minute authorization-request TTL (callback rejected expired request, no session issued). All eleven reviewed tools are now live-exercised. See
[docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md). Not yet live-validated:
broader Teams workflows (replies/attachments/edits/deletes), `ManagedIdentity` credentials,
Gateway.Administrator Entra tokens, MFA/Conditional Access challenge/denial and wrong-tenant
paths, other tenants, and multi-node/runtime deployment.

## Mode A: interactive delegated OAuth (opt-in)

Mode A is an **operator-enabled** authorization-code + PKCE flow for a signed-in Microsoft Entra
user. It is disabled by default; when disabled, creating a `Delegated` Graph connection is rejected
and `m365dlg_` tokens are rejected. The core flow was live-validated on 2026-12-19 in one private
tenant ([LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md)); behavior below is also exercised with
offline OAuth/Graph doubles, and each deployment must run its own credentialed check.

### Configuration

```json
{
  "Gateway": {
    "Entra": {
      "AuthorityHost": "https://login.microsoftonline.com",
      "AllowedTenants": ["<tenant-guid>"],
      "AllowedClientIds": ["<gateway-admin-app-client-id>"]
    },
    "DelegatedOAuth": {
      "Enabled": true,
      "RedirectUri": "https://gateway.example.com/oauth/delegated/callback",
      "SessionTtlMinutes": 480,
      "AuthorizationRequestTtlMinutes": 10
    }
  }
}
```

- Register `RedirectUri` **exactly** as a Web redirect URI on the gateway API app registration in
  the target Entra tenant. HTTPS is required outside `Development`; plain HTTP is accepted only for
  loopback hosts in `Development`. Embedded userinfo, query strings, and fragments are rejected;
  there is no client-supplied redirect or open redirect.
- Configure the same app's server-side credential under
  `Gateway:ConnectionCredentials:<connectionId>` (`Kind=ClientSecret`, `ClientCertificate`, or
  `ClientAssertionFile`). `ManagedIdentity` cannot perform interactive user sign-in and is rejected
  for this flow. Configure the app's delegated Graph permissions/consent policy for the scopes
  requested by assigned tools.
- `SessionTtlMinutes` must be 5–1440 (default 480); `AuthorizationRequestTtlMinutes` must be 1–30
  (default 10). Invalid timing or an unsafe callback URI fails closed at the OAuth endpoints.
- Use a `graph` connection with `authenticationMode=Delegated`, a policy whose `allowedAuthModes`
  includes `delegated` and whose `allowedTenants` includes the connection tenant, and an active agent
  assigned that connection/tenant and the delegated tools. No `entraClientId` agent binding is
  required for Mode A.

### Sign-in and session issuance

1. An operator gives the intended user the URL
   `GET /oauth/delegated/authorize?agentId=<agent-id>` (served with `cache-control: no-store` and
   `referrer-policy: no-referrer`). The agent ID is an identifier, not a credential; the user still
   signs in and is subject to tenant/user/resource/time policy at execution.
2. The gateway computes the **minimum delegated permission set** from tools assigned to that agent
   that the active policy can potentially allow in `Delegated` mode (contributing tools must be
   assigned, supported by delegated mode, permitted by tool allow/deny patterns, have a positive
   rate-limit category, have a potentially matching allow rule including operation, risk,
   sensitivity, and tenant if constrained, and are not statically excluded by an unconditional
   deny rule). It generates a 256-bit one-time `state` (stored only
   as SHA-256) and PKCE verifier/challenge (S256; verifier encrypted at rest), then redirects to
   Microsoft Entra's v2 authorize endpoint with `response_type=code`, `response_mode=form_post`,
   `prompt=select_account`, `openid profile offline_access`, and Graph scopes for those
   permissions. The URL contains no client secret and no PKCE verifier. Requests are rate limited
   (30/minute per resolved client IP in this single-node preview).
3. Entra submits `POST /oauth/delegated/callback` (`form_post`, 16 KiB body limit) so the
   authorization code and state are never placed in a URL or request log. The gateway validates
   form shape, atomically consumes state before any exchange (one-time even on denial/failure),
   checks request expiry and current agent/connection/policy binding/permission set, decrypts the
   PKCE verifier, and exchanges the code server-side with the connection's configured client
   credential.
4. The gateway validates the returned access-token `tid` against the connection tenant and requires
   a GUID `oid`, a cacheable MSAL account/cache, and that **every requested delegated permission is
   granted**. Wrong tenant, missing/incomplete consent, cancellation, timeout, or exchange failure
   issue no session.
5. On success the browser receives a `no-store`, `X-Frame-Options: DENY`, CSP-restricted HTML page
   showing a newly generated opaque gateway credential `m365dlg_…` **once**. That is the only
   credential returned. Upstream Microsoft access/refresh tokens remain server-side encrypted.
6. Configure an MCP client to send `Authorization: Bearer m365dlg_…`. The credential works only on
   `/mcp` (role `Gateway.Agent`); it cannot call admin APIs and is never displayed in the admin
   session list.

### Session validation, refresh, and revocation

- The gateway credential is 32 random bytes (base64url) prefixed `m365dlg_`; only its SHA-256 hash is
  stored. Sessions are bound to `AgentId`, `ConnectionId`, tenant, `UserObjectId`, and the gateway
  `ClientAppId`.
- Every `/mcp` request revalidates session existence, token hash, non-revoked/non-expired status,
  active agent/connection, `Delegated` mode, tenant/client binding, and active policy
  `allowedAuthModes`/`allowedTenants`. `tools/list` is limited to tools the session's granted
  permission scopes cover, and the stored `ScopesJson` snapshot is enforced again on every delegated
  token acquisition so a direct `tools/call` cannot exceed the issued scope set even if policy is
  broadened later or `tools/list` was bypassed.
- Before a tool executes, the pipeline acquires a Microsoft Graph token using MSAL
  `AcquireTokenSilent` for exactly the tool's required delegated permissions, serialized per
  session with a process-wide singleton keyed lock shared by all scoped request services. The
  token’s tenant/object ID is cross-checked against MSAL’s account metadata and the session user ID
  (access-token claims are read from the TLS-delivered MSAL result; independent JWT signature
  validation of Graph access tokens is not performed). The refreshed MSAL v3 user cache is re-encrypted with
  ASP.NET Data Protection (`delegated-token-cache-v1`) and persisted; required permissions must be
  present in the access token's effective scopes or the call fails with `permission_denied`. The
  upstream access token never leaves server memory or appears in envelopes/audit.
- If Entra requires interaction/consent, the code returns a safe `consent_required` failure; start
  a new Mode A sign-in. There is no fallback to OBO, application, mock, or user-token passthrough.
- **Admin APIs:** `GET /api/admin/delegated-sessions` lists up to 200 recent sessions with status
  `active`/`expired`/`revoked`, user/display/UPN, bound agent/connection/client app, granted
  permission names, timestamps, and revoke metadata. They never include token hashes, cached
  tokens, or raw credentials.
  `POST /api/admin/delegated-sessions/{id}/revoke` with optional `{ "reason": "..." }` revokes an
  active session immediately (`409` if not active) and clears its encrypted upstream cache/account
  identifier in the same conditional update. The Security console page lists sessions, provides a
  confirmed revoke dialog, and generates a copyable sign-in link for an active `Delegated` agent.
  Revoke/expiry/agent disable takes effect on the next request (`401`) without downstream calls.
  `DelegatedSessionMaintenanceWorker` (1-minute sweep) clears encrypted caches/account identifiers
  from expired sessions; only redacted lifecycle metadata remains.
- **Audit:** `delegated.authorization_requested`, `delegated.authorization_failed`,
  `delegated.session_issued`, and `delegated.session_revoked` record safe metadata (session ID,
  connection/client app identifiers, failure reason code, and a non-reversible correlation derived
  from the hashed state ID; replayed/unknown callbacks are audited and revocation events carry
  agent/tenant/user attribution) in the hash chain. State, code, PKCE
  verifier, OAuth tokens/cache, and gateway session credentials are never audited or logged.

### Deliberate limits

- Mode A core auth-code/silent MSAL operations, Entra consent, encrypted refresh, five Graph reads,
  one approval-gated self-email, and revoke/cache scrub were live-validated on 2026-12-19 in one
  private non-production tenant ([LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md)). Conditional
  Access/MFA denial, wrong-tenant/incomplete-consent, other tenants/tools, and your
  deployment's own configuration remain unverified live and must be tested before production use.
  The console lists/revokes sessions and generates a copyable authorize link, but the intended user
  completes sign-in in their own browser; there is no self-service user portal.
- The per-session refresh lock is a singleton within one process. The persistent SQLite deployment is single-node;
  multi-replica operation would require a distributed lock/coordination story. A Data Protection
  key-ring loss makes stored session caches unreadable (fail closed; users re-authenticate).
- Session lifetime is fixed by `SessionTtlMinutes`; there is no sliding renewal of the gateway
  credential. Users re-authenticate after expiry. Revocation blocks gateway credentials but does
  not revoke Microsoft-side sign-ins/refresh tokens; use Entra revocation for that.
- The gateway is not itself an MCP OAuth authorization server: it does not implement dynamic client
  registration, protected-resource metadata, resource indicators, or DPoP for MCP clients. The
  one-time credential is configured in the client's secret store as a bearer token.
- OAuth start endpoints are unauthenticated by design (the user signs in at Entra) and rate limited
  in-process. Behind a reverse proxy, set `Gateway:Http:TrustedProxies` (IPs/CIDRs; Helm
  `http.trustedProxies`) to the ingress peer range so X-Forwarded-For is trusted only from those
  peers and the rightmost untrusted client is bucketed; without it all clients share the ingress
  bucket. Untrusted clients cannot spoof their bucket. Upstream proxy limits should also be applied.
  The same trusted-proxy list governs HSTS behind TLS termination: `Strict-Transport-Security`
  is emitted for direct HTTPS requests and for plain-HTTP requests only when the direct peer
  matches `TrustedProxies` and the rightmost (proxy-appended) `X-Forwarded-Proto` value is
  exactly `https`. Otherwise rely on ingress-level HSTS. Startup refuses a missing/non-HTTPS
  `Gateway:Entra:AuthorityHost` or authority hosts containing
  credentials, query, fragment or extra path; use an explicit HTTPS origin.
  Cross-origin opener/resource policies are emitted on all responses, with
  `X-Robots-Tag: noindex, nofollow` and
  `X-Permitted-Cross-Domain-Policies: none`; API, MCP and
  `/oauth` responses and the admin shell paths `/admin`, `/admin/`, `/admin/index.html` also
  carry `Cache-Control: no-store` as defense in depth for one-time session HTML/callbacks and
  signed-in admin shell HTML.
  Consuming a one-time authorization state clears its protected PKCE verifier in the same
  conditional update (including denied/failed callbacks after state consumption; denied-callback
  consumption live-confirmed in the eleventh validation run and successful-code exchange
  consumption live-confirmed in the twelfth). The one-minute
  maintenance worker clears verifiers from unconsumed expired/abandoned requests as soon as it
  observes expiry (live-confirmed in the tenth validation run); non-secret request metadata remains
  for one-time state replay audit and is pruned once more than 24 hours beyond expiry by the
  same maintenance worker (and opportunistically when new requests start), so abandoned sign-ins
  are bounded even if no new request begins.

## Encrypting the persisted Data Protection key ring

By default the ASP.NET Core Data Protection key ring is persisted under `<DataDirectory>/keys` and
protects approval arguments, Mode A token caches and encrypted credential envelopes. The key ring
itself is not certificate-encrypted unless configured. Supply a PKCS#12 (`.pfx`/`.p12`) certificate
with an RSA private key via `Gateway__DataProtection__CertificatePath` and
`Gateway__DataProtection__CertificatePassword`; loaded certificates encrypt new key-ring elements
with `ProtectKeysWithCertificate` (existing keys remain readable until key-ring refresh). Set
`Gateway__DataProtection__RequireEncryptedKeyRing=true` to fail startup if the certificate path,
file or password-backed private key is absent, the certificate is outside its validity period, or the
PKCS#12 password is wrong. Startup errors identify the configuration key without echoing the
certificate password. Certificate paths may be absolute or relative to the
server content root. Production refuses to start without the certificate. Keep the PFX/password
outside the data volume and source control. On Linux/Windows PKCS#12 private keys load with
ephemeral storage flags rather than an OS key store; macOS uses its platform-supported default
key set. On Unix-like hosts the gateway restricts the created
newly created data directory to owner-only `0700` permissions (warned if the filesystem refuses the
change). Pre-existing configured directories keep their existing mode; the gateway warns on Unix
when they allow group/other access (or if inspection fails). Windows ACLs and pre-created directory
permissions must be restricted/verified by the operator. This does not replace volume encryption, backup
controls, HSM/KMS-backed key management or key rotation/clearance of existing payloads.

## Token and secret handling checklist

- Use HTTPS at the ingress; the gateway listens HTTP internally/by default.
- Set explicit `Gateway:Entra:AllowedClientIds`; do not use wildcard or shared clients casually.
- Keep `AllowBootstrapKey=false` in Production and use Entra administrator role tokens.
- Configure Graph credentials through environment variables or a secret store, not the admin API or
  repository.
- Grant only permissions listed in each tool contract; revoke unused consent.
- Rotate agent keys and Graph credentials after suspected exposure; keys are shown once.
- The gateway does not log tokens or arguments; keep client-side logs/proxies from logging bearer
  headers.
