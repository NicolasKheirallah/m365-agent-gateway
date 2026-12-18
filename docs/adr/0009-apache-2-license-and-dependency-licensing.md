# ADR 0009: Apache-2.0 project license and reviewed dependency exclusions

**Status:** Accepted.

## Context

The project should be straightforward to self-host and contribute to, with patent language and
redistribution clarity. Research found that `JsonSchema.Net` 9.7.3 NuGet binaries carry an
OSMFEULA fee for organizations with revenue at or above $10k, which is incompatible with a simple
open-source dependency posture for this project.

## Decision

License original project code under Apache-2.0 (`LICENSE`, `NOTICE`). Use NJsonSchema 11.6.2 (MIT)
for JSON Schema validation and do not re-add `JsonSchema.Net`. Keep the official MCP C# SDK,
Microsoft.Identity.Client, Microsoft Graph SDK, OpenTelemetry, Fluent UI React, and OPA under their
respective licenses, listed in [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md). Review
licenses before adding dependencies and regenerate SBOM/notices in CI. Contributions are accepted
under the Apache-2.0 license with a Developer Certificate of Origin sign-off; no CLA is currently
required.

## Consequences

- The research note in [docs/research/LICENSING_AND_COST.md](../research/LICENSING_AND_COST.md) is
  retained as a dated snapshot, not legal advice.
- `@axe-core/playwright` pulls in MPL-2.0-licensed axe-core as a development-only dependency; it is
  not redistributed in the production runtime image. MPL-2.0 is file-level copyleft and does not
  change the project license.
- A release process must produce a complete SBOM and verify dependency license obligations before
  distributing binaries; not yet automated beyond notices and dependency review.
