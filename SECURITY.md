# Security policy

## Status and supported versions

`m365-agent-gateway` is an **alpha / private preview** project and is **not production-ready**.
No version is currently supported for production use; only the latest `main` commit (if any) is
considered for vulnerability fixes. No SLA or response-time guarantee is offered. Live Microsoft
Graph/Entra/OBO/application integration has **not** been validated against a tenant, and Docker /
Kubernetes runtime assets are statically checked only. These live integration paths remain
**unverified**. See [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md)
and [THREAT_MODEL.md](THREAT_MODEL.md).

## Reporting a vulnerability

**Do not open a public issue, discussion, or pull request for a suspected vulnerability, and do not
include real tenant credentials, key files, tokens, or customer data in any report.**

Use GitHub's private **Security → Report a vulnerability** (private vulnerability reporting) for
this repository once it is hosted on GitHub. If the repository is not yet published with private
reporting enabled, contact the maintainers through the same private channel that gave you access
to the code. Maintainers should enable private vulnerability reporting and publish a monitored
security contact before public distribution; no email address is fabricated here.

Please include: affected version/commit, component, impact, reproduction using synthetic/test
fixtures only, and any suggested fix. Redact keys and personal data.

### Handling expectations (best effort, no warranty)

Maintainers aim to acknowledge a complete report privately, triage severity, and coordinate a fix
and disclosure. Timelines depend on volunteer availability; no bounty or guaranteed credit is
offered. We may ask you not to disclose until a fix or mitigation is available. Good-faith
research that follows this policy will not be pursued; this does not authorize accessing data or
systems you do not own or have permission to test.

## Security-relevant configuration checklist

1. Keep `Gateway:Admin:AllowBootstrapKey=false` in Production. Preferred onboarding uses an
   explicitly configured `Gateway:Entra:AllowedTenants` tenant GUID plus a role-bearing Entra
   administrator token to register the first Graph connection. If bootstrap is temporarily needed
   as a fallback, use a generated high-entropy `m365adm_` key, limit access, register the first
   Graph connection, verify Entra admin access works, then remove the key and restart. Never use
   the Development key generator in shared environments.
2. Terminate HTTPS at a trusted reverse proxy/ingress. Do not expose plain HTTP beyond loopback.
3. Configure explicit `Gateway:Entra:AllowedClientIds`; grant least-privilege Graph delegated and
   application permissions; use a dedicated tenant/test scope for initial validation.
4. Store Graph credentials outside git (`Gateway:ConnectionCredentials:<connectionId>`), rotate
   after exposure, and restrict access to `/data` (SQLite database and Data Protection key ring).
5. Prefer a local OPA process/sidecar or the built-in engine; OPA failures deny by design. Do not
   run unreviewed Rego/bundles.
6. Restrict admin console/API access at the network edge, use named administrator identities
   (Entra role) where possible, and review approvals and audit events.
7. Read-only filesystem, non-root UID, bound loopback port, and secret injection are configured in
   the provided Compose/Helm assets but **not runtime-verified**; validate in your environment.
8. Keep agent API keys, `.env`, `data/`, `.tools/` binaries, and local key files out of git. The
   E2E fixture keys in tests are fixed, non-functional test values.
9. Back up SQLite and the Data Protection key ring together; do not claim tamper-proof audit (see
   ADR 0010).

## Known limitations (not vulnerabilities by themselves)

- No live Microsoft Entra/Graph verification and no live Mode A consent/refresh validation; Work IQ
  tools are not implemented. Mode A is opt-in, offline fixture-tested, and uses encrypted
  per-session MSAL caches with a process-local refresh lock.
- In-database hash chain is tamper-evident only; DB owners can rewrite history consistently.
- Single-node SQLite and in-process rate limiting; no HA or distributed guarantees.
- Mode A OAuth authorize/callback endpoints are unauthenticated by design and rate limited per
  observed remote IP (30/min in-process); configure proxy-aware limits at the ingress. The
  one-time session credential is displayed once in the callback page; a compromised browser or
  extension at that moment can copy it. Revoking a gateway session does not revoke Microsoft-side
  tokens. Gateway-as-MCP-OAuth-authorization-server, DCR, and DPoP are not implemented.
- Write responses that fail validation/timeout after execution are `Indeterminate`; verify the
  target manually. No automatic retry is attempted.
- No cost/billing metering, retention policy, SBOM automation, or independent penetration test.
- Docker/Compose, a Kubernetes cluster, and CI execution have not been exercised here. Helm is
  linted/rendered offline with schema guards; OPA/Helm downloads are version-pinned and
  SHA-256-verified by `bootstrap-tools.sh`, but base images and GitHub Actions are not yet
  digest/SHA-pinned. Kubernetes admission and network-policy behavior remain unverified.

Full residual risk analysis: [THREAT_MODEL.md](THREAT_MODEL.md).
