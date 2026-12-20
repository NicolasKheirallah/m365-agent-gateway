# MoSCoW prioritization

**Date:** 2026-12-19 · **Baseline:** `0.1.0-alpha` at `aa1a6dc` · **Classified items:** Must: 22 · Should: 92 · Could: 41 · Won't: 14 · Shipped baseline: 28

Item details, evidence and scores live in [FEATURE_INVENTORY.md](FEATURE_INVENTORY.md). This file is
the decision view: what we build, in what order, and what we deliberately do not build.

## Executive summary

### Current maturity

An **honest, well-tested alpha with a narrow scope**. The gateway exposes 11 reviewed Microsoft 365
tools over a stateless MCP endpoint, with three explicit identity modes (interactive delegated,
On-Behalf-Of, application), a deny-by-default policy engine, exact-argument single-use approvals for
every write and a hash-chained audit trail. 90 backend tests and 25 console unit tests passed when
re-run for this audit; core identity paths were validated in one private tenant on 2026-12-19.
It is single-node, single-tenant in practice, and not production-ready, which its own documentation
already states.

### Major strengths

1. **Approval integrity** ([AGW-APR-001](FEATURE_INVENTORY.md#agw-apr-001)): canonical argument
   hashing, encryption at rest, binding to identity, policy version and tool version, conditional
   single consumption, and `Indeterminate` handling for uncertain writes. Better than any reviewed
   competitor’s documented approval model.
2. **Identity discipline**: no fallback between modes, agent keys refused for OBO/delegated
   connections, tokens never returned to agents.
3. **Safe execution path**: one pipeline, compile-time tool catalogue, strict schemas, output
   sanitization, no raw Graph proxy.
4. **Evidence culture**: research briefs with primary sources, recorded live validation, explicit
   "not verified" labels.

### Major weaknesses

1. **The administrative plane trusts too broadly.** One admin role, no tenant pinning, no
   separation of duties, and a static bootstrap key that never retires.
2. **Secrets at rest depend on an unprotected key ring** stored beside the database.
3. **Scope is thin for real agent work**: 11 tools, no people lookup, no drafts, no Teams discovery,
   OneDrive-only search, no pagination.
4. **Onboarding requires Entra expertise**: raw-token console login, JSON policy editing, no
   consent preflight, no troubleshooter.
5. **Operations are single-node and unexercised**: containers and Helm never run; no backup
   automation; audit growth unbounded.

### Critical security findings (detail in [SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md))

| ID | Finding | Severity | Fix |
|---|---|---|---|
| SR-01 | Admin role accepted from any allowed tenant, including customer tenants | **High** (Critical if the API app is multi-tenant) | [AGW-AUTH-001](FEATURE_INVENTORY.md#agw-auth-001) |
| SR-02 | Data Protection keys unencrypted on the database volume | **High** | [AGW-AUTH-002](FEATURE_INVENTORY.md#agw-auth-002) |
| SR-03 | Approver may approve their own request; one role does everything | **High** | [AGW-APR-002](FEATURE_INVENTORY.md#agw-apr-002), [AGW-SEC-001](FEATURE_INVENTORY.md#agw-sec-001) |
| SR-04 | Any tenant user can mint a Mode A session for any Mode A agent | **Medium** | [AGW-AUTH-007](FEATURE_INVENTORY.md#agw-auth-007) |
| SR-05 | No recipient constraints on `m365_send_email` | **Medium** | [AGW-TOOL-003](FEATURE_INVENTORY.md#agw-tool-003) |
| SR-06 | Non-expiring bearer agent keys unlock tenant-wide app permissions | **Medium** | [AGW-AUTH-005](FEATURE_INVENTORY.md#agw-auth-005), [AGW-SPO-003](FEATURE_INVENTORY.md#agw-spo-003) |

### Most important missing capabilities

Admin RBAC and tenant pinning, emergency stop, MCP Protected Resource Metadata, argument
constraints, Entra sign-in for the console, consent preflight and troubleshooting, Teams discovery,
mail drafts, people lookup, and Microsoft Search-backed file search.

### Recommended product direction

Be **the governed Microsoft 365 tool plane for self-hosted and non-Microsoft agents**: deep,
reviewed Microsoft 365 tools with correct identity and human control, not a general MCP gateway and
not an agent platform. Integrate with Microsoft’s own surfaces (Work IQ as an upstream provider,
Entra Agent ID as an identity option) instead of competing with Agent 365 on breadth. The detailed
argument is in [DIFFERENTIATION_STRATEGY.md](DIFFERENTIATION_STRATEGY.md).

## Must have

Without these the gateway is not safe to put in front of real tenant data or not usable by the
clients it targets. Sorted by score inside the class.

| ID | Feature | Status | Effort | Score | Milestone | Depends on | Rationale |
|---|---|---|---|---:|---|---|---|
| [AGW-AGT-009](FEATURE_INVENTORY.md#agw-agt-009) | Emergency stop: freeze all agents or force read-only gateway-wide | M | S | 80 | M1 | — | Incident response needs one action that halts every write (and optionally every call) and is audited. |
| [AGW-AUTH-001](FEATURE_INVENTORY.md#agw-auth-001) | Pin administrator tokens to a home tenant; tenant-scope the admin plane | M | S | 77 | M1 | — | If the gateway API app is multi-tenant, a customer tenant admin can assign themselves Gateway.Administrator and administer every tenant. Critical for any multi-tenant deployment. |
| [AGW-TOOL-003](FEATURE_INVENTORY.md#agw-tool-003) | Policy argument constraints (recipient domains, site/team allowlists, ranges) | M | M | 77 | M3 | — | Email to arbitrary external recipients is the main exfiltration path; today only a human reviewer stands in the way. |
| [AGW-AUTH-003](FEATURE_INVENTORY.md#agw-auth-003) | MCP Protected Resource Metadata (RFC 9728) and WWW-Authenticate challenges | P | M | 74 | M1 | — | MCP 2026-07-28 requires PRM for servers that use the OAuth profile. Without it, standards-compliant clients cannot discover Entra and Mode B stays a manual setup. Remaining: live client validation and a scope parameter in challenges. |
| [AGW-FND-001](FEATURE_INVENTORY.md#agw-fnd-001) | Fail-fast production configuration validator | P | S | 74 | M1 | — | Unsafe production settings (HTTP PublicBaseUrl, unprotected key ring, client secrets in plain config, bootstrap key on) are accepted silently today. |
| [AGW-SEC-001](FEATURE_INVENTORY.md#agw-sec-001) | Admin RBAC: Administrator, Approver, Auditor, Operator | M | M | 73 | M1 | AGW-AUTH-001 | Approvers should not edit policy; auditors should not approve. Separation of duties is a baseline enterprise expectation. |
| [AGW-POL-007](FEATURE_INVENTORY.md#agw-pol-007) | Tool-level kill switch across all policies | M | S | 72 | M1 | AGW-AGT-009 | Needed when a tool or Graph API is found faulty. |
| [AGW-AUTH-005](FEATURE_INVENTORY.md#agw-auth-005) | Agent key expiry, rotation reminders and optional source-network binding | P | S | 71 | M1 | — | A static non-expiring bearer key unlocks application-permission connections (tenant-wide Sites.Read.All). Expiry limits the damage of a leaked key. |
| [AGW-APR-002](FEATURE_INVENTORY.md#agw-apr-002) | Block self-approval (approver must differ from requesting user) | M | XS | 70 | M1 | — | An Entra admin who is also the OBO/Mode A user can approve their own agent’s write. |
| [AGW-AUTH-002](FEATURE_INVENTORY.md#agw-auth-002) | Encrypt the Data Protection key ring at rest; external key store option | M | M | 70 | M1 | — | Approval arguments and Mode A refresh-token caches are only as safe as an unencrypted XML key next to the database. A copied volume or backup exposes them. |
| [AGW-AUTH-017](FEATURE_INVENTORY.md#agw-auth-017) | Entra sign-in for the admin console (OIDC + PKCE in the browser) | M | M | 70 | M4 | AGW-AUTH-001, AGW-SEC-001 | Pasting bearer tokens is unusable and trains admins in unsafe habits. Shared deployments need a real sign-in. |
| [AGW-SPO-003](FEATURE_INVENTORY.md#agw-spo-003) | Sites.Selected for application mode | M | M | 70 | M2 | — | Tenant-wide app permissions are rarely approvable by security teams; Sites.Selected scopes app access to named sites. Site and drive-item search do not support Sites.Selected, so search tools are hidden on such connections. |
| [AGW-AUTH-007](FEATURE_INVENTORY.md#agw-auth-007) | Mode A: per-agent allowed users/groups and assignment-required check | P | S | 69 | M1 | — | Before per-agent lists, any user who can consent in the tenant could mint a session for any Mode A agent whose ID they know. Per-agent user lists are enforced; the opt-in requirement refuses agents with no list. Group assignment needs a product decision and a live tenant. |
| [AGW-APR-003](FEATURE_INVENTORY.md#agw-apr-003) | Cap pending approvals per agent and per user | M | XS | 67 | M1 | — | An agent can fill the queue with near-identical requests (approval fatigue). |
| [AGW-SEC-002](FEATURE_INVENTORY.md#agw-sec-002) | Bootstrap key retirement once an Entra admin exists | P | S | 66 | M1 | AGW-AUTH-001 | A shared static admin key is the most valuable secret in the system. |
| [AGW-AUTH-018](FEATURE_INVENTORY.md#agw-auth-018) | Live validation of CA/MFA denial, wrong-tenant and guest paths | PL | M | 62 | M2 | — | Negative identity paths are the ones attackers use; they are unverified against a real tenant. |
| [AGW-MCP-003](FEATURE_INVENTORY.md#agw-mcp-003) | MCP 2026-07-28 conformance suite (discover, version errors, header mirroring) | P | M | 62 | M1 | — | Protocol drift between SDK versions breaks every client at once. |
| [AGW-OPS-001](FEATURE_INVENTORY.md#agw-ops-001) | Container build and smoke test executed in CI | P | S | 62 | M1 | — | Deployment assets that were never executed should not be offered to users. |
| [AGW-SEC-008](FEATURE_INVENTORY.md#agw-sec-008) | Independent penetration test and threat-model review | PL | L | 61 | M9 | — | Release gate for 1.0. |
| [AGW-MCP-002](FEATURE_INVENTORY.md#agw-mcp-002) | Validate Origin on /mcp (DNS-rebinding protection) | M | XS | 59 | M1 | — | Spec MUST. Risk is reduced because agent keys are bearer headers, but a loopback gateway is the classic rebinding target. |
| [AGW-UX-002](FEATURE_INVENTORY.md#agw-ux-002) | Windows high contrast / forced-colors support | M | M | 49 | M4 | AGW-UX-001 | Accessibility requirement for Microsoft-ecosystem customers. |
| [AGW-UX-008](FEATURE_INVENTORY.md#agw-ux-008) | Manual screen-reader and keyboard audit (NVDA, JAWS, VoiceOver) | PL | M | 47 | M9 | — | Automated checks catch roughly a third of issues. |


## Should have

High value for usability, governance and operations. The list is long on purpose; the 1.0 scope in
[ESTIMATES.md](../planning/ESTIMATES.md#scope-cut-for-10) keeps only the Shoulds scheduled for M1–M4
and defers the rest.

| ID | Feature | Status | Effort | Score | Milestone | Depends on | Rationale |
|---|---|---|---|---:|---|---|---|
| [AGW-ADM-004](FEATURE_INVENTORY.md#agw-adm-004) | Authentication troubleshooter (decoded claims, aud/scp/roles checks, no secrets) | M | M | 71 | M4 | — | Token audience and scope mistakes are the most common Entra support issue. |
| [AGW-POL-005](FEATURE_INVENTORY.md#agw-pol-005) | Saved policy test scenarios run on every save | P | M | 71 | M3 | — | Regression tests for policy are what makes non-experts safe editing it. |
| [AGW-ADM-002](FEATURE_INVENTORY.md#agw-adm-002) | Policy Studio structured rule builder with JSON as advanced mode | M | L | 70 | M4 | AGW-POL-005, AGW-POL-006 | Raw JSON is the main barrier for administrators who are not developers. |
| [AGW-ADM-005](FEATURE_INVENTORY.md#agw-adm-005) | Effective-access view per agent (tools × mode × consent × policy) | M | M | 70 | M4 | AGW-TOOL-005 | Answers "what can this agent actually do?" in one place; precursor to the permission graph. |
| [AGW-APR-006](FEATURE_INVENTORY.md#agw-apr-006) | Rich approval preview (rendered email, external-recipient warning, diff) | P | S | 70 | M4 | — | Reviewers approve what they understand; raw JSON hides external recipients. |
| [AGW-TMO-003](FEATURE_INVENTORY.md#agw-tmo-003) | Create mail draft (reversible alternative to send) | M | S | 70 | M2 | — | A draft lets the user review in Outlook; safer default for most agent mail tasks. |
| [AGW-APR-005](FEATURE_INVENTORY.md#agw-apr-005) | Requester self-confirmation path for low-risk delegated writes | M | M | 69 | M6 | AGW-AUTH-017, AGW-APR-002 | A user drafting their own email should not need an admin. Confirmation must be authenticated by Entra in the gateway UI, never by the agent client. |
| [AGW-WIQ-001](FEATURE_INVENTORY.md#agw-wiq-001) | Work IQ MCP as an upstream provider behind gateway policy (delegated only) | PL | L | 69 | M5 | AGW-AUTH-007, AGW-TOOL-003, AGW-WIQ-002 | Work IQ is GA and delegated-only; proxying it under gateway policy and approvals is a credible differentiator, but tenant licensing and enablement gate it. |
| [AGW-ADM-003](FEATURE_INVENTORY.md#agw-adm-003) | Connection setup wizard with consent checklist and live test | P | M | 68 | M4 | AGW-TOOL-005 | Connection setup is where most first-run failures happen. |
| [AGW-INNO-002](FEATURE_INVENTORY.md#agw-inno-002) | Policy impact analysis ("what changes if I save this") | P | M | 68 | M3 | AGW-POL-005 | Replays recent audited requests against the draft policy. |
| [AGW-TOOL-004](FEATURE_INVENTORY.md#agw-tool-004) | Mark Microsoft 365 content in tool output as untrusted | M | S | 68 | M2 | — | Subjects and file names are attacker-controlled text that agents read as context. |
| [AGW-AUTH-010](FEATURE_INVENTORY.md#agw-auth-010) | Secret references to Key Vault and external secret stores | PL | M | 67 | M7 | AGW-AUTH-009 | Client secrets in environment variables are the weakest supported option. |
| [AGW-FND-004](FEATURE_INVENTORY.md#agw-fnd-004) | Enforced deployment profiles (LocalDeveloper, SelfHosted, Enterprise) | P | S | 67 | M1 | AGW-FND-001 | Profiles make safe defaults explicit instead of scattered environment checks. |
| [AGW-GRAPH-004](FEATURE_INVENTORY.md#agw-graph-004) | Microsoft Search API for files across SharePoint and OneDrive | M | M | 67 | M2 | — | The tool name promises enterprise file search; users will expect SharePoint results. |
| [AGW-OBS-003](FEATURE_INVENTORY.md#agw-obs-003) | Stream audit events to SIEM (OTLP logs, syslog, Sentinel) | PL | M | 67 | M7 | — | An external copy is the real defence against chain rewrite by a DB owner. |
| [AGW-SPO-005](FEATURE_INVENTORY.md#agw-spo-005) | File text retrieval with size caps and label checks | M | L | 67 | M5 | AGW-SPO-007, AGW-TOOL-004 | The most requested capability and the riskiest read; needs label awareness and output limits. |
| [AGW-WIQ-003](FEATURE_INVENTORY.md#agw-wiq-003) | Pin Work IQ tools to a reviewed allowlist; never auto-expose discovered tools | M | M | 67 | M5 | AGW-WIQ-001 | Upstream tool lists change; each tool needs a reviewed schema hash. |
| [AGW-POL-003](FEATURE_INVENTORY.md#agw-pol-003) | Policy rules that require approval (reads, users, resources) | B | M | 66 | M3 | — | Approval is fixed per tool; admins cannot require review for, say, mail reads of a VIP mailbox. |
| [AGW-TOOL-005](FEATURE_INVENTORY.md#agw-tool-005) | Per-connection tool readiness preflight (consent and permission check) | P | M | 66 | M2 | — | Operators discover missing consent on the first failed agent call. |
| [AGW-APR-009](FEATURE_INVENTORY.md#agw-apr-009) | Indeterminate-write reconciliation workflow | P | S | 65 | M6 | — | Operators need a place to close the loop on uncertain writes. |
| [AGW-OPS-007](FEATURE_INVENTORY.md#agw-ops-007) | Azure reference deployment (Container Apps, managed identity, Key Vault) | M | M | 65 | M7 | AGW-AUTH-010 | The Microsoft-centric audience will deploy on Azure first. |
| [AGW-AGT-005](FEATURE_INVENTORY.md#agw-agt-005) | Agent quotas (daily and monthly call budgets) | M | S | 64 | M6 | — | Per-minute limits do not stop slow, sustained exfiltration. |
| [AGW-AUTH-004](FEATURE_INVENTORY.md#agw-auth-004) | Continuous Access Evaluation (cp1) and claims-challenge propagation | M | M | 64 | M2 | AGW-AUTH-003 | Without CAE, user disablement or location changes take up to token lifetime to take effect, and claims challenges surface as opaque failures. |
| [AGW-AUTH-006](FEATURE_INVENTORY.md#agw-auth-006) | Agent client authentication with private_key_jwt or mTLS | M | L | 64 | M6 | AGW-AUTH-005 | Proof-of-possession removes the replayable shared secret for headless agents. |
| [AGW-FND-006](FEATURE_INVENTORY.md#agw-fnd-006) | Online backup and restore of database plus key ring | M | M | 64 | M7 | AGW-AUTH-002 | Losing the key ring makes approvals and Mode A caches unreadable; backups must capture both consistently. |
| [AGW-SEC-009](FEATURE_INVENTORY.md#agw-sec-009) | Security alerting (auth-failure spikes, denial spikes, approval anomalies) | M | M | 64 | M7 | AGW-OBS-003 | Detection matters as much as prevention. |
| [AGW-SPO-007](FEATURE_INVENTORY.md#agw-spo-007) | Sensitivity label awareness for file reads | M | M | 64 | M5 | — | Label-aware denial is an enterprise expectation for content retrieval. |
| [AGW-AGT-007](FEATURE_INVENTORY.md#agw-agt-007) | Per-client configuration export (Claude Code, Codex, OpenCode, stdio bridge) | P | S | 63 | M4 | — | Most onboarding friction is copying the right snippet with the right env variable name. |
| [AGW-GRAPH-006](FEATURE_INVENTORY.md#agw-graph-006) | People and user lookup tool (User.ReadBasic.All / People.Read) | M | S | 62 | M2 | — | Agents need recipient resolution before drafting mail or meetings. |
| [AGW-INNO-004](FEATURE_INVENTORY.md#agw-inno-004) | Tenant capability discovery report | M | M | 62 | M5 | AGW-TOOL-005, AGW-WIQ-002 | Shows consent, licences and Work IQ enablement before agents fail. |
| [AGW-POL-009](FEATURE_INVENTORY.md#agw-pol-009) | Decision explanations (matched rule, unmet conditions) | P | S | 62 | M3 | — | Shortens policy troubleshooting. |
| [AGW-SEC-010](FEATURE_INVENTORY.md#agw-sec-010) | Prompt-injection test corpus for tool outputs | P | S | 62 | M2 | AGW-TOOL-004 | Demonstrates the gateway’s claims about agent-facing data. |
| [AGW-AGT-008](FEATURE_INVENTORY.md#agw-agt-008) | Agent onboarding wizard (identity mode, tools, policy, client snippet) | M | M | 61 | M4 | AGW-AGT-007 | Choosing between Modes A/B/C is the hardest decision for new operators. |
| [AGW-AGT-010](FEATURE_INVENTORY.md#agw-agt-010) | Agent detail page with activity, sessions and effective tools | P | S | 61 | M4 | AGW-ADM-007 | Investigation currently spans three pages. |
| [AGW-AUTH-009](FEATURE_INVENTORY.md#agw-auth-009) | Credential hot reload (secret/cert rotation without restart) | M | S | 61 | M2 | — | Credential rotation currently requires a restart, which discourages rotation. |
| [AGW-FND-009](FEATURE_INVENTORY.md#agw-fnd-009) | Published, stable error-code catalogue | P | S | 61 | M2 | — | Agents and operators need machine-stable codes with documented remediation. |
| [AGW-POL-006](FEATURE_INVENTORY.md#agw-pol-006) | Policy version diff view | M | S | 61 | M3 | — | Reviewers cannot see what changed. |
| [AGW-APR-004](FEATURE_INVENTORY.md#agw-apr-004) | Approval notifications (email, Teams webhook, generic webhook) | M | M | 60 | M6 | AGW-SEC-001 | Pending approvals expire unseen; TTL default is 15 minutes. |
| [AGW-AUTH-019](FEATURE_INVENTORY.md#agw-auth-019) | Guest (B2B) and multi-tenant identity rules documented and tested | M | S | 60 | M2 | AGW-AUTH-001 | Guest tokens carry the resource tenant tid and a different oid; behaviour must be explicit. |
| [AGW-POL-004](FEATURE_INVENTORY.md#agw-pol-004) | Two-person review for policy changes | M | M | 60 | M3 | AGW-SEC-001 | A single compromised admin can widen every agent’s access. |
| [AGW-POL-008](FEATURE_INVENTORY.md#agw-pol-008) | Entra group targeting in policy rules | M | M | 60 | M3 | — | Per-user lists do not scale; groups are how tenants manage access. |
| [AGW-WIQ-002](FEATURE_INVENTORY.md#agw-wiq-002) | Tenant capability detection (enablement, policy toggle, licence prerequisites) | M | M | 60 | M5 | — | Prevents opaque 403s; nothing should be advertised to agents until detected. |
| [AGW-AGT-004](FEATURE_INVENTORY.md#agw-agt-004) | Agent ownership bound to Entra objects (owner, backup owner) | P | S | 59 | M6 | AGW-AUTH-017 | Ownership drives approvals routing, reviews and incident contact. |
| [AGW-OBS-002](FEATURE_INVENTORY.md#agw-obs-002) | Scalable audit chain (checkpoints, signed anchors, incremental verify) | M | M | 59 | M7 | — | Verification time and append contention grow with history. |
| [AGW-OPS-006](FEATURE_INVENTORY.md#agw-ops-006) | Reverse-proxy and TLS reference configs | P | S | 59 | M7 | — | Most deployments fail at TLS and forwarded headers. |
| [AGW-TMO-006](FEATURE_INVENTORY.md#agw-tmo-006) | Meeting creation (approval) | M | M | 59 | M5 | AGW-TMO-005, AGW-TOOL-003 | Natural next write after email. |
| [AGW-UX-005](FEATURE_INVENTORY.md#agw-ux-005) | Action-first Overview (needs attention, posture, recent failures) | I | M | 59 | M4 | — | The first screen should say what needs action, not restate counters. |
| [AGW-AUTH-011](FEATURE_INVENTORY.md#agw-auth-011) | Consistent sovereign-cloud profile (authority, Graph host, scope prefix) | B | S | 58 | M2 | — | A GCC High or 21Vianet connection would request tokens for the wrong audience. Either fix or declare sovereign clouds unsupported. |
| [AGW-OBS-005](FEATURE_INVENTORY.md#agw-obs-005) | OpenTelemetry spans for policy, token, approval and provider stages | P | S | 58 | M2 | — | Gateway overhead cannot be separated from Graph latency today. |
| [AGW-AGT-002](FEATURE_INVENTORY.md#agw-agt-002) | Record agent last-used time | B | XS | 57 | M1 | — | The console shows a field that is always empty; stale-agent detection depends on it. |
| [AGW-DX-004](FEATURE_INVENTORY.md#agw-dx-004) | Mock provider fault injection (403, 404, 429, timeout, indeterminate) | P | S | 57 | M2 | — | Lets client developers test error handling without a tenant. |
| [AGW-FND-003](FEATURE_INVENTORY.md#agw-fnd-003) | Graceful shutdown that drains in-flight approved writes | P | S | 57 | M7 | — | A rolling restart mid-write produces Indeterminate approvals that need manual reconciliation. |
| [AGW-GRAPH-002](FEATURE_INVENTORY.md#agw-graph-002) | Honour Retry-After; bounded jittered retry for reads only | P | S | 57 | M2 | — | Agents retry blindly; Graph throttling guidance requires honouring Retry-After. |
| [AGW-TMO-004](FEATURE_INVENTORY.md#agw-tmo-004) | Teams and channel discovery | M | S | 57 | M2 | — | The only Teams write tool is unusable without out-of-band IDs. |
| [AGW-DX-001](FEATURE_INVENTORY.md#agw-dx-001) | One-command demo (compose up with mock provider) | P | S | 56 | M2 | AGW-OPS-001 | First-run time decides adoption. |
| [AGW-FND-010](FEATURE_INVENTORY.md#agw-fnd-010) | End-to-end deadline budget (token + policy + provider) | P | S | 56 | M2 | — | A slow Entra endpoint can hold a request beyond the tool timeout. |
| [AGW-OBS-007](FEATURE_INVENTORY.md#agw-obs-007) | Streaming NDJSON audit export with cursor | I | S | 56 | M3 | — | Investigations need full ranges. |
| [AGW-SEC-012](FEATURE_INVENTORY.md#agw-sec-012) | Pre-authentication request limiting per client IP | P | S | 56 | M1 | — | Invalid-token floods still cost a DB query and a JWT parse each. |
| [AGW-TMO-005](FEATURE_INVENTORY.md#agw-tmo-005) | Free/busy and meeting time suggestions | M | S | 56 | M5 | — | High-value scheduling read. |
| [AGW-GRAPH-003](FEATURE_INVENTORY.md#agw-graph-003) | Pass client-request-id and capture Graph request-id | M | XS | 55 | M2 | — | Microsoft support cases need the Graph request-id. |
| [AGW-OPS-003](FEATURE_INVENTORY.md#agw-ops-003) | PostgreSQL persistence | PL | L | 55 | M7 | — | Required for HA and for organisations that will not run SQLite in production. |
| [AGW-OSS-002](FEATURE_INVENTORY.md#agw-oss-002) | Versioning and compatibility policy for tool contracts and admin API | M | S | 55 | M2 | AGW-TOOL-002 | Agents depend on tool schemas; breaking them silently breaks automations. |
| [AGW-PERF-004](FEATURE_INVENTORY.md#agw-perf-004) | Per-agent in-flight concurrency limit | M | S | 55 | M2 | — | Bursty agents can exhaust Graph throttling budgets for everyone. |
| [AGW-DX-005](FEATURE_INVENTORY.md#agw-dx-005) | Troubleshooting guide indexed by error code | P | S | 54 | M2 | AGW-FND-009 | Pairs with the error catalogue. |
| [AGW-GRAPH-010](FEATURE_INVENTORY.md#agw-graph-010) | Graph error detail mapping with inner error codes | P | S | 54 | M2 | — | Distinguishes mailbox-not-found from consent problems. |
| [AGW-OSS-001](FEATURE_INVENTORY.md#agw-oss-001) | Release automation (tags, notes, artifacts) | M | S | 54 | M2 | — | Prerequisite for signed artifacts and SBOM publication. |
| [AGW-OSS-006](FEATURE_INVENTORY.md#agw-oss-006) | "Adding a tool" contributor checklist | M | S | 54 | M2 | — | Tool review is the core security process of the project. |
| [AGW-SEC-005](FEATURE_INVENTORY.md#agw-sec-005) | Secret scanning in CI (gitleaks or equivalent) | P | XS | 54 | M1 | — | Cheap, standard control. |
| [AGW-SEC-006](FEATURE_INVENTORY.md#agw-sec-006) | Signed container images with provenance attestations | PL | M | 54 | M9 | AGW-OSS-001 | Required by many enterprise intake processes. |
| [AGW-SEC-011](FEATURE_INVENTORY.md#agw-sec-011) | PII minimisation and retention for audit identity fields | M | M | 54 | M7 | AGW-OBS-004 | GDPR-style deletion and retention questions will come from every enterprise. |
| [AGW-SPO-004](FEATURE_INVENTORY.md#agw-spo-004) | List and list-item read | M | M | 54 | M5 | — | SharePoint lists hold much of the structured data agents ask about. |
| [AGW-TOOL-002](FEATURE_INVENTORY.md#agw-tool-002) | Per-tool semantic versions that change with contract changes | I | XS | 54 | M2 | — | Approval binding includes ToolVersion, which only helps if versions actually change. |
| [AGW-TOOL-006](FEATURE_INVENTORY.md#agw-tool-006) | Opaque pagination cursors for list tools | M | M | 54 | M2 | — | Agents cannot see past the first 25 results. |
| [AGW-MCP-011](FEATURE_INVENTORY.md#agw-mcp-011) | Real-client compatibility run in CI | P | S | 53 | M2 | — | Client regressions are found by users today. |
| [AGW-OBS-004](FEATURE_INVENTORY.md#agw-obs-004) | Audit retention, archival and pruning with chain continuity | M | S | 53 | M7 | AGW-OBS-002 | SQLite growth is unbounded. |
| [AGW-UX-006](FEATURE_INVENTORY.md#agw-ux-006) | One provenance-badge pattern instead of repeated disclaimers | I | S | 53 | M4 | — | Repetition trains users to ignore the one warning that matters. |
| [AGW-AUTH-008](FEATURE_INVENTORY.md#agw-auth-008) | Bounded, partitioned OBO token cache | M | S | 52 | M2 | — | OBO cache entries grow with every distinct user; long-running gateways leak memory. |
| [AGW-FND-007](FEATURE_INVENTORY.md#agw-fnd-007) | Schema upgrade and rollback rehearsal tests | PL | M | 52 | M7 | — | Needed before any user upgrades a populated database. |
| [AGW-GRAPH-007](FEATURE_INVENTORY.md#agw-graph-007) | Planner task read tool | M | M | 52 | M5 | — | Common agent use case; read-only first. |
| [AGW-OPS-002](FEATURE_INVENTORY.md#agw-ops-002) | Helm install test on kind in CI | P | M | 52 | M7 | AGW-OPS-001 | Same reasoning for Kubernetes. |
| [AGW-TOOL-008](FEATURE_INVENTORY.md#agw-tool-008) | Recorded-response contract tests for every Graph tool | P | M | 52 | M2 | — | Graph response drift would otherwise surface as Indeterminate writes. |
| [AGW-DX-002](FEATURE_INVENTORY.md#agw-dx-002) | OpenAPI document for the admin API | M | S | 51 | M3 | — | Enables generated clients and automation. |
| [AGW-OPS-004](FEATURE_INVENTORY.md#agw-ops-004) | Distributed rate limits and Mode A refresh lock | PL | M | 51 | M7 | AGW-OPS-003 | Prerequisite for more than one replica. |
| [AGW-PERF-001](FEATURE_INVENTORY.md#agw-perf-001) | Load and soak test harness with published SLOs | M | M | 50 | M7 | — | All performance claims are currently unverified. |
| [AGW-SEC-007](FEATURE_INVENTORY.md#agw-sec-007) | Publish SBOM with releases | I | S | 50 | M9 | AGW-OSS-001 | Generation exists; publication does not. |
| [AGW-UX-001](FEATURE_INVENTORY.md#agw-ux-001) | Move styling to Fluent tokens and makeStyles; remove hard-coded colours | I | L | 49 | M4 | — | Hard-coded colours break theme switching and high contrast and make the UI drift from Fluent 2. |
| [AGW-OSS-004](FEATURE_INVENTORY.md#agw-oss-004) | Documentation consolidation and single status source | I | M | 48 | M3 | — | Every change edits five files; drift is inevitable. |
| [AGW-PERF-002](FEATURE_INVENTORY.md#agw-perf-002) | Remove global audit semaphore from the hot path | M | M | 48 | M7 | AGW-OBS-002 | Serialises all tool calls on one lock. |
| [AGW-UX-007](FEATURE_INVENTORY.md#agw-ux-007) | Loading, empty and error state system (skeletons, retry) | P | S | 48 | M4 | — | Consistency and perceived performance. |
| [AGW-UX-003](FEATURE_INVENTORY.md#agw-ux-003) | Fluent Table/DataGrid with sorting, sizing and keyboard navigation | P | M | 47 | M4 | — | Lists are the primary surface of an admin console. |
| [AGW-UX-004](FEATURE_INVENTORY.md#agw-ux-004) | Fix shell layout: full-height navigation rail | B | XS | 41 | M1 | — | Visible defect on every long page. |
| [AGW-OSS-003](FEATURE_INVENTORY.md#agw-oss-003) | Issue and pull-request templates | M | XS | 40 | M1 | — | Standard contributor hygiene. |


## Could have

| ID | Feature | Status | Effort | Score | Milestone | Depends on | Rationale |
|---|---|---|---|---:|---|---|---|
| [AGW-INNO-003](FEATURE_INVENTORY.md#agw-inno-003) | Least-privilege recommendations from audit history | M | M | 63 | M8 | AGW-INNO-002 | Deterministic (unused tools/scopes), no LLM. |
| [AGW-TMO-007](FEATURE_INVENTORY.md#agw-tmo-007) | Mail body retrieval (opt-in, sanitized) | M | M | 62 | M5 | AGW-TOOL-004 | High value, high injection risk; keep opt-in per policy. |
| [AGW-AUTH-016](FEATURE_INVENTORY.md#agw-auth-016) | Microsoft Entra Agent ID identities as agent credentials | M | L | 61 | M8 | AGW-AUTH-006 | Aligns agent identity with Microsoft’s own model, but the surface is new; evaluate after core is stable. |
| [AGW-INNO-001](FEATURE_INVENTORY.md#agw-inno-001) | Interactive permission graph (agent → tool → permission → consent → policy) | M | L | 61 | M8 | AGW-ADM-005 | Strong differentiator; build the tabular effective-access view first. |
| [AGW-INNO-007](FEATURE_INVENTORY.md#agw-inno-007) | Security posture report (Zero Trust checklist from configuration) | P | M | 59 | M8 | AGW-FND-001 | Extend existing findings rather than build a new product. |
| [AGW-TMO-008](FEATURE_INVENTORY.md#agw-tmo-008) | Teams chat message read | M | M | 59 | M8 | AGW-TOOL-004 | Privacy-heavy; defer. |
| [AGW-APR-008](FEATURE_INVENTORY.md#agw-apr-008) | Two-approver rule for high-risk tools | M | M | 57 | M6 | AGW-SEC-001 | High-assurance tenants ask for it; most do not need it. |
| [AGW-APR-010](FEATURE_INVENTORY.md#agw-apr-010) | Approvals through Teams Adaptive Cards | M | L | 56 | M8 | AGW-APR-004, AGW-AUTH-017 | Needs a bot registration and Entra SSO in Teams; worth it after web approvals mature. |
| [AGW-INNO-006](FEATURE_INVENTORY.md#agw-inno-006) | Per-correlation activity timeline (request → policy → approval → Graph) | P | S | 56 | M8 | — | Replay of what happened, not re-execution. |
| [AGW-FND-008](FEATURE_INVENTORY.md#agw-fnd-008) | Preview feature flags (Work IQ, Mode A, retrieve) | P | S | 55 | M5 | — | Useful once preview APIs land; not needed before Work IQ. |
| [AGW-ADM-006](FEATURE_INVENTORY.md#agw-adm-006) | Tenant view (connections, agents and sessions per tenant) | M | S | 53 | M4 | AGW-AUTH-001 | Useful once more than one tenant is connected. |
| [AGW-AGT-006](FEATURE_INVENTORY.md#agw-agt-006) | Agent labels, groups and trust tiers for policy targeting | M | M | 53 | M8 | AGW-POL-003 | Helps at 20+ agents; premature for current scale. |
| [AGW-SPO-006](FEATURE_INVENTORY.md#agw-spo-006) | File create/upload (approval) | M | M | 53 | M5 | AGW-TOOL-003 | Writes after reads are proven. |
| [AGW-WIQ-004](FEATURE_INVENTORY.md#agw-wiq-004) | Work IQ retrieve behind a preview flag | M | S | 52 | M5 | AGW-FND-008 | Preview terms; opt-in only. |
| [AGW-GRAPH-008](FEATURE_INVENTORY.md#agw-graph-008) | Planner task create (approval) | M | M | 51 | M5 | AGW-GRAPH-007 | Low-risk write; useful after read. |
| [AGW-OBS-006](FEATURE_INVENTORY.md#agw-obs-006) | Dashboard and alert bundle (Grafana JSON, Azure Monitor workbook) | M | M | 51 | M7 | AGW-OBS-005 | Operators otherwise build their own. |
| [AGW-OPS-008](FEATURE_INVENTORY.md#agw-ops-008) | Kubernetes egress NetworkPolicy to Entra, Graph and OPA only | P | S | 51 | M7 | — | Defence in depth against SSRF and exfiltration from a compromised pod. |
| [AGW-MCP-006](FEATURE_INVENTORY.md#agw-mcp-006) | MCP prompts (curated, read-only task templates) | M | S | 50 | M8 | — | Nice onboarding aid; low security value. |
| [AGW-APR-007](FEATURE_INVENTORY.md#agw-apr-007) | Approval delegation and escalation | M | M | 49 | M6 | AGW-APR-004 | Useful for larger teams. |
| [AGW-DX-003](FEATURE_INVENTORY.md#agw-dx-003) | CLI for agents, keys, policy tests and client configs | M | M | 49 | M8 | AGW-DX-002 | Automation-friendly; after OpenAPI. |
| [AGW-INNO-005](FEATURE_INVENTORY.md#agw-inno-005) | MCP compatibility self-test report | P | S | 49 | M8 | AGW-MCP-003 | Useful for client authors. |
| [AGW-MCP-005](FEATURE_INVENTORY.md#agw-mcp-005) | MCP resources for file and site metadata | M | M | 49 | M8 | — | Tools already cover the use cases; resources add a second authorization path. |
| [AGW-MCP-008](FEATURE_INVENTORY.md#agw-mcp-008) | Change notifications when an agent’s visible tool list changes | M | M | 48 | M8 | — | Policy edits currently require clients to re-list tools. |
| [AGW-OPS-005](FEATURE_INVENTORY.md#agw-ops-005) | Multi-replica high availability | PL | L | 47 | M9 | AGW-OPS-003, AGW-OPS-004 | Most self-hosted users accept a single node with fast restart; do not let HA delay security work. |
| [AGW-GRAPH-009](FEATURE_INVENTORY.md#agw-graph-009) | Group membership read | M | S | 46 | M5 | — | Supporting tool for routing questions. |
| [AGW-ADM-007](FEATURE_INVENTORY.md#agw-adm-007) | Entity search in the command palette | P | S | 45 | M4 | — | Quality-of-life. |
| [AGW-TOOL-009](FEATURE_INVENTORY.md#agw-tool-009) | Provider SDK for third-party Microsoft providers | M | XL | 45 | M8 | AGW-TOOL-002, AGW-TOOL-008 | Opening the catalogue weakens the reviewed-tool guarantee; do it only after contract tests and signing exist. |
| [AGW-PERF-005](FEATURE_INVENTORY.md#agw-perf-005) | Per-connection circuit breaker during Graph outages | M | S | 44 | M7 | — | Fail fast instead of piling timeouts. |
| [AGW-TOOL-010](FEATURE_INVENTORY.md#agw-tool-010) | Generated tool reference docs from the catalogue | P | S | 44 | M4 | — | Removes drift between code and docs. |
| [AGW-WIQ-005](FEATURE_INVENTORY.md#agw-wiq-005) | Work IQ usage visibility that links to Microsoft cost tools | M | S | 44 | M5 | AGW-WIQ-001 | Show gateway-observed counts and link out; never invent prices. |
| [AGW-MCP-007](FEATURE_INVENTORY.md#agw-mcp-007) | Progress notifications for long tool calls | M | S | 43 | M8 | — | Current tools finish in under 30 s. |
| [AGW-PERF-003](FEATURE_INVENTORY.md#agw-perf-003) | Cache agent/connection/policy lookups with version invalidation | M | S | 43 | M7 | — | Small win; measure first. |
| [AGW-TOOL-007](FEATURE_INVENTORY.md#agw-tool-007) | Tool deprecation and sunset metadata | M | S | 43 | M8 | AGW-TOOL-002 | Needed only once tools are replaced. |
| [AGW-PERF-006](FEATURE_INVENTORY.md#agw-perf-006) | SocketsHttpHandler with pooled connection lifetime for Graph | P | XS | 41 | M2 | — | Long-lived static handlers ignore DNS changes. |
| [AGW-SPO-008](FEATURE_INVENTORY.md#agw-spo-008) | Version history read | M | S | 41 | M8 | — | Low demand. |
| [AGW-GRAPH-005](FEATURE_INVENTORY.md#agw-graph-005) | Graph JSON batching for multi-item reads | M | M | 40 | M8 | — | Only valuable once tools fan out. |
| [AGW-POL-010](FEATURE_INVENTORY.md#agw-pol-010) | Parse-once policy cache keyed by policy version | M | XS | 40 | M3 | — | Cheap latency win. |
| [AGW-DX-006](FEATURE_INVENTORY.md#agw-dx-006) | Dev container | M | S | 39 | M8 | — | Convenience. |
| [AGW-UX-009](FEATURE_INVENTORY.md#agw-ux-009) | Reduced-motion coverage | P | XS | 35 | M4 | — | Cheap. |
| [AGW-OSS-005](FEATURE_INVENTORY.md#agw-oss-005) | Consolidate verification scripts and regex-based doc checks | I | M | 34 | M3 | AGW-OSS-004 | Phrase-matching checks make honest edits expensive. |
| [AGW-UX-010](FEATURE_INVENTORY.md#agw-ux-010) | Localization readiness (string extraction) | M | L | 33 | M9 | — | Matters for broad adoption, not for MVP. |


## Won't have for now

| ID | Feature | Why not now | Revisit when |
|---|---|---|---|
| [AGW-ADM-008](FEATURE_INVENTORY.md#agw-adm-008) | Editable runtime settings in the console | Configuration-as-code is safer and auditable through deployment tooling; keep Settings read-only. | Never: keep configuration in code |
| [AGW-INNO-008](FEATURE_INVENTORY.md#agw-inno-008) | Behavioural anomaly detection for agents | Low data volume and high false positives; Defender and Sentinel do this better from exported audit. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-INNO-009](FEATURE_INVENTORY.md#agw-inno-009) | LLM-generated policy recommendations | A security control plane should not take policy advice from a model; deterministic recommendations (AGW-INNO-003) cover the need. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-INNO-010](FEATURE_INVENTORY.md#agw-inno-010) | Agent cost attribution in currency | The gateway has no access to Microsoft billing data; any currency figure would be invented. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-001](FEATURE_INVENTORY.md#agw-wont-001) | Raw or unrestricted Microsoft Graph proxy tool | Defeats reviewed contracts, least privilege and approval binding. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-002](FEATURE_INVENTORY.md#agw-wont-002) | Aggregating arbitrary third-party MCP servers | Generic MCP gateways exist; the project wins by being the best Microsoft 365 tool plane. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-003](FEATURE_INVENTORY.md#agw-wont-003) | Application-only Work IQ or application-only mail send | Unsupported or unacceptable identity model. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-004](FEATURE_INVENTORY.md#agw-wont-004) | Graph change notifications and delta sync | Needs a public webhook endpoint and subscription lifecycle; turns the gateway into a sync engine. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-005](FEATURE_INVENTORY.md#agw-wont-005) | File delete and sharing-link creation tools | Destructive or exfiltration-prone; revisit only with argument constraints and two-approver rules in production use. | Argument constraints and two-approver rules are in production use |
| [AGW-WONT-006](FEATURE_INVENTORY.md#agw-wont-006) | Agent orchestration, planning or memory features | Out of scope; Microsoft Agent Framework and the clients own orchestration. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-007](FEATURE_INVENTORY.md#agw-wont-007) | Full A2A protocol server | No client demand evidenced; MCP covers tool access. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-008](FEATURE_INVENTORY.md#agw-wont-008) | Admin-authored arbitrary Rego and OPA bundle management | Moves the trust boundary into user-supplied code; structured rules plus tests cover the need. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-009](FEATURE_INVENTORY.md#agw-wont-009) | MCP elicitation as a substitute for human approval | The agent host controls elicitation and can auto-accept it; it is not an authenticated human decision. | A concrete user need and a safe design are documented in DECISION_LOG.md |
| [AGW-WONT-010](FEATURE_INVENTORY.md#agw-wont-010) | Reimplementing Entra features (own user directory, own MFA, own consent) | Duplicates Microsoft’s controls and weakens them. | A concrete user need and a safe design are documented in DECISION_LOG.md |


## Shipped baseline (keep, do not regress)

| ID | Capability | Status | Evidence |
|---|---|---|---|
| [AGW-ADM-001](FEATURE_INVENTORY.md#agw-adm-001) | Ten-view Fluent admin console | V · Implemented and verified | apps/admin-console/src/pages/*; 25 Vitest + 13 Playwright |
| [AGW-AGT-001](FEATURE_INVENTORY.md#agw-agt-001) | Agent registry lifecycle (create, disable, enable, revoke, rotate key) | V · Implemented and verified | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs; src/M365Gateway.Infrastructure/Admin/RegistryService.cs; AdminOnboardingTests.cs |
| [AGW-AGT-003](FEATURE_INVENTORY.md#agw-agt-003) | Remove or implement the EnhancedAudit flag | V · Implemented and verified | Removed: migration RemoveAgentEnhancedAudit drops Agents.EnhancedAudit; tests/M365Gateway.Tests/ReadinessAndMigrationTests.cs (upgrade keeps agent rows) and tests/M365Gateway.Tests/AgentEnhancedAuditRemovalTests.cs (legacy field ignored) |
| [AGW-APR-001](FEATURE_INVENTORY.md#agw-apr-001) | Exact-binding, single-use, encrypted approvals | V · Implemented and verified | src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs; AuditAndApprovalUnitTests.cs; McpProtocolTests.cs |
| [AGW-AUTH-012](FEATURE_INVENTORY.md#agw-auth-012) | Local Entra JWT validation (signature, iss, aud, tid, azp, scp, roles) | V · Implemented and verified | src/M365Gateway.Infrastructure/Security/EntraTokenValidator.cs; tests/.../EntraTokenValidationTests.cs; docs/LIVE_VALIDATION.md |
| [AGW-AUTH-013](FEATURE_INVENTORY.md#agw-auth-013) | Mode B On-Behalf-Of exchange | V · Implemented and verified | MsalConnectionTokenService.cs; OboAndApplicationModeTests.cs; live-validated 2026-12-19 |
| [AGW-AUTH-014](FEATURE_INVENTORY.md#agw-auth-014) | Mode C application permissions (secret, certificate, assertion file, managed identity) | I · Implemented, needs improvement | Live-validated for secret/cert/assertion; managed identity live-unverified (docs/LIVE_VALIDATION.md) |
| [AGW-AUTH-015](FEATURE_INVENTORY.md#agw-auth-015) | Mode A interactive delegated sessions (auth code + PKCE) | I · Implemented, needs improvement | DelegatedOAuthService.cs; DelegatedOAuthModeATests.cs; live-validated; refresh lock is process-local |
| [AGW-FND-002](FEATURE_INVENTORY.md#agw-fnd-002) | Liveness and readiness probes (DB + policy engine) | V · Implemented and verified | src/M365Gateway.Server/Program.cs /health/live, /health/ready; tests/M365Gateway.Tests/ReadinessAndMigrationTests.cs |
| [AGW-FND-005](FEATURE_INVENTORY.md#agw-fnd-005) | Versioned EF Core migrations applied at startup | V · Implemented and verified | src/M365Gateway.Infrastructure/Migrations/*; ReadinessAndMigrationTests.cs |
| [AGW-GRAPH-001](FEATURE_INVENTORY.md#agw-graph-001) | Typed Graph SDK adapter for the 11 reviewed tools | V · Implemented and verified | src/M365Gateway.Infrastructure/Providers/GraphMicrosoft365Provider.cs; all 11 tools live-exercised (docs/LIVE_VALIDATION.md) |
| [AGW-MCP-001](FEATURE_INVENTORY.md#agw-mcp-001) | Stateless Streamable HTTP endpoint via official .NET SDK | V · Implemented and verified | src/M365Gateway.Server/Mcp/McpGatewayEndpoint.cs (Stateless = true); McpProtocolTests.cs (10) |
| [AGW-MCP-004](FEATURE_INVENTORY.md#agw-mcp-004) | stdio bridge for stdio-only hosts | V · Implemented and verified | apps/mcp-stdio-bridge/bridge.mjs; stdio-bridge.spec.ts |
| [AGW-MCP-009](FEATURE_INVENTORY.md#agw-mcp-009) | Structured envelope with safe error codes and provenance | V · Implemented and verified | McpGatewayEndpoint.cs BuildEnvelopeOutputSchema; ToolContracts.cs |
| [AGW-MCP-010](FEATURE_INVENTORY.md#agw-mcp-010) | Per-agent tool filtering in tools/list | V · Implemented and verified | ToolExecutionPipeline.ListVisibleToolsAsync |
| [AGW-OBS-001](FEATURE_INVENTORY.md#agw-obs-001) | Hash-chained append-only audit with verify endpoint | V · Implemented and verified | src/M365Gateway.Infrastructure/Audit/AuditService.cs; /api/admin/audit/verify |
| [AGW-POL-001](FEATURE_INVENTORY.md#agw-pol-001) | Deny-by-default built-in evaluator with structural invariants | V · Implemented and verified | src/M365Gateway.Infrastructure/Policy/BuiltInPolicyEvaluator.cs; PolicyTests.cs; 27 shared parity cases |
| [AGW-POL-002](FEATURE_INVENTORY.md#agw-pol-002) | OPA/Rego decision point with fail-closed parity | V · Implemented and verified | OpaPolicyEvaluator.cs; policies/rego/gateway.rego; OpaPolicyTests.cs |
| [AGW-POL-011](FEATURE_INVENTORY.md#agw-pol-011) | Policy time windows, tenants, users, resource prefixes | V · Implemented and verified | PolicyModels.cs PolicyRule |
| [AGW-POL-012](FEATURE_INVENTORY.md#agw-pol-012) | Versioned policies with immutable history | V · Implemented and verified | PolicyRevisionEntity; E2E saves v2 |
| [AGW-SEC-003](FEATURE_INVENTORY.md#agw-sec-003) | Response sanitization and size caps | V · Implemented and verified | ResponseSanitizer.cs; SanitizerAndSchemaTests.cs |
| [AGW-SEC-004](FEATURE_INVENTORY.md#agw-sec-004) | Outbound host allowlist and no-redirect Graph client | V · Implemented and verified | GraphMicrosoft365Provider.cs AllowedGraphHosts, AllowAutoRedirect=false |
| [AGW-SPO-001](FEATURE_INVENTORY.md#agw-spo-001) | Site discovery and site details | V · Implemented and verified | m365_list_sites, m365_get_site |
| [AGW-SPO-002](FEATURE_INVENTORY.md#agw-spo-002) | Drive and file metadata | V · Implemented and verified | m365_list_drives, m365_get_file_metadata |
| [AGW-TMO-001](FEATURE_INVENTORY.md#agw-tmo-001) | Mail and calendar metadata reads | V · Implemented and verified | m365_list_mail_metadata, m365_get_message_metadata, m365_list_calendar_events |
| [AGW-TMO-002](FEATURE_INVENTORY.md#agw-tmo-002) | Send email (approval) | V · Implemented and verified | m365_send_email; live self-email via approval |
| [AGW-TMO-009](FEATURE_INVENTORY.md#agw-tmo-009) | Teams channel post (approval) | V · Implemented and verified | m365_post_teams_message; one live post |
| [AGW-TOOL-001](FEATURE_INVENTORY.md#agw-tool-001) | Static, reviewed tool catalogue with strict schemas | V · Implemented and verified | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (11 tools); SchemaValidation.cs; SanitizerAndSchemaTests.cs |


## Top 20 improvements to existing functionality

| # | ID | Improvement | Why now |
|---:|---|---|---|
| 1 | [AGW-AUTH-002](FEATURE_INVENTORY.md#agw-auth-002) | Protect the key ring that encrypts approvals and Mode A caches | Encryption at rest is currently ineffective on Linux |
| 2 | [AGW-APR-002](FEATURE_INVENTORY.md#agw-apr-002) | Refuse self-approval | One-line authorization gap in the best feature |
| 3 | [AGW-AUTH-005](FEATURE_INVENTORY.md#agw-auth-005) | Agent key expiry and network binding | Per-key expiry shipped; per-agent network binding and rotation reminders missing |
| 4 | [AGW-SEC-002](FEATURE_INVENTORY.md#agw-sec-002) | Retire the bootstrap key after first Entra admin | Removes the most valuable static secret |
| 5 | [AGW-POL-003](FEATURE_INVENTORY.md#agw-pol-003) | Make `RequireApproval` a real policy outcome | Dead enum today |
| 6 | [AGW-MCP-003](FEATURE_INVENTORY.md#agw-mcp-003) | Protocol conformance suite incl. negative cases | Protects every client at once |
| 7 | [AGW-GRAPH-004](FEATURE_INVENTORY.md#agw-graph-004) | File search across SharePoint, not just OneDrive | Tool does less than its name says |
| 8 | [AGW-TOOL-005](FEATURE_INVENTORY.md#agw-tool-005) | Consent/permission preflight per connection | Turns first-call failures into setup-time checks |
| 9 | [AGW-APR-006](FEATURE_INVENTORY.md#agw-apr-006) | Rendered approval preview with external-recipient warning | Reviewers approve raw JSON today |
| 10 | [AGW-GRAPH-002](FEATURE_INVENTORY.md#agw-graph-002) | Honour Graph `Retry-After` | Throttling compliance |
| 11 | [AGW-AUTH-011](FEATURE_INVENTORY.md#agw-auth-011) | Fix or disable sovereign-cloud connections | Broken today |
| 12 | [AGW-AUTH-008](FEATURE_INVENTORY.md#agw-auth-008) | Bound the OBO token cache | Memory growth per user |
| 13 | [AGW-OPS-001](FEATURE_INVENTORY.md#agw-ops-001) | Run the container in CI | Image never executed |
| 14 | [AGW-OBS-005](FEATURE_INVENTORY.md#agw-obs-005) | Stage-level spans | Overhead vs Graph latency is invisible |
| 15 | [AGW-UX-005](FEATURE_INVENTORY.md#agw-ux-005) | Action-first Overview | First screen restates counters |
| 16 | [AGW-UX-001](FEATURE_INVENTORY.md#agw-ux-001) | Fluent tokens instead of literal colours | Theming and high contrast |
| 17 | [AGW-TOOL-002](FEATURE_INVENTORY.md#agw-tool-002) | Real per-tool versions | Approval binding depends on it |
| 18 | [AGW-AGT-002](FEATURE_INVENTORY.md#agw-agt-002) | Write `LastUsedAt` | Always-empty column |
| 19 | [AGW-PERF-002](FEATURE_INVENTORY.md#agw-perf-002) | Take the audit lock off the hot path | All calls serialise on one semaphore |
| 20 | [AGW-OSS-004](FEATURE_INVENTORY.md#agw-oss-004) | One source of truth for status | Six documents restate the same claims |

## Top 20 missing features

| # | ID | Feature |
|---:|---|---|
| 1 | [AGW-AUTH-001](FEATURE_INVENTORY.md#agw-auth-001) | Admin home-tenant pinning |
| 2 | [AGW-SEC-001](FEATURE_INVENTORY.md#agw-sec-001) | Admin RBAC (Administrator, Approver, Auditor, Operator) |
| 3 | [AGW-AGT-009](FEATURE_INVENTORY.md#agw-agt-009) | Emergency stop |
| 4 | [AGW-TOOL-003](FEATURE_INVENTORY.md#agw-tool-003) | Argument constraints (recipient domains, site/team allowlists) |
| 5 | [AGW-AUTH-003](FEATURE_INVENTORY.md#agw-auth-003) | MCP Protected Resource Metadata |
| 6 | [AGW-AUTH-007](FEATURE_INVENTORY.md#agw-auth-007) | Mode A user/group assignment per agent |
| 7 | [AGW-AUTH-017](FEATURE_INVENTORY.md#agw-auth-017) | Entra sign-in for the console |
| 8 | [AGW-SPO-003](FEATURE_INVENTORY.md#agw-spo-003) | Sites.Selected for application mode |
| 9 | [AGW-APR-003](FEATURE_INVENTORY.md#agw-apr-003) | Pending-approval caps |
| 10 | [AGW-POL-007](FEATURE_INVENTORY.md#agw-pol-007) | Tool kill switch |
| 11 | [AGW-ADM-004](FEATURE_INVENTORY.md#agw-adm-004) | Authentication troubleshooter |
| 12 | [AGW-ADM-005](FEATURE_INVENTORY.md#agw-adm-005) | Effective-access view per agent |
| 13 | [AGW-ADM-002](FEATURE_INVENTORY.md#agw-adm-002) | Policy Studio rule builder |
| 14 | [AGW-TMO-003](FEATURE_INVENTORY.md#agw-tmo-003) | Mail drafts |
| 15 | [AGW-TMO-004](FEATURE_INVENTORY.md#agw-tmo-004) | Teams and channel discovery |
| 16 | [AGW-GRAPH-006](FEATURE_INVENTORY.md#agw-graph-006) | People lookup |
| 17 | [AGW-TOOL-004](FEATURE_INVENTORY.md#agw-tool-004) | Untrusted-content marking |
| 18 | [AGW-APR-004](FEATURE_INVENTORY.md#agw-apr-004) | Approval notifications |
| 19 | [AGW-OBS-003](FEATURE_INVENTORY.md#agw-obs-003) | SIEM streaming |
| 20 | [AGW-WIQ-001](FEATURE_INVENTORY.md#agw-wiq-001) | Work IQ upstream provider |

## Top 10 security improvements

1. [AGW-AUTH-001](FEATURE_INVENTORY.md#agw-auth-001) admin home-tenant pinning.
2. [AGW-AUTH-002](FEATURE_INVENTORY.md#agw-auth-002) protected key ring.
3. [AGW-SEC-001](FEATURE_INVENTORY.md#agw-sec-001) admin RBAC, with [AGW-APR-002](FEATURE_INVENTORY.md#agw-apr-002) no self-approval.
4. [AGW-AUTH-007](FEATURE_INVENTORY.md#agw-auth-007) Mode A assignment.
5. [AGW-TOOL-003](FEATURE_INVENTORY.md#agw-tool-003) argument constraints for writes.
6. [AGW-AUTH-005](FEATURE_INVENTORY.md#agw-auth-005) expiring, network-bound agent keys.
7. [AGW-AGT-009](FEATURE_INVENTORY.md#agw-agt-009) emergency stop and [AGW-POL-007](FEATURE_INVENTORY.md#agw-pol-007) tool kill switch.
8. [AGW-SPO-003](FEATURE_INVENTORY.md#agw-spo-003) Sites.Selected for app mode.
9. [AGW-MCP-002](FEATURE_INVENTORY.md#agw-mcp-002) Origin validation and [AGW-SEC-012](FEATURE_INVENTORY.md#agw-sec-012) pre-auth request limiting.
10. [AGW-AUTH-004](FEATURE_INVENTORY.md#agw-auth-004) CAE and claims challenges.

## Top 10 UX improvements

1. [AGW-AUTH-017](FEATURE_INVENTORY.md#agw-auth-017) real sign-in instead of pasting tokens.
2. [AGW-ADM-004](FEATURE_INVENTORY.md#agw-adm-004) authentication troubleshooter.
3. [AGW-ADM-003](FEATURE_INVENTORY.md#agw-adm-003) connection wizard with consent checklist.
4. [AGW-AGT-008](FEATURE_INVENTORY.md#agw-agt-008) agent onboarding wizard with [AGW-AGT-007](FEATURE_INVENTORY.md#agw-agt-007) client snippets.
5. [AGW-ADM-002](FEATURE_INVENTORY.md#agw-adm-002) Policy Studio rule builder.
6. [AGW-APR-006](FEATURE_INVENTORY.md#agw-apr-006) rendered approval preview.
7. [AGW-ADM-005](FEATURE_INVENTORY.md#agw-adm-005) effective-access view.
8. [AGW-UX-005](FEATURE_INVENTORY.md#agw-ux-005) action-first Overview and [AGW-UX-006](FEATURE_INVENTORY.md#agw-ux-006) one provenance pattern.
9. [AGW-UX-003](FEATURE_INVENTORY.md#agw-ux-003) Fluent DataGrid for lists.
10. [AGW-UX-001](FEATURE_INVENTORY.md#agw-ux-001) / [AGW-UX-002](FEATURE_INVENTORY.md#agw-ux-002) token-based styling and high contrast.

## Top 10 architecture improvements

Detail and migration plans: [ARCHITECTURE_REVIEW.md](../architecture/ARCHITECTURE_REVIEW.md).

1. Tenant-aware administrative plane (AR-01).
2. Key management abstraction with external protection (AR-02).
3. Tool constraint descriptors shared by both policy engines (AR-03).
4. Asynchronous audit outbox with checkpoints and external sink (AR-04).
5. Gateway state table for emergency controls (AR-05).
6. Token service hardening: bounded caches, CAE, hot reload (AR-06).
7. Upstream-MCP provider type for Work IQ that keeps the catalogue closed (AR-07).
8. Explicit pipeline stages with spans and a stage contract (AR-08).
9. Persistence abstraction ready for PostgreSQL and distributed locks (AR-09).
10. Versioned admin API with OpenAPI (AR-10).

## Quick wins

High value, at most three days each. Full list with rationale: [QUICK_WINS.md](../planning/QUICK_WINS.md).
The first ten can ship in one week: AGW-APR-002, AGW-APR-003, AGW-MCP-002, AGW-AGT-002,
AGW-UX-004, AGW-GRAPH-003, AGW-SEC-005, AGW-OSS-003, AGW-AGT-003, AGW-POL-010.

## Strategic bets

| Bet | IDs | Why it could matter | What would kill it |
|---|---|---|---|
| Work IQ under gateway policy | AGW-WIQ-001..005 | Brings Copilot-grade grounding to any MCP client with approvals and audit Microsoft does not offer to self-hosted agents | Tenant licensing friction; Microsoft adding equivalent controls to Agent 365 for third-party clients |
| Requester self-confirmation | AGW-APR-005 | Makes delegated writes usable without an admin in the loop while keeping a real human decision | Users approving without reading; mitigated by rendered previews and constraints |
| Effective access and permission graph | AGW-ADM-005, AGW-INNO-001 | Answers "what can this agent do?" across Entra consent, policy and tools: no reviewed product shows this for Microsoft 365 agents | Low admin engagement; build the table before the graph |
| Policy impact analysis | AGW-INNO-002, AGW-POL-005 | Safe policy change for non-experts | Insufficient audit history in small deployments |
| Least-privilege application mode | AGW-SPO-003 | Makes app-mode agents approvable by security teams | Sites.Selected behaviour for list operations |
| Entra Agent ID | AGW-AUTH-016 | Aligns agent identity with Microsoft’s model and Conditional Access for agents | Preview churn and licensing |

## Dependencies

The critical path to a secure MVP is
AGW-AUTH-001 → AGW-SEC-001 → AGW-SEC-002 (Entra administrators can already call the admin API with a token, so retiring the key does not wait for console sign-in), with AGW-APR-002 and AGW-AGT-009 → AGW-POL-007 alongside; then AGW-AUTH-017 → console work,
running in parallel with AGW-AUTH-002 → AGW-FND-001 → AGW-OPS-001, and AGW-TOOL-003 → AGW-POL-003.
Full graph: [DEPENDENCY_GRAPH.md](../architecture/DEPENDENCY_GRAPH.md).

## Recommended roadmap

| Phase | Milestone | Focus | Gate |
|---|---|---|---|
| 0 | this audit | Research, audit, prioritization | Documents merged |
| 1 | M1 `0.2.0` | Admin plane trust, key ring, emergency controls, MCP compliance basics | SR-01 to SR-04 and SR-06 to SR-10 closed with tests (SR-05 closes in M3) |
| 2 | M2 `0.3.0` | Graph core: drafts, discovery, people, search, Sites.Selected, throttling, live negative identity tests | Live validation report v2 |
| 3 | M3 `0.4.0` | Policy v2: constraints, requireApproval, groups, tests, diffs, impact | Parity suite green in both engines |
| 4 | M4 `0.5.0` | Console v2: sign-in, wizards, troubleshooter, Policy Studio, effective access, Fluent tokens | Manual a11y smoke; task-based usability test |
| 5 | M5 `0.6.0` | Work IQ and expanded M365 | Work IQ validated in a licensed tenant |
| 6 | M6 `0.7.0` | Approvals at scale and agent operations | Approval security tests incl. notifications |
| 7 | M7 `0.8.0` | PostgreSQL, observability, deployment verified | Container/Helm executed; restore drill |
| 8 | M8 `0.9.0` | Differentiation features | Usability evidence |
| 9 | M9 `1.0.0` | Pen test, a11y audit, signed releases | Release gates in [QUALITY_SCORECARD.md](../planning/QUALITY_SCORECARD.md) |

Phase detail: [PHASES.md](../planning/PHASES.md). Sequencing and overlaps: [ROADMAP.md](../planning/ROADMAP.md).

## Risks and unknowns

- **Unverified in this audit:** Work IQ behaviour (no licensed tenant), Sites.Selected with list
  operations, Microsoft Search permission minimums, CAE behaviour through OBO, Entra as an MCP
  authorization server for real clients, container and Kubernetes runtime.
- **External research was not re-fetched.** Facts about Microsoft APIs, MCP and competitors come from
  the project’s research briefs dated 2026-12-18 ([docs/research/](../research/README.md)), which
  cite primary sources. They are one day old; preview features can change faster than that.
- **Competitive risk:** Microsoft Agent 365 and Work IQ already cover hosted, Microsoft-governed
  scenarios. The project’s value depends on self-hosting, any-client support and approval depth.
- Full register: [RISK_REGISTER.md](../planning/RISK_REGISTER.md).
