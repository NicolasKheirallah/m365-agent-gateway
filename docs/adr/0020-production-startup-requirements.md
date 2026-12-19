# ADR 0020: Production startup requirements

**Status:** Accepted for alpha; offline-verified on 2026-12-19. Not verified on a Docker host or a
Kubernetes cluster.

## Context

Administrator tenant pinning, key-ring encryption and agent key expiry were opt-in. A Production gateway
without them started normally; a missing certificate or key lifetime appeared only as a security finding,
and a missing tenant pin did not appear at all. An operator could run for a long time without noticing.

## Decision

1. With the `Production` environment the gateway refuses to start unless `Entra:AdminTenantIds` holds only
   tenant GUIDs and at least one, `DataProtection:CertificatePath` is set, and `AgentKeys:MaxAgeDays` is
   above zero.
2. The error lists every missing protection at once, with setting names and never configured values.
3. There is no override switch. Other environments are unaffected.
4. No default lifetime is applied. A silent default would disable older agent keys without a decision.
5. The findings `data_protection_unprotected_key_ring`, `data_protection_key_ring_requirement_not_enforced`
   and `agent_key_lifetime_unbounded` are removed, because Production can no longer reach those states.
   `RequireEncryptedKeyRing` remains for enforcing the certificate in other environments.
6. The Helm chart and Compose file can supply all three, including a read-only certificate mount.

## Consequences

- Existing Production deployments stop starting after an upgrade until they are configured. DEPLOYMENT.md
  lists the steps to take first.
- Setting a lifetime immediately rejects agent keys that are already older.
- The bootstrap (break-glass) path needs the three settings as well.
- The certificate must be backed up and renewed. An expired certificate also prevents startup.
- Deployments that run under an environment name other than `Production` are not protected by this check.
