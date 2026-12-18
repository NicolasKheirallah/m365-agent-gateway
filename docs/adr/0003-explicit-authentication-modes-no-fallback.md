# ADR 0003: Explicit authentication modes with no fallback

**Status:** Accepted for alpha.

## Context

Silently exchanging a user token for an application token, or accepting an agent API key for a
delegated connection, would broaden access beyond the intended identity. The research distinguishes
interactive delegated (Mode A), On-Behalf-Of (Mode B), application identity (Mode C), and Work IQ
delegated flows.

## Decision

Each connection records one explicit mode: `MockDelegated`, `OnBehalfOf`, `Application`, or the
placeholder unsupported modes `Delegated` and `WorkIqDelegated`.

- Mock connections accept only gateway agent API keys and return synthetic data.
- `OnBehalfOf` connections require a validated Entra user token whose `azp` matches an agent bound to
  the connection tenant, and exchange it through MSAL OBO. Failure never falls back to app identity.
- `Application` connections accept only gateway agent API keys and acquire app tokens server-side.
  Entra user tokens are rejected for these connections.
- `Delegated` is now implemented as opt-in Mode A per [ADR 0011](0011-opt-in-mode-a-delegated-oauth-sessions.md)
  (disabled by default; `m365dlg_` sessions only). `WorkIqDelegated` still fails closed and is not
  implemented.

The authentication handler resolves agent keys to connections and only accepts a user token when an
active agent and active `OnBehalfOf` Graph connection match the client application ID and tenant.
The pipeline re-checks the principal against the agent and connection, and re-checks effective
permissions after token acquisition.

## Consequences

- Identity confusion and privilege downgrade/upgrade are blocked by construction and covered by
  offline tests with signed fixtures and fake token providers.
- Live Entra app registrations, OBO consent, Graph app-role consent, and tenant policy interactions
  remain unverified until a credentialed validation run is recorded. See [AUTHENTICATION.md](../../AUTHENTICATION.md).
