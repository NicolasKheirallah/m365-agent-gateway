# Changelog

All notable changes to this project are documented here. Format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/). The project uses alpha versions; APIs,
schemas, and behavior may change. This is **not** a production release.

## [Unreleased]

Nothing yet. See [ROADMAP.md](ROADMAP.md) for live validation, scale-out, and hardening work.

## [0.1.0-alpha] - 2026-12-18

Initial offline-verifiable private-preview slice. No live Microsoft 365 tenant was contacted.

### Added

- ASP.NET Core 10 modular monolith (`Core`, `Infrastructure`, `Server`) with a single
  `ToolExecutionPipeline` and SQLite/EF Core persistence.
- Stateless MCP Streamable HTTP `/mcp` using official .NET MCP SDK 2.5.0; filtered `tools/list`,
  structured `tools/call` envelope, strict schema validation, safe errors, correlation IDs.
- Reviewed catalog of 11 Microsoft 365 tools (9 read, 2 approval-gated writes) with least-privilege
  delegated/application permission contracts, risk/sensitivity/timeouts, strict input/output
  schemas, sanitization, and mock/Graph provider implementations. Graph calls remain
  live-unverified; mock is labelled synthetic-only.
- Explicit authentication modes: gateway agent API keys, Entra user token validation with RSA/JWT
  checks, On-Behalf-Of MSAL exchange, application credential acquisition (client secret,
  certificate, client assertion, managed identity), bootstrap admin key; no identity fallback.
- Deny-by-default policy engine with structural invariants, strict versioned JSON policy documents,
  validator warnings, policy history/simulation API, per-agent/category rate limiting, and optional
  OPA/Rego decision point mirroring shared parity cases (fail-closed on errors/timeouts).
- Human approval for every write: canonical argument binding encrypted at rest with Data
  Protection, conditional atomic single-consumption before provider execution, sibling
  superseding, expiry enforcement plus `ApprovalExpiryWorker` sweep, replay/substitution/policy
  version invalidation, and `Indeterminate` handling for ambiguous write outcomes.
- Hash-chained audit events with query/pagination and verify endpoint; safe non-secret metadata;
  seeded security findings, diagnostics validation matrix, overview, and read-only settings APIs.
- Fluent UI React v9 admin console (light/dark, responsive, command palette, 10 views) for agents,
  connections, reviewed tools, policies, approvals, activity, security, diagnostics, and settings;
  sessionStorage bearer session.
- Apache-2.0 `LICENSE`, `NOTICE`, third-party notices; architecture diagrams, ADR set, feature
  inventory, API/operations/auth/policy/threat/development/deployment docs, env template, examples,
  and admin console screenshots from the E2E build.
- Verification scripts for research, docs, policies, UI/E2E, deployment assets, scorecard, and repo
  hygiene; GATES.md with evidence mapping.
- Static deployment/CI assets: multi-stage non-root Dockerfile, `.dockerignore`, Compose stack with
  OPA sidecar, Helm chart (single replica, persistence, hardened contexts, optional OPA/ingress/
  network policy/PDB), GitHub Actions CI/security workflows, Dependabot, and examples. **None of
  these runtime assets has been executed in the authoring environment.**

### Changed / fixed during alpha hardening

- Removed `JsonSchema.Net` in favor of NJsonSchema (MIT) after license review.
- Aligned OPA JSON serialization (enum/options serializer) with built-in decision input; fixed
  policy validation shadow handling; normalized parsed Entra client GUIDs to lowercase; omitted
  user object ID from safe token text.
- Hardened write path so an invalid provider response after execution marks the approval and result
  `Indeterminate` instead of a retryable failure.
- Removed a Fluent UI provider layout class that caused full-screen portal overlays to intercept
  clicks; fixed mobile navigation button specificity, tool argument reset ordering, policy history
  ordering, pending badge wrapping, and overview/mobile table sizing.
- Added provider registry, approval expiry worker, and deterministic policy parity fixture.

### Unverified / not implemented (explicitly not in this release)

- No live Microsoft Entra token issuance, OBO exchange, application consent/roles, or Microsoft
  Graph call was exercised. OBO/application/Graph paths are fixture/offline-verified or
  live-unverified.
- Interactive delegated Mode A sessions, Work IQ tools, MCP OAuth resource discovery/DPoP, external
  policy bundles/WORM audit sink, billing/cost metering, PostgreSQL/Redis/multi-replica support,
  production migrations, and Docker/Compose/Helm/Kubernetes/CI runtime execution are not
  implemented or not verified. See [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md).

<!-- Release comparison links will be added when a public repository URL exists. -->
