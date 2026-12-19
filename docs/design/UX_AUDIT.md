# UX audit

> **Historical baseline — superseded 2026-12-19.** This is the pre-redesign audit retained as evidence of the starting state. Current direction, implementation rules, per-screen outcome, and evidence live in [DESIGN_VISION.md](DESIGN_VISION.md), [SCREEN_BY_SCREEN_AUDIT.md](SCREEN_BY_SCREEN_AUDIT.md), [UX_IMPROVEMENTS.md](UX_IMPROVEMENTS.md), and [DESIGN_SCORECARD.md](DESIGN_SCORECARD.md). The screenshots in this repository were regenerated after the redesign.

**Date:** 2026-12-19. **Method:** source review of `apps/admin-console/src` (10 pages, 6,228 lines of
TSX including tests, 3,169-line `styles.css`), the 13 screenshots in
[docs/screenshots](../screenshots/README.md), and the existing Playwright/axe and Vitest suites.
**Not done:** no usability sessions, no manual screen-reader pass, no live-browser keyboard walk in
this audit. Findings marked *(screenshot)* are visible in the committed screenshots; others come
from source.

Companion documents: [FLUENT_2_REVIEW.md](FLUENT_2_REVIEW.md) (design-system compliance),
[SCREEN_BY_SCREEN_REVIEW.md](SCREEN_BY_SCREEN_REVIEW.md) (per page),
[DESIGN_IMPROVEMENTS.md](DESIGN_IMPROVEMENTS.md) (proposals).

## Overall judgement

The console is **honest and careful**: every page explains its evidence boundary, nothing claims
live validation it lacks, credentials never pass through it, destructive actions use dialogs. That
is rare and worth keeping.

It is **not yet approachable**. It speaks in the gateway’s internal vocabulary (object IDs, policy
JSON, permission strings, hashes), repeats disclaimers on every page, and leaves administrators to
assemble answers across pages. The visual layer is Fluent-flavoured custom CSS rather than Fluent
tokens, which is why forced colours, density and theming are fragile.

## Top problems

| # | Problem | Evidence | Impact | Fix |
|---|---|---|---|---|
| 1 | Sign-in requires pasting a bootstrap key or a raw Entra token | `LoginScreen.tsx`; token kept in `sessionStorage` (`api.ts:8-17`) | Blocks real administrators; trains people to handle tokens | AGW-AUTH-017 |
| 2 | No single answer to "what can this agent do?" | Agents table lists tools and permission strings; policy, consent and mode are elsewhere *(screenshot 02)* | Security review takes several pages and Entra | AGW-ADM-005 |
| 3 | Policy Studio is a JSON textarea with templates | `PoliciesPage.tsx` (2 `Textarea`) *(screenshot 04)* | Non-experts cannot edit safely; no diff, no tests | AGW-ADM-002 |
| 4 | Approval detail shows raw argument JSON and GUIDs | *(screenshot 05)*: body in JSON, tenant/user/client as GUIDs | Approver cannot quickly see "external recipient?"; risk of rubber-stamping | AGW-APR-006 |
| 5 | Approval does not execute; the agent must retry, and nobody is told | Footer copy on Approvals *(screenshot 05)* | Requester waits indefinitely; approvals expire unused | AGW-APR-004, AGW-APR-005 |
| 6 | Repeated disclaimers and evidence banners on every page | `MessageBar` count per page (Policies 7, Agents 5, Connections 4) | Banner blindness; real warnings get missed | AGW-UX-006 |
| 7 | Navigation rail background stops part way down long pages | *(screenshots 02, 05)* | Looks unfinished | AGW-UX-004 |
| 8 | Raw `<table>` elements without sorting, sizing or row keyboard model | 10 raw tables; no `DataGrid` | Hard to scan at 50+ rows; inconsistent focus | AGW-UX-003 |
| 9 | No forced-colours support; literal hex colours | 1 `prefers-reduced-motion`, 0 `forced-colors` in CSS; `#0f6cbd` ×6, `#b10e1c` ×6 | Windows High Contrast users lose state cues | AGW-UX-002, AGW-UX-001 |
| 10 | Overview leads with KPI cards and a "cost not metered" panel | *(screenshot 01)* | First screen shows nothing to act on | AGW-UX-005 |
| 11 | Agents table mixes delegated and application permissions for one agent | *(screenshot 02)*: delegated chips plus "Application: Files.Read.All" on a delegated agent | Suggests the agent has app permissions it cannot use | AGW-ADM-005 (show only the mode in effect) |
| 12 | Destructive "Revoke" sits in a vertical list of text actions next to "Edit" | *(screenshot 02)* | Mis-click risk (mitigated by confirm dialog) | Overflow menu, DESIGN_IMPROVEMENTS §Agents |

## Accessibility status

| Area | Status | Evidence |
|---|---|---|
| Automated axe (Playwright) | Passing on covered pages | E2E suite (not re-run in this audit) |
| Keyboard: command palette, dialogs | Present | `CommandPalette.tsx`, Fluent `Dialog` |
| Keyboard: tables | Native tab order only; no grid navigation | Raw tables |
| Forced colours | **Missing** | No `forced-colors` media query |
| Reduced motion | Partial | 1 media query |
| Screen reader | **Unverified** (no NVDA/JAWS/VoiceOver pass) | AGW-UX-008 |
| Colour contrast | Likely fine on Fluent tokens; literal colours unverified in dark theme | Hex colours in CSS |
| Loading states | Spinners only, no skeletons; layout shift on load | 4 `Spinner`, 0 `Skeleton` |

## Information architecture

Current: Monitor (Overview, Activity, Approvals) · Manage (Agents, Connections, Tools, Policies) ·
Govern (Security, Diagnostics, Settings).

Proposed (DESIGN_IMPROVEMENTS §IA): **Home** · **Approvals** · **Agents** · **Access**
(Policies, Tools, Effective access) · **Connections** · **Activity** · **Health** (Diagnostics +
Security posture merged) · **Settings**. Rationale: Security and Diagnostics overlap (both show
posture and evidence boundaries), and "Govern" vs "Manage" is not a distinction administrators make.

## What to keep

- Evidence honesty (move to one provenance pattern, do not remove).
- Exact-argument display for approvals (render it better, keep the raw view one click away).
- Confirm dialogs for revoke and reject with reason.
- Command palette with ⌘K.
- "Credentials never pass through this console" stance.
