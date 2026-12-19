# Layout system

## Design tokens at a glance

| Category | Implementation |
|---|---|
| Navigation rail | 240 px fixed desktop sidebar (`--sidebar-width`) |
| Topbar | 56 px (`--topbar-height`) |
| Content cap | 1440 px maximum width, centered inside available main width |
| Mobile drawer | 272 px wide, off-canvas transform with scrim |
| Spacing | Local aliases mapped to Fluent spacing variables (`--s0` through `--s7`), based on a 4 px scale |
| Typography | Segoe-first base stack; Cascadia Mono for identifiers, hashes, and JSON; 24 px page titles |
| Radius | Fluent circle, small, medium, large, and extra-large radii; compact panel radius and restrained rounding |
| Borders | 1 px semantic neutral strokes with lighter dividers inside tables/panels |
| Elevation | Mostly flat bordered panels; Fluent shadows on drawers, dialogs, menus, and the login card |
| Motion | Fluent fast/normal durations and easy-ease curve; transform transition on the mobile drawer; reduced-motion override |

Exact values are defined once in [styles.css](../../apps/admin-console/src/styles.css) and
[theme.ts](../../apps/admin-console/src/theme.ts). Application CSS uses semantic Fluent variables
rather than raw color literals.

## App shell

```text
┌──────────────┬─────────────────────────────────────────────────────────┐
│ Brand        │ Topbar: breadcrumb       mode · refresh · search · …   │
│              ├─────────────────────────────────────────────────────────┤
│ Overview     │ Main (max 1440 px, 24 px gutters)                       │
│              │  Page header (h1 + description + actions)               │
│ MANAGE       │  Context / notice                                       │
│  Agents      │  Primary work surface                                   │
│  Connections │  Supporting panels                                      │
│  Tools       │                                                         │
│ GOVERN       │                                                         │
│  …           │                                                         │
│ Settings     │                                                         │
│ Data mode    │                                                         │
└──────────────┴─────────────────────────────────────────────────────────┘
```

The shell is a fixed sidebar plus a margin-offset app frame on desktop. At ≤ 1024 px, the sidebar
is removed from the layout flow via off-canvas transform and the app frame occupies the full
width. Portal content rendered by Fluent is excluded from shell sizing through
`.fluent-root:not([data-portal-node])`, preventing dialogs and menus from becoming flex/grid
containers for the application.

## Page layout patterns

### Overview

- Status health strip across the content width.
- Single-line provenance statement.
- Six-column metric strip on wide screens; each metric is a compact value/label/supporting-detail
  unit rather than a large card.
- Provider health and usage/cost split row.
- Recent activity and recent policy denials split row.
- The health and primary metric areas appear before lower-frequency historical panels.

### Master-detail workspaces

Used by Connections, Tools, Policies, and Approvals:

| Workspace | List column | Detail column | Behavior |
|---|---|---|---|
| Connections | 280–340 px | Flexible minimum 0 | Sticky list; detail pane shows identity, auth, readiness, permissions, tests |
| Tools | 280–340 px | Flexible minimum 0 | Sticky catalog list with internal scroll; detail pane has tabbed contract/schema/test content |
| Policies | 260–310 px | Flexible minimum 0 | Sticky versioned policy list; Policy Studio panel with tabs |
| Approvals | 280–340 px | Flexible minimum 0 | Pending queue list, review pane, then decision history below the split |

At ≤ 1024 px these grids collapse to a single column. List items have clear selected state
(neutral selected fill and brand rail), are keyboard buttons, and expose `aria-pressed` where
applicable.

### Tables

Tables use Fluent `Table` semantics inside a `.table-scroll` region:

- `tabIndex={0}` so keyboard users can scroll horizontally when needed.
- An `aria-label` identifies each table region (e.g. `Registered agents table`).
- Column headers describe identity/status/context rather than raw API keys.
- Row actions live in labelled overflow menus or rightmost controls with accessible names that
  include the object name.
- On narrow screens the table scrolls inside its region; the page itself must not overflow.
- Compact table toolbars stack search, filter, refresh, and primary button at ≤ 720 px.

Polished but bounded width: long IDs use monospace previews and copy affordances; raw JSON is
available through disclosures, code blocks, or dedicated JSON tabs rather than dominating the
first row.

### Forms and wizards

- Two-column `.form-grid` on wide dialogs; fields stack at ≤ 720 px and long fields span both
  columns (`.form-row-wide`).
- The agent wizard is a 940 px Fluent dialog on desktop with a 200 px step rail and flexible main
  pane. On narrow screens the step rail is hidden and replaced by a "Step n of 6 · Title" marker
  above the form.
- Wizard `DialogActions` uses Fluent `fluid` layout so Cancel, Back, and the primary action have
  the full dialog width instead of being constrained to the default Fluent action column. This
  fixed a real wrapping defect found while screenshotting the review step.
- Field help text sits immediately below its control; errors appear above the form or inline next
  to the action that failed.

### Drawers and dialogs

- Overlay drawers handle investigation without losing the table/list context (Agents inspector,
  Activity event).
- Dialogs handle create/edit and confirmation decisions. Focused dialogs rather than sheets keep
  destructive decisions deliberate.
- Dialog width overrides that must beat Fluent's runtime atomic styles use combined
  `.fui-DialogSurface.<class>` specificity. The wizard uses this to reach 940 px; the default
  600 px dialog width remains for confirmation and create flows.

## Responsive behavior

| Breakpoint | Primary changes |
|---|---|
| ≤ 1280 px | Metric strip reduces from six to three columns; secondary grids compact |
| ≤ 1024 px | Sidebar becomes off-canvas drawer; master-detail and split workspaces stack to one column |
| ≤ 720 px | Table toolbar stacks (search full width), secondary topbar actions hide, dialog/form grids and nested permission grids go single-column, wizard rail is replaced by progress text, compact page gutters |
| ≤ 520 px | Additional compact spacing; small-screen login and topbar adjustments |

The Playwright mobile run uses **390 × 844**, a realistic narrow phone viewport. It verifies that
the page itself does not horizontally overflow on the six representative surfaces listed in
[NAVIGATION_SPEC.md](NAVIGATION_SPEC.md). Tables remain horizontally scrollable within their
regions instead of being converted into a different content model.

## Visual audit notes from implementation

- **Portal scoping bug:** Initially, `.fluent-root` styling turned Fluent portal roots into
  full-screen flex containers and intercepted clicks. App-origin shell rules are now scoped with
  `:not([data-portal-node])` and confirmed through open-menu/dialog tests and screenshots.
- **Alias resolution bug:** Local aliases initially lived on `:root` and could not resolve Fluent
  variables defined inside the provider. They now live on `.fluent-root`, which fixed missing
  typography and surface styles visible in the first audit capture.
- **Fixed sidebar in tall screenshots:** Documentation captures expand the viewport to the full
  document height before capturing, so the fixed sidebar and topbar are rendered once at their
  real positions instead of appearing only at the bottom of a stitched full-page image. This is a
  capture technique, not a runtime layout workaround.

## Known layout constraints

- The emitted CSS is 65,516 bytes, leaving 20 bytes under the 65,536-byte budget. Further layout
  polish requires freeing CSS or deliberately revising the budget.
- Very wide data rows (identity matrix, permissions, audit metadata) can still be tall at desktop
  widths because evidence strings are preserved verbatim.
- The mobile table model uses horizontal scrolling rather than column prioritization; see
  [DESIGN_ROADMAP.md](DESIGN_ROADMAP.md).
