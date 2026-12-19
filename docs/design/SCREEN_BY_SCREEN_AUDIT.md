# Screen-by-screen audit

## Method

The baseline was reviewed before implementation using the original pages and captures 01–13. The
rebuilt console was rendered from the production Vite build served by the isolated E2E gateway
and inspected at 1440 × 1000 (light and dark) and 390 × 844. Secondary states inspected during the
audit included sign-in, command palette, every wizard step reached during a test run, template
dialog, policy Builder/JSON/History/Simulation, tool Test arguments/Schemas, connection creation,
agent and activity drawers. Thirteen images are shipped in [docs/screenshots](../screenshots/README.md);
several secondary states were reviewed in-session and are covered by automated tests rather than
shipped images.

Ratings below are design-review judgments for that surface, not statistically measured scores.

## Summary

| Surface | Baseline problem | Redesigned outcome | Surface assessment |
|---|---|---|---|
| Sign-in | Plain split/generic card; footer text lacked grouping when first ported | Focused Microsoft-native credential card, labelled input, clear trust copy, preserved theme behavior | 9.3 |
| Shell / navigation | Flat ten-item list; duplicated title in topbar/body | Grouped rail, one `h1`, breadcrumb, command palette, mobile drawer with focus trap | 9.6 |
| Overview | Six equal KPI cards and repeated notices; weak priority | Action-first health strip, compact metric strip, provenance/cost boundaries, activity/denial panels | 9.5 |
| Agents | Dense unstructured rows and inline action overload; created agents via long form | Sortable fluent table, row menus, inspector drawer, six-step wizard, one-time secret handling | 9.5 |
| Connections | List and form dominated by raw details; unclear unconfigured state | Master-detail connection readiness, auth guidance, inline validation and test action | 9.4 |
| Tools | Raw catalog/code presentation | Catalog explorer with Contract/Schemas/Test arguments and schema-only validation | 9.5 |
| Policies | JSON-first document; little guidance or safe evaluation context | Structured Builder, rules and local pre-check, Simulation decision card, History, JSON escape hatch | 9.6 |
| Approvals | Decrypted email JSON was the primary review surface | Two-pane queue/review with readable email summary, canonical binding, confirmations, history | 9.6 |
| Activity | Raw table and filter block; weak event detail | Compact filters, clear table, drawer with readable fields, hashes, verify and export | 9.4 |
| Security | A flat list of disclosure sections; dense permission text | Integrity/severity summary first, remediation list, compact exposure, credential and delegated session tables | 9.3 |
| Diagnostics | Long evidence matrix competing with runtime facts | Explicit boundary callout, scannable runtime/auth panels, matrix with calibrated columns | 9.4 |
| Settings | Ad-hoc long cards with low visual hierarchy | Appearance card, grouped read-only runtime facts, clear environment names with copy | 9.4 |

## Sign-in (`LoginScreen.tsx`)

**Baseline.** The original screen presented a generic credential entry surface with limited
trust/context framing. The initial ported CSS also lost grouping for its assurance/footer text,
which visual inspection caught before finalization.

**Redesign.**

- Centered Fluent card with brand lockup top-left and a theme control top-right.
- Eyebrow `MICROSOFT 365 AGENT GATEWAY`, single `h1` `Administration console`, and concise
  self-hosted control-plane description.
- Lock icon tile, labelled `Administrator credential` field, plain help text with environment/
  `data/dev-admin-key` breadcrumb styling in monospace, full-width primary button disabled until
  input, and trust assurances in a wrapping footer row.
- Credentials stay in the browser tab; bootstrap-key and Entra administrator behavior is
  unchanged from the baseline implementation.

**Evidence.** `LoginScreen.test.tsx` verifies accessible form rendering and disabled-until-entered
behavior; Playwright axe scans the sign-in surface before logging in; desktop and 390 px mobile
renders were visually inspected. No sign-in screenshot is among the 13 shipped deliverables.

**Residual.** No manual screen-reader pass; field is intentionally a secret input, not a full
identity-provider login UI.

## Shell and navigation (`AppShell.tsx`, `CommandPalette.tsx`)

**Baseline.** Flat navigation mixed operational and governance areas; topbar and hero duplicated
the page title; mobile navigation was basic; command palette existed but visual integration was
thin.

**Redesign.**

- Sidebar groups Manage, Govern, Monitor; Settings pinned in the footer; data-mode and version
  metadata at the base.
- Compact topbar with breadcrumb, mode badge, refresh, search trigger, theme, notifications, help,
  and account menu.
- Mobile drawer opens with scrim, focuses Close, traps Tab, closes with Escape and restores focus.
- Command palette groups page and action commands, supports arrow keys, Enter, Escape, mouse
  selection, and highlighted query matching.
- Help dialog supplies keyboard shortcuts and navigation context; keyboard hints use visible
  `<kbd>` elements.

**Evidence.** [12-navigation-mobile.png](../screenshots/12-navigation-mobile.png); Playwright
navigation, palette, accessibility, and mobile tests; axe scans across the shell. Portal scoping
and focus-on-open defects found during visual inspection were fixed and re-tested.

**Residual.** No full command-palette fuzzy search; it is a focused page/action launcher. Account
and help dialogs are not individually axe-scanned in opened state (they are built from Fluent
controls covered elsewhere).

## Overview (`OverviewPage.tsx`)

**Baseline.** Six equally styled KPI cards, oversized panels, repeated notice banners, and a
sparse lower page gave no clear "what needs attention now" priority.

**Redesign.**

- A green/attention health strip with database, policy engine, and synthetic connection facts.
- Prominent `Open activity` / `Review approvals` actions; when pending approvals exist, the
  attention summary surfaces them.
- A compact six-metric strip: active agents, requests (24h), pending approvals, policy denials,
  active connections, error rate. Supporting text names the denominator or limitation.
- Single provenance line instead of stacked banners, using a `role="note"` with local-only and
  Microsoft-billing boundaries.
- Provider health/provenance table; usage and cost panel that explicitly states local throughput
  and `Not metered`; recent activity and recent denials panels side by side.

**Evidence.** [01-overview-light.png](../screenshots/01-overview-light.png),
[09-overview-dark.png](../screenshots/09-overview-dark.png),
[11-overview-mobile.png](../screenshots/11-overview-mobile.png); Playwright provenance/command
test and axe scan.

**Residual.** The cost disclosure paragraph is necessarily wordy to avoid implying billing
coverage; provider table is horizontally scrollable on mobile.

## Agents (`AgentsPage.tsx`)

**Baseline.** A flat registry with identity, access, and credential metadata competing in wide
table rows; actions were not consistently grouped; creation lacked guided structure.

**Redesign.**

- Toolbar with search over name/owner/policy, status filter, refresh, count summary; sortable
  Agent column via header button.
- Compact identity cell with initials avatar, name, owner/client type, and bounded description;
  access shows assigned tool count and permission chips with overflow count; credential column
  shows masked prefix, created time, and key-use status.
- Overflow row menu with Edit, Rotate key, Enable/Disable, and Revoke, with disabled states
  reflecting lifecycle.
- Overlay inspector drawer with identity/tenant/auth facts, credential status, permission chips,
  effective tools, recent activity, and actions.
- Six-step wizard with left step rail (progress-only on mobile), inline validation, review step,
  and full-width actions. One-time key dialog exposes copy and requires explicit acknowledgement.
- Confirmation dialogs for rotate/disable/enable/revoke explain consequences.

**Evidence.** [02-agents-light.png](../screenshots/02-agents-light.png),
[13-agents-mobile.png](../screenshots/13-agents-mobile.png); Playwright agent lifecycle test
covering create, secret reveal, rotate, disable, re-enable, revoke, menu disabled states; axe.
Wizard step 1/review and the inspector drawer were visually inspected in-session.

**Residual.** The table scrolls horizontally on mobile; a compact card/list fallback is a
roadmap item. Editing preserves some immutability constraints through disabled controls and helper
text, backed by backend validation.

## Connections (`ConnectionsPage.tsx`)

**Baseline.** Page presented connection records as list plus raw detail; credential requirements
and auth modes were easy to confuse; `Not configured` was easy to miss.

**Redesign.**

- Master list with credential/status tags and active count; detail pane with synthetic/provider
  label, name, ID with copy, auth state, and test/disable/edit actions.
- `Tenant & authentication` fact grid, `Credential readiness` with explicit `Not configured` or
  configured/synthetic badge, and `Permissions & consent` permission chips plus auth-mode
  disclosure.
- `Configuration test` action reports readiness (does not call Graph); result appears inline and
  as feedback.
- Create/edit dialogs with validation, GUID/tenancy fields, auth mode selection with contextual
  guidance, and explicit out-of-band credential instructions. The creation copy explains that
  configuration remains unverified until server-side credentials exist.
- Selected connection is retained correctly across reloads after creation; list changes cannot
  silently jump back to the first connection while the new record is loading.

**Evidence.** Playwright connection lifecycle test (create, unconfigured state, test, disable,
enable, edit); axe scan of Connections. Desktop renders and the create dialog were visually
inspected in-session; no Connections screenshot is in the 13 shipped images.

**Residual.** Credential entry is intentionally absent; operators must follow environment/
configuration documentation. Some long GUIDs wrap rather than truncate.

## Tools (`ToolsPage.tsx`)

**Baseline.** Catalog and tool detail were presented as long raw documentation/code; interaction
risks (read/write, approval requirement, risk) were not prioritized for scanning.

**Redesign.**

- Catalog explorer with search and Operation/Risk filters; each item shows title, identifier,
  risk/sensitivity, and Read/Write plus approval badges.
- Detail header surfaces provider/capability label, title, ID with copy, description, risk,
  validation status, and supported auth modes as accessible chips.
- Tabs: **Contract** (operation, sensitivity, approval, rate limit category, timeout, resource
  argument, permissions), **Schemas** (input/output code panels with copy), **Test arguments**
  (editable JSON, format/load example, validate button, success/error feedback, schema-only
  disclaimer).
- Static-catalog boundary is shown in a compact context bar: validation does not execute a tool,
  evaluate policy, acquire a token, or verify a live Graph response.

**Evidence.** [03-tools-light.png](../screenshots/03-tools-light.png); Playwright validation
test covers valid input, missing required fields, invalid email format, and schema tab; axe.
Invalid-argument and Schemas states were visually inspected in-session.

**Residual.** Schema rendering is readable monospace rather than a rich syntax-highlighted editor;
large schemas require scrolling inside code blocks. No live validation claim is made.

## Policies / Policy Studio (`PoliciesPage.tsx`)

**Baseline.** The policy experience was JSON-first: operators had to inspect raw documents to
understand scope, rules, and risk, with little pre-save validation feedback and no integrated
simulation/history context.

**Redesign.**

- Searchable policy list with description, assignment count, tool pattern count, and version
  labels; selected policy detail header with immutable ID, version/status badges, description.
- **Builder** tab: Access scope (allowed/denied tools, allowed tenants token editor, auth-mode
  checkboxes), Rules list with effect badge/rail, rule ID, effect, tool scope, operations, risk
  levels, data sensitivities, advanced conditions disclosure, add/duplicate/remove rule, rate
  limits and approval lifetime, local pre-check summary, change note, Save as new version and
  Reset. Changes are versioned on save; validation errors localize to the rule and block save.
- **Simulation** tab: explicit saved-policy caveat, agent and tool selectors, arguments JSON,
  load example, run button. Result card uses tone/badge, plain-language reason, reason/rule/engine
  codes, approval consequence warning, and a two-column fact grid; no live execution.
- **History** tab: immutable revision list with version/current badges, author/time, description,
  rule/tool/limit summary, and expandable document snapshot.
- **JSON** tab: advanced document editor with Format/Reset and local pre-check; invalid JSON
  returns an explicit error and the draft remains editable.
- Template creation dialog offers three starting points (Read-only, Read + approval-gated writes,
  Deny-all baseline) with a visibility warning about synthetic defaults.

**Evidence.** [04-policy-studio-light.png](../screenshots/04-policy-studio-light.png),
[10-policy-simulation-dark.png](../screenshots/10-policy-simulation-dark.png). Playwright policy
test covers roving tabs, allow simulation, deny for unassigned write, approval-required result,
Builder invalid-rule-ID blocking, invalid JSON rejection, successful version 2 save, and History.
Local pre-check code also validates duplicate rule IDs and tenant/tool duplicates; the template
unit suite exercises template and JSON helpers.
Axe scans default and selected builder states.

**Residual.** The Builder is long by nature; advanced conditions are intentionally separated. No
visual diff between versions is offered. Very complex rules still use JSON editing.

## Approvals (`ApprovalsPage.tsx`)

**Baseline.** Pending requests exposed raw JSON as the primary artifact; operators had to parse
email addresses and JSON manually to understand who requested what, for which policy/tool version,
and what an approval would authorize.

**Redesign.**

- Two-pane pending queue + review detail; history below.
- Review begins with title, requester agent, policy/version, tool ID, expiry, and a human review
  notice.
- Argument block provides message body/subject/recipient for email-style tool arguments and a
  labelled readable summary for other arguments; raw exact canonical arguments remain available
  in a disclosure with copy action and hash copy.
- Identity/binding grid ties the request to agent, connection, policy/version, tool version,
  tenant, user, client application, auth mode, requested/expires timestamps.
- Optional rejection reason / approval comment dialogs. Success feedback names the request ID;
  pending clears; history updates. Approved history explains the agent has not executed yet and
  must retry; `Awaiting agent retry` / status context.
- History loads bounded pages; state is shown in badges and comments; sensitive decrypted
  arguments do not remain visible after switching or deciding.

**Evidence.** [05-approvals-light.png](../screenshots/05-approvals-light.png); Playwright approval
test covers exact decrypt rendering, rejection with reason, empty state, fresh request refresh,
approval with comment, approved history; Approvals pagination unit test; axe.

**Residual.** Generic non-email arguments are less tailored than email but receive a readable key/
value summary and canonical JSON. Approval decisions are intentionally immediate (no "scheduled
approval") once confirmed.

## Activity (`ActivityPage.tsx`)

**Baseline.** Filter controls and raw event rows were serviceable but visually plain; event detail
did not guide interpretation of hashes and chain context.

**Redesign.**

- Compact filter grid: agent, tool, policy decision, outcome, time window; summary line and
  Clear filters/Export JSON/Refresh controls. Disabled export/filter controls reflect state.
- Table: time + event number, event title + type, actor/tool, policy decision code, outcome badge,
  detail action. Pagination bounded with accessible labels.
- Detail drawer groups readable facts (timestamp, latency, correlation/request IDs with copy,
  event type, actor, IDs, policy, approval ID, outcome, error category), metadata JSON, and a
  Hash chain section with labelled `Previous hash` and `Event hash` plus copy buttons.
- Audit-chain verification banner is explicit success/error with checked count and time. Export
  downloads metadata JSON and confirms the download in-page; it explicitly says metadata, not a
  signed/WORM archive.
- "How to read this log" disclosure provides operator context.

**Evidence.** [06-activity-light.png](../screenshots/06-activity-light.png); Playwright verifies
chain verification, opening/closing the event drawer, hash labels, export JSON download with
formatVersion/maxRows/exported/totalMatching coherence, and status text. ActivityPage unit test
and axe scan also pass.

**Residual.** Event tables and metadata are verbose by nature; table remains horizontally
scrollable at narrow widths. Export is metadata, not a compliance archive.

## Security (`SecurityPage.tsx`)

**Baseline.** Long ordered disclosure sections for findings, exposure, credentials, and delegated
sessions read as a flat checklist; high-severity remediation was not prioritized enough.

**Redesign.**

- Header actions Verify audit chain and Recompute findings; summary split: integrity status card
  (valid/invalid, events checked, generated time) and severity counts (critical/high/medium/low/
  info) with explanatory footer; `No high-severity findings` status when applicable.
- Findings list shows severity badge, title, description, remediation guidance, and finding ID.
- Permission exposure table condenses agent identity, auth, exposure risk, assigned tool count
  with bounded tool-name summary, and permission chips with full list in title attribute.
- Credential health table shows connection, provider, credential readiness, live verification
  badge, and summary. Explicitly not live-verified.
- Delegated sessions (Mode A) toolbar with status/agent filters, counts, Load more, Get sign-in
  link and table with user, agent/connection, scopes, created/expires, status/revocation reason,
  and revoke action. Revocation confirmation is explicit and destructive; revoked rows become
  disabled.
- Boundaries are visible: not a replacement for Entra/tenant security review; no live verification
  claimed; refresh token limitations stated.

**Evidence.** [07-security-light.png](../screenshots/07-security-light.png); Playwright security/
diagnostics/settings test (findings, verify chain, exposures, delegated session empty state,
disabled sign-in link); three SecurityPage unit tests cover metadata without token leaks, revoke
confirmation, bounded pagination, and filter failure hiding stale rows; axe.

**Residual.** Tool names in exposure cells are summarized with the full list in the tooltip title;
keyboard/AT users may need the Agents inspector for full details. One unit assertion now waits
asynchronously for Fluent's modal aria-hidden wrapper cleanup; this is test stability for real
modal behavior, not a relaxed functional assertion.

## Diagnostics (`DiagnosticsPage.tsx`)

**Baseline.** Very long validation evidence table competed visually with runtime/auth facts;
column allocation made dense evidence wrap excessively.

**Redesign.**

- Top boundary callout states maintainer live validation is not a deployment validation and names
  the remaining live-unverified areas.
- Diagnostic meta strip (version, environment, deployment, data mode, generated time).
- Runtime components and Authentication paths panels with compact label/value rows and status
  badges; backend evidence wording is preserved.
- Validation status matrix gives Capability ~18%, Status ~24%, and Evidence the remaining width,
  reducing badge/evidence collisions; rows distinguish exercised automated tests, reference live
  validated, partial, not implemented, and static-only.
- Configured connections table closes the page with mode/live verification facts.
- Read-only refresh action.

**Evidence.** [08-diagnostics-light.png](../screenshots/08-diagnostics-light.png); Playwright
asserts the matrix, known capability labels/statuses, and boundary copy; axe scan on Diagnostics.

**Residual.** Matrix content is inherently long; evidence text is not summarized, on purpose, to
avoid hiding qualifications.

## Settings (`SettingsPage.tsx`)

**Baseline.** Flat card presentation of read-only runtime configuration and environment variables
with weak grouping and potentially long inline code.

**Redesign.**

- Read-only boundary notice.
- Appearance card with current theme label, concise explanation, and action to toggle theme
  (`Use dark theme` / `Use light theme`) alongside the topbar control.
- Grouped read-only cards: Runtime & deployment, Policy engine (with OPA fail-closed note),
  Identity & token validation, Graph connections & credentials, Observability, Cost metering &
  disclosure, Operator notes.
- Environment variable names listed separately from values (values are never shown), each row
  with Copy name feedback.

**Evidence.** Playwright settings check covers read-only notice, metering truth, env var names,
and copy feedback; axe scan; desktop rendering inspected in-session. No Settings screenshot is in
the shipped 13.

**Residual.** Read-only by design; changes require environment/config edits and refresh. Some
explanations are long.

## Overall screen conclusion

Every major surface was reviewed and changed where the baseline had a structural or visual
weakness. All surface ratings are 9.3 or above in this review. The weighted product-level
assessment in [DESIGN_SCORECARD.md](DESIGN_SCORECARD.md) is authoritative for target tracking; it
accounts for residual cross-cutting risks (manual accessibility testing, cross-browser coverage,
budget headroom, and absence of moderated usability research).
