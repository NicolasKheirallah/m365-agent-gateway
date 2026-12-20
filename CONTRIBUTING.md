# Contributing

Thanks for considering a contribution. This project is an **alpha**; correctness, security, and
honest evidence matter more than feature count. By participating you agree to the
[Code of Conduct](CODE_OF_CONDUCT.md).

## License and sign-off

Original contributions are licensed under the **Apache License 2.0** (see [LICENSE](LICENSE)).
Contributions are accepted with a **Developer Certificate of Origin (DCO) 1.1** sign-off; add a
`Signed-off-by: Your Name <you@example.com>` trailer to each commit (`git commit -s`). No CLA is
currently required. Do not contribute code you cannot license under Apache-2.0. Do not add
dependencies with incompatible licenses; specifically do **not** re-add `JsonSchema.Net` (OSMFEULA
binary), and call out any MPL/LGPL or source-available packages in review.

## Development setup

Follow [DEVELOPMENT.md](DEVELOPMENT.md): .NET SDK from `global.json`, Node 22 + pnpm 12.29 via
Corepack, OPA 1.23.3 via `bash scripts/bootstrap-tools.sh`, and Chrome for E2E. Docker/Helm are not
required for code contributions, but any deployment-asset change must keep
`node scripts/verify-deploy.mjs` green (runtime verification is still required before claiming it
works in a cluster).

Before opening a pull request:

```bash
dotnet build M365AgentGateway.sln -c Release --nologo
dotnet test M365AgentGateway.sln -c Release --no-build --nologo
node scripts/verify-policies.mjs      # if policy/OPA/tool contracts changed
node scripts/verify-docs.mjs          # if documentation/links/claims changed
node scripts/verify-deploy.mjs        # if deployment/assets/examples changed
node scripts/verify-ui.mjs            # if admin console or UI-facing API changed (runs Playwright + screenshots)
node scripts/verify-scorecard.mjs     # scores/evidence must reflect current state
```

Run the gates relevant to your change and say which you ran in the PR description. Never report a
gate as passed unless the command actually succeeded. `verify-hygiene.mjs` is intended for the
committed tree; use it before finalizing a commit series.

## Ways to contribute

- Live-validation runbooks/tests for Entra OBO and Application mode (no secrets or tenant data in
  the repository; sanitized results only).
- Security/compatibility bug fixes with regression tests.
- Admin console accessibility, responsive layout, i18n, and UX improvements with automated tests.
- Deployment runtime validation (Docker Compose, Helm) once tooling is available: include exact
  versions and sanitized command output.
- Documentation improvements that preserve honest status labels.

Open an issue to discuss substantial features first, especially new tools, identity modes, policy
language changes, storage backends, or public API changes. Do not disclose security issues
publicly; follow [SECURITY.md](SECURITY.md).

## Coding and evidence standards

- **One execution path.** Never add a tool that bypasses `ToolExecutionPipeline` or a raw Graph
  proxy. New tools must declare strict input/output schema, risk, sensitivity, permissions, modes,
  rate category, timeout, approval requirement (writes always), sanitizer, and tests.
- **Explicit identity, no fallback.** Do not accept client-supplied tenant/user/mode fields or
  silently switch authentication mode/token identity. Token assertions stay server-side.
- **Fail closed.** Policy engine, OPA, schema, auth, output validation, and provider failures map to
  safe typed errors; writes with ambiguous outcomes must be `Indeterminate`, never auto-retried.
- **Policy parity.** Changes to rule semantics/structural bounds require updating built-in C#,
  `policies/rego/gateway.rego`, Rego tests, and the shared case table in `PolicyTestData.cs`.
  Update the documented policy schema and version if the contract changes.
- **Secrets.** Never commit real keys, tenant IDs plus credentials, `.env`, databases, certificates,
  or tokens. Do not log tokens, assertions, arguments, or raw provider responses. Add only
  synthetic fixtures/test-only keys prefixed to make clear they are non-functional.
- **Backend tests** (xUnit): add a test for every bug fix/behavior change. Use `TestGatewayFactory`
  (`--no-build` after building; OPA tests need `.tools/opa`). Respect `TimeProvider`; tests must be
  deterministic and not share temp DBs. Use `[Trait("Category","MCP"|"Security"|"Policy"|"OPA")]`
  consistently. Keep warnings as errors.
- **Admin console** (TypeScript strict, React 19, Fluent UI React v9): no new UI framework unless
  an ADR updates the decision. Use Fluent components and existing CSS tokens; preserve light/dark
  and mobile behavior; label every button/input/table scroll region. Add Vitest tests for
  formatting/API/component logic. Do not wrap Fluent `Button` in links (use `useNavigate`), do not
  put layout classes on `FluentProvider`, and verify Axe/mobile if adding views. Update screenshot
  fixtures when UI changes intentionally (`e2e/00-screenshots.spec.ts`).
- **Docs and claims.** Use the status vocabulary: Offline-verified, Synthetic-only,
  Live-unverified, Not implemented, Static-validated only. Do not call fixture/mock tests "live
  verified" or the project "production-ready". Keep the scorecard, feature inventory, and GATES
  evidence synchronized with actual commands/results. Link existing files with relative links.
- **Formatting/commits.** Match surrounding style; keep diffs focused. Conventional, imperative
  commit subjects are encouraged; no specific commit linter is configured. Sign off commits (DCO).
  Do not commit generated `bin/`, `obj/`, `wwwroot/`, `node_modules/`, `.tools/`, `data/`,
  `test-results/`, or `.env`.

## Pull request checklist

- [ ] Problem and change explained; linked issue if applicable.
- [ ] Tests added/updated for behavior changes; all relevant local checks run and reported.
- [ ] Security impact considered (identity, policy, approval binding, audit, inputs/outputs).
- [ ] Policy parity kept if decision semantics changed.
- [ ] Console checks include accessibility/mobile when UI changed; screenshots regenerated.
- [ ] Docs/feature labels/scorecard updated and links valid; no overclaims.
- [ ] No secrets, credentials, tenant data, or generated artifacts; commits signed off (DCO).
- [ ] Deployment changes state runtime verification explicitly; never claim an untested runtime as
      verified.

Maintainers review correctness, security, test evidence, and honesty before merging. Reviews are
best-effort; alpha interfaces may change without notice.

## Adding a tool checklist (AGW-OSS-006)

Every new tool in `src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs` must satisfy all items below before review:

- [ ] **Strict input schema:** `additionalProperties: false`, explicit `minLength`/`maxLength`/`pattern` bounds, no `.` / `..` / `/` path traversal in single-segment Graph IDs.
- [ ] **Strict output schema:** Metadata-only projection by default; sensitive fields (tokens, secrets, unredacted bodies) excluded or behind an explicit opt-in flag.
- [ ] **Least-privilege permissions:** Minimum `RequiredDelegatedPermissions` and `RequiredApplicationPermissions` verified against Microsoft Graph documentation; never add a generic Graph proxy.
- [ ] **Authentication modes & approval gating:** Every `ToolOperation.Write` sets `RequiresApproval = true` and uses delegated modes where application-only writes are unsafe.
- [ ] **Semantic version & fingerprint:** Valid SemVer `Version` (`major.minor.patch`) bumped whenever the input/output schema or permission contract changes (`ToolContractFingerprint`).
- [ ] **Mock & Graph parity:** Implemented in both `MockMicrosoft365Provider` (synthetic data) and `GraphMicrosoft365Provider` (explicit `$select`, timeout, no auto-retry on writes).
- [ ] **Recorded-response contract test:** Add a recorded Graph response fixture so `GraphRecordedResponseContractTests` passes.
- [ ] **Generated docs & error codes:** Regenerate/verify `ToolReferenceDocumentTests`, update `ErrorCodeCatalog` / `docs/TROUBLESHOOTING.md` if adding a new error code, and run `node scripts/verify.mjs`.
