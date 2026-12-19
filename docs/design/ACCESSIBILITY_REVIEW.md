# Accessibility review

## Target and evidence standard

The console targets **WCAG 2.2 Level AA**. This review separates three evidence classes:

1. **Automated browser checks** — axe-core through `@axe-core/playwright`, with WCAG 2.0/2.1/2.2
   A and AA tags.
2. **Scripted keyboard and responsive behavior** — Playwright workflows that use keyboard input,
   focus assertions, inert state, and viewport overflow checks.
3. **Manual inspection** — visual review in Chrome at 1440 × 1000 and 390 × 844, light and dark
   themes, plus component code inspection. This was not a screen-reader session.

No claim of full WCAG conformance is made. Automated checks do not cover all criteria, and
assistive-technology testing with real users remains outstanding.

## Automated axe results

The final verification run (`node scripts/verify-ui.mjs`, 2026-12-19) passed this assertion for
every scanned surface: zero axe violations for tags `wcag2a`, `wcag2aa`, `wcag21a`, `wcag21aa`,
and `wcag22aa`.

The **12 scans** are:

1. Sign-in screen (`Administration console`)
2. Overview
3. Agents
4. Connections
5. Tools
6. Policies (default view)
7. Policy Studio Builder on a selected policy
8. Approvals
9. Activity
10. Security
11. Diagnostics
12. Settings

The scans run after `networkidle` and two animation frames so Fluent controls are settled. The
Playwright project also runs with `reducedMotion: 'reduce'`, avoiding false color readings during
transitions.

### Defects found and fixed by the accessibility pass

The first axe run after the redesign reported **label-content-name-mismatch** issues that static
JSX review did not catch:

- The command palette trigger's `aria-label` did not include all visible shortcut text. Its
  accessible name now includes the visible key hint (`Search ⌘K` / `Search Ctrl K`).
- The profile menu trigger had an overriding `aria-label` that omitted the visible administrator
  name. The label now comes from its visible content.
- The Activity export button had an `aria-label` that did not match its visible `Export JSON`
  label (and would also have mismatched the in-progress label). The visible label is now the
  accessible name; the descriptive download title remains a tooltip/title.

After these fixes, the official pipeline passed all 12 surface scans. This is why the verification
summary was updated from the baseline's six axe surfaces to 12.

## Keyboard and focus behavior verified by tests

| Behavior | Evidence |
|---|---|
| Skip link exists as the first focusable control and targets main content | AppShell markup; axe scans |
| Command palette opens from Ctrl/⌘K, focuses search, filters with keyboard, activates on Enter | Playwright login/palette test |
| Sidebar navigation works by keyboard/links across all views | Playwright navigation test |
| Policy Studio tabs use roving focus and Left/Right/Home/End selection | Playwright policy test (Builder → ArrowRight → Simulation; End → JSON; Home → Builder) |
| Tools and Policy tabs expose selected state and panel relationships | Playwright workflow tests, axe scans |
| Mobile drawer exposes inert closed state, moves focus to Close on open, traps Tab, closes on Escape, restores focus to Open | Playwright mobile test; supplementary runtime check confirmed both focus transfers |
| Mobile route navigation closes the drawer and focuses main | AppShell effect; mobile test |
| Dialogs and drawers use Fluent focus management; Escape closes dialogs tested in flows | E2E workflow tests and axe scans on modal surfaces |
| Policy form errors are announced in an alert/visible MessageBar | Policy E2E invalid JSON and local validation test; `role="alert"` on MessageBar bodies |
| Loading and result regions expose status semantics | `TableSkeleton` / `InlineLoader` (`role="status"`, `aria-live="polite"`), Simulation result (`aria-live="polite"`) |

### Focus implementation notes

- On route change, focus moves to the main region with `preventScroll`, and the page title is
  updated. This avoids repeated announcements of the unchanged shell.
- The mobile drawer opens with a CSS transform/visibility change; focus is scheduled in a
  requestAnimationFrame after the open state is committed. Attempting to focus while the drawer
  was still computed as hidden was a real defect found during audit. Closed navigation is also
  `inert`, so it is removed from the tab order and accessibility tree.
- Account and row menus are Fluent `Menu` instances, with disabled items expressed through
  `aria-disabled`/disabled semantics.
- Dialogs have accessible names from `DialogTitle` or an explicit `aria-label` on `DialogSurface`.
  The wizard uses `fluid` DialogActions to avoid compressed/wrapped controls that could obscure
  the primary Next/Create action.

## WCAG 2.2 criteria mapping

This is a working engineering mapping, not a formal audit.

| Criterion | Status | Notes / evidence |
|---|---|---|
| 1.1.1 Non-text content | Applied | Decorative icons are `aria-hidden`; icon-only buttons have labels; status is never conveyed by icon alone |
| 1.3.1 Info and relationships | Applied | Landmarks, one `h1` per page, table headers, labelled form controls, grouped checkboxes and filters; some local groups use ARIA group labels rather than fieldset/legend |
| 1.3.2 Meaningful sequence | Applied | DOM order matches visual order: skip link, sidebar, topbar, main; overlays mount at top level |
| 1.4.1 Use of color | Applied | Status badges include text; selected rows have fill/rail; form errors use text/icons |
| 1.4.3 Contrast (minimum) | Automated partial | Axe color-contrast checks pass on scanned surfaces/states; hover/disabled/custom chart-free content not manually measured across every state |
| 1.4.4 Resize text | Not fully tested | Relative Fluent typography and responsive breakpoints in use; 200% browser zoom was not separately verified |
| 1.4.10 Reflow | Tested narrow viewport | 390 × 844 has no page-level horizontal overflow on six representative surfaces; wide data tables scroll inside labelled regions |
| 1.4.11 Non-text contrast | Automated partial | Fluent control styling and axe checks; no manual contrast meter pass over every icon/border state |
| 2.1.1 Keyboard | Substantially tested | All admin workflows driven by Playwright; custom tabs, palette, and mobile drawer explicitly exercised; not every possible focus path manually inspected |
| 2.1.2 No keyboard trap | Applied on tested paths | Fluent dialogs/drawers trap temporarily and Escape closes; mobile drawer Tab is contained and Escape closes; command palette Escape closes via Fluent Dialog |
| 2.2.2 Pause, stop, hide | Not applicable / reduced | No auto-advancing carousel or essential animation; `prefers-reduced-motion` collapses transitions/animations; copy label timer is non-essential |
| 2.3.1 Three flashes | Applied | No flashing content in the console |
| 2.4.1 Bypass blocks | Applied | Skip to main content link |
| 2.4.2 Page titled | Applied | Route title `{Page} · Microsoft 365 Agent Gateway` |
| 2.4.3 Focus order | Inspected | DOM order and modal focus management; not exhaustively verified with a screen reader |
| 2.4.4 Link purpose | Applied | Sidebar/help links have descriptive text; external documentation links name their destinations |
| 2.4.6 Headings and labels | Applied | One `h1`, section headings, explicit form labels and accessible control names |
| 2.4.7 Focus visible | Applied | Fluent focus styles plus `:focus-visible` and skip-link focus styling; keyboard screenshots not separately certified |
| 2.4.11 Focus not obscured | Not exhaustively tested | Sticky topbar/sidebar and scroll offsets are implemented; a dedicated keyboard focus-at-zoom check remains |
| 2.5.7 Dragging movements | Not applicable | No operation requires dragging |
| 2.5.8 Target size (minimum) | Not measured | Controls use Fluent button/input sizing and 36 px navigation rows; a full rendered target-size audit was not performed |
| 3.2.2 On input | Applied | Inputs do not submit or navigate unexpectedly; selections update local state; saves are explicit |
| 3.3.1 Error identification | Applied | Local validation summary, server error MessageBars, invalid JSON errors, schema path errors |
| 3.3.2 Labels or instructions | Applied | Labels and field help for forms, schemas, key/session explanations, policy pre-check description |
| 3.3.3 Error suggestion | Applied where known | Policy builder lists the specific rule/id/range problem; invalid JSON reports a syntax error; schema validation names failed paths and rules |
| 3.3.7 Redundant entry | Applied in wizard | Multi-step agent creation preserves values across steps; approver comment/reason is not requested twice |
| 3.3.8 Accessible authentication | Applied | Administrator credential is a labelled paste-friendly secret field with no cognitive puzzle; no user-account password tests or CAPTCHA |
| 4.1.2 Name, role, value | Automated passed | Axe passes after the three label fixes; Fluent controls and local primitives use semantic roles |
| 4.1.3 Status messages | Applied | `role="status"`/`aria-live` loading and simulation regions; alert roles on error bodies |

## Responsive and zoom evidence

The Playwright mobile test sets 390 × 844 and checks six surfaces: Overview, Agents, Connections,
Policies, Security, and Settings. It verifies `documentElement.scrollWidth` does not exceed the
client width plus one pixel. `11-overview-mobile.png`, `12-navigation-mobile.png`, and
`13-agents-mobile.png` provide visual evidence. On the Agents page, the table is intentionally a
horizontal scroll region on mobile rather than a card list; this preserves column semantics but is
less comfortable than a dedicated compact-column design.

## Unverified or incomplete accessibility work

- **Screen-reader testing:** No NVDA, JAWS, VoiceOver, or Narrator session was performed. Reading
  order, verbosity of complex tables, announcements after async rerenders, and help-dialog
  announcements remain unverified by assistive-technology users.
- **Cross-browser/OS:** Only Playwright's Chrome channel was exercised. Safari/Firefox and mobile
  browsers were not tested.
- **Forced colors / Windows High Contrast:** CSS includes `@media (forced-colors: active)` rules,
  but no forced-colors runtime session was captured.
- **Zoom and focus visibility:** 200% text resize/zoom, reflow at 320 CSS px, and focus under
  sticky headers were not exhaustively tested.
- **Target size:** WCAG 2.2 target-size measurements were not automated. Small icon/copy controls
  should be included in a manual measurement pass.
- **Complex motion/interaction:** Reduced motion is configured globally in tests and covered in
  CSS; no vestibular user testing was performed.
- **Usability with disabled users:** No moderated usability research with administrators or
  disabled participants was conducted.

## Accessibility assessment

**Score: 9.4 / 10.** Strong automated coverage (12 surfaces, zero axe violations), real keyboard
and focus tests for the custom navigation/tab interactions, and explicit reduced-motion/inert
handling support the score. Deductions are for absent manual screen-reader and forced-colors
testing, horizontal scrolling tables on narrow screens, and incomplete target-size/zoom checks.
