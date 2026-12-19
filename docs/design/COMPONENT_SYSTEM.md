# Component system

## Foundation

The component system has two layers:

1. **Fluent UI React v9** supplies interactive controls, surfaces, tokens, focus behavior, and
   theme infrastructure.
2. **Local composition primitives and page patterns** in
   [Primitives.tsx](../../apps/admin-console/src/components/Primitives.tsx) and page modules own
   gateway-specific composition (page headers, context bars, master-detail, wizard, policy
   builder, validation summaries, hash-chain disclosure).

Global tokens and layout composition live in [styles.css](../../apps/admin-console/src/styles.css).
The brand ramp and provider themes live in [theme.ts](../../apps/admin-console/src/theme.ts).

## Fluent components in use

| Need | Fluent components | Usage notes |
|---|---|---|
| Surfaces and actions | `Button`, `Tooltip` | Primary only for the principal action in a region; subtle buttons for icon actions; destructive confirmations use danger styling and explicit verbs |
| Text and selection inputs | `Input`, `Textarea`, `Dropdown`, `Option`, `Checkbox`, `Radio`, `RadioGroup`, `Switch` | Labels are real `<label>` elements with ids; helper text follows the control; validation is local pre-check plus server errors |
| Status | `Badge`, `MessageBar` | Badges use words as well as tone; notices distinguish info, warning, error, success; error bodies use `role="alert"` where appropriate |
| Data | `Table`, `TableHeader`, `TableHeaderCell`, `TableRow`, `TableBody`, `TableCell` | Wrapped in labelled `.table-scroll` regions; sortable Agent header is a button with sort indicator |
| Focused overlays | `Dialog`, `DialogSurface`, `DialogBody`, `DialogTitle`, `DialogContent`, `DialogActions` | Explicit accessible names; deliberate forms and confirmations; `fluid` actions on the wizard |
| Investigation overlays | `OverlayDrawer`, `DrawerHeader`, `DrawerHeaderTitle`, `DrawerBody` | Agents and Activity; close controls are labelled |
| Menus | `Menu`, `MenuTrigger`, `MenuPopover`, `MenuList`, `MenuItem`, `MenuDivider` | Row overflow menus and account menu; destructive items are separated and disabled when invalid |
| Loading | `Skeleton`, `SkeletonItem`, `Spinner` | Skeletons for tables/cards, spinner for inline loads |
| Provider | `FluentProvider` | App shell and lazily loaded pages; light/dark themes |
| Icons | `@fluentui/react-icons` | Decorative icons are `aria-hidden`; icon-only buttons always have an `aria-label` |

## Local primitives

### `PageHeader`

Renders the page's single `h1`, optional status meta line, description, and right-aligned actions.
Replaces the old split between a topbar page title and a duplicated in-page hero heading.

### `CopyButton`

- Fluent subtle icon button with a clipboard action and a tooltip/label (`Copy <label>`).
- Announces `Copied` state and resets on a timer; copied state is exposed in the accessible label
  (`<label>: <copiedLabel>`).
- Used for identifiers, hashes, schema JSON, and environment variable names. Never used to copy
  secrets that should not leave the server-side boundary; one-time agent key copy is a dedicated
  control in the secret dialog.

### `ContextBar`

Compact, single-purpose note for provenance or policy context. Variants include neutral, warning,
and success/danger tones keyed to semantic tokens and optional icon. It is a `role="note"` with
an accessible label. Used for synthetic data provenance, cost boundaries, simulation disclaimers,
and read-only settings.

### `InfoDisclosure`

Native `<details>` with a styled summary and optional icon. Used for "How this works" explanations
so explanatory copy does not overpower the active task.

### `AdminTabs`

A controlled, accessible tablist:

- `role="tablist"` with an `aria-label`.
- Each tab is a `button role="tab"` with `aria-selected`, `tabIndex` 0 only for the selected tab,
  and `aria-controls` pointing at the mounted panel when selected.
- ArrowLeft/ArrowRight wrap, Home selects the first tab, End selects the last. Selection and focus
  move together.
- The active tab has a brand underline and stronger text; counts can appear in a tab.
- Used by Tools (Contract / Schemas / Test arguments), Policies (Builder / Simulation / History /
  JSON), and reused visually for page-local tab patterns.

### Feedback and state primitives

| Primitive | Purpose |
|---|---|
| `LoadingPanel` / `InlineLoader` | Bounded page/panel loading with status semantics |
| `TableSkeleton` | Structured placeholder rows, labelled for assistive technology |
| `ErrorPanel` / `RetryButton` | Visible error message and explicit retry action; no silent failure |
| `EmptyPanel` | Icon + title + explanation for legitimate empty states |
| `MessageBar` (page-level) | Action success/failure notice; errors remain visible alongside the form |
| `StatusBadge` | Inline success/warning/danger/info/neutral badge with a decorative glyph and text label |
| `PermissionChips` | Compact monospace chips for Microsoft Graph permission names with a bounded overflow indicator |

### Domain components

| Domain | Composition |
|---|---|
| Overview | Health strip, metric strip, provider provenance table, usage/cost panel, recent activity/denial panels |
| Agents | Registry toolbar, sortable table, row action menu, detail inspector drawer, six-step wizard, one-time key dialog, confirmation dialog |
| Connections | Connection list, selected detail pane, readiness block, auth-mode guide disclosure, test action, create/edit forms |
| Tools | Catalog search/filter, selected tool header, Contract facts and badges, Schemas code panels with copy, Test arguments sandbox with validation result |
| Policies | Searchable version list, document header, structured Builder sections, rule cards, advanced conditions disclosure, validation summary, Simulation panel with decision card, immutable History list, JSON editor with format/reset |
| Approvals | Pending queue, readable argument summary for email and generic arguments, raw JSON disclosure, binding facts, decision confirmations, decision history with pagination |
| Activity | Filter panel, summary/export toolbar, event table, event drawer with field grid, metadata, previous/event hash chain, verify-chain and export actions |
| Security | Audit integrity/finding severity summary, remediation list, permission exposure table, credential health table, delegated sessions filters/table/revoke dialog/sign-in link dialog |
| Diagnostics | Boundary context bar, diagnostic meta strip, runtime and authentication panels, validation status matrix, configured connections table |
| Settings | Appearance card, read-only runtime cards, operator notes, environment-variable names table with copy controls |

## State model

Every data surface follows the same state sequence:

1. **Loading** — labelled spinner/panel or table skeleton; previous data may remain visible during
   background refresh, with controls disabled while an action is in flight.
2. **Ready** — data with explicit scope/provenance, current selection, and actions.
3. **Empty** — a named empty state explaining why there is nothing and what to do next; for
   Approvals, "No approvals are waiting" distinguishes an empty queue from an error.
4. **Error** — error panel or MessageBar with the gateway message and retry where the operation is
   repeatable. Server rejection remains visible next to the save action.
5. **Partial/limited** — where the contract provides one-sided or unverified states (e.g.
   credential "Not configured", simulation unavailable, delegated sessions missing), show that
   state explicitly instead of fabricating success.

## Component content rules

- Buttons use precise verbs: `Create connection`, `Rotate key`, `Record rejection`,
  `Create agent & issue key`. Confirmation titles restate the consequence.
- Destructive verbs are never the default primary blue without confirmation and explicit danger
  styling.
- Badge labels are title case or sentence case consistently: `Active`, `Pending`, `Not metered`,
  `Live unverified`.
- Identifiers remain monospace and copyable; descriptions are human-readable and scannable.
- Technical names from the gateway (tool names, reason codes, schema field names, environment
  variables) are preserved rather than rewritten, because operators match them against logs and
  configuration.

## Styling rules and constraints

- No raw palette hex values in application CSS; use `.fluent-root` aliases of Fluent semantic
  tokens.
- Aliases must resolve inside `.fluent-root`, because portal content mounts under portal providers.
- `.fluent-root:not([data-portal-node])` is reserved for shell-level layout; overlay classes are
  scoped separately.
- Prefer Fluent props (e.g. `DialogActions fluid`) over additional CSS overrides.
- Do not add CSS casually: the current build has only 20 bytes of CSS headroom. The login footer
  inline-style exception is documented in [FLUENT_2_COMPLIANCE.md](FLUENT_2_COMPLIANCE.md).

## Tests by component area

- **Unit/component (25 Vitest tests):** API helpers, policy templates and JSON helper validation, formatting,
  LoginScreen accessible form, Approvals pagination, Security delegated sessions (list,
  revoke confirmation, pagination, filter failure), Activity helper behavior.
- **Playwright (11 admin tests + screenshot + stdio bridge = 13):** command palette, themes,
  navigation across all views, agent wizard/key rotation/revoke, tool schema validation, policy
  builder tabs/simulation/version save, connection lifecycle, activity export/drawer, security
  diagnostics settings, approval decrypt/reject/approve, axe scans, mobile navigation and
  overflow, screenshot capture.
