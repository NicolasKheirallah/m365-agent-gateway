# ADR 0004: Deny-by-default policy with built-in and OPA decision points

**Status:** Accepted for alpha.

## Context

Policy must be readable and testable locally without an external dependency, yet the project also
needs an OPA/Rego decision point for teams that standardize on OPA. Two independent implementations
risk divergent decisions.

## Decision

Use a strict JSON policy document with: allowed/denied tool patterns, allowed tenants, allowed
authentication modes, ordered rules (deny rules win over allow rules), per-category rate limits, and
approval TTL. Evaluation always starts from deny. Containment checks that no policy can waive are
applied before policy evaluation (agent assignment, tenant, auth mode, permission contract).

`BuiltInPolicyEvaluator` is the default reference. `OpaPolicyEvaluator` calls the local OPA HTTP
decision endpoint (`POST /v1/data/<path>`) using the same serialized input and only accepts an
explicit `allow` outcome. Every HTTP error, timeout, malformed response, unknown outcome, or
unrecognized engine value fails closed. `PolicyValidator` rejects invalid documents and flags
non-fatal issues such as a shadowed allow rule.

## Consequences

- Shared parity cases run against both the built-in evaluator and a real OPA process in tests.
- Rego tests are native `opa test` cases; changing policy semantics requires updating both the
  built-in evaluator and Rego plus the shared case table.
- Policy evaluation is limited to the reviewed document language; OPA bundles, external data,
  signed bundles, and arbitrary Rego supplied through the API are not part of this slice.
