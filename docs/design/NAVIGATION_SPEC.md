# Navigation specification

## Global shell

### Sidebar navigation

- **Desktop (> 1024 px):** fixed 240 px navigation rail. It contains the Agent Gateway brand
  lockup, an Overview link, three labelled groups (Manage, Govern, Monitor), Settings in the
  footer, a data-mode indicator, the current environment/deployment mode, and the gateway version.
- **Active state:** `NavLink` applies the active class, shown as a neutral selected surface,
  stronger text, and a 3 px brand-blue rail marker. The active page is also represented in the
  breadcrumb with `aria-current="page"`.
- **Icons:** Fluent icons decorate labels and are hidden from assistive technology; every
  destination has a visible text label.
- **Pending work:** Govern → Approvals shows a numeric badge only when pending approvals exist.
  The number also updates the topbar Approvals control's accessible name, e.g.
  `Approvals waiting: 1`.
- **Native landmarks:** the sidebar is a labelled complementary landmark
  (`Primary navigation`) containing a labelled `Administration` navigation region.

### Topbar

The 56 px topbar begins after the sidebar on desktop and spans the remaining width. It contains:

1. **Breadcrumb** — `Agent Gateway`, group (omitted on Overview), and current page. The last item
   is current; earlier items are plain text, not fake links.
2. **Data-mode badge** — persistent label for synthetic/demo mode or the reported data mode.
3. **Refresh current data** — reloads overview data and dispatches the console refresh event used
   by other pages; announces that fresh data was requested.
4. **Search / command palette trigger** — opens the palette; shows platform shortcut (`⌘K` or
   `Ctrl K`).
5. **Theme switch** — switches light/dark using Fluent themes; label reflects the destination
   theme (`Switch to dark theme` / `Switch to light theme`). Available in the account menu and
   Settings as well.
6. **Approvals waiting** — navigates to Approvals; accessible label reports count or no pending
   work.
7. **Help** — opens the Help and shortcuts dialog.
8. **Account menu** — avatar, administrator ID and identity kind; menu contains theme toggle,
   refresh, help, settings, and sign out.

At widths below 720 px, secondary topbar actions that do not fit are hidden from the bar but
remain available from the account menu, Settings, help, or the mobile navigation button.

## Mobile and narrow navigation

At **≤ 1024 px** the sidebar becomes an off-canvas drawer:

- A labelled **Open navigation** button appears at the left of the topbar with
  `aria-controls="primary-navigation"` and `aria-expanded`.
- Closed navigation is `inert`; its content cannot receive focus or pointer activation.
- Opening applies the `open` class, removes `inert` from the drawer, and marks the app frame
  `inert` so background content is unavailable. A scrim separates the 272 px drawer from the
  page.
- Focus moves to **Close navigation** after the opening frame. Tab/Shift+Tab are contained within
  the drawer. Escape closes the drawer and returns focus to **Open navigation**.
- Following any navigation link closes the drawer and moves focus to the main content region.
- Resizing up past 1024 px closes the drawer and restores the persistent desktop sidebar.

## Command palette

The palette is an accelerator for page navigation and common actions; the sidebar remains the
complete navigation source of truth.

- **Open:** `Ctrl+K` on Windows/Linux, `⌘K` on macOS, or the topbar Search trigger.
- **Structure:** Fluent `Dialog` with an accessible name `Command palette`; a search input
  (`aria-label="Search commands"`, `aria-controls="command-results"`) and a `role="listbox"`
  grouped by page or Actions.
- **Filtering:** case-insensitive match over command label, description, and group. Matches are
  highlighted with `<mark>`; the count updates in the palette.
- **Keyboard:** ArrowDown/ArrowUp wrap the active option; Enter runs it; Escape closes the dialog.
  The active option is exposed with `aria-selected="true"` and `aria-activedescendant`.
- **Pointer:** pointer movement updates the active option; clicking runs it.
- **Result:** navigation commands close the palette and route to the destination. Action commands
  close the palette and invoke the same handler as their visible controls.
- **Empty state:** "No matches for …" with examples of page names.

## Focus, titles, and route changes

- A **Skip to main content** link is the first focusable element; it targets the main region.
- On route change, the document title becomes `{Page} · Microsoft 365 Agent Gateway`, the main
  region receives programmatic focus (without scrolling), and the mobile drawer closes.
- Every page exposes exactly one `h1` in the page header. Section titles use `h2`/`h3` within the
  page; dialogs and drawers use their own Fluent title headings.
- Returning from a drawer or dialog restores focus to the invoking control through Fluent
  components or explicit close behavior.

## Navigation guarantees verified in the repository

The Playwright suite includes:

- Command palette keyboard navigation from shortcut to the Agents page.
- Sidebar traversal of every administration view and return to Overview.
- Mobile drawer `inert`, focus-on-open, Escape close, focus restoration, and link navigation.
- Page-level horizontal overflow checks at 390 × 844 for Overview, Agents, Connections, Policies,
  Security, and Settings.

The mobile drawer focus timing uses a requestAnimationFrame so the off-canvas visibility/transform
state is applied before focus moves. This addressed a real defect found during audit where focus
was attempted before the drawer became focusable.

## Related documents

- [INFORMATION_ARCHITECTURE.md](INFORMATION_ARCHITECTURE.md)
- [ACCESSIBILITY_REVIEW.md](ACCESSIBILITY_REVIEW.md)
- [AppShell.tsx](../../apps/admin-console/src/components/AppShell.tsx)
