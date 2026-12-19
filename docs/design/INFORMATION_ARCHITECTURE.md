# Information architecture

## Problem with the baseline

The original sidebar was a flat list of ten equal destinations. That made overview, operations,
governance, and monitoring feel equally weighted and forced operators to remember where a task
lived. In the page body, the title was repeated in the topbar and the page hero, and large KPI or
notice blocks pushed operational content below the fold. Policy editing and tool exploration
presented raw configuration before task context.

The redesign keeps the same destinations and URLs but groups them by operator intent.

## Current structure

```text
Agent Gateway console
├── Overview                         (top-level orientation)
├── Manage
│   ├── Agents
│   ├── Connections
│   └── Tools
├── Govern
│   ├── Policies
│   ├── Approvals
│   └── Security
├── Monitor
│   ├── Activity
│   └── Diagnostics
└── Settings                         (footer utility)
```

### Group rationale

| Group | Operator question | Destinations |
|---|---|---|
| Overview | "What is happening now and what needs attention?" | Gateway health, action links, key metrics, provider provenance, usage boundary, recent activity/denials |
| Manage | "What is connected and what can agents use?" | Agents, Connections, Tools |
| Govern | "What is allowed and what requires a human decision?" | Policies, Approvals, Security |
| Monitor | "What happened and what is this runtime?" | Activity, Diagnostics |
| Settings | "What preferences and read-only runtime facts apply?" | Appearance and read-only configuration, environment variable names |

Approvals carries a live pending count in navigation and the topbar notification control, so it
works as the human-action queue for the Govern group.

## Page-level information architecture

Each page follows a consistent hierarchy:

1. **Page header** — one `h1`, one plain-language description, optional concise status metadata,
   and at most one primary action in the top right. The page title is not repeated in the topbar;
   the topbar breadcrumb carries location.
2. **Context** — a short provenance/boundary line or callout only when the page's data requires a
   trust qualification (synthetic data, simulation, unverified live status, read-only settings).
3. **Primary work surface** — either a full-width data region or a master-detail workspace.
4. **Secondary history/help** — collapsed "How this works" explanations or lower-page history so
   they do not compete with the active task.

### Screen structures

| Screen | Primary panel structure | Detail interaction | Deep-link behavior |
|---|---|---|---|
| Overview | Health strip → metrics → provider/usage split → activity/denials split | Links/actions to the relevant operational page | `/admin` |
| Agents | Search/filter table, row menus | Overlay drawer for inspection; six-step dialog for create/edit; key dialog for one-time reveal | `/admin/agents` |
| Connections | Connection list + detail panel | Inline detail pane actions; create/edit dialogs | `/admin/connections` |
| Tools | Catalog list + detail panel | Tabs: Contract, Schemas, Test arguments | `/admin/tools` |
| Policies | Policy list + Policy Studio | Tabs: Builder, Simulation, History, JSON; template dialog | `/admin/policies` |
| Approvals | Pending queue + review pane; decision history below | Confirmation dialogs for approve/reject; raw JSON disclosure | `/admin/approvals` |
| Activity | Filters + event table (+ drawer) | Drawer with readable fields, hashes, raw metadata | `/admin/activity` |
| Security | Integrity/findings → permission exposure → credential health → delegated sessions | Confirmation dialog for revocation; sign-in link dialog | `/admin/security` |
| Diagnostics | Context bar + meta strip → runtime/auth panels → validation matrix → connections | Read-only | `/admin/diagnostics` |
| Settings | Appearance + read-only runtime cards → environment variable names | Copy buttons; theme toggle | `/admin/settings` |

## Preserved routes and focus

No route was removed or renamed. E2E navigation covers all ten console views and returns to
Overview. Sidebar links use React Router `NavLink` active state and `aria-current="page"` on the
current breadcrumb item. `/api`, `/mcp`, and `/health` boundaries are untouched by this frontend
work.

The command palette (Ctrl/⌘K or the topbar search trigger) provides a second route into pages and
common actions while keeping the visible navigation stable. It is an accelerator, not the only path
to any destination.

## Content ownership and honesty

The console renders gateway responses; it does not invent classification. Synthetic data labels,
credential readiness, tool schemas, validation-matrix states, and approval binding facts originate
from the backend responses. The UI's responsibility is to surface them with consistent hierarchy
and plain language, and to leave unverified or unimplemented states visibly unverified rather than
softening them.

## Related documents

- [NAVIGATION_SPEC.md](NAVIGATION_SPEC.md) for interaction details.
- [SCREEN_BY_SCREEN_AUDIT.md](SCREEN_BY_SCREEN_AUDIT.md) for per-screen changes and evidence.
- [DECISION_LOG.md](DECISION_LOG.md) decisions D3–D6 for IA tradeoffs.
