# Roadmap

This roadmap separates an **offline-verifiable private-preview slice** from live integration and
production hardening. Checked items are backed by evidence in [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md);
unchecked items are not claimed. No dates are promised.

## Phase 0: Research and architecture (complete)

- [x] Nine dated research briefs with primary sources, status labels, and explicit unknowns
      ([docs/research/](docs/research/README.md)).
- [x] Architecture diagrams, trust boundaries, threat model, ADR set, feature inventory, quality
      scorecard, and research verification scripts.
- [x] Explicit exclusions: `JsonSchema.Net` licensing, Work IQ not implemented, live verification
      distinct from offline fixtures. (Mode A was excluded at Phase 0 and implemented later as an
      opt-in, offline-tested feature.)

## Phase 1: Offline-verifiable gateway slice (complete for alpha)

- [x] Stateless MCP Streamable HTTP via official SDK with filtered tool list, structured results,
      input/output schema validation, output sanitization, per-agent rate limiting, and audit.
- [x] Eleven reviewed tools (9 read, 2 approval-gated writes) with synthetic mock provider and
      typed Graph SDK adapter compiled but live-unverified.
- [x] Entra token validation (signed fixtures), OBO/application token services with fake
      providers, no fallback, and explicit structural binding to agents/connections.
- [x] Deny-by-default built-in and OPA policy engines, parity and fail-closed tests, strict
      validation, versioned policy API/history/simulation.
- [x] Approval encryption/canonical binding, atomic consumption, replay/substitution/expiry/
      policy-change handling, expiry worker, and indeterminate-write safety.
- [x] Fluent admin console with all operator views, light/dark, responsive layout, keyboard command
      palette, Axe checks, and captured screenshots.
- [x] Dockerfile/Compose/Helm/workflows, static deployment validation, plus real Helm 3.19
      lint/template/schema renders offline (Docker/Compose/cluster/CI runtime not exercised).
- [x] Startup EF Core migrations, SQLite WAL/busy timeout, AllowedTenants Entra-admin onboarding,
      cancellation-safe terminal approval bookkeeping, and client configuration matrix.
- [x] Opt-in Mode A authorization-code + PKCE flow (`form_post` callback, one-time state, minimal
      delegated scopes, Data-Protection-encrypted per-session MSAL cache, opaque hashed gateway
      session tokens, silent refresh, admin list/revoke + Security console dialog); offline
      OAuth/Graph fixtures only, disabled by default.

## Phase 2: Live Microsoft 365 validation (next; requires operator tenant)

- [ ] Create dedicated Entra app registrations for gateway API and calling client(s); configure
      `Gateway:Entra:GatewayAudience`, `AllowedClientIds`, `ApiScope`, and an admin role assignment.
- [ ] Register a real Graph OBO connection and agent; record successful read call for each of the
      nine read tools against a test tenant with least-privilege consent.
- [ ] Record live Graph 403/404/429/timeout mappings and verify safe envelope mapping and audit.
- [ ] Exercise application-mode connection and managed identity/client secret acquisition; confirm
      app roles and effective permission enforcement.
- [ ] Perform a synthetic **test mailbox/team** write in a non-production tenant: send email and
      post Teams message through approval flow; verify exactly one side effect and replay behavior.
- [ ] Validate Entra-administrator onboarding with `AllowedTenants` on a fresh Production database
      (no bootstrap key): register the first Graph connection, then confirm non-admin tokens gain
      no agent access and remove/retain the onboarding allowlist deliberately.
- [ ] Validate expiry and policy change against a running server with real clock; verify worker
      sweep and admin UI list state.
- [ ] Validate Mode A against a non-production tenant: exact redirect registration, MFA/Conditional
      Access/consent, partial/denied consent, refresh-token rotation/revocation, silent-consent failure,
      and gateway session expiry/revoke; record sanitized evidence.
- [ ] Record results (with sanitized transcript hashes) in a dated live-validation report; only then
      mark OBO/Graph/application paths live-verified.

Exit criteria: a reproducible, recorded tenant test covering each read tool and both writes with
least-privilege permissions, plus negative consent/role tests. Until then all Graph paths remain
**live-unverified**.

## Phase 3: Identity and protocol hardening

- [x] Implement interactive delegated Mode A OAuth (authorization code + PKCE, one-time protected
      session issuance, encrypted single-node session cache, admin revoke/expiry; tested offline).
- [ ] Extend Mode A to live-verified Entra behavior, distributed per-session refresh coordination,
      and a user-initiated console/start flow; retain no-fallback and least-privilege checks.
- [ ] Evaluate Work IQ under tenant preview terms; only add tools if least-privilege permission
      mapping and API stability are documented. Keep it out unless approved.
      Progress (2026-12-19): temporary delegated `WorkIQAgent.Ask` app confirmed MCP endpoint,
      metadata at `/.well-known/oauth-protected-resource/mcp`, protocol `2025-11-25` (not
      `2026-07-28`), and 12 upstream tools including mutation/action tools. No `tools/call`,
      billing call or gateway integration was attempted; permission-to-tool mapping and billing
      controls remain open. ADR 0012 records the integration boundary and read-only-first decision.
- [ ] MCP OAuth resource indicator binding; evaluate DPoP; ensure token audience/scope validation
      matches client flow.
      Progress (2026-12-19): optional global allowlists added outside policy parity — Mode A
      delegated Entra user object IDs (rejected before session/token with failure audit) and
      exact outbound `m365_send_email` recipient domains (denied before approval/rate limit with
      deny audit); ADR 0015 records validation, global scope and limitations (no per-agent
      assignment, no BuiltIn/OPA parity, restart/config only). Progress (2026-12-19): opt-in RFC 9728 metadata endpoint and MCP
      `resource_metadata` challenge implemented from canonical `PublicBaseUrl`; resource-indicator
      request binding, dynamic client registration, DPoP and live MCP OAuth client flow remain open.
- [ ] Multi-tenant agent mapping review (unique client binding limits, tenant allowlists, admin
      scoping), Conditional Access/CAE claim handling documentation.
      Progress (2026-12-19): optional fixed `Gateway.Approver` (approval detail/decisions only)
      and `Gateway.Auditor` (audit metadata plus approval list metadata only) Entra roles with
      administrator > approver > auditor priority, tested endpoint minimum-role matrix and
      approver self-approval guard; ADR 0014 records limits (optional global roles, no mandatory
      dual control, per-tenant grants or dedicated UI).
- [ ] Harden token validation configuration: explicit HTTPS-only authority hosts, key rotation/
      refresh tests, OpenID metadata failure behaviour, optional downstream proof-of-possession.
      Progress (2026-12-19): optional PKCS#12 Data Protection key-ring certificate encryption
      with startup validity checks and Production findings; optional global local-agent-key max
      age and source IPv4/IPv6 CIDR allowlist with audit reasons and diagnostics. ADR 0013
      records the opt-in decision; HSM/KMS, per-agent lifecycle/CIDR and automatic rotation remain
      open.
      Progress (2026-12-19): HTTPS-only authority origin validation and unknown-signing-key
      metadata refresh tests are implemented, including real ConfigurationManager rollover and
      unknown-kid refresh cooldown and expiry using injected time; initial and rollover OpenID
      metadata failure tests fail closed; concurrent unknown-key requests share one refresh. Optional
      DPoP and live rollover validation remain open.

## Phase 4: Persistence and scale-out

- [x] Initial versioned EF Core migration applied at startup with SQLite WAL and idempotence test.
- [ ] Exercise upgrades from each historical schema, rollback/forward-fix procedures, and
      migration behavior under interrupted startup; document the alpha baseline reset path.
- [ ] PostgreSQL persistence with transactions and row locks; SQLite remains local demo option.
- [ ] Distributed rate limiting (e.g., Valkey/Redis) and distributed approval coordination; remove
      single-replica deployment constraint after concurrency tests.
- [ ] External Data Protection key ring/secret manager integration and rotation runbook.
- [ ] Load, concurrency, and failure-injection tests; define SLOs and capacity guidance.
- [ ] Validate Docker/Compose, Helm rendering/install, NetworkPolicy, PDB, backups on a real
      cluster. Do not claim Kubernetes support before then.

## Phase 5: Operations and compliance

- [ ] External append-only/WORM audit sink or signed external anchor; database-level append
      protections; detect rollback and whole-chain rewrite; alerting.
- [ ] Secret manager references for Graph credentials and admin bootstrap retirement; no raw keys
      in local files outside `Development`.
- [ ] Cost/usage telemetry with explicit distinction between gateway observations and Microsoft
      billing; avoid inventing prices.
- [ ] SBOM generation, signed images, base-image digest pinning, GitHub Action SHA pinning,
  Progress: all GitHub Actions steps pinned to full commit SHAs (`5942f2e`) with Dependabot updates and least-privilege workflow permissions; `verify-deploy` accepts SHA/tag pins. Base images (Node, .NET SDK, ASP.NET runtime) are pinned to multi-architecture manifest digests in `Dockerfile`; A deterministic local CycloneDX 1.5 inventory is generated by `scripts/verify-sbom.mjs` (NuGet + admin/pnpm + stdio bridge; 387 components, path-free, readback/dedup checks; dedicated schema/signing validation remains open); signed images remain open.
      OCI provenance/attestations, license scan in CI. (`bootstrap-tools.sh` now checksum-verifies
      OPA/Helm downloads; image/action pinning remains pending.)
- [ ] Backup/restore automation, retention, disaster recovery runbook and restore drill.

## Phase 6: Enterprise assurance

- [ ] Independent threat-model review and penetration test; remediate findings.
- [ ] Manual WCAG 2.2 audit with screen readers and multiple browsers; localize admin console.
- [ ] Performance budget for admin console and responsive card layouts for wide tables.
- [ ] Formal data retention, privacy, and Microsoft terms review for target tenants.
- [ ] Operator documentation for tenant consent, app-role assignment, conditional access, and
      incident response validated in a real deployment.

## Phase 7: GA readiness gate

- [ ] All Phase 2 live validation recorded and reproducible.
- [ ] Scale-out store and coordination validated if claiming HA.
- [ ] Security review, SBOM, signed release artifacts, documented support policy and versioning.
- [ ] Quality scorecard reviewed with no critical/high open gaps; production readiness decision
      recorded by maintainers.

## Explicit non-goals for the alpha

Arbitrary Graph request proxy, bypassing policy/approval via raw HTTP tools, storing Microsoft
tokens in the admin database/browser, multi-replica SQLite, auto-retrying non-idempotent writes,
claiming live verification from mock/fixture tests, or charging/licensing based on Microsoft usage.
