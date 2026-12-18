# ADR 0006: SQLite, EF Core, and single-node process-local coordination

**Status:** Accepted for alpha; revisit before horizontal scaling.

## Context

The gateway needs durable policy revisions, approvals, encrypted arguments, an audit chain, and
connection metadata for a local-first pilot. The evaluation environment has no Docker, PostgreSQL,
or Redis. A single-node deployment is the only runtime-verified persistence path.

## Decision

Use SQLite through EF Core with a data-protection key ring under the configured data directory.
The schema is managed by versioned EF Core migrations applied at startup (amended from the initial
`EnsureCreated` alpha scaffolding), with WAL mode, a busy timeout, and unique indexes on key hashes,
Entra bindings, and audit predecessor hashes. Rate limiting and approval serialization use
in-process primitives; a conditional database update guards approval consumption. The runtime is
deployed as one gateway replica with a single-writer volume. The admin API does not configure
PostgreSQL. Docker Compose and the Helm chart therefore pin one replica (the Helm values schema
rejects `replicaCount != 1`).

## Consequences

- Local evaluation needs no external database; backup is a copy of the SQLite database and key ring.
- Multi-replica deployments are unsupported: distributed rate limits, distributed locks, and a
  proven transactional store (PostgreSQL) remain roadmap work with migration tooling.
- Startup migrations cover the forward initial schema; rehearsed multi-version upgrades, rollback
  procedures, and PostgreSQL remain roadmap work. Databases created by pre-migration alpha builds
  need recreation or a reviewed manual baseline.
