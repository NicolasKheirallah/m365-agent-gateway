# Deployment assets

**Offline validation, no cluster run.** The Dockerfile, Compose stack, Helm chart, workflows, and
examples are validated by [scripts/verify-deploy.mjs](../scripts/verify-deploy.mjs). The Helm chart
is linted (`--strict`) and rendered with Helm 3.19.0 for default and alternate values, including
negative schema guards; no Docker image was built, no Compose stack was started, and no chart was
installed on a Kubernetes cluster (none was available). See
[DEPLOYMENT.md](../DEPLOYMENT.md) for complete operator guidance and honest limits.

| Path | Purpose |
|---|---|
| [../Dockerfile](../Dockerfile) | Multi-stage build: Fluent console → Release server publish → non-root ASP.NET runtime on 8080 with `/data` volume and healthcheck |
| [../.dockerignore](../.dockerignore) | Excludes git, secrets, data, build outputs, docs, tests, deploy, scripts from build context |
| [docker-compose.yml](docker-compose.yml) | Single-node gateway + local OPA sidecar; loopback-published 8080; named `gateway-data` volume; read-only/cap-drop/no-new-privileges; optional root `.env` via env_file |
| [helm/m365-agent-gateway/](helm/m365-agent-gateway) | Chart v2, pinned to one replica/Recreate; PVC; hardened pod/container contexts; optional OPA sidecar ConfigMap/Deployment/Service; optional ingress, network policy, PDB (off by default); `values.schema.json` blocks multi-replica and `:latest` overrides; `policy.engine` follows `opa.enabled` unless overridden |
| [helm/ci/kind-values.yaml](helm/ci/kind-values.yaml) | Production-mode values for the CI kind install job (`helm-kind-install`, AGW-OPS-002); placeholders only, not executed in this repository |
| [reverse-proxy/nginx.conf.example](reverse-proxy/nginx.conf.example) | Reference nginx TLS (1.2/1.3), HTTP-to-HTTPS redirect, forwarded-header overwrite, gateway routes only, admin network restriction, edge rate limit for Mode A OAuth; not executed (AGW-OPS-006) |
| [reverse-proxy/Caddyfile.example](reverse-proxy/Caddyfile.example) | Reference Caddy equivalent with automatic certificates; not executed (AGW-OPS-006) |
| [azure/main.bicep](azure/main.bicep) | Azure Container Apps reference with a managed identity, Key Vault and single-replica settings; not compiled or deployed (AGW-OPS-007) |
| [azure/main.parameters.example.json](azure/main.parameters.example.json) | Placeholder parameters for the Azure reference (`REPLACE_*`) |
| [azure/README.md](azure/README.md) | Azure runbook, open risks and what was not verified |
| [observability/prometheus-alerts.yaml](observability/prometheus-alerts.yaml) | Six security alert rules on declared gateway metrics; thresholds are starting points (AGW-SEC-009) |
| [observability/grafana-dashboard.json](observability/grafana-dashboard.json) | Security dashboard, ten panels on a Prometheus data source variable (AGW-OBS-006); not loaded into Grafana |
| [observability/README.md](observability/README.md) | Metric mapping, label sources, assumptions and what was not executed |
| [../examples/](../examples) | Production appsettings example, MCP client HTTP example, three seed-equivalent policy documents |
| [../.env.example](../.env.example) | Annotated environment variable template with placeholders (never real secrets) |
| [../.github/workflows/](../.github/workflows) | CI (`ci.yml`) and security (`security.yml`) workflows; Dependabot config at `.github/dependabot.yml` |

## Commands

```bash
# Static validation only:
pnpm --dir apps/admin-console install --frozen-lockfile
node scripts/verify-deploy.mjs

# Container image (not run in authoring environment):
docker build -t m365-agent-gateway:0.1.0-alpha .

# Compose local evaluation (not run in authoring environment):
cp .env.example .env   # fill explicit values; git-ignored
docker compose -f deploy/docker-compose.yml up --build
```

## Non-negotiable constraints

1. **One replica.** SQLite, the in-memory rate limiter, and approval coordination are node-local in
   this alpha. Compose and Helm pin one replica (`values.schema.json` rejects `replicaCount != 1`);
   do not scale them without implementing the roadmap's PostgreSQL/distributed coordination work.
2. **Credentials are out-of-band.** Graph credentials go under
   `Gateway:ConnectionCredentials:<connectionId>`; admin UI/API never accepts or returns them. In
   Compose use root `.env`/secret injection; in Helm use `existingSecret` or `extraEnv` with
   `secretKeyRef`. Do not put credentials in values or git.
3. **Bootstrap admin is off by default in Production.** Preferred onboarding is an explicit
   `Gateway__Entra__AllowedTenants` + administrator role token; bootstrap is a temporary
   fallback/break-glass path. Follow
   [DEPLOYMENT.md](../DEPLOYMENT.md#first-administrator-access-important); leaving bootstrap on is
   flagged by Security diagnostics.
4. **TLS at the edge.** The gateway listens HTTP inside the pod/container; Compose binds the host
   port to loopback only. Put a trusted reverse proxy/ingress in front for any remote access.
5. **OPA failure is a denial.** Compose defaults policy engine to OPA against the sidecar; Helm
   provides an OPA Deployment/Service/ConfigMap and injects `Gateway__Policy__OpaBaseUrl`. If OPA is
   unavailable, `/health/ready` is 503 and tool calls fail closed. To use purely local policy,
   intentionally set engine `BuiltIn` and remove the OPA dependency (Helm: override env; Compose:
   edit/disable the sidecar) and document the change.
6. **No runtime is claimed.** Record environment-specific packaging (image digest, registry,
   TLS/ingress controller, secret manager, storage class, backup) outside this repository until
   those checks actually run.
