# Estimates

**Date:** 2026-12-19. Generated from [FEATURE_INVENTORY.md](../product/FEATURE_INVENTORY.md); edit the
inventory, not these numbers.

## Size model

| Size | Range | Midpoint used |
|---|---|---:|
| XS | < 1 day | 0.5 |
| S | 1–3 days | 2 |
| M | 4–10 days | 7 |
| L | 2–4 weeks | 15 |
| XL | > 4 weeks | 30 |

Estimates are engineering days for one experienced .NET/React developer familiar with Entra, and
include tests and documentation for the item. They exclude live-tenant scheduling delays (consent,
licences, admin availability), which have historically dominated identity work.

Each item’s days are split across disciplines by domain profile (for example identity work is about
15% research, 40% backend, 15% security analysis, 20% testing). The split is a planning heuristic,
not a measurement.

## By milestone

| Milestone | Must | Should | Could | Items | Must+Should days | All planned days | Research | Backend | Frontend | Security | Testing | Docs | Deployment |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| M1 0.2.0 Secure foundation | 15 | 6 | 1 | 22 | 51.5 | 52.0 | 5.9 | 19.7 | 3.4 | 8.3 | 10.2 | 3.0 | 1.6 |
| M2 0.3.0 Graph core | 2 | 29 | 1 | 32 | 94.0 | 94.5 | 10.5 | 38.6 | 3.2 | 9.4 | 20.9 | 9.6 | 2.3 |
| M3 0.4.0 Policy v2 | 1 | 10 | 2 | 13 | 57.0 | 64.5 | 3.6 | 23.2 | 7.5 | 5.9 | 11.0 | 10.0 | 3.2 |
| M4 0.5.0 Console v2 | 2 | 13 | 4 | 19 | 96.0 | 102.5 | 9.9 | 16.9 | 47.9 | 4.0 | 18.6 | 5.1 | 0.0 |
| M5 0.6.0 Work IQ and M365 expansion | 0 | 10 | 7 | 17 | 81.0 | 110.0 | 18.8 | 47.3 | 3.0 | 9.8 | 24.7 | 6.3 | 0.1 |
| M6 0.7.0 Approvals and agent ops | 0 | 6 | 2 | 8 | 35.0 | 49.0 | 4.0 | 19.6 | 7.8 | 5.5 | 9.8 | 2.5 | 0.0 |
| M7 0.8.0 Enterprise deployment | 0 | 16 | 4 | 20 | 105.0 | 118.0 | 8.2 | 39.4 | 3.0 | 13.1 | 26.5 | 9.9 | 17.8 |
| M8 0.9.0 Differentiation | 0 | 0 | 19 | 19 | 0.0 | 145.0 | 16.7 | 59.2 | 17.8 | 12.0 | 28.5 | 9.8 | 0.9 |
| M9 1.0.0 GA hardening | 2 | 2 | 2 | 6 | 31.0 | 61.0 | 5.3 | 9.4 | 15.5 | 8.7 | 11.0 | 4.5 | 6.5 |
| **Total** | | | | **156** | **550.5** | **796.5** | **82.9** | **273.4** | **109.0** | **76.8** | **161.3** | **60.8** | **32.3** |


## Delivery scenarios

Assumptions: 21 working days a month; one developer has 75% focus time; with coding agents, the
implementation share (about 55%) is 40% faster while research, security review and live integration
testing are not faster; a team of three has 70% focus each plus 15% coordination overhead.
**Coding agents do not remove security review or live-tenant testing**, which is why the agent
scenario saves roughly a fifth, not half.

| Scope | Days | One developer | One developer + coding agents | Team of three |
|---|---:|---:|---:|---:|
| Must only | 103 | 6.5 months | 5.1 months | 2.7 months |
| 1.0 scope (Must + Should in M1–M4) | 321 | 20.3 months | 15.9 months | 8.4 months |
| Must + all Should | 551 | 35.0 months | 27.3 months | 14.4 months |
| Everything planned (incl. Could) | 797 | 50.6 months | 39.4 months | 20.8 months |

The team-of-three figure assumes work can be parallelised. The identity critical path
(AGW-AUTH-001 → AGW-SEC-001 → AGW-AUTH-017) is sequential, so M1 does not get three times faster.

## Scope cut for 1.0

The full Should list is larger than one release can carry. 1.0 ships **all Musts plus the
80 items that are Must or Should and scheduled in M1–M4** (321 days), plus the
M9 release gates (pen test, accessibility audit, signed artifacts) that are Must. Work IQ (M5),
approvals at scale (M6), PostgreSQL and HA (M7) and differentiation (M8) move to 1.x unless a
sponsor funds a second track. This is recorded as DEC-012 in
[DECISION_LOG.md](DECISION_LOG.md).

## Confidence

- **High** for M1 and M3: code paths are known and testable offline.
- **Medium** for M2 and M4: depend on live tenant behaviour (Sites.Selected, Microsoft Search
  permissions) and on usability feedback.
- **Low** for M5: Work IQ was not exercised; licensing and enablement could add weeks.
- Historical calibration: the repository reached its current state in 89 commits; no velocity data
  per item exists, so these numbers are not calibrated against past delivery.

## Item detail

| ID | Feature | MoSCoW | Size | Days (mid) | Milestone |
|---|---|---|---|---:|---|
| [AGW-AGT-009](../product/FEATURE_INVENTORY.md#agw-agt-009) | Emergency stop: freeze all agents or force read-only gateway-wide | Must | S | 2 | M1 |
| [AGW-AUTH-001](../product/FEATURE_INVENTORY.md#agw-auth-001) | Pin administrator tokens to a home tenant; tenant-scope the admin plane | Must | S | 2 | M1 |
| [AGW-AUTH-003](../product/FEATURE_INVENTORY.md#agw-auth-003) | MCP Protected Resource Metadata (RFC 9728) and WWW-Authenticate challenges | Must | M | 7 | M1 |
| [AGW-FND-001](../product/FEATURE_INVENTORY.md#agw-fnd-001) | Fail-fast production configuration validator | Must | S | 2 | M1 |
| [AGW-SEC-001](../product/FEATURE_INVENTORY.md#agw-sec-001) | Admin RBAC: Administrator, Approver, Auditor, Operator | Must | M | 7 | M1 |
| [AGW-POL-007](../product/FEATURE_INVENTORY.md#agw-pol-007) | Tool-level kill switch across all policies | Must | S | 2 | M1 |
| [AGW-AUTH-005](../product/FEATURE_INVENTORY.md#agw-auth-005) | Agent key expiry, rotation reminders and optional source-network binding | Must | S | 2 | M1 |
| [AGW-APR-002](../product/FEATURE_INVENTORY.md#agw-apr-002) | Block self-approval (approver must differ from requesting user) | Must | XS | 0.5 | M1 |
| [AGW-AUTH-002](../product/FEATURE_INVENTORY.md#agw-auth-002) | Encrypt the Data Protection key ring at rest; external key store option | Must | M | 7 | M1 |
| [AGW-AUTH-007](../product/FEATURE_INVENTORY.md#agw-auth-007) | Mode A: per-agent allowed users/groups and assignment-required check | Must | S | 2 | M1 |
| [AGW-APR-003](../product/FEATURE_INVENTORY.md#agw-apr-003) | Cap pending approvals per agent and per user | Must | XS | 0.5 | M1 |
| [AGW-FND-004](../product/FEATURE_INVENTORY.md#agw-fnd-004) | Enforced deployment profiles (LocalDeveloper, SelfHosted, Enterprise) | Should | S | 2 | M1 |
| [AGW-SEC-002](../product/FEATURE_INVENTORY.md#agw-sec-002) | Bootstrap key retirement once an Entra admin exists | Must | S | 2 | M1 |
| [AGW-MCP-003](../product/FEATURE_INVENTORY.md#agw-mcp-003) | MCP 2026-07-28 conformance suite (discover, version errors, header mirroring) | Must | M | 7 | M1 |
| [AGW-OPS-001](../product/FEATURE_INVENTORY.md#agw-ops-001) | Container build and smoke test executed in CI | Must | S | 2 | M1 |
| [AGW-MCP-002](../product/FEATURE_INVENTORY.md#agw-mcp-002) | Validate Origin on /mcp (DNS-rebinding protection) | Must | XS | 0.5 | M1 |
| [AGW-AGT-002](../product/FEATURE_INVENTORY.md#agw-agt-002) | Record agent last-used time | Should | XS | 0.5 | M1 |
| [AGW-SEC-012](../product/FEATURE_INVENTORY.md#agw-sec-012) | Pre-authentication request limiting per client IP | Should | S | 2 | M1 |
| [AGW-SEC-005](../product/FEATURE_INVENTORY.md#agw-sec-005) | Secret scanning in CI (gitleaks or equivalent) | Should | XS | 0.5 | M1 |
| [AGW-UX-004](../product/FEATURE_INVENTORY.md#agw-ux-004) | Fix shell layout: full-height navigation rail | Should | XS | 0.5 | M1 |
| [AGW-OSS-003](../product/FEATURE_INVENTORY.md#agw-oss-003) | Issue and pull-request templates | Should | XS | 0.5 | M1 |
| [AGW-AGT-003](../product/FEATURE_INVENTORY.md#agw-agt-003) | Remove or implement the EnhancedAudit flag | Could | XS | 0.5 | M1 |
| [AGW-SPO-003](../product/FEATURE_INVENTORY.md#agw-spo-003) | Sites.Selected for application mode | Must | M | 7 | M2 |
| [AGW-TMO-003](../product/FEATURE_INVENTORY.md#agw-tmo-003) | Create mail draft (reversible alternative to send) | Should | S | 2 | M2 |
| [AGW-TOOL-004](../product/FEATURE_INVENTORY.md#agw-tool-004) | Mark Microsoft 365 content in tool output as untrusted | Should | S | 2 | M2 |
| [AGW-GRAPH-004](../product/FEATURE_INVENTORY.md#agw-graph-004) | Microsoft Search API for files across SharePoint and OneDrive | Should | M | 7 | M2 |
| [AGW-TOOL-005](../product/FEATURE_INVENTORY.md#agw-tool-005) | Per-connection tool readiness preflight (consent and permission check) | Should | M | 7 | M2 |
| [AGW-AUTH-004](../product/FEATURE_INVENTORY.md#agw-auth-004) | Continuous Access Evaluation (cp1) and claims-challenge propagation | Should | M | 7 | M2 |
| [AGW-AUTH-018](../product/FEATURE_INVENTORY.md#agw-auth-018) | Live validation of CA/MFA denial, wrong-tenant and guest paths | Must | M | 7 | M2 |
| [AGW-GRAPH-006](../product/FEATURE_INVENTORY.md#agw-graph-006) | People and user lookup tool (User.ReadBasic.All / People.Read) | Should | S | 2 | M2 |
| [AGW-SEC-010](../product/FEATURE_INVENTORY.md#agw-sec-010) | Prompt-injection test corpus for tool outputs | Should | S | 2 | M2 |
| [AGW-AUTH-009](../product/FEATURE_INVENTORY.md#agw-auth-009) | Credential hot reload (secret/cert rotation without restart) | Should | S | 2 | M2 |
| [AGW-FND-009](../product/FEATURE_INVENTORY.md#agw-fnd-009) | Published, stable error-code catalogue | Should | S | 2 | M2 |
| [AGW-AUTH-019](../product/FEATURE_INVENTORY.md#agw-auth-019) | Guest (B2B) and multi-tenant identity rules documented and tested | Should | S | 2 | M2 |
| [AGW-AUTH-011](../product/FEATURE_INVENTORY.md#agw-auth-011) | Consistent sovereign-cloud profile (authority, Graph host, scope prefix) | Should | S | 2 | M2 |
| [AGW-OBS-005](../product/FEATURE_INVENTORY.md#agw-obs-005) | OpenTelemetry spans for policy, token, approval and provider stages | Should | S | 2 | M2 |
| [AGW-DX-004](../product/FEATURE_INVENTORY.md#agw-dx-004) | Mock provider fault injection (403, 404, 429, timeout, indeterminate) | Should | S | 2 | M2 |
| [AGW-GRAPH-002](../product/FEATURE_INVENTORY.md#agw-graph-002) | Honour Retry-After; bounded jittered retry for reads only | Should | S | 2 | M2 |
| [AGW-TMO-004](../product/FEATURE_INVENTORY.md#agw-tmo-004) | Teams and channel discovery | Should | S | 2 | M2 |
| [AGW-DX-001](../product/FEATURE_INVENTORY.md#agw-dx-001) | One-command demo (compose up with mock provider) | Should | S | 2 | M2 |
| [AGW-FND-010](../product/FEATURE_INVENTORY.md#agw-fnd-010) | End-to-end deadline budget (token + policy + provider) | Should | S | 2 | M2 |
| [AGW-GRAPH-003](../product/FEATURE_INVENTORY.md#agw-graph-003) | Pass client-request-id and capture Graph request-id | Should | XS | 0.5 | M2 |
| [AGW-OSS-002](../product/FEATURE_INVENTORY.md#agw-oss-002) | Versioning and compatibility policy for tool contracts and admin API | Should | S | 2 | M2 |
| [AGW-PERF-004](../product/FEATURE_INVENTORY.md#agw-perf-004) | Per-agent in-flight concurrency limit | Should | S | 2 | M2 |
| [AGW-DX-005](../product/FEATURE_INVENTORY.md#agw-dx-005) | Troubleshooting guide indexed by error code | Should | S | 2 | M2 |
| [AGW-GRAPH-010](../product/FEATURE_INVENTORY.md#agw-graph-010) | Graph error detail mapping with inner error codes | Should | S | 2 | M2 |
| [AGW-OSS-001](../product/FEATURE_INVENTORY.md#agw-oss-001) | Release automation (tags, notes, artifacts) | Should | S | 2 | M2 |
| [AGW-OSS-006](../product/FEATURE_INVENTORY.md#agw-oss-006) | "Adding a tool" contributor checklist | Should | S | 2 | M2 |
| [AGW-TOOL-002](../product/FEATURE_INVENTORY.md#agw-tool-002) | Per-tool semantic versions that change with contract changes | Should | XS | 0.5 | M2 |
| [AGW-TOOL-006](../product/FEATURE_INVENTORY.md#agw-tool-006) | Opaque pagination cursors for list tools | Should | M | 7 | M2 |
| [AGW-MCP-011](../product/FEATURE_INVENTORY.md#agw-mcp-011) | Real-client compatibility run in CI | Should | S | 2 | M2 |
| [AGW-AUTH-008](../product/FEATURE_INVENTORY.md#agw-auth-008) | Bounded, partitioned OBO token cache | Should | S | 2 | M2 |
| [AGW-TOOL-008](../product/FEATURE_INVENTORY.md#agw-tool-008) | Recorded-response contract tests for every Graph tool | Should | M | 7 | M2 |
| [AGW-PERF-006](../product/FEATURE_INVENTORY.md#agw-perf-006) | SocketsHttpHandler with pooled connection lifetime for Graph | Could | XS | 0.5 | M2 |
| [AGW-TOOL-003](../product/FEATURE_INVENTORY.md#agw-tool-003) | Policy argument constraints (recipient domains, site/team allowlists, ranges) | Must | M | 7 | M3 |
| [AGW-POL-005](../product/FEATURE_INVENTORY.md#agw-pol-005) | Saved policy test scenarios run on every save | Should | M | 7 | M3 |
| [AGW-INNO-002](../product/FEATURE_INVENTORY.md#agw-inno-002) | Policy impact analysis ("what changes if I save this") | Should | M | 7 | M3 |
| [AGW-POL-003](../product/FEATURE_INVENTORY.md#agw-pol-003) | Policy rules that require approval (reads, users, resources) | Should | M | 7 | M3 |
| [AGW-POL-009](../product/FEATURE_INVENTORY.md#agw-pol-009) | Decision explanations (matched rule, unmet conditions) | Should | S | 2 | M3 |
| [AGW-POL-006](../product/FEATURE_INVENTORY.md#agw-pol-006) | Policy version diff view | Should | S | 2 | M3 |
| [AGW-POL-004](../product/FEATURE_INVENTORY.md#agw-pol-004) | Two-person review for policy changes | Should | M | 7 | M3 |
| [AGW-POL-008](../product/FEATURE_INVENTORY.md#agw-pol-008) | Entra group targeting in policy rules | Should | M | 7 | M3 |
| [AGW-OBS-007](../product/FEATURE_INVENTORY.md#agw-obs-007) | Streaming NDJSON audit export with cursor | Should | S | 2 | M3 |
| [AGW-DX-002](../product/FEATURE_INVENTORY.md#agw-dx-002) | OpenAPI document for the admin API | Should | S | 2 | M3 |
| [AGW-OSS-004](../product/FEATURE_INVENTORY.md#agw-oss-004) | Documentation consolidation and single status source | Should | M | 7 | M3 |
| [AGW-POL-010](../product/FEATURE_INVENTORY.md#agw-pol-010) | Parse-once policy cache keyed by policy version | Could | XS | 0.5 | M3 |
| [AGW-OSS-005](../product/FEATURE_INVENTORY.md#agw-oss-005) | Consolidate verification scripts and regex-based doc checks | Could | M | 7 | M3 |
| [AGW-ADM-004](../product/FEATURE_INVENTORY.md#agw-adm-004) | Authentication troubleshooter (decoded claims, aud/scp/roles checks, no secrets) | Should | M | 7 | M4 |
| [AGW-ADM-002](../product/FEATURE_INVENTORY.md#agw-adm-002) | Policy Studio structured rule builder with JSON as advanced mode | Should | L | 15 | M4 |
| [AGW-ADM-005](../product/FEATURE_INVENTORY.md#agw-adm-005) | Effective-access view per agent (tools × mode × consent × policy) | Should | M | 7 | M4 |
| [AGW-APR-006](../product/FEATURE_INVENTORY.md#agw-apr-006) | Rich approval preview (rendered email, external-recipient warning, diff) | Should | S | 2 | M4 |
| [AGW-AUTH-017](../product/FEATURE_INVENTORY.md#agw-auth-017) | Entra sign-in for the admin console (OIDC + PKCE in the browser) | Must | M | 7 | M4 |
| [AGW-ADM-003](../product/FEATURE_INVENTORY.md#agw-adm-003) | Connection setup wizard with consent checklist and live test | Should | M | 7 | M4 |
| [AGW-AGT-007](../product/FEATURE_INVENTORY.md#agw-agt-007) | Per-client configuration export (Claude Code, Codex, OpenCode, stdio bridge) | Should | S | 2 | M4 |
| [AGW-AGT-008](../product/FEATURE_INVENTORY.md#agw-agt-008) | Agent onboarding wizard (identity mode, tools, policy, client snippet) | Should | M | 7 | M4 |
| [AGW-AGT-010](../product/FEATURE_INVENTORY.md#agw-agt-010) | Agent detail page with activity, sessions and effective tools | Should | S | 2 | M4 |
| [AGW-UX-005](../product/FEATURE_INVENTORY.md#agw-ux-005) | Action-first Overview (needs attention, posture, recent failures) | Should | M | 7 | M4 |
| [AGW-ADM-006](../product/FEATURE_INVENTORY.md#agw-adm-006) | Tenant view (connections, agents and sessions per tenant) | Could | S | 2 | M4 |
| [AGW-UX-006](../product/FEATURE_INVENTORY.md#agw-ux-006) | One provenance-badge pattern instead of repeated disclaimers | Should | S | 2 | M4 |
| [AGW-UX-001](../product/FEATURE_INVENTORY.md#agw-ux-001) | Move styling to Fluent tokens and makeStyles; remove hard-coded colours | Should | L | 15 | M4 |
| [AGW-UX-002](../product/FEATURE_INVENTORY.md#agw-ux-002) | Windows high contrast / forced-colors support | Must | M | 7 | M4 |
| [AGW-UX-007](../product/FEATURE_INVENTORY.md#agw-ux-007) | Loading, empty and error state system (skeletons, retry) | Should | S | 2 | M4 |
| [AGW-UX-003](../product/FEATURE_INVENTORY.md#agw-ux-003) | Fluent Table/DataGrid with sorting, sizing and keyboard navigation | Should | M | 7 | M4 |
| [AGW-ADM-007](../product/FEATURE_INVENTORY.md#agw-adm-007) | Entity search in the command palette | Could | S | 2 | M4 |
| [AGW-TOOL-010](../product/FEATURE_INVENTORY.md#agw-tool-010) | Generated tool reference docs from the catalogue | Could | S | 2 | M4 |
| [AGW-UX-009](../product/FEATURE_INVENTORY.md#agw-ux-009) | Reduced-motion coverage | Could | XS | 0.5 | M4 |
| [AGW-WIQ-001](../product/FEATURE_INVENTORY.md#agw-wiq-001) | Work IQ MCP as an upstream provider behind gateway policy (delegated only) | Should | L | 15 | M5 |
| [AGW-SPO-005](../product/FEATURE_INVENTORY.md#agw-spo-005) | File text retrieval with size caps and label checks | Should | L | 15 | M5 |
| [AGW-WIQ-003](../product/FEATURE_INVENTORY.md#agw-wiq-003) | Pin Work IQ tools to a reviewed allowlist; never auto-expose discovered tools | Should | M | 7 | M5 |
| [AGW-SPO-007](../product/FEATURE_INVENTORY.md#agw-spo-007) | Sensitivity label awareness for file reads | Should | M | 7 | M5 |
| [AGW-INNO-004](../product/FEATURE_INVENTORY.md#agw-inno-004) | Tenant capability discovery report | Should | M | 7 | M5 |
| [AGW-TMO-007](../product/FEATURE_INVENTORY.md#agw-tmo-007) | Mail body retrieval (opt-in, sanitized) | Could | M | 7 | M5 |
| [AGW-WIQ-002](../product/FEATURE_INVENTORY.md#agw-wiq-002) | Tenant capability detection (enablement, policy toggle, licence prerequisites) | Should | M | 7 | M5 |
| [AGW-TMO-006](../product/FEATURE_INVENTORY.md#agw-tmo-006) | Meeting creation (approval) | Should | M | 7 | M5 |
| [AGW-TMO-005](../product/FEATURE_INVENTORY.md#agw-tmo-005) | Free/busy and meeting time suggestions | Should | S | 2 | M5 |
| [AGW-FND-008](../product/FEATURE_INVENTORY.md#agw-fnd-008) | Preview feature flags (Work IQ, Mode A, retrieve) | Could | S | 2 | M5 |
| [AGW-SPO-004](../product/FEATURE_INVENTORY.md#agw-spo-004) | List and list-item read | Should | M | 7 | M5 |
| [AGW-SPO-006](../product/FEATURE_INVENTORY.md#agw-spo-006) | File create/upload (approval) | Could | M | 7 | M5 |
| [AGW-GRAPH-007](../product/FEATURE_INVENTORY.md#agw-graph-007) | Planner task read tool | Should | M | 7 | M5 |
| [AGW-WIQ-004](../product/FEATURE_INVENTORY.md#agw-wiq-004) | Work IQ retrieve behind a preview flag | Could | S | 2 | M5 |
| [AGW-GRAPH-008](../product/FEATURE_INVENTORY.md#agw-graph-008) | Planner task create (approval) | Could | M | 7 | M5 |
| [AGW-GRAPH-009](../product/FEATURE_INVENTORY.md#agw-graph-009) | Group membership read | Could | S | 2 | M5 |
| [AGW-WIQ-005](../product/FEATURE_INVENTORY.md#agw-wiq-005) | Work IQ usage visibility that links to Microsoft cost tools | Could | S | 2 | M5 |
| [AGW-APR-005](../product/FEATURE_INVENTORY.md#agw-apr-005) | Requester self-confirmation path for low-risk delegated writes | Should | M | 7 | M6 |
| [AGW-APR-009](../product/FEATURE_INVENTORY.md#agw-apr-009) | Indeterminate-write reconciliation workflow | Should | S | 2 | M6 |
| [AGW-AGT-005](../product/FEATURE_INVENTORY.md#agw-agt-005) | Agent quotas (daily and monthly call budgets) | Should | S | 2 | M6 |
| [AGW-AUTH-006](../product/FEATURE_INVENTORY.md#agw-auth-006) | Agent client authentication with private_key_jwt or mTLS | Should | L | 15 | M6 |
| [AGW-APR-004](../product/FEATURE_INVENTORY.md#agw-apr-004) | Approval notifications (email, Teams webhook, generic webhook) | Should | M | 7 | M6 |
| [AGW-AGT-004](../product/FEATURE_INVENTORY.md#agw-agt-004) | Agent ownership bound to Entra objects (owner, backup owner) | Should | S | 2 | M6 |
| [AGW-APR-008](../product/FEATURE_INVENTORY.md#agw-apr-008) | Two-approver rule for high-risk tools | Could | M | 7 | M6 |
| [AGW-APR-007](../product/FEATURE_INVENTORY.md#agw-apr-007) | Approval delegation and escalation | Could | M | 7 | M6 |
| [AGW-AUTH-010](../product/FEATURE_INVENTORY.md#agw-auth-010) | Secret references to Key Vault and external secret stores | Should | M | 7 | M7 |
| [AGW-OBS-003](../product/FEATURE_INVENTORY.md#agw-obs-003) | Stream audit events to SIEM (OTLP logs, syslog, Sentinel) | Should | M | 7 | M7 |
| [AGW-OPS-007](../product/FEATURE_INVENTORY.md#agw-ops-007) | Azure reference deployment (Container Apps, managed identity, Key Vault) | Should | M | 7 | M7 |
| [AGW-FND-006](../product/FEATURE_INVENTORY.md#agw-fnd-006) | Online backup and restore of database plus key ring | Should | M | 7 | M7 |
| [AGW-SEC-009](../product/FEATURE_INVENTORY.md#agw-sec-009) | Security alerting (auth-failure spikes, denial spikes, approval anomalies) | Should | M | 7 | M7 |
| [AGW-OBS-002](../product/FEATURE_INVENTORY.md#agw-obs-002) | Scalable audit chain (checkpoints, signed anchors, incremental verify) | Should | M | 7 | M7 |
| [AGW-OPS-006](../product/FEATURE_INVENTORY.md#agw-ops-006) | Reverse-proxy and TLS reference configs | Should | S | 2 | M7 |
| [AGW-FND-003](../product/FEATURE_INVENTORY.md#agw-fnd-003) | Graceful shutdown that drains in-flight approved writes | Should | S | 2 | M7 |
| [AGW-OPS-003](../product/FEATURE_INVENTORY.md#agw-ops-003) | PostgreSQL persistence | Should | L | 15 | M7 |
| [AGW-SEC-011](../product/FEATURE_INVENTORY.md#agw-sec-011) | PII minimisation and retention for audit identity fields | Should | M | 7 | M7 |
| [AGW-OBS-004](../product/FEATURE_INVENTORY.md#agw-obs-004) | Audit retention, archival and pruning with chain continuity | Should | S | 2 | M7 |
| [AGW-FND-007](../product/FEATURE_INVENTORY.md#agw-fnd-007) | Schema upgrade and rollback rehearsal tests | Should | M | 7 | M7 |
| [AGW-OPS-002](../product/FEATURE_INVENTORY.md#agw-ops-002) | Helm install test on kind in CI | Should | M | 7 | M7 |
| [AGW-OBS-006](../product/FEATURE_INVENTORY.md#agw-obs-006) | Dashboard and alert bundle (Grafana JSON, Azure Monitor workbook) | Could | M | 7 | M7 |
| [AGW-OPS-004](../product/FEATURE_INVENTORY.md#agw-ops-004) | Distributed rate limits and Mode A refresh lock | Should | M | 7 | M7 |
| [AGW-OPS-008](../product/FEATURE_INVENTORY.md#agw-ops-008) | Kubernetes egress NetworkPolicy to Entra, Graph and OPA only | Could | S | 2 | M7 |
| [AGW-PERF-001](../product/FEATURE_INVENTORY.md#agw-perf-001) | Load and soak test harness with published SLOs | Should | M | 7 | M7 |
| [AGW-PERF-002](../product/FEATURE_INVENTORY.md#agw-perf-002) | Remove global audit semaphore from the hot path | Should | M | 7 | M7 |
| [AGW-PERF-005](../product/FEATURE_INVENTORY.md#agw-perf-005) | Per-connection circuit breaker during Graph outages | Could | S | 2 | M7 |
| [AGW-PERF-003](../product/FEATURE_INVENTORY.md#agw-perf-003) | Cache agent/connection/policy lookups with version invalidation | Could | S | 2 | M7 |
| [AGW-INNO-003](../product/FEATURE_INVENTORY.md#agw-inno-003) | Least-privilege recommendations from audit history | Could | M | 7 | M8 |
| [AGW-AUTH-016](../product/FEATURE_INVENTORY.md#agw-auth-016) | Microsoft Entra Agent ID identities as agent credentials | Could | L | 15 | M8 |
| [AGW-INNO-001](../product/FEATURE_INVENTORY.md#agw-inno-001) | Interactive permission graph (agent → tool → permission → consent → policy) | Could | L | 15 | M8 |
| [AGW-INNO-007](../product/FEATURE_INVENTORY.md#agw-inno-007) | Security posture report (Zero Trust checklist from configuration) | Could | M | 7 | M8 |
| [AGW-TMO-008](../product/FEATURE_INVENTORY.md#agw-tmo-008) | Teams chat message read | Could | M | 7 | M8 |
| [AGW-APR-010](../product/FEATURE_INVENTORY.md#agw-apr-010) | Approvals through Teams Adaptive Cards | Could | L | 15 | M8 |
| [AGW-INNO-006](../product/FEATURE_INVENTORY.md#agw-inno-006) | Per-correlation activity timeline (request → policy → approval → Graph) | Could | S | 2 | M8 |
| [AGW-AGT-006](../product/FEATURE_INVENTORY.md#agw-agt-006) | Agent labels, groups and trust tiers for policy targeting | Could | M | 7 | M8 |
| [AGW-MCP-006](../product/FEATURE_INVENTORY.md#agw-mcp-006) | MCP prompts (curated, read-only task templates) | Could | S | 2 | M8 |
| [AGW-DX-003](../product/FEATURE_INVENTORY.md#agw-dx-003) | CLI for agents, keys, policy tests and client configs | Could | M | 7 | M8 |
| [AGW-INNO-005](../product/FEATURE_INVENTORY.md#agw-inno-005) | MCP compatibility self-test report | Could | S | 2 | M8 |
| [AGW-MCP-005](../product/FEATURE_INVENTORY.md#agw-mcp-005) | MCP resources for file and site metadata | Could | M | 7 | M8 |
| [AGW-MCP-008](../product/FEATURE_INVENTORY.md#agw-mcp-008) | Change notifications when an agent’s visible tool list changes | Could | M | 7 | M8 |
| [AGW-TOOL-009](../product/FEATURE_INVENTORY.md#agw-tool-009) | Provider SDK for third-party Microsoft providers | Could | XL | 30 | M8 |
| [AGW-MCP-007](../product/FEATURE_INVENTORY.md#agw-mcp-007) | Progress notifications for long tool calls | Could | S | 2 | M8 |
| [AGW-TOOL-007](../product/FEATURE_INVENTORY.md#agw-tool-007) | Tool deprecation and sunset metadata | Could | S | 2 | M8 |
| [AGW-SPO-008](../product/FEATURE_INVENTORY.md#agw-spo-008) | Version history read | Could | S | 2 | M8 |
| [AGW-GRAPH-005](../product/FEATURE_INVENTORY.md#agw-graph-005) | Graph JSON batching for multi-item reads | Could | M | 7 | M8 |
| [AGW-DX-006](../product/FEATURE_INVENTORY.md#agw-dx-006) | Dev container | Could | S | 2 | M8 |
| [AGW-SEC-008](../product/FEATURE_INVENTORY.md#agw-sec-008) | Independent penetration test and threat-model review | Must | L | 15 | M9 |
| [AGW-SEC-006](../product/FEATURE_INVENTORY.md#agw-sec-006) | Signed container images with provenance attestations | Should | M | 7 | M9 |
| [AGW-SEC-007](../product/FEATURE_INVENTORY.md#agw-sec-007) | Publish SBOM with releases | Should | S | 2 | M9 |
| [AGW-OPS-005](../product/FEATURE_INVENTORY.md#agw-ops-005) | Multi-replica high availability | Could | L | 15 | M9 |
| [AGW-UX-008](../product/FEATURE_INVENTORY.md#agw-ux-008) | Manual screen-reader and keyboard audit (NVDA, JAWS, VoiceOver) | Must | M | 7 | M9 |
| [AGW-UX-010](../product/FEATURE_INVENTORY.md#agw-ux-010) | Localization readiness (string extraction) | Could | L | 15 | M9 |

