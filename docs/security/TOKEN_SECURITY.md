# Token and credential security

**Date:** 2026-12-19 · **Baseline:** `aa1a6dc`. Which flow is used for which service is in
[AUTHENTICATION_MATRIX.md](../architecture/AUTHENTICATION_MATRIX.md).

## Inventory of secrets and tokens

| Credential | Issued by | Format | Lifetime | Stored where | Protection at rest | Rotation | Gaps |
|---|---|---|---|---|---|---|---|
| Agent key `m365agt_` | Gateway | 256-bit random, base64url | **No expiry** | SHA-256 hash in `Agents.KeyHash`; raw value with the agent host | Hash (adequate for 256-bit random secrets) | Manual rotate endpoint | No expiry, no network binding, no PoP (AGW-AUTH-005/006) |
| Bootstrap admin key `m365adm_` | Operator or dev file | ≥32 chars after prefix | Until removed | Hash in memory; raw in env or `data/dev-admin-key` (dev) | File permission restriction in dev | Manual | Full admin, shared, never auto-retired (AGW-SEC-002) |
| Delegated session `m365dlg_` | Gateway (Mode A) | Opaque random | `SessionTtlMinutes` (default 480) | SHA-256 hash in `DelegatedSessions` | Hash | Re-sign-in | Bearer; holder is whoever pasted it into the agent host |
| Entra user access token (inbound, Mode B) | Entra | JWT RS256 | ~60–90 min | Memory only for the request (`IncomingUserAssertion`) | Not persisted | Entra | No CAE (`cp1`) |
| Entra admin access token (inbound) | Entra | JWT | ~60–90 min | Browser `sessionStorage` (pasted) | Browser | Entra | Pasted by hand; should be MSAL-managed in memory (AGW-AUTH-017) |
| OBO Graph token (outbound) | Entra | JWT | ~60–90 min | MSAL in-memory cache, per connection app | Process memory | Automatic | Unbounded cache (AGW-AUTH-008) |
| Mode A Graph access + refresh token | Entra | JWT + opaque RT | AT ~60–90 min; RT up to 90 days | MSAL cache serialised and Data-Protection-encrypted in `DelegatedSessions.ProtectedTokenCache` | Data Protection | Silent refresh; revoke scrubs | Key ring unprotected (SR-02); refresh lock process-local |
| App-only Graph token | Entra | JWT | ~60–90 min | MSAL in-memory cache | Process memory | Automatic | — |
| Connection client secret | Entra app | String | Up to 24 months | `IConfiguration` (env/appsettings) | None by the gateway | Restart required | Prefer certificate/federation; Key Vault refs (AGW-AUTH-010) |
| Connection certificate | Operator | PFX/PEM file | Cert validity | File path + optional password in config | File system | Restart required | Hot reload (AGW-AUTH-009); expiry finding exists |
| Client assertion file | Workload identity federation (e.g. projected service-account token) | Signed JWT | Short | File re-read on each MSAL call | File system | Automatic (file rotates) | Good: recommended for Kubernetes |
| Managed identity | Azure | — | — | None | — | Azure | Live-unverified |
| Approval arguments | Gateway | Canonical JSON | Approval TTL | `Approvals.ProtectedArguments` | Data Protection | n/a | Key ring (SR-02) |
| PKCE verifier | Gateway | Random | Request TTL (10 min) | `DelegatedOAuthRequests.ProtectedPkceVerifier`, scrubbed on use/expiry | Data Protection | n/a | — |
| Data Protection master keys | ASP.NET Core | XML | 90 days default rotation | `data/keys/*.xml` | **None on Linux** | Automatic key rotation, no re-encryption of old data | SR-02 |

## Validation of inbound tokens (verified in code)

`EntraTokenValidator.cs` validates locally: RS256 only; signing keys from tenant-specific OIDC
metadata; issuer `{authority}/{tid}/v2.0` (v2 tokens only); audience equals
`Gateway:Entra:GatewayAudience`; lifetime with clamped skew (≤300 s); `tid` is a GUID in the allowed
set and matches the validated claims; subject from `oid`/`sub`; client from `azp`/`appid` in
`AllowedClientIds`; required scope `ApiScope`. Admin role required only when requested. Tokens carrying `ver=1.0` are rejected
before metadata or signature work with `token_version_unsupported`; request a v2.0 token for the
gateway API audience (set `requestedAccessTokenVersion: 2` on the API app). A real Azure CLI-issued Graph v1 token
was rejected live on 2026-12-19 with an `auth.failure` audit reason `token_version_unsupported`
and no metadata/signature work; see [LIVE_VALIDATION.md](../LIVE_VALIDATION.md). `GatewayAudience` accepts the
primary exact `aud`; optional `GatewayAudienceAliases` accepts additional exact values such as both
the API client-ID GUID and its `api://` App ID URI. Unlisted audiences remain rejected, and the
single primary still drives protected-resource metadata scope construction.
Tests: `EntraTokenValidationTests.cs` (17 signed-token/rollover cases).

**Gaps and recommendations**

1. **No `xms_cc`/CAE.** Add `cp1` client capability for OBO and Mode A, and translate Graph
   `insufficient_claims` challenges into an MCP error carrying the claims challenge so the client can
   re-authenticate (AGW-AUTH-004).
2. **Admin tenant pinning (partially closed)** (AGW-AUTH-001): `AllowedTenants` onboarding is
   honored only while no active Graph connection exists, so another configured-but-inactive
   tenant's administrator is rejected once onboarding completes. `AdminTenantIds` can further pin
   role-bearing admin tokens to designated tenant GUID(s), rejecting admins from other active
   connection tenants. If `AdminTenantIds` is unset, multiple active connection tenants still
   share the global admin surface; per-tenant administrative scoping without this allowlist
   remains open, and setting the pin is recommended.

## Downstream token acquisition

- **No passthrough.** The inbound user token is exchanged; Graph tokens never leave the process.
- **Scopes requested** (`MsalConnectionTokenService.cs`): OBO requests the tool’s delegated
  permissions as Graph scopes; app mode requests `https://graph.microsoft.com/.default` (live-found
  fix); Mode A requests the union of permissions for policy-allowed assigned tools, excluding
  unconditional deny rules.
- **Effective-permission check** after acquisition compares `scp`/`roles` with the tool contract.
- **Sovereign clouds disabled until consistent (AGW-AUTH-011):** `GraphScopePrefix` is hard-coded
  to the global endpoint. `GraphMicrosoft365Provider` now accepts only `graph.microsoft.com`;
  sovereign US Government/China Graph hosts, non-HTTPS, non-`/v1.0`, credential-bearing or query
  URLs are refused before network access with `provider_configuration_error`. Re-enable a cloud only
  with its matching authority and token resource plus live validation.

## Token cache isolation

| Cache | Partition key | Isolation |
|---|---|---|
| OBO (MSAL) | Hash of user assertion (MSAL default for OBO) inside one app per connection | Per user per connection; never shared across connections |
| App-only (MSAL) | App + tenant | Per connection |
| Mode A | One serialised MSAL cache **per gateway session**, encrypted | Per session; revocation scrubs; expiry worker scrubs within ~1 min |

Recommendations: bound the OBO cache (size limit and sliding expiration, AGW-AUTH-008); clear the
per-connection MSAL app when connection or credential configuration changes (AGW-AUTH-009).

## Logging and telemetry

Verified: credential types override `ToString()` (`ConnectionCredentialSettings`,
`ValidatedEntraToken`); authentication failures log error types only; audit metadata is an explicit
allowlist. Missing: an automated test that captures all log output across the test suite and fails on
JWT-shaped strings or `m365agt_`/`m365dlg_`/`m365adm_` values (TD-016).

## Revocation paths

| Event | Effect today | Target |
|---|---|---|
| Admin revokes agent | Next request rejected (DB lookup per request) | Same |
| Admin revokes Mode A session | Next request 401; cache scrubbed immediately | Same |
| User disabled in Entra | OBO and Mode A continue until access token expiry (≤ ~90 min); Mode A refresh then fails | CAE: near-real-time for CAE-capable resources |
| Client secret rotated | Requires gateway restart | Hot reload |
| Data Protection key compromised | No procedure | Documented key revocation + re-sign-in for all Mode A sessions |

## Required controls before 1.0

AGW-AUTH-001, AGW-AUTH-002, AGW-AUTH-005, AGW-AUTH-007, AGW-SEC-002 (all Must), plus
AGW-AUTH-004, AGW-AUTH-008, AGW-AUTH-009 and AGW-AUTH-010 (Should).
