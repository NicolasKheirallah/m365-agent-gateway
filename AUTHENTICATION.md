# Authentication and authorization

This document describes the implemented authentication paths and how to configure them. It is not a
substitute for Microsoft Entra documentation; see the dated research in
[AUTHENTICATION_MODELS.md](docs/research/AUTHENTICATION_MODELS.md). **No live tenant flow has been
validated in this repository.** Modes B (**On-Behalf-Of**) and C (**Application**) are implemented
and fixture-tested offline. **Not implemented:** interactive delegated Mode A sessions and Work IQ
tools; these paths fail closed.

## Surface-to-credential matrix

| Credential | `/mcp` | `/api/admin/*` | Notes |
|---|---|---|---|
| Gateway agent API key (`m365agt_…`) | Yes — only connections in `MockDelegated` or `Application` mode | No (agent role only) | Revoked/disabled agents rejected; OBO connections reject agent keys |
| Bootstrap admin key (`m365adm_…`) | No (admin role only; `/mcp` requires `AgentOnly`) | Yes when enabled and key valid | Local operator credential, **not** an Entra identity |
| Entra user access token (RS256) | Yes — only when a unique active agent has `entraClientId == azp` on an active OBO Graph connection in the token tenant | Yes if `roles` contains `Gateway.Administrator` (and client/tenant allowed) | Client ID must be in `Gateway:Entra:AllowedClientIds`; admin role tokens are mapped to admin, never to an agent |
| `m365dlg_…` interactive session token | No | No | Explicitly rejected: not implemented |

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
      "GatewayAudience": "api://<gateway-app-client-id>",
      "ApiScope": "access_as_user",
      "AllowedClientIds": ["<calling-client-app-id>"],
      "AllowedTenants": ["<onboarding-tenant-guid>"],
      "ClockSkewSeconds": 60
    }
  }
}
```

Environment form: `Gateway__Entra__GatewayAudience`, `Gateway__Entra__AllowedClientIds__0`,
`Gateway__Entra__AllowedTenants__0`, `Gateway__Entra__ApiScope`, `Gateway__Entra__AuthorityHost`.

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
   configured clock skew are validated.
4. Client (`azp`/`appid`) must be in `AllowedClientIds`; scope claim `scp` must include
   `ApiScope`.
5. Subject is `oid` (or `sub` fallback); UPN/name are optional display claims.

If token validation is not configured (audience, tenant, or client list missing) or metadata
retrieval fails, the request is rejected; there is no development bypass. An Entra token carrying
`Gateway.Administrator` maps to the admin principal; any other valid user token is considered for
OBO agent mapping.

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
    `CertificatePassword`
  - `Kind=ClientAssertionFile` + `ClientAssertionFile` (workload identity federation assertion)
  - `Kind=ManagedIdentity` (+ optional `ManagedIdentityClientId`) — Azure Managed Identity via
    `Azure.Identity`, handled outside MSAL
- Agents on this connection authenticate with **gateway agent API keys**. A valid Entra user token
  for an Application connection does not map to an agent; if any administrator role token is not
  involved, it is rejected by the authentication handler. The pipeline also refuses an Entra user
  principal on an Application connection. There is no silent user→application upgrade.
- After approval/policy and agent-key authentication, the service acquires an app-only Graph token
  for the tool's required application permissions and verifies the token's roles include the
  required app roles. Only four tools support Application mode:
  `m365_get_file_metadata`, `m365_list_sites`, `m365_get_site`, `m365_list_drives`. Write tools are
  delegated-only and never run app-only.
- Token caching is MSAL's in-memory per-connection app cache in this process; no persistent
  distributed token cache.
- The Admin API `POST /connections/{id}/test` for Application connections checks credential
  presence and may acquire a token for `Sites.Read.All`; it **does not call Graph** and does not
  prove tenant app-role consent. OBO test is non-interactive and reports `unverified`.

## Explicitly not implemented

- **Mode A interactive delegated sessions:** no authorization-code/PKCE login flow, session token
  issuance, UI consent, or interactive token cache. Connection mode `Delegated` and tokens with
  prefix `m365dlg_` fail closed.
- **Work IQ delegated auth/tools:** no adapter, scopes, or endpoints.
- **MCP OAuth protected-resource metadata / resource indicators / DPoP:** bearer JWT validation is
  local; no OAuth authorization-server discovery or client registration.
- **Downstream token passthrough:** the gateway never accepts a Graph token from the agent. It
  exchanges its own credentials server-side.
- **Cross-tenant app-only allowlists:** Application connections use the configured tenant + server
  credential; choose tenant and app roles carefully.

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
