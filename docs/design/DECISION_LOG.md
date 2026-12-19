# Decision log

All decisions dated **2026-12-19** unless noted. Earlier baseline documents remain as historical
context.

## D1 — Build on Fluent UI React v9 and generated Fluent themes

**Context.** The baseline used Fluent components but also a generic visual skin that did not read
as a Microsoft 365 admin surface.

**Decision.** Use the official cold-blue Fluent brand ramp with `createLightTheme` and
`createDarkTheme`, Segoe-first typography, and Fluent components for all standard interactive
controls. Encode the ramp and font stacks once in
[theme.ts](../../apps/admin-console/src/theme.ts); use semantic variables in
[styles.css](../../apps/admin-console/src/styles.css).

**Tradeoff.** A cold-blue Fluent theme is intentionally familiar rather than novel. Fluent runtime
atomic styles have high specificity against some custom dialog widths; combined selectors solve
the wizard width without `!important`.

## D2 — Preserve backend contracts and scope

**Context.** This was a UI audit/redesign with a synthetic-preview backend and extensive existing
workflow tests.

**Decision.** Do not change API routes, payloads, policy semantics, or authentication behavior.
All UI improvements render existing gateway responses or derive local presentation state.
Rebuild only the admin frontend assets, tests, screenshots, and documentation.

**Consequence.** Some real-world capabilities remain visibly absent (live verification, billing
metering, refresh-token revocation); the UI explicitly labels them rather than implying them.

## D3 — Regroup navigation, preserve every route

**Context.** A flat ten-item list mixed operational, governance, and monitoring tasks.

**Decision.** Keep existing URLs and links, but group the sidebar into Manage, Govern, and
Monitor, place Overview at top, and move Settings to the footer. Add command palette
accelerators without removing the visible navigation path.

**Tradeoff.** The grouped names are operator-oriented, so one may need to learn whether something
is "Manage" versus "Govern". The command palette and consistent page headings mitigate this.

## D4 — One page title; topbar owns location

**Context.** The baseline duplicated the page title in the sidebar/topbar/hero, creating multiple
messages and heading noise.

**Decision.** `PageHeader` owns the single `h1`. Topbar shows a breadcrumb with the current page
marked `aria-current="page"`. Route changes update document title and focus main content.

**Consequence.** Screen readers and keyboard users get one clear page entry point; visual density
decreases. Old tests were updated to assert the new `h1` and description.

## D5 — Master-detail for connected records; drawers for investigation

**Context.** Policies, connections, tools, approvals, and agent detail are relationship-heavy.
Navigating away for detail loses list context; long in-row action sets increase cognitive load.

**Decision.** Use bounded master-detail layouts for Connections, Tools, Policies, and Approvals.
Use an overlay drawer for Agent inspection and Activity event inspection. Keep row menus for
immediate actions.

**Tradeoff.** Sticky panels and wide evidence columns must be capped in height or width; deep
content remains scrollable. On mobile, master-detail stacks rather than adding a second navigation
layer.

## D6 — Policy Studio is structured first, JSON as escape hatch

**Context.** JSON-first authoring was accurate for machine contracts but poor for human
comprehension and risk review.

**Decision.** Default to a Builder with access scope, tools, tenants, auth modes, rule cards,
limits, and local pre-check. Keep a dedicated JSON tab for edge cases. Add Simulation and History
tabs using existing backend endpoints, clearly distinguishing saved-policy behavior from draft
edits.

**Consequences.** Two representations must be kept coherent on edit. A local pre-check improves
feedback but is explicitly advisory; server validation remains authoritative. Version saves are
immutable and can conflict; the UI must preserve drafts on error.

## D7 — Simulation is presented as a decision explanation, not tool execution

**Context.** A misleading evaluation UI could imply a real write happened or an approval was
created.

**Decision.** Simulation result shows outcome badge, plain reason, reason code, matched rule,
engine, and binding fields. A warning says nothing was created and describes what a live call
would do. The Simulation tab states it evaluates the saved active policy; unsaved Builder/JSON
changes are not silently simulated.

**Tradeoff.** More explanatory copy and a taller result panel. This is justified because
operators might otherwise misunderstand side effects.

## D8 — Keep schema validation lightweight and explicit

**Context.** Tool contracts and schemas are large and potentially dangerous to misread as live
tests.

**Decision.** Use tabs for Contract, Schemas, and Test arguments. Keep JSON validation local
against the real input schema and display the "Schema validation only" boundary prominently.
Format/loading examples are conveniences, not execution.

**Tradeoff.** No rich editor with inline squiggles; readable monospace and explicit error text
were preferred to avoid bundle cost and misleading affordances.

## D9 — Readable approval review with exact canonical arguments retained

**Context.** Approvers were previously shown decrypted raw JSON as the primary review artifact.

**Decision.** Render a readable message summary for email-style arguments and a key/value summary
for other JSON, while preserving full canonical JSON in a disclosure. Surface identity/binding
facts and explicit "approve does not execute immediately" copy.

**Tradeoff.** Generic email heuristics must not mask the raw document; both are shown. Exact raw
JSON remains one click away and copyable.

## D10 — One-time secrets require explicit acknowledgement

**Context.** Agent API keys are shown once; accidental dismissal loses the key.

**Decision.** Show the key only in a dedicated secret dialog with copy feedback and an explicit
"I have stored this key" acknowledgement. Do not include raw keys in the registry, drawers, or
background DOM. Wrap destructive lifecycle actions in specific confirmation dialogs.

**Consequence.** Key rotation and creation require deliberate action; tests assert the key is not
found in background DOM or table text after acknowledgement.

## D11 — Provenance is placed at the point of decision

**Context.** Repeated full-width banners caused notice blindness, but removing warnings would
overstate capability.

**Decision.** Use a compact shell mode badge, a provenance line on Overview, but contextual
callouts exactly where needed (policy simulation, tool validation, diagnostics matrix, credentials,
delegated sessions, read-only settings). Preserve negative facts such as "Microsoft-billed usage
is not metered" and "not a signed/WORM archive".

**Consequence.** Some pages are still text-dense, especially Diagnostics. This is an intentional
honesty-over-tidiness tradeoff.

## D12 — Accessibility is an acceptance criterion, verified in layers

**Context.** Visual redesign can silently break accessible names, focus order, and mobile reach.

**Decision.** Run axe on every core page plus selected builder state; add keyboard tests for the
new custom patterns; assert mobile inert/focus behavior and page overflow. Fix issues discovered
by automation, including label-content-name mismatches and drawer focus timing. Do not claim full
WCAG conformance without manual assistive-technology testing.

**Consequence.** Axe coverage grew from 6 to 12 scans. Accessibility review records exact
unverified techniques instead of marking them pass.

## D13 — Respect strict bundle budgets, but surface the tradeoff

**Context.** The repository enforces JS total, gzip JS, largest chunk, and CSS budgets.

**Decision.** Meet the enforced budgets while improving the UI. Use lazy page routes, CSS
`cssTarget: 'chrome120'`, local semantic aliases, and trimmed rules to fit. Avoid adding chart or
UI libraries. Record exact final bytes and flag the 20-byte CSS / 3,287-byte JS margin as risk.

**Tradeoff.** Two login footer flex rows use inline token-valued style attributes to avoid adding
CSS bytes. That exception, the local primitives, and the tiny headroom are explicit debt in the
roadmap rather than hidden.

## D14 — Keep the baseline documents and relabel them

**Context.** Existing audit documents are useful evidence of the starting state, but their
findings no longer describe the current UI.

**Decision.** Preserve them unrewritten as historical baseline documents, add a supersession
banner at the top, and create the current design set with distinct names. Do not delete findings
to make the before/after record look cleaner.

## D15 — Verify through the repository's official pipeline

**Context.** Ad hoc screenshots and unit runs are insufficient for a redesign with strict
functional and byte budgets.

**Decision.** Update existing tests and screenshot generation to the new accessible UI, preserve
all test counts and workflows, extend axe and mobile checks, and run `node scripts/verify-ui.mjs`
as the authoritative acceptance command. The pipeline must pass without relaxing its assertions.

**Evidence.** The final official run passed all stages, 25 Vitest tests, 13 Playwright tests, 13
screenshots, and all asset budgets. A single jsdom query was made async-cleanup-safe for Fluent's
modal aria-hidden restoration; no functional assertion was removed or weakened.

## D16 — Documentation screenshots use viewport expansion

**Context.** Stitched full-page screenshots of fixed-sidebar layouts can place the fixed rail at
the bottom or omit it from upper regions, misrepresenting the actual UI.

**Decision.** The screenshot helper measures document height, expands the viewport height, waits
for layout, captures the viewport, then restores the original viewport. This keeps the fixed
sidebar/topbar at their real positions and produces honest documentation images.

**Tradeoff.** The capture technique changes viewport height during screenshot tests; it is not a
product layout change and tests restore the original viewport before subsequent interactions.
