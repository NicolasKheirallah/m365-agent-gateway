## Summary

<!-- What changes and why, in one or two sentences. -->

## Linked IDs

<!-- AGW-* IDs from docs/product/FEATURE_INVENTORY.md that this PR delivers or advances. Write "None" if there are none. -->

-

## Tests run

<!-- Record the commands you ran and their results. Do not mark a gate as passed unless it succeeded. -->

- [ ] `dotnet test M365AgentGateway.sln -c Release --no-build --nologo`
- [ ] `pnpm --dir apps/admin-console typecheck` and `pnpm --dir apps/admin-console test`
- [ ] Playwright E2E (`pnpm --dir apps/admin-console exec playwright test`) when the console or its API changed
- [ ] `node scripts/verify-deploy.mjs` when deployment assets, workflows, or examples changed
- [ ] `node scripts/verify-docs.mjs` when documentation changed
- [ ] Other (name the command and result):

## Security checklist

<!-- Tick each item, or write "not affected" with the reason. -->

- [ ] **Identity mode:** names the identity mode(s) the change touches (MockDelegated, OnBehalfOf, Delegated, Application, WorkIqDelegated), or states none.
- [ ] **Policy:** decisions are unchanged, or the change keeps built-in and OPA policy parity (`node scripts/verify-policies.mjs`).
- [ ] **Approval:** write approval binding is unchanged, or the change was reviewed against the approval rules.
- [ ] **Audit:** new or changed actions emit audit events, and no audit logging is disabled.
- [ ] **Secrets:** no keys, tokens, client secrets, tenant data, or generated artifacts are committed.
