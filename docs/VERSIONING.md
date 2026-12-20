# Versioning & Compatibility Policy

> Satisfies **AGW-OSS-002**. Applies to MCP tool contracts, the Admin HTTP API, and gateway releases.

## 1. Gateway Release Versioning

`m365-agent-gateway` follows [Semantic Versioning 2.0.0](https://semver.org/):
- **`0.x.y-alpha` / `0.x.y` (pre-1.0):** Minor releases may introduce breaking changes when documented in `CHANGELOG.md` and `docs/API.md`.
- **`1.0.0+`:** Breaking changes to stable MCP tool contracts, error codes (`ErrorCodeCatalog`), or Admin API endpoints require a major version increment.

## 2. MCP Tool Contract Versioning (`AGW-TOOL-002`, `AGW-TOOL-007`)

Every reviewed tool in `ToolCatalog` carries a semantic `Version` (`major.minor.patch`) verified by `ToolContractFingerprint`:
- **Patch (`0.0.x`):** Documentation, description, or internal Graph query optimizations that do not alter input/output schemas or required permissions.
- **Minor (`0.x.0`):** Backward-compatible additions (new optional input fields, new optional output fields, relaxed non-security constraints).
- **Major (`x.0.0`):** Breaking input/output schema changes, renamed fields, or additional required Microsoft Graph permissions.

### Deprecation & Sunset
- Deprecated tools carry `Deprecated = true`, `DeprecationNotice`, and `SunsetDate` in `tools/list` metadata and `GET /api/admin/tools` (`AGW-TOOL-007`).
- Minimum deprecation window before removal in `1.0.0+`: **90 days** and at least one minor release.

## 3. Admin HTTP API & Error Codes (`AGW-FND-009`)

- Additive JSON fields on responses and new optional query parameters are considered non-breaking.
- Removing or renaming JSON fields, tightening required fields, or changing HTTP status codes on existing endpoints is a breaking change.
- Error codes in `ErrorCodeCatalog` (`docs/TROUBLESHOOTING.md`) are append-only within a major version; existing codes are never repurposed with different semantics.
