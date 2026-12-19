# Implemented UX improvements

This document records what changed from the audited baseline. The baseline itself is preserved in
[UX_AUDIT.md](UX_AUDIT.md), [SCREEN_BY_SCREEN_REVIEW.md](SCREEN_BY_SCREEN_REVIEW.md),
[DESIGN_IMPROVEMENTS.md](DESIGN_IMPROVEMENTS.md), and [FLUENT_2_REVIEW.md](FLUENT_2_REVIEW.md).

## 1. Replace the flat dashboard with an action-first control plane

| Baseline problem | Change implemented | Operator benefit |
|---|---|---|
| Six undifferentiated KPI cards led the page | Health strip, two priority actions, and a compact metric strip with supporting denominators | Answers "is it healthy?" and "what needs attention?" before showing raw counters |
| Repeated full-width notices pushed work down | One concise provenance line plus contextual boundary callouts where a decision needs them | Reduces banner blindness and keeps trust information near the data it qualifies |
| Sparse lower page with oversized panels | Provider provenance and usage/cost panels; recent activity and policy-denial panels in a balanced grid | Makes provenance, limits, and recent evidence available without navigation |
| Cost data could be mistaken for Microsoft billing | Explicit local-throughput wording, `Not metered` badge, `Not available` currency cost, and footnote note | Prevents a self-hosted gateway from implying Microsoft-billed cost visibility |

Evidence: [01-overview-light.png](../screenshots/01-overview-light.png),
[09-overview-dark.png](../screenshots/09-overview-dark.png),
[11-overview-mobile.png](../screenshots/11-overview-mobile.png); login/Overview E2E test.

## 2. Group navigation by intent and remove duplicate page identity

| Baseline problem | Change implemented | Operator benefit |
|---|---|---|
| Ten flat destinations | Manage / Govern / Monitor groups; Overview first; Settings in the footer | Reduces search time and teaches the domain model |
| Product name repeated as sidebar title, topbar title, and page hero; two title levels | One page `h1` in `PageHeader`; topbar uses breadcrumbs; sidebar is location | Clear hierarchy and fewer heading-level surprises |
| No quick route to pages/actions from the keyboard | Grouped command palette with search, match highlighting, arrow/Enter navigation, and page/action commands | Faster navigation for keyboard users without replacing the visible sidebar |
| Basic mobile sidebar | Focus-managed off-canvas drawer with inert background, Escape/restore behavior, 44px menu affordance | Keeps navigation usable and understandable on narrow screens |

Evidence: AppShell/CommandPalette implementation; navigation/palette/mobile Playwright tests;
[12-navigation-mobile.png](../screenshots/12-navigation-mobile.png).

## 3. Turn raw administration data into scannable, inspectable records

| Screen | Baseline problem | Change | Evidence |
|---|---|---|---|
| Agents | Identity, policy, permission, credential, and action data all competed in flat rows; creating an agent lacked a guided workflow | Compact registry with sortable Agent column, row overflow menu, contextual inspector drawer, and a six-step wizard | [02-agents-light.png](../screenshots/02-agents-light.png), [13-agents-mobile.png](../screenshots/13-agents-mobile.png), agent lifecycle E2E |
| Connections | Configuration details, credentials, and tests were not sequenced around readiness | Master-detail pane with explicit auth facts, `Not configured` treatment, credential-readiness explanation, permissions, test action, and guided dialogs | Connection lifecycle E2E, Connections axe scan, in-session render |
| Tools | Capability catalog and contract were raw documentation/code | Catalog explorer with risk/approval badges and Contract / Schemas / Test arguments tabs; copy buttons for JSON | [03-tools-light.png](../screenshots/03-tools-light.png), tool validation E2E |
| Policies | JSON-first authoring had poor comprehension and little pre-save help | Policy Studio: structured Builder with rule cards and advanced conditions, local pre-check, Simulation, History, and JSON escape hatch; template creation dialog | [04-policy-studio-light.png](../screenshots/04-policy-studio-light.png), [10-policy-simulation-dark.png](../screenshots/10-policy-simulation-dark.png), policy E2E |
| Approvals | Raw JSON was the primary review artifact | Readable email summary / generic arguments with exact canonical JSON disclosure, binding facts, explicit confirmation dialogs, and decision history | [05-approvals-light.png](../screenshots/05-approvals-light.png), approval E2E and pagination unit test |
| Activity | Dense filters and raw event rows; hash semantics needed explanation | Compact filter grid, audit-chain banner, clean table, event drawer with field grid, metadata, labelled previous/event hashes, and export confirmation | [06-activity-light.png](../screenshots/06-activity-light.png), activity E2E |
| Security | Flat long page of disclosures; permission text wrapped into noisy lists | Integrity/severity summary first, remediation-oriented findings list, bounded exposure-tool summaries, credential health, and delegated-session management | [07-security-light.png](../screenshots/07-security-light.png), security E2E + unit tests |
| Diagnostics | The validation matrix competed with messy long rows | Boundary callout, compact meta strip, runtime/auth panels, calibrated matrix column widths, and clear configuration table | [08-diagnostics-light.png](../screenshots/08-diagnostics-light.png), security/diagnostics/settings E2E |
| Settings | Low hierarchy among configuration cards; env names and explanations mixed | Appearance control; grouped read-only runtime cards; operator notes; explicit env variable name list with copy feedback | Settings E2E, Settings axe scan, in-session render |

## 4. Make safety and provenance actionable, not decorative

- **Policy pre-check:** local validation catches malformed rule definitions, duplicate IDs, and
  missing scope before save; the UI states that the gateway remains authoritative. Server errors
  remain visible and the draft is preserved.
- **Simulation before enforcement:** operators can evaluate an allow, deny, or approval-required
  decision with the reason code and matched rule. A warning states that nothing was created and
  that this describes what a live call would do.
- **Schema-only tool validation:** the sandbox explicitly states that no tool, policy engine,
  token provider, or provider implementation is called. Errors name property paths and rules.
- **One-time secret handling:** rotating or creating an agent key reveals the key only in the
  follow-up dialog; closing requires explicit acknowledgement; the key is not present in the
  background DOM text or stored in table/detail views (asserted in Playwright and Login/agent
  behavior).
- **Audit chain and export boundaries:** chain verification is shown with checked-event count and
  time; export is labelled metadata JSON, not a signed/WORM archive; export API coherence is
  asserted (format version, max rows, exported count, matching count).
- **Delegated session boundaries:** revocation explains what stops working and what requires a
  fresh Entra sign-in; sign-in link copy states it contains only an agent identifier; raw
  credentials/tokens are never expected in session metadata (unit-tested absence of canary
  strings).
- **Negative capability statements stay visible:** Diagnostics distinguishes automated-test,
  reference-live, partial, not implemented, and static-only rows; Settings says runtime settings
  are read-only; Overview says Microsoft-billed usage is not metered.

## 5. Modernize the visual system without a repaint-only approach

- Replaced a generic dark/light palette with Fluent-rendered themes generated from an official
  cold-blue brand ramp. Dark mode is a first-class capture and keyboard/E2E path, not an
  afterthought.
- Introduced Segoe-first type and Cascadia Mono for technical identifiers.
- Reduced excessive rounding and elevation: in-flow panels are lightly rounded, bordered
  surfaces; depth is reserved for overlays.
- Used one primary brand action per region. Secondary actions are outlined or subtle; destructive
  actions require confirmation and danger styling.
- Reduced shell clutter: 240 px rail, 56 px topbar, 24 px page gutters, one H1, no repeated
  full-width promotional notices.
- Added coherent focus states, skip link, reduced-motion handling, forced-colors CSS, and
  meaningful empty/loading/error states using shared primitives.

## 6. Improve accessibility and confidence through evidence

- Expanded automated axe coverage from the baseline's six scans to **12 surfaces** and fixed all
  reported violations (including three label-content-name mismatches discovered by axe).
- Added keyboard coverage for the custom tablist, command palette, mobile drawer focus/inert/
  restore behavior, and disabled/terminal states.
- Added page-level horizontal overflow assertions on six mobile surfaces.
- Added real keyboard workflow coverage for wizard creation, policy validation, schema
  validation, connection creation, server error handling, and approval decisions.
- Kept all 25 unit/component tests and 13 Playwright tests passing after updating them to the new
  accessible UI.

## 7. What was deliberately not done

The redesign did not change backend APIs, the policy engine, Graph calls, or integration
semantics; did not claim real tenant verification; did not convert mobile tables to card layouts;
and did not add a charting library or data visualizations that would add bundle weight without
improving the operational decisions in this preview. Remaining work is prioritized in
[DESIGN_ROADMAP.md](DESIGN_ROADMAP.md).
