# Deployment

> **Runtime not verified here.** Docker, Docker Compose, Helm, Kubernetes, and `az` were not
> available in the authoring environment. The assets below are **statically validated** by
> `node scripts/verify-deploy.mjs`; no image was built, no container was started, and no chart was
> rendered/installed. Treat the commands as operator instructions to validate in your environment,
> not as a tested deployment claim. The gateway is **not production-ready** in this alpha.

## Supported topology in this slice

The alpha is designed for a **single-node** topology only; horizontal scaling is not supported.

One gateway process/replica, one node-local SQLite database and Data Protection key ring on a
persistent volume (`/data`), optional local OPA sidecar/process, HTTPS terminated by an external
reverse proxy/ingress. Replicas > 1, external PostgreSQL/Redis, HA, autoscaling, and multi-region
are **not implemented** (see [ROADMAP.md](ROADMAP.md)). The provided Compose file and Helm chart
therefore pin one replica and `Recreate` strategy.

## Runtime image

`Dockerfile` is a multi-stage build:

1. `node:22-bookworm-slim` installs admin-console dependencies from the lockfile and runs
   `pnpm build`.
2. `mcr.microsoft.com/dotnet/sdk:10.0` restores/publishes `M365Gateway.Server` in Release with the
   admin UI copied into its web root.
3. `mcr.microsoft.com/dotnet/aspnet:10.0` runs as the built-in non-root `$APP_UID` (1654), with
   `/data` owned by that user, `readOnlyRootFilesystem` support, `/tmp` tmpfs, healthcheck against
   `/health/ready` on port 8080, and `Gateway__DataDirectory=/data`.

Base tags are major-version pinned (`node:22`, `dotnet:10.0`) for readability; pin by digest for
reproducible production builds. The runtime adds `curl` in the image for the healthcheck. The
image contains no credentials, `.env`, source database, OPA binary, or admin-console node_modules.

## Docker Compose (local evaluation)

Files: [deploy/docker-compose.yml](deploy/docker-compose.yml). Services: `gateway` (port published
only on `127.0.0.1:8080`) and `opa` (not published; local policy sidecar loaded with
`policies/rego/gateway.rego`). Persistent volume `gateway-data` mounts at `/data`.

```bash
cp .env.example .env            # git-ignored; fill placeholders, never commit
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
  --set existingSecret=m365-gateway-secrets
```

Supply tenant-specific settings without committing them:

- Set `existingSecret` to a pre-created Secret whose keys are environment variable names (for
  example `Gateway__Admin__AllowBootstrapKey`, `Gateway__Admin__BootstrapKey`,
  `Gateway__Entra__GatewayAudience`, `Gateway__Entra__AllowedClientIds__0`, and
  `Gateway__ConnectionCredentials__<connectionId>__Kind`/`__ClientSecret`). The chart mounts it via
  `envFrom`.
- Or set `extraEnv` entries with `valueFrom.secretKeyRef` using Kubernetes `EnvVar` shape.
- `extraEnv` entries are appended after chart defaults, so `Gateway__Policy__Engine`/OPA URL can be
  overridden, but ensure OPA remains reachable or switch engine deliberately.
- No Secret template is shipped; create secrets with your secret manager/External Secrets. Never
  put credentials in `values.yaml` or git.
- `persistence.existingClaim` lets you use a pre-provisioned PVC. `persistence.storageClass` selects
  a class for the generated PVC. Do not enable multiple replicas.
- The ingress is disabled by default. Terminate TLS at ingress/proxy; do not expose plain HTTP
  broadly. `networkPolicy.enabled=true` restricts OPA ingress to gateway pods (verify your CNI).
  The chart has not been rendered with Helm; template syntax/helpers/policy equality are statically
  checked only.

## First administrator access (important)

A fresh Production database is empty and **no Production seeding runs**. Entra administrator tokens
only validate when an active Graph connection tenant exists, and connections are created through the
admin API. Therefore initial onboarding requires one of:

1. **Explicit bootstrap onboarding (documented path):** set a high-entropy
   `Gateway__Admin__BootstrapKey` and `Gateway__Admin__AllowBootstrapKey=true` for the initial
   deployment, sign in at `/admin/`, create the Graph connection(s) and policy/agent records,
   configure Entra admin access, verify an Entra admin token works, then remove the bootstrap key
   and set `AllowBootstrapKey=false` and restart. Security findings flag an active bootstrap admin
   in Production as high severity; do not leave it enabled.
2. **Pre-provisioned database** created by an operator-controlled bootstrap/migration procedure
   (not automated in this alpha) that already contains an active Graph connection so Entra admin
   validation can succeed.

Never use the Development generated key file in a shared/production deployment. `appsettings.json`
defaults `AllowBootstrapKey=false` in Production, so an accidentally configured bootstrap key
without the explicit flag fails startup closed.

## Required configuration

Environment variables use double underscores for configuration sections. See
[.env.example](.env.example) for the complete annotated template and
[docs/OPERATIONS.md](docs/OPERATIONS.md) for the runbook.

- **Storage:** `Gateway__DataDirectory=/data` (or mount that path) and optionally
  `ConnectionStrings__Gateway`. Back up SQLite + `<DataDirectory>/keys` together. Schema is created
  with `EnsureCreated`; migrations are not implemented.
- **Policy:** `Gateway__Policy__Engine=BuiltIn` (no external dependency) or `Opa` with
  `Gateway__Policy__OpaBaseUrl`, `OpaDecisionPath`, `OpaTimeoutMilliseconds`. OPA failure denies.
- **Entra:** `Gateway__Entra__GatewayAudience`, `Gateway__Entra__AllowedClientIds__0...`,
  `Gateway__Entra__ApiScope` (default `access_as_user`), `AuthorityHost` (HTTPS in production).
- **Graph credentials:** `Gateway__ConnectionCredentials__<connectionId>__Kind` plus matching
  value. Kinds: `ClientSecret`, `ClientCertificate`, `ClientAssertionFile`, `ManagedIdentity`
  (managed identity supported for Application connections only; OBO requires an MSAL client
  credential). Keep credential out of the database/admin UI; rotation requires updating config and
  reloading/restarting per your host.
- **Agent keys:** generated via admin API and shown once; deliver to MCP clients over a secure
  channel. There is no bulk agent provisioning CLI yet.
- **Telemetry:** optional `Gateway__Telemetry__OtlpEndpoint`; logs are JSON console.

## Microsoft Entra setup checklist

Not executed in this repository; complete in your tenant and record evidence:

1. Register the gateway API app; expose scope `access_as_user`; record its client ID and use
   `api://<gateway-client-id>` (or verified custom audience) as `Gateway:Entra:GatewayAudience`.
2. Register each calling client application allowed to obtain user tokens; add its client ID to
   `AllowedClientIds`. Grant delegated permission to the gateway scope and configure pre-consent
   where needed.
3. Define an app role `Gateway.Administrator` on the gateway API app and assign it to a dedicated
   administrator app/identity if using Entra admin tokens.
4. For each Graph OBO connection: configure gateway client credential out of band; add delegated
   Microsoft Graph permissions required by the tools the agent will use and grant tenant/user
   consent; create the agent with `entraClientId` = calling client app's client ID (unique).
5. For Application connections: create/assign Microsoft Graph **application** roles required by
   the four app-capable read tools; credential via client secret/certificate/assertion/managed
   identity. Writes are not supported app-only.
6. Verify with read-only calls in a non-production tenant first, inspect audit/approval records, and
   record the live validation in your own change log. This repository's scorecard does not claim it.

## Validation boundaries and hardening before real use

- Static checks: run `node scripts/verify-deploy.mjs` (after `pnpm --dir apps/admin-console install
  --frozen-lockfile`); it validates YAML/JSON syntax, Dockerfile stages/users/healthcheck, Compose
  safeguards, Helm helper/policy consistency, workflow permissions, and no literal credentials.
  It cannot prove the image builds, Helm renders, or pod runs.
- After deployment in your environment, verify: `/health/ready`; `/admin/` loads over HTTPS; CSP and
  security headers present at the external ingress; admin/agent credential separation (agent key
  gets 403 on admin API); tool call through a real MCP client; approval pause + retry; audit chain
  verification; backup/restore; logs contain no bearer tokens/arguments; OPA failure denies.
- Production hardening not implemented: DB migrations, HA/multi-replica coordination, WORM audit
  sink, secret manager plugin, automated certificate rotation, ingress/TLS templates, SBOM/signing,
  automated backup, container runtime validation.
