# Design improvements

> **Historical baseline — superseded 2026-12-19.** These proposals informed the redesign and are kept for traceability. Implemented changes are recorded in [UX_IMPROVEMENTS.md](UX_IMPROVEMENTS.md); the current interaction and layout rules are in [INTERACTION_PATTERNS.md](INTERACTION_PATTERNS.md) and [LAYOUT_SYSTEM.md](LAYOUT_SYSTEM.md), with remaining work in [DESIGN_ROADMAP.md](DESIGN_ROADMAP.md).

**Date:** 2026-12-19. Proposals that answer the findings in [UX_AUDIT.md](UX_AUDIT.md) and
[SCREEN_BY_SCREEN_REVIEW.md](SCREEN_BY_SCREEN_REVIEW.md). Direction: Fluent 2, quiet and precise,
built for operators. No decorative gradients, glass or card mosaics.

## Design principles for this console

1. **Answer, then evidence.** Lead with the answer ("Agent X can send mail inside contoso.com, with
   approval"); put IDs, hashes and JSON one click away.
2. **One place per concern.** A fact appears on one screen; others link to it.
3. **Names before IDs.** Every GUID has a friendly label and a copy button.
4. **State is never colour alone.** Icon + text + colour, and borders in forced colours.
5. **Explain refusals.** Every denial shows the gate, the reason in plain language and the fix.
6. **Destructive actions are separated and confirmed** with the object name typed or selected.

## Information architecture

| Section | Contains | Replaces |
|---|---|---|
| Home | Needs attention, activity trend, posture checklist | Overview |
| Approvals | Queue, detail, history | Approvals |
| Agents | List, agent detail (access, activity, sessions, client config) | Agents + Mode A sessions from Security |
| Access | Policies (Policy Studio), Tools, Effective access | Policies, Tools, permission exposure |
| Connections | List, wizard, credential health, readiness | Connections + credential health |
| Activity | Audit search, timelines, export, chain verification | Activity |
| Health | Findings, diagnostics, auth troubleshooter, emergency controls | Security findings + Diagnostics |
| Settings | Read-only configuration, validator results | Settings |

## Key layouts

### Approval detail (AGW-APR-006)

```text
┌ Send email · requested by Finance assistant for Alex Wilber · expires in 12 min ─────────┐
│ ⚠ 1 external recipient (fabrikam.com)                                                    │
│ To   alex@contoso.com, ⚠ pat@fabrikam.com                                                 │
│ Subject  Q4 numbers                                                                        │
│ Body  (rendered as plain text, 20 lines, "Show all")                                       │
│ ─────────────────────────────────────────────────────────────────────────────────────────│
│ Why approval: tool always requires approval · policy finance-v3 rule mail-internal-only   │
│ Binding: arguments hash d23a…  [Show raw JSON]  [Show identity details]                    │
│                                                    [Reject…]  [Approve]                    │
└───────────────────────────────────────────────────────────────────────────────────────────┘
```

Approve is disabled with an explanation when the approver is the requester (AGW-APR-002).

### Effective access (AGW-ADM-005)

DataGrid: rows = tools; columns = **Verdict** (Allowed / Needs approval / Blocked), **Blocking gate**
(Not assigned · Policy rule X · Mode unsupported · Consent missing · Kill switch), **Constraints**,
**Permission**, **Consent**. Filter "Writes only". Export CSV. The same data feeds the later permission
graph (AGW-INNO-001, see [IDENTITY_MODEL.md](../architecture/IDENTITY_MODEL.md#permission-graph)).

### Policy Studio (AGW-ADM-002)

Three columns at ≥ 1280 px, stacked below:
1. Rule list (drag to reorder only for readability; order does not change meaning, because effects are
   ordered deny > approval > allow).
2. Rule editor: effect segmented control; conditions as Fluent `TagPicker`s (tools, groups, tenants),
   constraint editors typed by tool declaration, time window picker.
3. Validation panel: schema errors, saved tests (pass/fail), impact summary, diff vs published.

"Advanced (JSON)" tab shows the same document; edits in either view stay in sync; invalid JSON
blocks switching back.

### Authentication troubleshooter (AGW-ADM-004)

Select agent → shows mode, expected token audience and scope, required permissions for its tools,
consent state from the last readiness check, last failure (reason code, time, correlation ID), and
the likely cause with a fix link (admin-consent URL, role assignment, Mode A assignment). Never
displays tokens or secrets; never asks for a pasted token.

### Home (AGW-UX-005)

1. **Needs attention** list (each row: icon, sentence, action button).
2. **Last 24 hours**: calls, denials, and approvals on one compact line chart, with denial rate highlighted.
3. **Posture**: checklist from the configuration validator and findings (pass/fail with link).

## Visual system

| Element | Rule |
|---|---|
| Page header | `Title2` + one-line `Body1` description + `InfoLabel` for details; primary action right |
| Sections | `Subtitle1` headings, `Divider` between; one surface per pane |
| Tables | `DataGrid`, `size="small"` default for audit and agents; sticky header; column resize |
| Status | `Badge` with icon; mapping: success = Allowed/Active, warning = Needs approval/Expiring, danger = Blocked/Revoked, informative = Synthetic |
| IDs | `Caption1` monospace, truncated middle, copy button |
| Empty states | Illustration-free: sentence + primary action |
| Loading | `Skeleton` mirroring final layout; no spinners for page loads |
| Motion | Fluent durations; disabled under `prefers-reduced-motion` |
| Dark / HC | Tokens only; forced-colours rules per [FLUENT_2_REVIEW.md](FLUENT_2_REVIEW.md) |

## Validation

- Three task-based usability sessions before and after M4 with administrators new to MCP:
  (1) connect an agent and make a first call, (2) find who can send external mail, (3) approve a
  request safely. Success: tasks done unaided in under 15, 5 and 1 minutes.
- Playwright visual baselines in light, dark and forced colours for every page.
- Manual NVDA + Windows High Contrast pass (AGW-UX-008) before 1.0.
