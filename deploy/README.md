# Deployment assets

**Static-only status.** The Dockerfile, Compose stack, Helm chart, workflows, and examples have been
validated structurally by [scripts/verify-deploy.mjs](../scripts/verify-deploy.mjs) in an
environment without Docker, Helm, Kubernetes, or `az`. None of them has been executed against a
runtime. See [DEPLOYMENT.md](../DEPLOYMENT.md) for complete operator guidance and honest limits.

| Path | Purpose |
|---|---|
| [../Dockerfile](../Dockerfile) | Multi-stage build: Fluent console → Release server publish → non-root ASP.NET runtime on 8080 with `/data` volume and healthcheck |
| [../.dockerignore](../.dockerignore) | Excludes git, secrets, data, build outputs, docs, tests, deploy, scripts from build context |
| [docker-compose.yml](docker-compose.yml) | Single-node gateway + local OPA sidecar; loopback-published 8080; named `gateway-data` volume; read-only/cap-drop/no-new-privileges; optional root `.env` via env_file |
| [helm/m365-agent-gateway/](helm/m365-agent-gateway) | Chart v2, pinned to one replica/Recreate; PVC; hardened pod/container contexts; optional OPA sidecar ConfigMap/Deployment/Service; optional ingress, network policy, PDB (off by default) |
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
   this alpha. Compose and Helm pin one replica; do not scale them without implementing the
   roadmap's PostgreSQL/distributed coordination work.
2. **Credentials are out-of-band.** Graph credentials go under
   `Gateway:ConnectionCredentials:<connectionId>`; admin UI/API never accepts or returns them. In
   Compose use root `.env`/secret injection; in Helm use `existingSecret` or `extraEnv` with
   `secretKeyRef`. Do not put credentials in values or git.
3. **Bootstrap admin is off by default in Production.** Follow the onboarding sequence in
   [DEPLOYMENT.md](../DEPLOYMENT.md#first-administrator-access-important): explicit temporary
   bootstrap with a high-entropy key, then disable it after Entra admin access works. Leaving it on
   is flagged by Security diagnostics.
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
