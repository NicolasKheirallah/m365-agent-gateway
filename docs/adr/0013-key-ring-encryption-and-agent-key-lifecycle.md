# ADR 0013: Opt-in key-ring certificate encryption and bounded local agent keys

**Status:** Accepted for alpha; offline-verified on 2026-12-19. Certificate protection and bounded
agent-key lifecycles are opt-in and do not by themselves establish production readiness.

## Context

Approval arguments, Mode A token caches and encrypted credential envelopes use ASP.NET Core Data
Protection with keys persisted under `<DataDirectory>/keys`. On Linux and macOS that key ring is
not encrypted at rest by default, so theft of the data directory and key files can decrypt those
values. Local `m365agt_…` API keys are hashed in the database but, without operator configuration,
have no maximum age or source-address restriction. A copied key remains usable until revoked.

Production also needs clear diagnostics that surface unsafe defaults without silently changing
existing deployments. Runtime deployments such as Docker Compose and Helm already manage secrets
through environment files or Kubernetes Secrets; no external HSM/KMS integration exists yet.

## Decision

1. Support an optional PKCS#12 certificate with an RSA private key via
   `Gateway:DataProtection:CertificatePath` and `CertificatePassword`, loaded at startup and
   applied with `ProtectKeysWithCertificate`. Load PKCS#12 with ephemeral key-storage flags on
   Linux/Windows (macOS uses its supported default key set to avoid persistent OS-store import
   where supported). Validate existence, private key, and NotBefore/NotAfter validity; wrap load
   failures without echoing password material.
2. `Gateway:DataProtection:RequireEncryptedKeyRing=true` makes absent/unusable certificate
   configuration fail startup. On Unix-like hosts a newly created data directory is restricted
   to owner-only `0700` (with a warning if the filesystem refuses); pre-existing directories are
   left unchanged to avoid rewriting mount/root ownership (startup warns when group/other access
   is detected or inspection fails), and Windows ACLs remain operator managed. Operators must
   verify permissions of pre-created/mounted directories. It defaults to false so existing local/development deployments
   continue to start, but Production `/api/admin/security` reports high
   `data_protection_unprotected_key_ring` when no certificate path is configured and medium
   `data_protection_key_ring_requirement_not_enforced` when configured but not enforced.
3. Add global `Gateway:AgentKeys:MaxAgeDays` (0 disables, 0..3650 accepted) measured from
   `KeyRotatedAt` or `CreatedAt`. Expired keys return generic `401` with persisted
   `agent_key_expired` audit; rotation issues a new key and old key remains invalid.
4. Add global `Gateway:AgentKeys:AllowedSourceCidrs` using the trusted-proxy-aware
   `ClientIpResolver`. Empty disables filtering; malformed entries fail startup; unmatched resolved
   sources return generic `401` with `agent_source_not_allowed`. Production overview reports
   `agent_key_lifetime_unbounded` medium and `agent_key_source_restriction_disabled` low while
   those configurations remain disabled.
5. Keep lifecycle controls opt-in, global, and explicit. Certificate encryption is not forced by
   environment name because deployments may choose an external volume/key-management control; the
   overview findings make that choice visible. Per-agent expiry/CIDR, HSM/KMS backing, automated
   rotation, and hardware-backed keys remain outside this decision.

## Consequences

- Operators can protect persisted key material and bound exposed local agent keys without a schema
  migration or breaking existing defaults.
- Existing unencrypted databases and non-expiring keys remain a residual risk unless configured;
  threat matrix items THR-11/TT-02 and THR-03/TT-06 are partial or complete only for the stated
  optional controls.
- Tests use generated self-signed PKCS#12 certificates in temporary files and verify encryption
  markers, startup failures, audit rows, source matching, and finding presence/clearance offline.
  No HSM/KMS or live key-rotation infrastructure was validated.
