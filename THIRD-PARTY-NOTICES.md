# Third-party notices

This file summarizes third-party components and licenses observed on **2026-12-20** from the pinned
manifests in this repository and package registry metadata. It is not legal advice. Before
distributing a binary or container image, regenerate a complete SBOM and include the exact license
texts shipped by each dependency.

## Project license

Original project code and documentation are licensed under **Apache-2.0** (see [LICENSE](LICENSE)).
`NOTICE` must be preserved in redistributions. The project is not affiliated with or endorsed by
Microsoft.

## .NET runtime and NuGet dependencies

| Component | Version (pinned / observed) | License | Notes |
|---|---|---|---|
| .NET / ASP.NET Core runtime | .NET 10 (SDK 10.0.203 in `global.json`) | MIT | Includes `M365Gateway.*`, `Microsoft.AspNetCore.Mvc.Testing` packages |
| Entity Framework Core / Microsoft.Data.Sqlite | 10.0.16 | MIT | SQLite itself is public domain (courtesy notice retained) |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL | PostgreSQL provider for EF Core; PostgreSQL server is not bundled |
| StackExchange.Redis | 3.6.0 | MIT | Redis client library; Redis server is not bundled |
| Microsoft.AspNetCore.OpenApi (with Microsoft.OpenApi 2.13.0) | 10.0.16 | MIT | Generates the admin OpenAPI document at `/api/admin/openapi.json` (AGW-DX-002) |
| Microsoft.Identity.Client (MSAL.NET) | 4.94.0 | MIT | Token acquisition subject to Microsoft identity platform terms |
| Microsoft.IdentityModel.JsonWebTokens / Protocols.OpenIdConnect | 8.25.0 | MIT | Token validation/metadata |
| Microsoft.Graph | 6.13.0 | MIT | SDK license; Graph API use governed by Microsoft API terms |
| Azure.Identity | 1.21.0 | MIT | Managed identity / Azure credential support |
| NJsonSchema | 11.6.2 | MIT | Chosen instead of `JsonSchema.Net`; see licensing note below |
| ModelContextProtocol / .NET SDK packages | 2.5.0 | Apache-2.0 | Official MCP C# SDK (transition from MIT to Apache-2.0 noted in its repository) |
| OpenTelemetry .NET packages | 1.22.0 | Apache-2.0 | Traces/metrics and OTLP exporter |
| xunit, xunit.runner.visualstudio | 2.9.3 / 4.0.2 | Apache-2.0 | Test-only |
| Microsoft.NET.Test.Sdk | 18.13.0 | MIT | Test-only |

### Deliberately excluded dependency

`JsonSchema.Net` 9.7.3 was evaluated during research and **removed**: its NuGet binary carries an
`OSMFEULA.txt` Open Source Maintenance Fee EULA that can require fees for organizations with
revenue at or above the published threshold. This project uses **NJsonSchema 11.6.2 (MIT)** instead.
Do not re-add `JsonSchema.Net` without a license review. Details and source links are in
[docs/research/LICENSING_AND_COST.md](docs/research/LICENSING_AND_COST.md).

## Frontend, development, and validation dependencies (`apps/admin-console`)

| Component | Version | License |
|---|---|---|
| React / React DOM | 19.3.1 | MIT |
| React Router DOM | 7.18.8 | MIT |
| @fluentui/react-components | 9.75.3 | MIT |
| @fluentui/react-icons | 2.0.348 | MIT |
| Vite / @vitejs/plugin-react | 8.4.4 / 6.3.1 | MIT |
| TypeScript | 7.1.2 | Apache-2.0 |
| Vitest | 5.1.2 | MIT |
| jsdom | 31.3.0 | MIT |
| @testing-library/react, jest-dom, user-event | 16.3.3 / 8.0.0 / 14.6.15 | MIT |
| @playwright/test / Playwright | 1.66.1 | Apache-2.0 |
| @modelcontextprotocol/sdk | 1.32.3 | MIT |
| yaml | 2.9.1 | ISC |
| @axe-core/playwright / axe-core | 4.14.1 | MPL-2.0 |
| @types/* packages | pinned in lockfile | MIT |
| Google Chrome used by Playwright | system/CI-managed | Separate Google Chrome terms; not redistributed |

`@axe-core/playwright` and its `axe-core` dependency are **development-only** tools for automated
accessibility testing and are not part of the published runtime image. MPL-2.0 is file-level
copyleft; it does not change the Apache-2.0 license of this project. If you redistribute modified
axe-core files, comply with MPL-2.0 for those files.

## Tools and operational assets (not vendored)

| Component | Version | License / terms | Distribution |
|---|---|---|---|
| Open Policy Agent (OPA) | 1.23.3 (downloaded by `scripts/bootstrap-tools.sh`; Compose/Helm pin 1.23.3) | Apache-2.0 | Not checked into git; fetched at setup/deployment. OPA/Rego are CNCF project marks; no trademark rights granted. |
| Node.js | 22.23.2 local / `node:22` Docker build stage | MIT-style Node license | Build stage only; not in runtime image |
| Docker base images | `mcr.microsoft.com/dotnet/sdk:10.0`, `mcr.microsoft.com/dotnet/aspnet:10.0`, `node:22-bookworm-slim`, `openpolicyagent/opa:1.23.3` | Respective image licenses | Pulled from registries; pin digests for production; Debian packages in runtime include `curl` and its dependencies |
| Chrome / Chromium | Playwright channel `chrome` | Google Chrome terms | Used for testing only; not bundled in gateway runtime |

## Microsoft services are not bundled software

The project calls Microsoft Entra ID and Microsoft Graph only when configured by an operator. Those
services, and any Work IQ / Microsoft 365 Copilot capability, are governed by your Microsoft
agreements, licensing, and tenant consent. Work IQ is **not implemented** in this repository.
No Microsoft logo, brand asset, or tenant credential is included.

## Research snapshot

The license and cost observations in [docs/research/LICENSING_AND_COST.md](docs/research/LICENSING_AND_COST.md)
are a dated research snapshot with primary source links. Re-verify package metadata and the resolved
lockfiles in CI before release.
