# Screen-by-screen review

> **Historical baseline — superseded 2026-12-19.** This review describes the pre-redesign console. The current before/after assessment for every major surface is [SCREEN_BY_SCREEN_AUDIT.md](SCREEN_BY_SCREEN_AUDIT.md); the evaluated outcome is [DESIGN_SCORECARD.md](DESIGN_SCORECARD.md). The old screenshots referenced below have been replaced by post-redesign captures in [docs/screenshots](../screenshots/README.md).

**Date:** 2026-12-19. Sources: page components in `apps/admin-console/src/pages/`, screenshots in
[docs/screenshots](../screenshots/README.md) (synthetic demo data, light theme unless noted).
Effort uses the inventory scale (XS < 1 day, S 1–3, M 4–10, L 2–4 weeks). Shared problems (tokens,
DataGrid, forced colours, banners) are in [FLUENT_2_REVIEW.md](FLUENT_2_REVIEW.md) and not repeated
per screen. Proposed layouts are in [DESIGN_IMPROVEMENTS.md](DESIGN_IMPROVEMENTS.md).

Each screen is scored on the brief’s twelve points; "Hierarchy", "Navigation", "Visual",
"Fluent", "A11y" and "Clarity" are rated **Good / Fair / Weak**.

---

## 0. Sign-in (`LoginScreen.tsx`)

| Point | Review |
|---|---|
| Purpose | Authenticate an administrator |
| Workflows | Paste bootstrap key, or paste an Entra access token |
| Hierarchy | Fair — two credential types side by side with equal weight |
| Navigation | n/a |
| Visual | Fair |
| Fluent | Good (Field, Input, Button) |
| A11y | Good labels; token stored in `sessionStorage` |
| Clarity | **Weak** — asks a human to obtain and paste a bearer token |
| Missing states | Expired token, wrong tenant, missing role (shown only as generic 401/403) |
| Improvements | "Sign in with Microsoft" (MSAL redirect, PKCE) as the only production path; bootstrap key behind "Local setup" disclosure and hidden in Production; explain missing role with the app role name |
| Acceptance | Entra sign-in works with redirect; tokens never in web storage; role failure names `Gateway.Administrator` (or the needed role) |
| Effort | M (AGW-AUTH-017) |

## 1. Overview (`OverviewPage.tsx`, screenshot 01, 09 dark, 11 mobile)

| Point | Review |
|---|---|
| Purpose | Show whether the gateway is healthy and what needs attention |
| Workflows | Glance; jump to approvals or failures |
| Hierarchy | **Weak** — six equal KPI cards; the pending approval is not the loudest thing |
| Navigation | Cards are not consistently links |
| Visual | Fair; card grid reads as a generic dashboard |
| Fluent | Fair |
| A11y | Fair; numbers without units for screen readers |
| Clarity | Weak — "cost not metered" panel describes an absence |
| Missing states | "Everything fine" state; first-run state (no connection yet) |
| Improvements | "Needs attention" list first (pending approvals, failing connections, expiring keys, audit verification failure, frozen state); then 24 h activity sparkline with denial rate; then posture checklist. Remove cost panel (AGW-INNO-010) |
| Acceptance | With one pending approval, it is the first focusable item; first-run shows a 3-step setup checklist |
| Effort | M (AGW-UX-005) |

## 2. Agents (`AgentsPage.tsx`, screenshot 02, 13 mobile)

| Point | Review |
|---|---|
| Purpose | Register and manage agents and their credentials |
| Workflows | Create agent, assign tools/policy, rotate key, disable, revoke |
| Hierarchy | Fair — the tools column dominates with permission chips |
| Navigation | No agent detail page; everything inline in a wide row |
| Visual | Fair; actions are a vertical list of text links |
| Fluent | Fair (raw table, styled spans for chips) |
| A11y | Fair; action list long for keyboard users |
| Clarity | **Weak** — a delegated agent shows "Application: Files.Read.All" too |
| Missing states | Key expiry, last used (never written: AGW-AGT-002), owner |
| Improvements | DataGrid with Name, Status, Mode, Connection, Policy, Last used, Key expires; overflow menu for actions with Revoke last and separated; agent detail page (AGW-AGT-010) with effective access (AGW-ADM-005), activity and client config export (AGW-AGT-007); show only permissions for the connection’s mode |
| Acceptance | No application permission appears for a delegated agent; revoke reachable only via menu + confirm |
| Effort | M |

## 3. Connections (`ConnectionsPage.tsx`)

| Point | Review |
|---|---|
| Purpose | Configure tenant connections and identity mode |
| Workflows | Add connection, choose mode, test |
| Hierarchy | Fair |
| Navigation | Dialog-based creation |
| Visual | Fair |
| Fluent | Good controls, custom layout |
| A11y | Fair |
| Clarity | Weak — no guidance on which mode to pick or which Entra permissions to grant |
| Missing states | Consent missing, credential expiring, last successful token |
| Improvements | Wizard (AGW-ADM-003): pick scenario → mode explained in one sentence each → generated Entra app checklist with exact permissions per selected tools → credential reference → live readiness test (AGW-TOOL-005) |
| Acceptance | A new admin completes a mock + one real connection without reading docs |
| Effort | M |

## 4. Tools (`ToolsPage.tsx`, screenshot 03)

| Point | Review |
|---|---|
| Purpose | Explain each tool’s contract; validate example arguments |
| Workflows | Browse, inspect, validate JSON |
| Hierarchy | Good master–detail |
| Navigation | List scrolls inside a fixed panel and is clipped (screenshot 03) |
| Visual | Good |
| Fluent | Fair |
| A11y | Fair |
| Clarity | Fair — the top button reads "Schema validation never executes a tool", a disclaimer used as a button label; static "Live unvalidated" badge although every tool was exercised live once ([FEATURE_INVENTORY](../architecture/FEATURE_INVENTORY.md)) |
| Missing states | Which agents use this tool; kill-switch state |
| Improvements | Label button "Validate arguments"; badge driven by the live-validation record, not static; "Used by N agents" with links; tool kill switch (AGW-POL-007); generate docs from catalogue (AGW-TOOL-010) |
| Acceptance | Badge text matches LIVE_VALIDATION.md; list not clipped at 768 px height |
| Effort | S |

## 5. Policies / Policy Studio (`PoliciesPage.tsx`, screenshots 04, 10 dark)

| Point | Review |
|---|---|
| Purpose | Author, version and simulate access policy |
| Workflows | Pick template, edit JSON, simulate, save |
| Hierarchy | Weak — JSON editor is the primary surface |
| Navigation | Versions not browsable as a timeline |
| Visual | Fair |
| Fluent | Fair |
| A11y | Weak for a textarea-based editor (no structure for screen readers) |
| Clarity | **Weak** — 7 MessageBars; effects of a change not shown |
| Missing states | Diff vs current, test results, impact, which agents use this policy |
| Improvements | Structured rule builder (AGW-ADM-002): rule list with effect chips, condition editor per rule (tools, groups, constraints, time), JSON as "Advanced"; right panel with saved tests (AGW-POL-005) and impact ("12 agents, 3 decisions change in the last 7 days", AGW-INNO-002); diff on save (AGW-POL-006) |
| Acceptance | Create an "internal mail only" policy without typing JSON; save blocked when a test fails |
| Effort | L |

## 6. Approvals (`ApprovalsPage.tsx`, screenshot 05)

| Point | Review |
|---|---|
| Purpose | Decide on pending writes |
| Workflows | Review, approve, reject with reason, see history |
| Hierarchy | Good master–detail |
| Navigation | Good |
| Visual | Good, if dense |
| Fluent | Fair |
| A11y | Fair; JSON block not structured |
| Clarity | Fair — arguments as JSON; identity block is mostly GUIDs; approving does not run the call and nobody is told |
| Missing states | Self-approval warning; external recipient warning; "approved, waiting for agent" vs "executed" |
| Improvements | Rendered preview per tool: email as To/Cc/Subject/Body with external domains flagged (AGW-APR-006); names before IDs; self-approval blocked with explanation (AGW-APR-002); status timeline Requested → Approved → Executed/Expired; notify requester (AGW-APR-004) |
| Acceptance | An external recipient is visually flagged; approver = requester sees a disabled Approve with reason |
| Effort | S–M |

## 7. Activity (`ActivityPage.tsx`, screenshot 06)

| Point | Review |
|---|---|
| Purpose | Search audit events and verify chain |
| Workflows | Filter, inspect event, export |
| Hierarchy | Good |
| Navigation | Drawer for detail |
| Visual | Fair |
| Fluent | Fair (raw table, OverlayDrawer) |
| A11y | Fair |
| Clarity | Fair — reason codes shown raw |
| Missing states | Correlation timeline across events |
| Improvements | DataGrid with saved filters; reason codes with plain-language text from the error catalogue (AGW-FND-009); "View timeline" per correlation ID (AGW-INNO-006); streaming export (AGW-OBS-007) |
| Acceptance | Every reason code has a human description; timeline shows policy → approval → provider for one request |
| Effort | M |

## 8. Security (`SecurityPage.tsx`, screenshot 07)

| Point | Review |
|---|---|
| Purpose | Posture findings, permission exposure, credential health, audit verification, Mode A sessions |
| Workflows | Verify chain, recompute findings, revoke sessions |
| Hierarchy | Fair — five unrelated sections on one long page |
| Navigation | Long scroll; no in-page navigation |
| Visual | Fair |
| Fluent | Fair |
| A11y | Fair |
| Clarity | Weak — "permission exposure" is the union of tool permissions, not effective access (the page says so); delegated sessions belong to agents |
| Missing states | Trend over time |
| Improvements | Split: findings + audit verification → **Health**; permission exposure → **Effective access** (AGW-ADM-005); sessions → agent detail; credential health → Connections |
| Acceptance | Each concern appears in one place only |
| Effort | M (mostly moving) |

## 9. Diagnostics (`DiagnosticsPage.tsx`, screenshot 08)

| Point | Review |
|---|---|
| Purpose | Runtime and evidence status |
| Workflows | Read-only check |
| Hierarchy | Fair |
| Navigation | — |
| Visual | Fair |
| Fluent | Fair |
| A11y | Fair |
| Clarity | Fair — runtime facts, but no troubleshooting |
| Missing states | Failing dependency with fix |
| Improvements | Merge with Security findings into **Health**; add Authentication troubleshooter (AGW-ADM-004): paste nothing — pick an agent/connection, see mode, expected audience, required scopes/roles, consent status from the last attempt, last failure reason code and the fix |
| Acceptance | For a `consent_required` failure, the page names the missing permission and the admin-consent URL |
| Effort | M |

## 10. Settings (`SettingsPage.tsx`)

| Point | Review |
|---|---|
| Purpose | Show read-only runtime configuration |
| Workflows | Read |
| Hierarchy | Fair |
| Navigation | — |
| Visual | Fair |
| Fluent | Fair |
| A11y | Fair |
| Clarity | Good — states it is not a credential editor |
| Missing states | Validation warnings from the startup validator (AGW-FND-001) |
| Improvements | Show validator results and the active deployment profile; keep read-only (AGW-ADM-008 is Won’t); add emergency controls here or in the header (AGW-AGT-009) |
| Acceptance | Every production-unsafe setting is listed with the rule that flags it |
| Effort | S |

## Shell (`AppShell.tsx`)

Navigation rail background ends part way down long pages (screenshots 02, 05, 07): AGW-UX-004 (XS).
Header shows the "Synthetic demo" pill, refresh, search, theme and identity. That works; add a persistent
red "Gateway frozen / read-only" banner when emergency controls are active.
