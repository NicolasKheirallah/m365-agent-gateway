# Microsoft 365 Agent Gateway

**Enterprise Model Context Protocol (MCP) control plane for Microsoft 365 — explicit Microsoft Entra identity isolation, deny-by-default policy enforcement, human-in-the-loop write approvals, and tamper-evident audit logging.**

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![MCP SDK 2.5](https://img.shields.io/badge/MCP-Streamable%20HTTP%202.5-0078D4)](https://modelcontextprotocol.io/)
[![Fluent UI v9](https://img.shields.io/badge/Admin%20Console-Fluent%20UI%20v9-0078D4)](apps/admin-console)
[![OPA Rego](https://img.shields.io/badge/Policy-Built--in%20%2B%20OPA%2FRego-7D9199)](POLICY_ENGINE.md)
[![License: Apache-2.0](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](LICENSE)

---

## Control Plane Preview

Captured against a live Microsoft 365 tenant using an isolated Release gateway. See [docs/screenshots/](docs/screenshots/README.md) for the complete 17-screen gallery (light, dark, and mobile).

| Overview — Live Graph Activity | Connections — Entra Token & Tool Readiness |
|---|---|
| ![Live Overview](docs/screenshots/14-live-overview-light.png) | ![Live Connections](docs/screenshots/15-live-connections-light.png) |

| Agents — Least-Privilege Binding | Activity — Verified Hash-Chained Audit |
|---|---|
| ![Live Agents](docs/screenshots/16-live-agents-light.png) | ![Live Activity](docs/screenshots/17-live-activity-light.png) |

---

## Core Capabilities

| Pillar | What the Gateway Enforces |
|---|---|
| **Zero-Fallback Identity Isolation** | Explicit **Delegated OAuth (Mode A, PKCE)**, **On-Behalf-Of (Mode B, Entra JWT)**, **Application (Mode C, client secret / certificate / assertion / Key Vault)**, and preview **Work IQ** connections. Never downgrades or falls back across identities. |
| **Deny-by-Default Policy Engine** | Strict versioned JSON policy documents evaluated by the built-in C# engine or an external **OPA/Rego** decision point (fail-closed on timeout or error). Supports per-agent rate limits, argument constraints, Entra group targeting, and two-person policy review. |
| **Human-in-the-Loop Write Governance** | Every mutating Microsoft 365 tool pauses for human approval cryptographically bound to exact canonical arguments, agent, user, tenant, policy version, and tool version. Includes external-recipient warnings, approval delegation, and atomic single-use consumption. |
| **Tamper-Evident Audit & Observability** | Append-only SHA-256 hash-chained audit trail with verification, PII pseudonymization, OpenTelemetry tracing, OTLP/SIEM streaming, RFC 5424 Syslog export, Zero Trust posture scoring, and Grafana + Azure Monitor workbooks. |
| **31 Curated, Schema-Pinned Tools** | No raw Graph proxy. Every tool declares pinned JSON input/output schemas, least-privilege Microsoft Graph scopes, content-trust labels, risk tier, and bounded execution timeouts. |
| **Enterprise Admin Console** | Fluent UI React v9 control plane with role-based access (`Administrator`, `Approver`, `Auditor`, `Operator`), visual Policy Studio, Approval Queue, Zero Trust Posture checklist, Authentication Token Troubleshooter, MCP Self-Test, and Correlation Timeline. |

---

## Architecture

```mermaid
flowchart LR
    Clients["MCP Clients<br/>Claude Code · Codex · OpenCode · Stdio Bridge"]
    MCP["Stateless MCP Endpoint<br/>POST /mcp (Streamable HTTP)"]
    Auth["Identity & Auth<br/>Entra JWT · Mode A Session · Agent Key / private_key_jwt"]
    Pipeline["Tool Execution Pipeline<br/>Schema → Policy / OPA → Rate Limit → Approval Gate"]
    Tokens["Server-Side Token Exchange<br/>MSAL (CAE cp1) · Encrypted Cache · Key Vault"]
    M365["Microsoft 365<br/>Microsoft Graph · Work IQ (Preview)"]
    Audit["Observability & Audit<br/>SHA-256 Hash Chain · OTel · SIEM / Syslog"]

    Clients --> MCP --> Auth --> Pipeline --> Tokens --> M365
    Pipeline --> Audit
```

See [ARCHITECTURE.md](ARCHITECTURE.md) and [docs/adr/](docs/adr/README.md) for trust boundaries, threat mitigations, and architectural decision records.

---

## Curated Tool Catalog (31 Tools)

Every tool is reviewed, schema-validated, and least-privilege scoped. Full contracts and permission tables are generated in [docs/TOOL_REFERENCE.md](docs/TOOL_REFERENCE.md).

| Domain | Read Tools | Approval-Gated Write Tools |
|---|---|---|
| **SharePoint & OneDrive** | `m365_list_sites`, `m365_get_site`, `m365_list_drives`, `m365_search_files`, `m365_search_sharepoint_files`, `m365_get_file_metadata`, `m365_list_file_versions`, `m365_list_sharepoint_lists`, `m365_list_sharepoint_list_items`, `m365_read_file_text`* | `m365_upload_text_file`* |
| **Mail & Calendar** | `m365_list_mail_metadata`, `m365_get_message_metadata`, `m365_read_mail_body`*, `m365_list_calendar_events`, `m365_get_free_busy`, `m365_suggest_meeting_times` | `m365_send_email`, `m365_create_mail_draft`, `m365_create_meeting` |
| **Teams, People & Planner** | `m365_user_profile`, `m365_find_people`, `m365_list_my_groups`, `m365_list_joined_teams`, `m365_list_team_channels`, `m365_list_chat_messages`, `m365_list_planner_tasks` | `m365_post_teams_message`, `m365_create_planner_task` |
| **Work IQ (Preview)** | `m365_workiq_ask`*, `m365_workiq_retrieve`* | — |

*\*Feature-gated off by default; enabled explicitly via configuration.*

---

## Quick start

### Local Development (Synthetic Demo Mode)

Prerequisites: [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0.203+`), Node.js 22+, and `pnpm` (or Corepack).

```bash
# 1. Build and test the gateway backend
dotnet build M365AgentGateway.sln -c Release
dotnet test M365AgentGateway.sln -c Release --no-build

# 2. Build the Fluent UI admin console into the server
corepack enable
pnpm --dir apps/admin-console install --frozen-lockfile
pnpm --dir apps/admin-console build

# 3. Start the gateway (seeds synthetic Contoso demo data in Development)
dotnet run --project src/M365Gateway.Server/M365Gateway.Server.csproj -c Release
```

Open **http://localhost:5080/admin/** and sign in with the local bootstrap key generated at `src/M365Gateway.Server/data/dev-admin-key`.

### Docker Compose Demo

```bash
docker compose -f deploy/docker-compose.demo.yml up --build
```

### Connect an MCP Client

Store the gateway-issued agent key in an environment variable (`M365_GATEWAY_API_KEY`) — never commit credentials to config files. Ready-to-use templates are in [examples/clients/](examples/clients/):

- **Claude Code:** `claude mcp add --transport http m365-gateway "https://<gateway>/mcp" --header "Authorization: Bearer ${M365_GATEWAY_API_KEY}"`
- **OpenAI Codex / OpenCode / Hermes:** See [examples/clients/](examples/clients/) and [docs/CLIENT_COMPATIBILITY.md](docs/CLIENT_COMPATIBILITY.md).
- **Stdio-only MCP hosts:** Use the bundled zero-dependency bridge in [apps/mcp-stdio-bridge/](apps/mcp-stdio-bridge/README.md).

---

## Enterprise Security & Deployment

- **Role-Based Access Control:** Separate duties across Entra app roles — `Gateway.Administrator`, `Gateway.Approver`, `Gateway.Auditor`, and `Gateway.Operator` — with automatic bootstrap-key retirement once an Entra administrator signs in.
- **Credential Hygiene:** Agent API keys are shown once, hashed with SHA-256, support per-key expiration and per-agent source CIDR allowlists, or `private_key_jwt` assertions. Upstream Graph credentials stay server-side via `env:`, `file:`, certificate, workload identity assertion, or Azure Key Vault (`kv:`) references.
- **Sovereign Clouds & Profiles:** Named deployment profiles (`LocalDeveloper`, `SelfHosted`, `Enterprise`) and paired sovereign cloud profiles (`Global`, `USGov`, `USGovDoD`, `China`).
- **Kubernetes & Observability:** Non-root multi-stage [Dockerfile](Dockerfile), [Helm chart](deploy/helm/m365-agent-gateway), [Grafana dashboard](deploy/observability/grafana-dashboard.json), and [Azure Monitor workbook](deploy/observability/azure-monitor-workbook.json).
- **Unified Verification:** Run `node scripts/verify.mjs` to validate backend tests, OPA Rego policies, admin console tests, documentation links, and Helm/Compose deployment assets.

---

## Documentation

| Topic | Reference |
|---|---|
| **Architecture & Design** | [ARCHITECTURE.md](ARCHITECTURE.md) · [Trust Boundaries](docs/architecture/README.md) · [ADRs](docs/adr/README.md) |
| **Authentication & Identity** | [AUTHENTICATION.md](AUTHENTICATION.md) · [Client Compatibility](docs/CLIENT_COMPATIBILITY.md) |
| **Policy & Approvals** | [POLICY_ENGINE.md](POLICY_ENGINE.md) · [Policy Examples](examples/policies/) |
| **API & Tool Contracts** | [API Reference](docs/API.md) · [Tool Reference (31 Tools)](docs/TOOL_REFERENCE.md) · [Versioning Policy](docs/VERSIONING.md) |
| **Operations & Deployment** | [DEPLOYMENT.md](DEPLOYMENT.md) · [Operations Runbook](docs/OPERATIONS.md) · [Troubleshooting](docs/TROUBLESHOOTING.md) |
| **Security & Threat Model** | [SECURITY.md](SECURITY.md) · [THREAT_MODEL.md](THREAT_MODEL.md) · [Live Validation Report](docs/LIVE_VALIDATION.md) |
| **Development & Roadmap** | [DEVELOPMENT.md](DEVELOPMENT.md) · [CONTRIBUTING.md](CONTRIBUTING.md) · [ROADMAP.md](ROADMAP.md) · [Implementation Status](docs/IMPLEMENTATION_STATUS.md) |

---

## Deployment Scope & Current Boundaries

This release (`0.1.0-alpha`) is **not production-ready** for unattended multi-tenant SaaS use without completing your own tenant validation and infrastructure hardening:

- **Persistence & Scale-Out:** Single-node SQLite WAL mode is the default; **PostgreSQL** (`Npgsql.EntityFrameworkCore.PostgreSQL`), **Redis** (`StackExchange.Redis` atomic fixed-window rate limiting + distributed refresh locks), **DPoP** (RFC 9449 proof verification), **WORM immutable audit segments**, and **Azure Key Vault (`kv:`)** secret resolution are implemented and unit-tested, with HA startup guardrails (`ReplicaCount > 1` fails closed without PostgreSQL, Redis, and encrypted Data Protection keys). Live multi-node cluster soak testing has not been run.
- **Live tenant verification:** Core Mode A, Mode B (OBO), and Mode C (application permissions) flows have been live-validated in a private test tenant ([docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md)); sovereign clouds, Conditional Access/MFA denial paths, B2B guest sign-in, and Work IQ remain live-unverified in external tenants.
- **Compliance & billing:** Gateway request counts are local operational telemetry only (Microsoft 365 billing APIs are not queried). Independent penetration testing and manual assistive-technology audits are not implemented in-repo.

---

## License

Licensed under the [Apache License, Version 2.0](LICENSE). See [NOTICE](NOTICE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for attributions.
