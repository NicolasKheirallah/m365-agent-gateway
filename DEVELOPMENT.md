# Development guide

## Toolchain

| Tool | Version used here | Notes |
|---|---|---|
| .NET SDK | 10.0.203 (runtime 10.0.7) | Pinned in `global.json` (`rollForward: latestFeature`); tests use xUnit 2.9.3, Test SDK 17.14.2 |
| Node.js / pnpm | 22.23.2 / 12.29.0 | Corepack can activate pnpm; admin console lockfile is `apps/admin-console/pnpm-lock.yaml` |
| Chrome | stable | Playwright config uses channel `chrome` (no bundled browser download needed for local E2E) |
| OPA | 1.23.3 | Required for policy checks and C# OPA parity/fail-closed tests; `bash scripts/bootstrap-tools.sh` downloads to `.tools/opa` |
| Helm | 3.19.0 | Required by `verify-deploy.mjs` for chart lint/render/schema checks (no cluster); `bootstrap-tools.sh` downloads/checksums to `.tools/helm` |
| dotnet-ef | 10.0.16 | Pinned in root `dotnet-tools.json`; `dotnet tool restore`, then `dotnet ef` from the repository root |
| Docker / Helm / kubectl | not installed in authoring environment | Only deployment assets can be edited/static-validated here; runtime deployment is not verified |

All commands run from the repository root unless noted. On Windows use Git Bash/WSL; the bootstrap
script supports Linux/Darwin x64/arm64 and fails with instructions otherwise.

`bootstrap-tools.sh` verifies the vendor-published SHA-256 for every OPA/Helm download. Both tools
go under git-ignored `.tools/`.

## First-time setup

```bash
bash scripts/bootstrap-tools.sh
dotnet restore M365AgentGateway.sln
dotnet build M365AgentGateway.sln -c Release
pnpm --dir apps/admin-console install --frozen-lockfile
```

The .NET projects treat analyzer warnings as errors (`Directory.Build.props`), and the admin
console runs strict TypeScript. Do not add `JsonSchema.Net` (see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).

## Running locally

1. Build the admin console into the server's web root: `pnpm --dir apps/admin-console build`
   (emits `src/M365Gateway.Server/wwwroot/admin`, which is git-ignored).
2. Start the gateway in Development:
   ```bash
   dotnet run --project src/M365Gateway.Server/M365Gateway.Server.csproj -c Release
   ```
   Default URL: `http://localhost:5080`. In Development, first startup seeds synthetic demo data in
   `src/M365Gateway.Server/data/` and generates local operator/agent keys (0600, never logged):
   - admin bootstrap key: `src/M365Gateway.Server/data/dev-admin-key`
   - standard demo agent key: `dev-agent-key` (`agt_demo_standard`)
   - read-only demo agent key: `dev-readonly-agent-key` (`agt_demo_readonly`)
3. Sign in at `http://localhost:5080/admin/` with the admin key. Keys are not recoverable later; do
   not paste them into issues or commit them.

The demo connection is synthetic-only and returns labelled Contoso mock data; it never calls
Microsoft. The Graph provider adapter and live OBO/application services compile but are
live-unverified. Delete `src/M365Gateway.Server/data/` (gateway stopped) to reset the demo and
regenerate keys.

For console UI development with HMR:

```bash
dotnet run --project src/M365Gateway.Server/M365Gateway.Server.csproj -c Release
pnpm --dir apps/admin-console dev   # http://localhost:5173/admin/, proxies /api,/health,/mcp to :5080
```

If the admin root returns JSON 404 `admin_console_not_built`, run the admin console build.

## Tests

```bash
# Backend — requires OPA binary for OpaPolicyTests (bootstrap-tools.sh)
dotnet test M365AgentGateway.sln -c Release --nologo

# Focused subsets (build first or omit --no-build if sources changed)
dotnet test tests/M365Gateway.Tests/M365Gateway.Tests.csproj -c Release --filter Category=MCP
dotnet test tests/M365Gateway.Tests/M365Gateway.Tests.csproj -c Release --filter Category=Security
dotnet test tests/M365Gateway.Tests/M365Gateway.Tests.csproj -c Release --filter "Category=Policy|Category=OPA"

# OPA directly
.tools/opa check --strict policies/rego/gateway.rego policies/rego/gateway_test.rego
.tools/opa test policies/rego -v

# Helm offline validation (no cluster required; OPA downloaded for policy checks first)
.tools/helm lint deploy/helm/m365-agent-gateway --strict
.tools/helm template gateway deploy/helm/m365-agent-gateway -n m365-gateway >/tmp/gateway-rendered.yaml

# Admin console
pnpm --dir apps/admin-console typecheck
pnpm --dir apps/admin-console test
pnpm --dir apps/admin-console build

# Optional stdio bridge (used by the Playwright bridge E2E)
pnpm --dir apps/mcp-stdio-bridge install --frozen-lockfile
pnpm --dir apps/mcp-stdio-bridge test

# Browser E2E (build Server Release + admin console first; requires Chrome)
dotnet build src/M365Gateway.Server/M365Gateway.Server.csproj -c Release --nologo
pnpm --dir apps/admin-console exec playwright test --reporter=line
```

`apps/admin-console/e2e-server.mjs` starts an isolated gateway instance on port **5091** with a
temporary SQLite data directory, fixed **test-only** fixture keys, Development seeding, and the
BuiltIn policy engine. Playwright launches Chrome channel. The E2E suite includes:

- admin workflows: login, palette, navigation, theme, agent lifecycle (key-once/rotation/revoke),
  tool schema validation, policy simulation/versioning/history, connection form, approvals
  (MCP-created synthetic request → reject → approve, exact arguments), audit inspect/verify,
  security/diagnostics/settings;
- automated Axe WCAG A/AA checks on login and five admin views (zero violations; not a manual audit);
- mobile viewport navigation and page-level horizontal-overflow checks;
- `e2e/00-screenshots.spec.ts`, which regenerates PNGs in `docs/screenshots/` (light, dark, mobile).
- `e2e/stdio-bridge.spec.ts`, which launches `apps/mcp-stdio-bridge/bridge.mjs` through the official
  TypeScript `StdioClientTransport`, lists filtered tools, and calls a synthetic profile through
  the gateway while asserting the agent key never appears in responses.

The E2E specs use the official TypeScript MCP SDK as a fixture client to generate real pending
approvals against `/mcp` and to validate output schemas over both Streamable HTTP and stdio; the C#
MCP tests use the official C# SDK. Neither claims live Microsoft connectivity.

### Database migrations

Startup applies EF Core migrations via `GatewayDatabaseBootstrapper` (and enables SQLite WAL). The
initial migration lives in `src/M365Gateway.Infrastructure/Migrations/`. To add one:

```bash
dotnet tool restore
dotnet build src/M365Gateway.Server/M365Gateway.Server.csproj -c Release --nologo
dotnet ef migrations add <Name> --project src/M365Gateway.Infrastructure \
  --startup-project src/M365Gateway.Server --output-dir Migrations --configuration Release --no-build
```

`--configuration Release` matters: the design-time startup assembly must include the EF Design
dependencies from the Release build. Review generated migration/snapshot changes. Startup
migrations are for the supported single replica; rehearse upgrades on a copy and never commit a
SQLite database.

## Test architecture

- `McpProtocolTests` (`Category=MCP`): in-process `WebApplicationFactory<Program>` with isolated
  temp data directory, SQLite, deterministic mutable `TimeProvider`, environment overrides, official
  MCP client; covers filtered list, read, validation errors, denial, approval/replay/expiry/policy
  version, rate limits, expiry sweep, audit verification.
- `EntraTokenValidationTests`, `OboAndApplicationModeTests` (`Category=Security`): generated RSA
  keys, fake OpenID configuration source, fake OBO/application token providers, fixture Graph
  provider; forged/wrong-key/wrong-audience/issuer/expired/unsigned/HMAC tokens, tenant/client/
  scope/role checks, no fallback, explicit application mode, invalid write output → indeterminate.
- `PolicyTests` (`Category=Policy`), `OpaPolicyTests` (`Category=OPA`): 27 shared policy cases,
  validator errors/warnings, strict JSON, real OPA server parity, fail-closed HTTP/timeout/malformed
  responses.
- `SanitizerAndSchemaTests`, `AuditAndApprovalUnitTests`: redaction, output contracts, catalog
  completeness, canonical approval arguments, tamper-evident audit chain, tamper-detect first
  broken event, rate limiter window.

### WebApplicationFactory notes

Critical `Gateway:*` settings are provided via `builder.UseSetting` before `ConfigureAppConfiguration`
because minimal-hosting registration reads data directory and connection string during service
registration. Unique temp directories avoid sharing the developer DB. Do not replace this with
environment mutation in parallel tests.

## Configuration and secrets

- [.env.example](.env.example) lists all supported environment variables with placeholders.
  [appsettings.json](src/M365Gateway.Server/appsettings.json) is the default; production secrets
  belong in environment/secret stores, not files in git.
- Graph connection credential configuration path: `Gateway:ConnectionCredentials:<connectionId>`
  (`Kind` plus `ClientSecret`, `CertificatePath`/`CertificatePassword`,
  `ClientAssertionFile`, or `ManagedIdentity` + optional `ManagedIdentityClientId`). See
  [AUTHENTICATION.md](AUTHENTICATION.md).
- OPA engine selection: `Gateway:Policy:Engine=Opa`, `OpaBaseUrl`, `OpaDecisionPath`,
  `OpaTimeoutMilliseconds`. If OPA is selected but unavailable, requests deny.
- Local `data/`, `.env`, `.tools/`, build outputs, node_modules, `wwwroot`, test results and
  screenshots are either git-ignored (generated files excluded from commits). Screenshots in
  `docs/screenshots/` are intentional documentation artifacts and are committed.

## Verification scripts

Run the gates in [GATES.md](GATES.md). `scripts/verify-ui.mjs` runs install/typecheck/Vitest/build,
rebuilds Server Release, runs Playwright, and checks screenshot output. `scripts/verify-policies.mjs`
uses `.tools/opa` (or `OPA_BINARY`). `scripts/verify-deploy.mjs` needs the admin console's installed
`yaml` devDependency. Scripts exit non-zero with errors that say what to fix; no secret values are printed.

## Contributing workflow

See [CONTRIBUTING.md](CONTRIBUTING.md). Before a pull request: format/style consistent with
`.editorconfig`, strict build/tests, OPA parity for policy changes, TypeScript/Vitest/Playwright for
console changes, and docs/scorecard updates where claims change. Feature status terms must remain
honest: synthetic-only, offline-verified, live-unverified, not implemented, static-only.

## Troubleshooting

- **Port 5091 in use / stale E2E gateway:** stop the previous Playwright process; `npm`/`pnpm` job
  cancellation may leave `node e2e-server.mjs` + `dotnet` children. Inspect
  `lsof -nP -iTCP:5091 -sTCP:LISTEN` and terminate only the E2E fixture processes.
- **Playwright browser missing:** config uses `channel: 'chrome'`; install Chrome if absent, or
  adjust to a Playwright-installed Chromium in your environment.
- **OPA tests fail with binary not found:** run `bash scripts/bootstrap-tools.sh` or set
  `OPA_BINARY` to an executable OPA 1.23.x binary.
- **Helm chart check fails with Helm not found:** run `bash scripts/bootstrap-tools.sh` or set
  `HELM_BINARY`. Chart schema validation requires Helm 3.19.x; no Kubernetes cluster is required.
- **OPA parity timeouts:** ensure loopback port binding is allowed and `OPA_BINARY` runs directly;
  the test fixture starts `opa run --server --addr 127.0.0.1:<free port>` and waits for the policy
  to load.
- **Stale backend binary after changes:** rebuild with `dotnet build ... --no-incremental` and stop
  any old process on port 5080 before restarting.
- **No admin console after fresh clone:** `wwwroot/admin` is a build artifact; run
  `pnpm --dir apps/admin-console build`.
