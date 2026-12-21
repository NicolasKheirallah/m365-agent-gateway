# Deployment

> **Runtime not verified here.** Docker, Docker Compose, a Kubernetes cluster, and `az` were not
> available in the authoring environment. Assets are statically validated and the Helm chart is
> linted/rendered offline (including schema guards and alternate values) by
> `node scripts/verify-deploy.mjs`; no image was built, no container was started, and no chart was
> installed on a cluster. Treat the commands as operator instructions to validate in your
> environment, not as a tested deployment claim. The gateway is **not production-ready** in this
> alpha.

## Supported topology in this slice

The alpha is designed for a **single-node** topology only; horizontal scaling is not supported.

One gateway process/replica, one node-local SQLite database and Data Protection key ring on a
persistent volume (`/data`), optional local OPA sidecar/process, HTTPS terminated by an external
reverse proxy/ingress. Replicas > 1, external PostgreSQL/Redis, HA, autoscaling, and multi-region
are **not implemented** (see [ROADMAP.md](ROADMAP.md)). The provided Compose file and Helm chart
therefore pin one replica and `Recreate` strategy.

## Runtime image

`Dockerfile` is a multi-stage build:

1. `node:25-bookworm-slim` installs admin-console dependencies from the lockfile and runs
   `pnpm build`.
2. `mcr.microsoft.com/dotnet/sdk:11.0` restores/publishes `M365Gateway.Server` in Release with the
   admin UI copied into its web root.
3. `mcr.microsoft.com/dotnet/aspnet:11.0` runs as the built-in non-root `$APP_UID` (1654), with
   `/data` owned by that user, `readOnlyRootFilesystem` support, `/tmp` tmpfs, healthcheck against
   `/health/ready` on port 8080, and `Gateway__DataDirectory=/data`.

Base images are pinned to multi-architecture registry digests (`node:25-bookworm-slim`,
`dotnet/sdk:11.0`, `dotnet/aspnet:11.0`) for reproducible builds. The runtime adds `curl` for the
healthcheck. The
image contains no credentials, `.env`, source database, OPA binary, or admin-console node_modules.

## Docker Compose (local evaluation)

Files: [deploy/docker-compose.yml](deploy/docker-compose.yml). Services: `gateway` (port published
only on `127.0.0.1:8080`) and `opa` (not published; local policy sidecar loaded with
`policies/rego/gateway.rego`). Persistent volume `gateway-data` mounts at `/data`.

```bash
cp .env.example .env            # git-ignored; fill placeholders, never commit
# Production mode also needs an admin tenant, key expiry and secrets/keyring/keyring.pfx:
# see "Required in Production" below.
# Compose injects root .env into the gateway via env_file (../.env relative to deploy/).
docker compose -f deploy/docker-compose.yml config   # static render check (not run here)
docker compose -f deploy/docker-compose.yml up --build
curl -fsS http://127.0.0.1:8080/health/ready
# Open http://127.0.0.1:8080/admin/ once an admin credential is configured.
```

Notes:

- The gateway waits for the OPA healthcheck. The gateway's policy engine is fixed to `Opa` with
  `OpaBaseUrl=http://opa:8181`; if OPA is absent/failing, requests fail closed (readiness 503).
- `env_file` uses Compose's optional-file form (`path`/`required: false`), which requires a modern
  Docker Compose v2.24+. Ensure `../.env` exists if you rely on it.
- Do not copy `.env.example` into version control; `.env` is git-ignored.
- Runtime verification on a Docker host remains outstanding.

## Helm (Kubernetes)

Chart: [deploy/helm/m365-agent-gateway](deploy/helm/m365-agent-gateway). It is `0.1.0-alpha`,
`apiVersion: v2`, single replica (`Recreate`), non-root pod/container security contexts, read-only
root filesystem with `/tmp` emptyDir, `/data` PVC (5 Gi default), ClusterIP service, readiness/
liveness probes, optional OPA deployment/service/ConfigMap with the same Rego policy, optional
ingress/network policy/PDB (disabled defaults). The OPA ConfigMap checksum is embedded as a pod
annotation for rollout on policy changes. `serviceAccount` disables token automounting.

```bash
# NOT EXECUTED in this environment:
helm lint deploy/helm/m365-agent-gateway
helm template gateway deploy/helm/m365-agent-gateway --set image.repository=<registry>/m365-agent-gateway --set image.tag=0.1.0-alpha
helm upgrade --install gateway deploy/helm/m365-agent-gateway -n m365-gateway --create-namespace \
  --set image.repository=<registry>/m365-agent-gateway --set image.tag=0.1.0-alpha \
  --set existingSecret=m365-gateway-secrets \
  --set production.adminTenantIds[0]=<admin-tenant-guid> --set production.agentKeyMaxAgeDays=90 \
  --set production.keyRingCertificate.secretName=gateway-keyring \
  --set production.publicBaseUrl=https://gateway.example.com
```

Supply tenant-specific settings without committing them:

- Set `existingSecret` to a pre-created Secret whose keys are environment variable names (for
  example `Gateway__Admin__AllowBootstrapKey`, `Gateway__Admin__BootstrapKey`,
  `Gateway__Entra__GatewayAudience`, `Gateway__Entra__AllowedClientIds__0`, and
  `Gateway__ConnectionCredentials__<connectionId>__Kind`/`__ClientSecret`). The chart mounts it via
  `envFrom`.
- Or set `extraEnv` entries with `valueFrom.secretKeyRef` using Kubernetes `EnvVar` shape.
- `policy.engine` selects `Opa` (default when `opa.enabled=true`) or `BuiltIn` (default when the
  sidecar is disabled). Setting `policy.engine=Opa` with no reachable OPA fails closed/readiness.
  `extraEnv` entries are appended after chart defaults for additional settings.
- No Secret template is shipped; create secrets with your secret manager/External Secrets. Never
  put credentials in `values.yaml` or git.
- `persistence.existingClaim` lets you use a pre-provisioned PVC. `persistence.storageClass` selects
  a class for the generated PVC. Do not enable multiple replicas.
- The ingress is disabled by default. Terminate TLS at ingress/proxy; do not expose plain HTTP
  broadly. `networkPolicy.enabled=true` restricts OPA ingress to gateway pods (verify your CNI).
  Helm 3.19.0 `lint --strict` and offline `template` renders for default and alternate values pass
  in `verify-deploy.mjs`, and `values.schema.json` rejects multiple replicas or `:latest` tags.
  No Kubernetes API server/admission/CNI behavior was exercised.

**CI kind install test (AGW-OPS-002, not executed in this repository).** The `helm-kind-install` job in
`.github/workflows/ci.yml` installs the chart on a throwaway kind cluster using
[deploy/helm/ci/kind-values.yaml](deploy/helm/ci/kind-values.yaml): Production mode, a placeholder tenant GUID and
public origin, and a key ring generated inside the job and stored only in a Secret. It then probes `/health/ready`
and `/health/live` inside the gateway container. No run of that job exists for this repository state.
`verify-deploy.mjs` checks the job's action pins and that the rendered environment satisfies the Production
startup rules; it does not start the gateway.

**Egress restriction (AGW-OPS-008, opt-in).** `networkPolicy.egress.enabled=true` adds a NetworkPolicy that lets
gateway pods reach only DNS (`networkPolicy.egress.dns`), the OPA pods on TCP 8181 (when `opa.enabled`), and TCP
443 to `networkPolicy.egress.ipBlocks`. Set `ipBlocks` to the Microsoft Entra ID and Microsoft Graph ranges for your
cloud. The chart refuses to render without them and refuses `0.0.0.0/0` and `::/0`. Standard NetworkPolicy matches
addresses, not host names, so you must keep the ranges current with Microsoft's published endpoints. Add the approval
webhook, SIEM and other HTTPS destinations to `ipBlocks`, and non-HTTPS destinations such as an OTLP gRPC collector to
`networkPolicy.egress.extraRules`. Enforcement depends on a CNI that implements egress NetworkPolicy; no cluster was
used to test it. `verify-deploy.mjs` checks the rendered rules and both refusals offline.

## Reverse proxy and TLS (AGW-OPS-006)

Reference configurations: [deploy/reverse-proxy/nginx.conf.example](deploy/reverse-proxy/nginx.conf.example)
and [deploy/reverse-proxy/Caddyfile.example](deploy/reverse-proxy/Caddyfile.example). **Not executed:** nginx and
Caddy were not available in the authoring environment, so `nginx -t` and `caddy validate` were not run.
`scripts/verify-deploy.mjs` checks only static rules: TLS 1.2 and 1.3 only, HTTP redirected to HTTPS, forwarded
headers overwritten, only the gateway routes (`/mcp`, `/oauth/delegated/`, `/api/admin/`, `/admin/`) proxied,
`/health/*` and every other path returning 404, and `/mcp` responses unbuffered. Both files contain `REPLACE_*`
placeholders and no certificate material.

The proxy and the gateway must agree:

- `Gateway__PublicBaseUrl` is the public HTTPS origin (Helm: `production.publicBaseUrl`).
- `AllowedHosts` lists the exact public host name (Helm: `ingress.hosts`). Wildcards are refused in Production.
- `Gateway__Http__TrustedProxies__0...` lists the proxy's address or CIDR only (Helm: `http.trustedProxies`). Without
  it the gateway ignores `X-Forwarded-For` and `X-Forwarded-Proto`, so every client shares the proxy's rate-limit
  bucket and the HTTPS scheme is not recognised.
- Mode A callback: `https://<public-host>/oauth/delegated/callback`, registered on the gateway Entra app.
- Administrator routes are restricted to an administrator network in the example. This is an additional control;
  Entra administrator tokens still apply.

Kubernetes probes and Compose health checks reach the gateway directly, not through this proxy.

## Azure reference deployment (AGW-OPS-007)

[deploy/azure/](deploy/azure/) holds a reference for Azure Container Apps: a single-replica app with a user-assigned
managed identity, Key Vault for the key-ring password, Azure Files shares for `/data` and `keyring.pfx`, and a Log
Analytics workspace. **Not executed:** no Bicep compile, `az` command, what-if or deployment was run, and no Azure
resource exists for it. `verify-deploy.mjs` checks the structure, the Production settings, the secure defaults and the
absence of secret values. [deploy/azure/README.md](deploy/azure/README.md) lists the runbook and the open risks. The
main ones: SQLite on Azure Files is not validated, the Key Vault bypass for Container Apps is unverified, and the
registry `AcrPull` assignment is an operator step.

## Security alerts and dashboard (AGW-SEC-009, AGW-OBS-006)

[deploy/observability/](deploy/observability/) has six Prometheus alert rules (authentication-failure spikes, denial
spikes, policy deny bursts, approval-request surges, indeterminate writes) and a Grafana dashboard. They use only
instruments declared in `GatewayTelemetry.cs`, and they need `Gateway__Telemetry__OtlpEndpoint` set so the metrics
leave the gateway. The thresholds are starting points, not measured values. `gateway.approval.transitions` is recorded
by `ApprovalService`, but no alert uses it. **Not executed:** no Prometheus, Grafana or alert firing was tested. The
metric-name mapping from OpenTelemetry to Prometheus is an assumption; see the README there.

## First administrator access (important)

The bootstrap administrator is **off by default** in every environment (`Gateway:Admin:AllowBootstrapKey`
defaults to `false`). The Development configuration (`src/M365Gateway.Server/appsettings.Development.json`)
enables it for local work, which generates `data/dev-admin-key`. A configured bootstrap key is refused at
startup unless `AllowBootstrapKey=true`. Automatic retirement once an Entra administrator exists is not
implemented: after onboarding, remove the key, set `AllowBootstrapKey=false` and restart.

A fresh Production database is empty and **no Production seeding runs**. Initial onboarding paths:

1. **Entra administrator onboarding (preferred):** configure `Gateway__Entra__AllowedTenants__0`
   with the operator tenant GUID, `Gateway__Entra__AllowedClientIds__0` with the administrator
   calling client ID, `Gateway__Entra__GatewayAudience`, and the `Gateway.Administrator` app role /
   assignment. Deploy without a bootstrap key. A validated administrator token can then register
   the first Graph connection through the API/console. Allowed tenants alone do not authenticate
   non-admin users or agents; OBO still requires a unique active agent bound to an active Graph
   connection. Remove the tenant from the onboarding allowlist later if desired.
2. **Explicit bootstrap onboarding (fallback / break-glass):** if Entra admin tokens cannot be
   configured yet, set a high-entropy `Gateway__Admin__BootstrapKey` and
   `Gateway__Admin__AllowBootstrapKey=true` for the initial deployment, sign in at `/admin/`,
   create the Graph connection(s) and policy/agent records, configure and verify Entra admin
   access, then remove the bootstrap key, set `AllowBootstrapKey=false`, and restart. Security
   findings flag an active bootstrap admin in Production as high severity; do not leave it on.

Never use the Development generated key file in a shared/production deployment. `appsettings.json`
defaults `AllowBootstrapKey=false`, so an accidentally configured bootstrap key without the explicit
flag fails startup closed. A Production bootstrap admin that is enabled is reported as a high-severity
security finding until it is removed.

## Required configuration

Environment variables use double underscores for configuration sections. See
[.env.example](.env.example) for the complete annotated template and
[docs/OPERATIONS.md](docs/OPERATIONS.md) for the runbook.

### Required in Production

With `ASPNETCORE_ENVIRONMENT=Production` the gateway refuses to start until all three are set and the
other Production rules below pass. Startup validates all configuration at once (`GatewayConfigurationValidator`)
and the error lists every problem, naming each setting and its fix. Messages never include secret values.

| Protection | Setting | Helm value |
|---|---|---|
| HTTPS public origin | `Gateway__PublicBaseUrl` | `production.publicBaseUrl` |
| Pinned administrator tenant (GUIDs only) | `Gateway__Entra__AdminTenantIds__0` | `production.adminTenantIds` |
| Encrypted key ring | `Gateway__DataProtection__CertificatePath`, `Gateway__DataProtection__CertificatePassword` | `production.keyRingCertificate.secretName` |
| Agent key expiry | `Gateway__AgentKeys__MaxAgeDays` (1-3650) | `production.agentKeyMaxAgeDays` |

Startup also checks these Production rules:

- `Gateway__PublicBaseUrl` is an absolute HTTPS origin, for example `https://gateway.example.com`. It is
  not set by the shipped Dockerfile, Compose file or Helm chart, so set it yourself (Helm: `extraEnv` or
  `existingSecret`).
- `Gateway__DeploymentMode` is not `LocalDeveloper` or `Demo`. Those modes seed synthetic tenant data and
  a mock connection. Use `SingleNode`, `DockerSingleNode` or `KubernetesSingleNode`.
- When `Gateway__DelegatedOAuth__Enabled=true`, `Gateway__DelegatedOAuth__RedirectUri` is an HTTPS URL.
- A configured `Gateway__Admin__BootstrapKey` needs `Gateway__Admin__AllowBootstrapKey=true`. An enabled
  bootstrap key stays reported as a high-severity finding.

Before upgrading an existing Production deployment:

1. **Pin the right tenant.** Administrators, approvers, auditors and operators from any other tenant
   lose access. The tenant does not need a Graph connection.
2. **Check key ages.** Agent keys already older than the limit return `401` as soon as the gateway
   restarts. Rotate them first, or start with a limit longer than the oldest key.
3. **Create and back up the certificate.** Without it, the encrypted key ring cannot be read and
   pending approvals and Mode A sessions are lost. Existing keys are not re-encrypted.
4. **Set the public origin and deployment mode.** A Production run that leaves `Gateway__PublicBaseUrl`
   as `http://localhost:5080`, or `Gateway__DeploymentMode` at its `LocalDeveloper` default, now refuses
   to start. Set both as described above before restarting.

For evaluation you can create a self-signed certificate. Compose reads it from
`secrets/keyring/keyring.pfx` (git-ignored), which must be readable by UID 1654:

```bash
mkdir -p secrets/keyring
openssl req -x509 -newkey rsa:3072 -nodes -days 365 -subj "/CN=m365-gateway-keyring" -keyout secrets/keyring/key.pem -out secrets/keyring/cert.pem
openssl pkcs12 -export -inkey secrets/keyring/key.pem -in secrets/keyring/cert.pem -out secrets/keyring/keyring.pfx
```

For Helm, store the file and its password in a Secret:

```bash
kubectl -n m365-gateway create secret generic gateway-keyring --from-file=keyring.pfx=secrets/keyring/keyring.pfx --from-literal=password=<password>
```

Startup also refuses an expired certificate, so plan its renewal.

### Settings

- **Graceful shutdown (AGW-FND-003):** `Gateway__Shutdown__DrainSeconds` (default 20, 1 to 60) is how long in-flight
  tool calls may run after the gateway starts refusing new ones. `Gateway__Shutdown__ForceStopGraceSeconds` (default 10,
  1 to 30) is the time cancelled calls get to record their outcome. The host waits at most the sum plus 10 seconds.
  Compose sets `stop_grace_period: 60s` and the Helm chart sets `terminationGracePeriodSeconds: 60`; keep the runtime's
  grace period at least as long as that budget. See [OPERATIONS.md](docs/OPERATIONS.md#graceful-shutdown-agw-fnd-003).
- **Audit checkpoints and retention (AGW-OBS-002, AGW-OBS-004):** `Gateway:Audit:Checkpoints:*` is on by default. `SigningKeyFile` is optional: it names a file that holds a base64 key of at least 32 bytes, mounted from a secret; the gateway refuses to start when that file cannot be read or the key is too short. `Gateway:Audit:Retention:*` is off by default. When `Enabled` is true, `ArchiveDirectory` is required: an absolute path on persistent storage that is backed up with the database, because the state backup covers only the database and the keyring. The Helm chart and Compose file do not mount an archive directory; add a volume when you enable retention. See [OPERATIONS.md](docs/OPERATIONS.md#audit-checkpoints-and-retention-agw-obs-002-agw-obs-004).
- **Agent assertions (AGW-AUTH-006):** `Gateway:AgentAssertions:Audience` is empty by default, which refuses every assertion. Set it to the exact `aud` value agents sign for. `MaxLifetimeSeconds` (300) and `ClockSkewSeconds` (60) are capped by validation. Agents opt in one at a time with `PUT /api/admin/agents/{id}/assertion-keys` (see [API.md](docs/API.md)). Mutual TLS (client certificates) is not implemented: the reverse proxy terminates TLS, and the gateway trusts only the forwarded address and scheme from `TrustedProxies`, so a client certificate never reaches it.
- **File text and sensitivity labels (AGW-SPO-007):** `Gateway:FileText:SensitivityLabels:Enforce` is `true` by default. When it is on, a file whose label cannot be determined is refused, and so is a file that carries a label listed in `Gateway:FileText:SensitivityLabels:BlockedLabelIds`; the entries must be label GUIDs and startup fails otherwise. No tool reads the label check yet; the file-text tool that uses it is documented with AGW-SPO-005. `Gateway:FileText:Enabled` (off), `MaxBytes` (262144, up to 1048576) and `MaxCharacters` (32768, up to 65536) are validated at startup.
- **SIEM streaming (AGW-OBS-003):** off by default. `Gateway:AuditSiem:Enabled`, `Url` (an HTTPS OTLP/HTTP logs endpoint on a public host unless `AllowPrivateAddresses` is set), `BearerToken` (from a secret store), `TimeoutSeconds`, `BatchSize` and `PollSeconds`. Delivery is at least once and resumes from a persisted cursor; see [OPERATIONS.md](docs/OPERATIONS.md#streaming-audit-events-to-a-siem-agw-obs-003).
- **Two-person review of policy changes (AGW-POL-004):** `Gateway__Policy__TwoPersonReview=true` holds policy creates, policy updates and agent moves between policies until a different administrator approves them. Default `false`, read at startup. See [API.md](docs/API.md#two-person-review-of-policy-changes-agw-pol-004).
- **Data Protection key ring (certificate encryption is required in Production):**
  `Gateway__DataProtection__CertificatePath` (PKCS#12 with private key; absolute or content-root
  relative), `Gateway__DataProtection__CertificatePassword`, and
  `Gateway__DataProtection__RequireEncryptedKeyRing=true` to enforce the certificate outside
  Production too. Without these the persisted key ring is unencrypted; protect the data volume and
  backups independently or configure certificate encryption. The PFX/password are secret inputs.
  On Unix-like hosts the gateway applies owner-only `0700` only when it creates the data
  directory (warns if refused). A pre-created directory keeps its mode (startup warns on Unix if
  group/other access is present or inspection fails), so verify/restrict it;
  on Windows restrict the data directory ACL and protect PFX/password and database
  backups with OS controls. On Linux/Windows the PKCS#12 private key loads with ephemeral storage
  flags rather than being imported into an OS key store; macOS uses its platform-supported default
  key set, so secure the service account and key material there. Enabling encryption does not
  re-encrypt existing key-ring items; plan clearance/rotation of old token caches before retiring
  the previous key.
- **Interactive delegated user allowlist (optional, disabled by default):**
  `Gateway__DelegatedOAuth__AllowedUserObjectIds__0`, `__1`, etc. contain GUID Entra user object IDs
  permitted to complete Mode A authorization. Empty allows any validated user in the connected
  tenant. Invalid GUIDs fail startup. A disallowed callback returns `400`, issues no session/token
  and audits `delegated.authorization_failed` / `delegated_user_not_allowed`. This is a global
  allowlist. Per-agent lists are set on each agent (`allowedUserObjectIds`). Optional
  `Gateway__DelegatedOAuth__RequireAgentUserAssignment=true` (default `false`, so existing deployments keep working)
  refuses every Mode A agent with an empty per-agent list: sign-in, callbacks and existing sessions are refused.
  Mode B/OBO is unaffected. Existing sessions are
  re-checked on MCP authentication after configuration restart, so tightening the list immediately
  makes removed users' unexpired sessions return `401`. Production security
  overview reports medium `delegated_user_allowlist_disabled` while Mode A is enabled and this
  list is empty.
- **Outbound email recipient allowlist (optional, disabled by default):**
  `Gateway__Email__AllowedRecipientDomains__0`, `__1`, etc. list exact lowercase ASCII domain names
  (valid labels, no whitespace, scheme, `@`, leading/trailing dot or uppercase; invalid entries fail
  startup). When nonempty, `m365_send_email` is denied before rate-limit consumption or approval
  creation with `denied` / `recipient_domain_not_allowed` (category `policy`) if any `to` recipient's
  domain is not an exact case-insensitive match (subdomains must be listed separately). This is a
  global gateway guard for the email send tool only; it is not part of the BuiltIn/OPA policy
  document or parity matrix and does not inspect any other future tool that could send externally.
  The check runs before approval lookup, so a pending or already-approved binding for a disallowed
  recipient cannot execute or be consumed and remains unchanged.
  Malformed recipient values (missing/non-string/empty arrays, whitespace/control characters, multiple
  `@`, empty local/domain, leading or trailing domain dot) fail closed when the allowlist is active.
- **Rate-limit retry metadata:** per-agent/per-category fixed-window limits are configured in
  policy documents. The tool error's `retryAfterSeconds` is the computed time remaining in the
  current UTC minute (and delegated OAuth rate-limited responses set the HTTP `Retry-After`
  header from the same limiter). There is no static `Gateway:RateLimit:RetryAfterSeconds` knob.
  Optional `Gateway__Concurrency__MaxInFlightPerAgent` (default `0` disabled, `0..1000`) bounds
  concurrent MCP tool requests per agent in this process. Excess calls fail fast with MCP
  `rate_limited` / `agent_concurrency_limited` and error detail `retryAfterSeconds=1` (no HTTP
  header); distinct agents have independent gates. Both limiters are process-local and do not
  coordinate across replicas; automatic downstream Graph Retry-After backoff is not implemented.
  The default `appsettings.json` exposes these optional settings at their disabled/empty defaults so
  operators can discover them; Helm supplies overrides through `env`/`extraEnv`/`existingSecret`.
  In Production `/api/admin/security` reports low `agent_concurrency_limit_disabled` while
  `MaxInFlightPerAgent=0`.

- **Agent key lifetime (required in Production, `0` disables it elsewhere):** `Gateway__AgentKeys__MaxAgeDays=30`
  enforces a global maximum age for local `m365agt_` keys; expiry is measured from rotation or
  creation, rotation resets the clock, and `0..3650` is accepted. Entra/OBO/delegated tokens are
  governed by their own lifetimes. Optional `Gateway__AgentKeys__AllowedSourceCidrs__0...` restricts
  local agent keys by IPv4/IPv6 address or CIDR through the trusted-proxy-aware source resolver;
  invalid entries fail startup. Each agent key also has its own expiry (`keyLifetimeDays` when created or rotated, default 90, capped by
  `MaxAgeDays`); per-agent CIDRs are not implemented.
- **Host filtering:** `AllowedHosts` defaults to `localhost;127.0.0.1;[::1]`; unlisted `Host`
  headers receive `400`. Compose forwards an `AllowedHosts` override from `.env` (default loopback).
  The Helm chart appends configured `ingress.hosts` to the loopback list and sets probe Host headers
  to `localhost`. Add every public hostname when serving behind a reverse proxy; never use `*`.
  In Production, startup refuses an empty `AllowedHosts` or any `*` entry, so deployments must
  enumerate exact names.
  Browser-originated `/mcp` requests additionally require `Origin` to match the request origin or
  configured canonical `Gateway:PublicBaseUrl` origin; foreign or opaque `null` origins receive
  `403`. Non-browser MCP clients omit `Origin`.
- **Storage:** `Gateway__DataDirectory=/data` (or mount that path) and optionally
  `ConnectionStrings__Gateway`. Back up SQLite + `<DataDirectory>/keys` together. The per-agent call budget counters (AGW-AGT-005) are kept in the same SQLite file, so a restore restores them too. The migrations `AddAgentCallQuotas` and `AddApprovalReconciliation` only add nullable columns and a counter table and rewrite no existing rows. Startup applies
  versioned EF Core migrations and enables SQLite WAL; the generated default connection string
  sets a 30s busy timeout and foreign keys. Single replica only. No migration rollback automation
  exists; rehearse upgrades/restores on a copy first. Databases from pre-migration alpha builds
  (`EnsureCreated`, no migration history) must be recreated from configuration or manually
  baselined; do not point an old database at a new build without review.
- **Approval notifications (AGW-APR-004, off by default):** `Gateway__ApprovalWebhook__Enabled=true` with
  `Gateway__ApprovalWebhook__Url` (public HTTPS), `Gateway__ApprovalWebhook__Secret` (at least 32 characters, from your
  secret store), and optionally `__Format` (`generic` or `teamsWorkflow`), `__TimeoutSeconds`, `__MaxAttempts`,
  `__QueueCapacity`. `__AllowPrivateAddresses=true` is needed only for a trusted internal receiver. Requires outbound HTTPS
  from the gateway to that receiver; no HTTP proxy is used. No database migration is involved. Queued notifications are not
  persisted. See [API.md](docs/API.md#approval-webhook-notifications-agw-apr-004).
- **Policy:** `Gateway__Policy__Engine=BuiltIn` (no external dependency) or `Opa` with
  `Gateway__Policy__OpaBaseUrl`, `OpaDecisionPath`, `OpaTimeoutMilliseconds`. OPA failure denies.
- **Entra:** `Gateway__Entra__GatewayAudience` (optional exact `Gateway__Entra__GatewayAudienceAliases__0...`), `Gateway__Entra__AllowedClientIds__0...`,
  `Gateway__Entra__AllowedTenants__0...` (onboarding only while no active connection),
  `Gateway__Entra__AdminTenantIds__0...` (tenant pin for role-bearing admin tokens; required in Production),
  `Gateway__Entra__ApiScope` (default `access_as_user`), `AuthorityHost` (HTTPS in production).
- **MCP OAuth protected-resource metadata (optional, disabled by default):**
  `Gateway__McpOAuthMetadata__Enabled=true` with canonical
  `Gateway__PublicBaseUrl=https://gateway.example.com` (HTTPS required; loopback HTTP only in
  Development). Publishes `/.well-known/oauth-protected-resource/mcp` and advertises its URL in
  `/mcp` `401` challenges. It does not add DPoP, dynamic client registration, resource-indicator
  binding or a live client OAuth flow.
- **Graph credentials:** `Gateway__ConnectionCredentials__<connectionId>__Kind` plus matching
  value. Kinds: `ClientSecret`, `ClientCertificate`, `ClientAssertionFile`, `ManagedIdentity`
  (managed identity supported for Application connections only; OBO requires an MSAL client
  credential). Keep credential out of the database/admin UI. To rotate a client secret or certificate, update
  the configured value or file; the next token request uses it, without a restart (AGW-AUTH-009). A changed
  credential that cannot be read fails the request and is not replaced by the previous one.
- **Mode A interactive delegated OAuth (optional, disabled by default):**
  `Gateway__DelegatedOAuth__Enabled=true` with exact
  `Gateway__DelegatedOAuth__RedirectUri=https://<gateway-host>/oauth/delegated/callback` (HTTPS
  outside local Development), optional `SessionTtlMinutes` (5–1440, default 480) and
  `AuthorizationRequestTtlMinutes` (1–30, default 10). Register that URI on the gateway API app;
  supply its client secret/certificate/assertion under
  `Gateway__ConnectionCredentials__<connectionId>__*` (managed identity is rejected for user
  sign-in). Add ingress rate limits for `/oauth/delegated/*` in addition to the gateway's
  in-process 30/minute/IP limiter. Helm exposes these as `delegatedOAuth.*`; the schema rejects
  non-HTTPS callbacks. Behind ingress, set `Gateway__Http__TrustedProxies__0...` (IPs/CIDRs; Helm
  `http.trustedProxies`) to the ingress peer range so X-Forwarded-For client attribution works;
  leave empty when clients connect directly. See
  [AUTHENTICATION.md](AUTHENTICATION.md#mode-a-interactive-delegated-oauth-opt-in).
- **Agent keys:** generated via admin API and shown once; deliver to MCP clients over a secure
  channel. There is no bulk agent provisioning CLI yet.
- **Telemetry:** optional `Gateway__Telemetry__OtlpEndpoint`; logs are JSON console.

## Microsoft Entra setup checklist

Not executed in this repository; complete in your tenant and record evidence:

1. Register the gateway API app; expose scope `access_as_user`; record its client ID and set
   `Gateway:Entra:GatewayAudience` to the exact `aud` Entra issues (for a v2 API app in the
   2026-12-19 live run this was the client-ID GUID, not `api://<client-id>`; v1/custom audiences
   can differ). Decode a test token to confirm `aud`.
2. Register each calling client application allowed to obtain user tokens; add its client ID to
   `AllowedClientIds`. Grant delegated permission to the gateway scope and configure pre-consent
   where needed.
3. Define an app role `Gateway.Administrator` on the gateway API app and assign it to dedicated
   administrator identities. For least privilege also define fixed exact roles `Gateway.Approver`
   and/or `Gateway.Auditor`. Approvers can list approvals, view decrypted approval detail and
   approve/reject, but cannot create/update policies, rotate keys or read security/audit/settings
   views. Auditors can read/export/verify audit metadata and list approval metadata, but cannot
   open decrypted approval arguments, decide approvals or mutate state. A token holding multiple
   scoped roles uses administrator > approver > auditor priority. Roles are exact (no wildcard or
   prefix); `AdminTenantIds` pinning applies to all three. The admin role name defaults to
   `Gateway.Administrator` and can be customized with `Gateway__Admin__AdministratorRole`; custom
   administrator tokens are canonicalized internally, and blank, padded or case-variant reserved
   names (`Gateway.Agent`, `Gateway.Auditor`, `Gateway.Approver`) fail startup. The approver and
   auditor roles are fixed exact names.
4. For each Graph OBO connection: configure gateway client credential out of band; add delegated
   Microsoft Graph permissions required by the tools the agent will use and grant tenant/user
   consent; create the agent with `entraClientId` = calling client app's client ID (unique).
5. For Application connections: create/assign Microsoft Graph **application** roles required by
   the four app-capable read tools; credential via client secret/certificate/assertion/managed
   identity. Writes are not supported app-only.
6. For opt-in Mode A: register the exact `https://<gateway>/oauth/delegated/callback` redirect URI
   on the gateway API app, configure its client credential and delegated Graph permissions
   (`openid profile offline_access` plus tool scopes), then create a `Delegated` Graph connection
   while OAuth is enabled. Test MFA/Conditional Access, consent denial/partial consent, refresh,
   gateway revoke and expiry in a non-production tenant before real data.
7. Verify with read-only calls in a non-production tenant first, inspect audit/approval records, and
   record the live validation in your own change log. This repository's scorecard does not claim it.

### Lookup tool permissions (AGW-GRAPH-006, AGW-TMO-004)

The three lookup tools use these delegated Microsoft Graph permissions. None is an application permission. An
agent requests a scope only when it is assigned the tool that needs it, so agents without a lookup tool request
no new scope and existing Application roles do not change.

| Delegated permission | Tool | Graph request | Delegated admin consent | Evidence |
|---|---|---|---|---|
| `User.ReadBasic.All` | `m365_find_people` | `GET /users` with `$search` on `displayName` | No (repository research; not re-verified on the permissions reference this session) | `docs/research/MICROSOFT_PERMISSIONS.md`; Microsoft Learn `user-list` lists it as least delegated permission |
| `Team.ReadBasic.All` | `m365_list_joined_teams` | `GET /me/joinedTeams` | No (repository research; not re-verified this session) | Microsoft Learn `user-list-joinedteams`; no OData query options |
| `Channel.ReadBasic.All` | `m365_list_team_channels` | `GET /teams/{team-id}/channels` with `$select` | No (Microsoft Learn permissions reference, checked this session) | Microsoft Learn `channel-list`; `$filter` and `$select` only |

Tenant or user consent for a new scope must exist before an agent is assigned the tool. The gateway does not
test that consent live; treat the scope as unverified until a non-production tenant run confirms it.

### Planner task permission (AGW-GRAPH-007)

`m365_list_planner_tasks` uses one delegated permission and no application permission. An agent requests `Tasks.Read` only when it is assigned this tool.

| Delegated permission | Tool | Graph request | Delegated admin consent | Evidence |
|---|---|---|---|---|
| `Tasks.Read` | `m365_list_planner_tasks` | `GET /me/planner/tasks`, no query options | No (repository research in `docs/research/MICROSOFT_PERMISSIONS.md`; not re-checked on the permissions reference this session) | Microsoft Learn `planneruser-list-tasks`: least privileged delegated `Tasks.Read`; higher delegated `Group.Read.All`, `Group.ReadWrite.All`, `Tasks.ReadWrite` are not requested |

Tenant or user consent for `Tasks.Read` must exist before an agent is assigned the tool. The gateway does not test that consent live.

### SharePoint list permissions (AGW-SPO-004)

`m365_list_sharepoint_lists` and `m365_list_sharepoint_list_items` each use one delegated permission and no application permission. An agent requests `Sites.Read.All` only when it is assigned one of these tools.

| Delegated permission | Tool | Graph request | Delegated admin consent | Evidence |
|---|---|---|---|---|
| `Sites.Read.All` | `m365_list_sharepoint_lists` | `GET /sites/{site-id}/lists` | Not re-checked this session (the permissions reference page was not read in full) | Microsoft Learn `list-list`: delegated `Sites.Read.All`, higher `Sites.ReadWrite.All` |
| `Sites.Read.All` | `m365_list_sharepoint_list_items` | `GET /sites/{site-id}/lists/{list-id}/items` | Not re-checked this session | Microsoft Learn `listitem-list`: delegated `Sites.Read.All`, higher `Sites.ReadWrite.All` |

Neither tool offers application mode, and neither declares `Sites.Selected` support. Learn's `Sites.Selected` overview introduces list-level selected permissions, but the permission tables for these two endpoints do not list them. Tenant or user consent for `Sites.Read.All` must exist before an agent is assigned either tool. The gateway does not test that consent live.

### Scheduling permissions (AGW-TMO-005)

Each scheduling tool uses one delegated permission and no application permission. An agent requests the permission only when it is assigned the tool.

| Delegated permission | Tool | Graph request | Delegated admin consent | Evidence |
|---|---|---|---|---|
| `Calendars.ReadBasic` | `m365_get_free_busy` | `POST /me/calendar/getSchedule` | No (Microsoft Learn permissions reference) | Microsoft Learn `calendar-getschedule`: least privileged delegated `Calendars.ReadBasic`; higher `Calendars.Read`, `Calendars.ReadWrite` |
| `Calendars.Read.Shared` | `m365_suggest_meeting_times` | `POST /me/findMeetingTimes` | No (Microsoft Learn permissions reference) | Microsoft Learn `user-findmeetingtimes`: least privileged delegated `Calendars.Read.Shared`; higher `Calendars.ReadWrite.Shared`; application permission not supported; personal Microsoft accounts not supported |

`Calendars.Read.Shared` reads events in every calendar the user can access, including delegate and shared calendars, so it is wider than `Calendars.ReadBasic`. Tenant or user consent for each permission must exist before an agent is assigned the tool. The gateway does not test that consent live.

### Meeting creation permission (AGW-TMO-006)

`m365_create_meeting` uses one delegated permission and no application permission. It is assigned to no existing agent or policy, so the permission is requested only for an agent an administrator assigns the tool to.

| Delegated permission | Tool | Graph request | Delegated admin consent | Evidence |
|---|---|---|---|---|
| `Calendars.ReadWrite` | `m365_create_meeting` | `POST /me/events` | Not confirmed from the pages read | Microsoft Learn `user-post-events`: permission table lists `Calendars.ReadWrite` as the only permission for delegated work or school accounts, delegated personal Microsoft accounts and application; the page states that creating an event with attendees makes the server send invitations to all attendees |

`Calendars.ReadWrite` is wider than the read permissions the scheduling tools use. It lets the signed-in user's calendar be changed, so each call is approval-gated, and attendees are subject to the global recipient allowlist. Tenant or user consent for `Calendars.ReadWrite` must exist before an agent is assigned the tool. The gateway does not test that consent live.

### Planner task permission (AGW-GRAPH-008)

`m365_create_planner_task` uses one delegated permission and no application permission. It is assigned to no existing agent or policy, so the permission is requested only for an agent an administrator assigns the tool to.

| Delegated permission | Tool | Graph request | Delegated admin consent | Evidence |
|---|---|---|---|---|
| `Tasks.ReadWrite` | `m365_create_planner_task` | `POST /planner/tasks` | Not confirmed from the pages read | Microsoft Learn `planner-post-tasks`: least privileged delegated permission `Tasks.ReadWrite`; higher privileged `Group.ReadWrite.All`; personal Microsoft accounts not supported; application least privileged `Tasks.ReadWrite.All` |

The gateway requests only `Tasks.ReadWrite`. It does not request `Group.ReadWrite.All`, which Learn lists as a higher privilege. Whether a plan the user can see needs group membership or further access is not confirmed from the pages read, so it must be tested in a tenant before an agent is assigned the tool.

### Group membership permission (AGW-GRAPH-009)

`m365_list_my_groups` uses one delegated permission and no application permission. It is assigned to no existing agent or policy, so the permission is requested only for an agent an administrator assigns the tool to.

| Delegated permission | Tool | Graph request | Delegated admin consent | Evidence |
|---|---|---|---|---|
| `GroupMember.Read.All` | `m365_list_my_groups` | `GET /me/memberOf` | Not confirmed from the pages read | Microsoft Learn `user-list-memberof`: least privileged delegated permission `User.Read`; higher privileged `Directory.Read.All`, `Directory.ReadWrite.All` and `GroupMember.Read.All`; application permissions not supported. Microsoft Learn `permissions-overview`: when an app lacks permission to read an object type, `memberOf` returns only `@odata.type` and `id`; `GroupMember.Read.All` is named there as the least privileged permission for basic group properties |

The gateway requests `GroupMember.Read.All` rather than the least privileged `User.Read`, so that group names are returned where Graph allows them. This is an inference from the limited-information rule and is not verified live. The permissions reference page was not retrieved in full, so the scope of `GroupMember.Read.All` is not described here. Tenant or user consent for `GroupMember.Read.All` must exist before an agent is assigned the tool. The gateway does not test that consent live.

### File text permissions (AGW-SPO-005)

`m365_read_file_text` uses two delegated permissions and no application permission. It is off unless
`Gateway:FileText:Enabled` is true, and it is assigned to no existing agent or policy.

| Delegated permission | Tool | Graph request | Evidence |
|---|---|---|---|
| `Files.Read` | `m365_read_file_text` | `GET /drives/{drive-id}/items/{item-id}` and `GET .../content` | Microsoft Learn `driveitem-get-content`: least privileged delegated work or school `Files.Read`, delegated personal `Files.Read`, application `Files.Read.All` |
| `Files.Read.All` | `m365_read_file_text` | `POST .../extractSensitivityLabels` | Microsoft Learn `driveitem-extractsensitivitylabels`: least privileged delegated work or school `Files.Read.All`; delegated personal Microsoft account not supported; application `Files.Read.All`; not supported for SharePoint Embedded |

The tool requests `Files.Read.All` because the label check needs it. That permission lets the delegated session read every
file the user can open, not only the file a caller names, so assign the tool only where that is intended. Whether a tenant
administrator must consent to `Files.Read.All` was not checked and is not tested live. A personal Microsoft account cannot
use the label check, so with enforcement on, the tool refuses those reads. Learn does not list `Sites.Selected` for these
two operations, so the tool is refused on connections that use it.

### File upload permissions (AGW-SPO-006)

`m365_upload_text_file` uses one delegated permission and no application permission. It is off unless
`Gateway:FileWrite:Enabled` is true, and it is assigned to no existing agent or policy.

| Delegated permission | Tool | Graph request | Evidence |
|---|---|---|---|
| `Files.ReadWrite` | `m365_upload_text_file` | `POST .../items/{parent-id}:/{name}:/createUploadSession`, then `PUT` to the returned upload URL | Microsoft Learn `driveitem-createuploadsession`: least privileged delegated work or school `Files.ReadWrite`, delegated personal `Files.ReadWrite`, application `Sites.ReadWrite.All`; Microsoft Learn `driveitem-put-content`: least privileged delegated `Files.ReadWrite`, application `Files.ReadWrite.All` |

The session is created with `conflictBehavior` set to `fail`, so an existing file is not replaced or renamed. The upload URL
is requested without the bearer token. Its host must end in `.sharepoint.com` or `.1drv.com`, the same inferred suffixes
used for file reads. Learn does not list those hosts, so this is not verified live. The gateway does not check the sensitivity
label of the destination folder. `Files.ReadWrite` lets the delegated session write to any file the user can edit, not only
the folder a caller names, so assign the tool only where that is intended. Whether a tenant administrator must consent to it
was not checked and is not tested live.

### Mail body permissions (AGW-TMO-007)

`m365_read_mail_body` uses one delegated permission and no application permission. It is off unless
`Gateway:MailBody:Enabled` is true, and it is assigned to no existing agent or policy.

| Delegated permission | Tool | Graph request | Evidence |
|---|---|---|---|
| `Mail.ReadBasic` | `m365_read_mail_body` | `GET /me/messages/{id}?$select=id,body` with `Prefer: outlook.body-content-type="text"` | Microsoft Learn `message-get`: delegated `Mail.ReadBasic` is the least privileged work or school and personal permission, `Mail.Read` is higher; application `Mail.ReadBasic.All`. The page's own example returns the body with `contentType` `text` under that header. |

Not verified: Learn's permissions reference page was not read to its Mail section, so whether `Mail.ReadBasic` returns the
message body, rather than only basic properties, is not confirmed. If a tenant returns no text body, the tool refuses with
`body_not_plain_text` and does not request a broader permission. `Mail.Read` is the next permission to evaluate. Whether a
tenant administrator must consent to `Mail.ReadBasic` was not checked and is not tested live. The delegated session can read
the body of any message the user can open, not only the one a caller names, so assign the tool only where that is intended.

## Validation boundaries and hardening before real use

- Static checks: run `node scripts/verify-deploy.mjs` (after `pnpm --dir apps/admin-console install
  --frozen-lockfile`); it validates YAML/JSON syntax, Dockerfile stages/users/healthcheck, Compose
  safeguards, Helm helper/policy consistency, Helm 3.19.0 lint/template/schema rendering, client
  config examples, workflow permissions, and no literal credentials. It cannot prove the Docker
  image builds, Compose starts, or a pod runs on Kubernetes.
- After deployment in your environment, verify: `/health/ready`; `/admin/` loads over HTTPS; CSP and
  security headers present at the external ingress; admin/agent credential separation (agent key
  gets 403 on admin API); tool call through a real MCP client; approval pause + retry; audit chain
  verification; backup/restore; logs contain no bearer tokens/arguments; OPA failure denies.
- Production hardening not implemented: migration rollback/upgrade rehearsals, HA/multi-replica coordination, WORM audit
  sink, secret manager plugin, automated certificate rotation, ingress/TLS templates, SBOM/signing,
  automated backup, container runtime validation.
