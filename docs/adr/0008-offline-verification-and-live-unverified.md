# ADR 0008: Offline verification is distinct from live Microsoft verification

**Status:** Accepted.

## Context

The gateway can be fully built and tested without a Microsoft 365 tenant, but no test with fake
tokens, mock Graph responses, or a mock provider proves that a real tenant grants consent or accepts
a call. Conflating those states would create false confidence about a system that can send email
and post messages.

## Decision

Label every data source and verification claim. Mock results carry `isSynthetic=true` and
`dataSource="synthetic-mock"`; the console shows synthetic-demo data mode and never describes it as
live. Tests use signed, locally generated RSA tokens and fake identity metadata for token-validation
logic; they never contact Microsoft. OBO and application token flows are exercised in-process with
fake token providers and a fixture Graph provider. Diagnostics reports which capabilities are
fixture-tested, exercised by automated tests, live-unverified, synthetic-only, or not implemented.
The quality scorecard separates "offline-verifiable slice" from live readiness and production
readiness.

## Consequences

- A live validation run requires an operator-owned tenant, app registrations, consent, and network
  access; it is a roadmap gate, not a checkbox satisfied here.
- No deployment is described as production-ready. See
  [QUALITY_SCORECARD.md](../../QUALITY_SCORECARD.md) and [ROADMAP.md](../../ROADMAP.md).
