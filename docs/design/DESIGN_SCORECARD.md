# Design scorecard

## Scope, date, and meaning of the scores

**Review date:** 2026-12-19 (Europe/Stockholm).  
**Scope:** Microsoft 365 Agent Gateway administration console in this repository, rendered against
the isolated synthetic E2E gateway and inspected in the tested Chrome environment.  
**Target:** every weighted dimension ≥ 9.0 and weighted overall ≥ 9.5.

These are evidence-anchored design-review judgments on a 10-point scale, not statistically
normalized measurements, WCAG certification, or proof of production usability. Each score has a
rationale and an explicit limiting factor. Confidence is strongest for build/test/screenshot
facts and weakest for claims that require real assistive-technology users, other browsers, or a
production Microsoft 365 tenant.

## Weighted assessment

| # | Dimension | Weight | Score | Contribution | Basis |
|---|---|---:|---:|---:|---|
| 1 | Fluent 2 and first-party Microsoft visual fidelity | 15% | 9.7 | 1.455 | Official-brand ramp generated themes, Segoe-first type, quiet Microsoft-native shell, semantic component states; light/dark/mobile screenshots inspected; no pixel-parity claim |
| 2 | Information architecture and findability | 12% | 9.6 | 1.152 | Grouped sidebar, breadcrumbs, contextual tabs, command palette, and preserved routes align with operator intent |
| 3 | Task workflows and interaction design | 13% | 9.6 | 1.248 | Master-detail surfaces, six-step wizard, policy simulation/pre-check, schema-only validation, readable approval review; advanced policy cases still go to JSON |
| 4 | States, feedback, and error prevention | 10% | 9.5 | 0.950 | Explicit loading/empty/error/success states, confirmations, inline validation, adversarial error paths tested; no exhaustive visual state coverage of every transient |
| 5 | Accessibility (WCAG 2.2 AA evidence) | 15% | 9.4 | 1.410 | Zero axe A/AA violations on 12 scans, keyboard/focus/mobile tests, skip link, reduced motion; no screen-reader or forced-colors session, target size not measured |
| 6 | Responsive and mobile usability | 8% | 9.2 | 0.736 | 390 px navigation and six page-overflow checks pass; mobile screenshots clean; wide tables scroll horizontally rather than adapt into compact column priorities |
| 7 | Content clarity, provenance, and trust | 10% | 9.7 | 0.970 | Synthetic/unverified/not-metered boundaries are explicit at point of use; exact arguments and immutable versions readable; some backend evidence copy is inherently long |
| 8 | Design-system consistency and token discipline | 7% | 9.6 | 0.672 | Fluent components plus small primitives, `.fluent-root` semantic aliases, no raw palette hex in app CSS; local tabs own behavior and login footer uses a token-valued inline exception |
| 9 | Engineering quality, performance, and asset discipline | 6% | 9.1 | 0.546 | Typecheck and tests pass, lazy routes, successful production build; budgets are met but CSS has only 20 B and total JS 3,287 B headroom; one chunk warning >500 kB |
| 10 | Documentation and auditability | 4% | 9.5 | 0.380 | This design set, cross-links, baseline banners, explicit limitations, and reproducible scripts; no independent external review |
| | **Weighted total** | **100%** | | **9.519 → 9.52** | Every dimension ≥ 9.1; target thresholds met |

### Threshold check

- Minimum dimension: **9.1** (Engineering quality, performance, and asset discipline) ≥ 9.0 — pass.
- Weighted overall: **9.52** (unrounded 9.519) ≥ 9.5 — pass.
- All ten dimensions are at or above 9.0 — pass.

These results should be read with the confidence notes below. In particular, the accessibility
score is based on automated checks plus targeted keyboard/focus tests, not a manual audit with
assistive-technology users.

## Verification evidence

### Official UI pipeline

Command: `node scripts/verify-ui.mjs`  
Result: **passed** on 2026-12-19.

| Stage | Observed result |
|---|---|
| Locked dependency installs | Admin console and stdio bridge lockfiles pass policy checks |
| Stdio bridge unit checks | Pass (`tests 3`, `pass 3`, `fail 0`) |
| TypeScript strict typecheck | `tsc --noEmit` passes |
| Vitest unit/component tests | **25 passed** across 7 files |
| Production Vite build | Emits to `src/M365Gateway.Server/wwwroot/admin`; passes |
| .NET Release build | `dotnet build ... -c Release --no-incremental` passes |
| Playwright | **13 passed** (11 admin console tests, 1 screenshot capture test, 1 stdio bridge end-to-end) |
| Screenshots | **13** substantive PNGs regenerated, including light, dark, and mobile |
| Axe | **12 surfaces** scanned; zero WCAG A/AA violations reported |

The Vitest count is asserted by `verify-ui.mjs` (`Tests 25 passed`), and Playwright must report at
least 13 passing with no failures. The documentation link/content check `node scripts/verify-docs.mjs` also passes (38 required deliverables; 91 Markdown files; 956 relative links resolved). One jsdom assertion was changed from a synchronous query to
`findByRole` while awaiting Fluent's modal aria-hidden cleanup; the same disabled-button
assertion still runs.

### Emitted asset budgets

Measured by the verifier's buffer/gzip method after the final build:

| Asset measure | Emitted | Budget | Headroom | Status |
|---|---:|---:|---:|---|
| Total JavaScript | 969,513 B (946.79 KiB) | 972,800 B (950 KiB) | 3,287 B (3.21 KiB) | Pass |
| JavaScript gzip | 282,371 B (275.75 KiB) | 358,400 B (350 KiB) | 76,029 B (74.25 KiB) | Pass |
| Largest JS chunk | 632,353 B (617.53 KiB) | 655,360 B (640 KiB) | 23,007 B (22.47 KiB) | Pass |
| CSS | 65,516 B (63.98 KiB) | 65,536 B (64 KiB) | 20 B | Pass, razor-thin |

Vite emitted its standard chunk-size warning for a chunk over 500 kB. Lazy routes already split
page code (20 JS assets emitted); the remaining large shared vendor chunk is the main performance
and budget risk.

### Functional and visual coverage

- **Agent lifecycle:** create via six-step wizard, issue key, copy, acknowledge, confirm key absent
  from background DOM, rotate, disable, enable, revoke, and verify disabled menu items.
- **Tools:** validate a valid schema, empty required object, invalid email format, and switch to
  schema views.
- **Policies:** roving-tab keyboard operation, allow decision, deny for unassigned write,
  approval-required decision, invalid Builder rule ID blocked, invalid JSON rejected, valid new
  version saved, history shows version 2 and change note.
- **Connections:** create an unconfigured application-mode connection, test configuration,
  disable, enable, edit display name.
- **Activity:** verify chain, inspect event with previous/event hashes, export metadata JSON and
  validate response shape.
- **Approvals:** exact request binding and decrypted arguments, rejection reason, refresh for a
  fresh request, approval with comment, pending cleared and history updated.
- **Security/Diagnostics/Settings:** explicit statuses, matrix evidence, read-only settings,
  environment names and copy feedback.
- **Themes/navigation:** all ten views, light↔dark in the topbar, command palette navigation.
- **Accessibility:** twelve axe scans, keyboard tablist/nav/palette, mobile focus/inert and six
  no-page-overflow checks.

### Visual inspection

Final [docs/screenshots](../screenshots/README.md) were inspected after regeneration. The review
also inspected in-session secondary states: sign-in at desktop/mobile, command palette, agent
wizard steps and review, policy template dialog, policy JSON and History tabs, tool invalid
arguments and Schemas tabs, connection creation dialog, agent inspector drawer, and activity event
drawer. Defects found and fixed during these inspections included portal scoping, semantic CSS
alias resolution, cramped wizard width and wrapping footer actions, undersized simulation fact
columns, mobile toolbar flex-basis whitespace, detached login footer groups, and label/name
mismatches. Those were implementation defects, not score adjustments.

## Confidence and limitations by dimension

| Dimension | Confidence | Strongest evidence | Main uncertainty |
|---|---|---|---|
| Visual fidelity | High for tested Chrome | Inspected screenshots in both themes; theme source; consistent Fluent primitives | No Safari/Firefox rendering, no formal side-by-side Microsoft design review |
| IA and findability | Medium-high | Navigation/workflows, sidebar grouping, direct page routes | No tree test or time-on-task study with administrators |
| Workflow/interaction | Medium-high | End-to-end tool/policy/approval/agent/connection tests | No moderated usability study; some advanced policy tasks require JSON |
| States/error prevention | High for covered paths | Unit + E2E error cases; server-side errors shown; confirmations | Not every API failure or transient state has a browser test |
| Accessibility | Medium | Axe 12 scans zero violations; keyboard/focus tests; semantic fixes | No manual screen-reader session, forced-colors run, target-size measurement, or 200% zoom check |
| Responsive/mobile | Medium-high | 390 × 844 real rendering with no page overflow on six surfaces; screenshots | Tables scroll horizontally; no physical-device or landscape/tablet test |
| Content/trust | High | UI copy inspected; tests assert not-metered, simulation, unverified, synthetic copy | Source content can be long/technical; no comprehension study |
| Design-system consistency | High | Fluent usage inventory, token inspection, alias scoping | Local primitives, inline login footer exception, tight CSS budget |
| Engineering/performance | High (measured) | Verifier output with exact bytes and budgets | Thin headroom is a real maintainability risk; no performance field data (LCP/TTI) measured |
| Documentation/audit | High (presence) | Full set, links, recorded limitations | Self-authored; no independent design or accessibility reviewer |

### What would change the scores

- A manual screen-reader and forced-colors audit passing on all major workflows would raise
  accessibility confidence and likely its score.
- Cross-browser and physical mobile testing, plus an adaptive mobile table treatment, would likely
  raise responsive and overall confidence.
- Raising the CSS budget deliberately (or refactoring into a smaller token sheet) and reducing
  the largest shared chunk would address the two engineering deductions.
- A moderated usability study with platform administrators and disabled participants is required
  before treating these scores as externally validated.

## Evidence and traceability

- [DESIGN_VISION.md](DESIGN_VISION.md)
- [FLUENT_2_COMPLIANCE.md](FLUENT_2_COMPLIANCE.md)
- [ACCESSIBILITY_REVIEW.md](ACCESSIBILITY_REVIEW.md)
- [SCREEN_BY_SCREEN_AUDIT.md](SCREEN_BY_SCREEN_AUDIT.md)
- [UX_IMPROVEMENTS.md](UX_IMPROVEMENTS.md)
- [DESIGN_ROADMAP.md](DESIGN_ROADMAP.md)
- [DECISION_LOG.md](DECISION_LOG.md)
- [verify-ui.mjs](../../scripts/verify-ui.mjs)
- [Shipped screenshots and captions](../screenshots/README.md)
