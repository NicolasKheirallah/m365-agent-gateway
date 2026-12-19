# Interaction patterns

## 1. List → inspect → act

Master-detail and inspector patterns keep context visible while an operator drills in.

### Connections, Tools, and Policies

- The list remains on the left; choosing an item updates the detail pane in place on wide screens.
- Selected list items show selected background and brand rail; list items are buttons with
  `aria-pressed` where selection is a toggle.
- Detail actions (`Test configuration`, `Disable`, `Edit details`, `Run simulation`,
  `Validate arguments`) live in the detail header or the relevant tab, not on every list row.
- Choosing a different policy resets the simulator to the saved active policy for that selection;
  unsaved Builder or JSON edits are not silently simulated. The Simulation tab states that it
  evaluates the saved active policy and that unsaved edits require saving a new version first.

### Agents

- The main table keeps high-frequency scanning information: identity, status, connection/tenant,
  policy/access, credential timestamps. ID and client details move into the inspector.
- Row overflow menu holds Edit, Rotate key, Disable/Enable, and Revoke; unavailable actions are
  disabled. The menu button's accessible name includes the agent name
  (`More actions for …`).
- Viewing the agent name/row control opens a contextual OverlayDrawer with identity, tenant
  binding, credential metadata, permission chips, effective tool scope, and recent activity.
- Revoked agents retain read-only inspection; mutating actions are disabled.

### Approvals

- Pending queue and selected request are visible together. The review pane orders information by
  decision need: what is being requested, why it needs a human, exact decrypted arguments, then
  identity/binding facts.
- Email arguments get a readable message/subject/to presentation plus raw JSON disclosure; generic
  tools use a structured argument list. The raw canonical JSON remains available and copyable.
- The reviewer is told that approving records the decision but does not execute immediately: the
  agent must retry the identical request, at which point approval is revalidated and consumed
  once.
- Approve and Reject open confirmation dialogs with optional comment/reason fields. The dialog
  buttons state the action (`Record approval`, `Record rejection`).
- After a decision, the selected request clears, pending refreshes, and history shows the recorded
  decision. Approval history paginates in bounded steps.

## 2. Progressive disclosure

- **Contextual explanation:** `InfoDisclosure` and "How this works" collapsed sections keep help
  available without repeating full manuals above the data.
- **Raw JSON:** Tools schemas, approval arguments, activity metadata, and policy JSON are available
  in disclosures or dedicated tabs. Policy Studio opens in the structured Builder.
- **Advanced policy controls:** tenant lists, time windows, and advanced rule restrictions appear
  in an expandable "Advanced conditions" region or the JSON tab.
- **Metadata grids:** drawers use a compact two-column fact grid; long IDs wrap or are clipped
  with copy affordances rather than expanding the entire row.

## 3. Multi-step creation: agent wizard

Creating an agent uses a six-step Fluent dialog instead of one long form:

1. **Agent profile** — display name (required), owner team, purpose.
2. **Client configuration** — client type and explanation of inventory/audit use.
3. **Authentication** — connection selection, bound mode summary, mode-specific client ID field
   and guidance.
4. **Tenant access & tools** — effective tenant/permissions context and tool selection with
   incompatible tools disabled and explained.
5. **Policy & audit** — policy assignment, enhanced audit option, and policy/AI boundary copy.
6. **Review & create** — grouped summary of profile, identity/authentication, policy/tools, and
   the one-time key notice before creation.

Behavior:

- Steps 1–5 use **Next**; steps after 1 expose **Back**; **Cancel** is always available unless a
  write is in flight.
- Validation errors appear in a MessageBar above the form and block advancing when required fields
  are missing. Current-step context remains visible.
- Data from earlier steps is preserved when moving Back/Next.
- The left rail shows completed, current, and upcoming steps. On mobile it is replaced by a
  one-line progress summary.
- The review footer uses full-width Fluent actions so the primary create button never collapses
  into a narrow wrapped column.
- On create, the server returns the API key once. The secret dialog presents it for copy and
  requires **I have stored this key** before closing; after close, the raw key is not shown in the
  registry, details drawer, or audit tables.

Editing an existing agent reuses the wizard with identity/connection constraints enforced by the
backend; connection binding is explained as immutable on the authentication step.

## 4. Confirmation and destructive actions

Destructive or state-changing actions use explicit confirmations:

| Action | Confirmation intent |
|---|---|
| Rotate agent key | Warns that the current key stops working immediately and the replacement is shown once |
| Disable agent | Confirms the agent stops authenticating until re-enabled |
| Enable agent | Confirms re-enablement of the existing identity |
| Revoke agent | Terminal warning: revocation cannot be undone |
| Revoke delegated session | Explains the user's MCP credential stops working immediately and requires new Entra sign-in; optional reason |
| Approve / reject request | Records human decision with optional comment/reason; approving does not execute immediately |

Confirm dialogs keep the initiating object's name in the title or body, use specific button text,
and show server errors inline without closing prematurely. While a request is pending, action
buttons show a working label and are disabled to prevent duplicate submissions.

## 5. Validation and failure recovery

- **Local pre-check (policy builder):** validates draft structure, duplicate rule IDs, invalid
  ranges, and missing required fields before save. It is described as a local pre-check; the
  gateway remains authoritative. Blocking rules are summarized above the save controls and
  attached to the affected section.
- **JSON editor:** `Format JSON` repairs indentation only; invalid syntax returns an inline error
  and does not save. Saving an invalid document leaves the editor open with the error visible and
  the Save action still available after correction.
- **Server-side rejections:** API error text is shown in a MessageBar or ErrorPanel. Version
  conflicts and validation failures do not discard the operator's draft.
- **Tool argument sandbox:** validates entered JSON against the real input schema without calling
  a tool, policy engine, or provider. Errors identify failing property paths and rules. A valid
  result states "Schema validation only" and that no tool was executed.
- **Policy simulation:** runs real schema validation and policy evaluation for the selected agent
  and tool, and reports allow, deny, or approval-required with reason codes, matched rule, policy
  version, engine, and binding context. A warning explains that nothing was created by the
  simulation and that this is what would happen for a live call.
- **Network/load failures:** ErrorPanel includes a Retry action; background reloads preserve the
  previous content while in flight where appropriate.

## 6. Feedback and announcements

- Success and failure notices use MessageBar at the top of the working area and remain visible
  until the next relevant action.
- Transient confirmations (copy actions) change button text/accessible label to `Copied` briefly.
- The topbar refresh triggers an `m365-admin-refresh` event; pages reload their data and show
  updated information. The overview announces that fresh data was requested.
- Live regions are used for simulation results and status messages; loading regions announce
  their purpose rather than only showing an animation.

## 7. Theme and environment

- Light and dark themes are applied through FluentProvider. Toggling from the topbar, account
  menu, login screen, or Settings updates controls, panels, tables, and overlays consistently; the
  preference persists in browser storage and follows the existing App behavior.
- Synthetic/demo mode is always labeled in the shell and in the relevant data views. Theme
  switching does not change data or permissions.

## 8. Keyboard and pointer

- All primary workflows are operable with keyboard through native Fluent controls and explicit
  tab patterns; pointer interactions are not the only route.
- Tables with horizontal scroll regions are keyboard focusable; overflow menus are Fluent menus
  with menu-item roles; drawers/dialogs trap focus until closed and restore it on close.
- Escape closes modal surfaces and the mobile drawer; Enter runs the active command palette item.
- Tooltips supplement icon-only control names; they are not the sole label.

## Pattern evidence

The E2E suite exercises these patterns end to end. The only behavioral test adjustment during the
audit was adding an asynchronous wait for Fluent's aria-hidden cleanup after a revoke dialog closes
in the jsdom unit test; the assertion (disabled revoke button after revocation) is unchanged.
