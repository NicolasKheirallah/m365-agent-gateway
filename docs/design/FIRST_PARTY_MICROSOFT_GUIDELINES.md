# First-party Microsoft guidance: research and application

## Research record and limitations

Research was performed on 2026-12-19 from public official sources during this engagement. The
following official pages were fetched and reviewed:

- Fluent 2 design system: [design principles](https://fluent2.microsoft.design/design-principles),
  [accessibility](https://fluent2.microsoft.design/accessibility),
  [layout](https://fluent2.microsoft.design/layout),
  [typography](https://fluent2.microsoft.design/typography),
  [color](https://fluent2.microsoft.design/color),
  [elevation](https://fluent2.microsoft.design/elevation), and
  [motion](https://fluent2.microsoft.design/motion).
- [Microsoft Fluent UI on GitHub](https://github.com/microsoft/fluentui) and the
  [Fluent UI React storybook](https://storybooks.fluentui.dev/react/).
- [Microsoft Accessibility](https://www.microsoft.com/en-us/accessibility).
- [W3C Web Content Accessibility Guidelines 2.2](https://www.w3.org/TR/WCAG22/).

The research session had real limitations. Web search returned an access error (HTTP 402), several
Microsoft Learn URLs returned 404, and `react.fluentui.dev` redirected to the storybooks. Several
Fluent 2 pages exposed only partial text to the fetcher, and the storybook is a JavaScript shell
that did not yield component-level documentation through static fetching. Package versions were
verified locally in `apps/admin-console/package.json`: `@fluentui/react-components@9.75.3`,
`@fluentui/react-icons@2.0.348`, React `19.3.1`, and React Router `7.18.8`.

This was therefore a targeted review of official guidance plus direct use of the installed Fluent
v9 implementation. It was **not** an exhaustive line-by-line audit of every Microsoft brand or
component specification, and no claim of Microsoft review or endorsement is made.

## What "first-party" means for this console

For an internal Microsoft 365 control plane, first-party quality means:

1. **Native visual vocabulary.** Use Fluent tokens, typography, spacing, states, and interaction
   conventions that operators already meet in Microsoft 365 admin surfaces.
2. **Enterprise restraint.** Quiet surfaces, one brand-blue action per region, semantic color only
   for state, and density that supports scanning rather than marketing impact.
3. **Task clarity.** Names match the domain objects (Agents, Connections, Tools, Policies,
   Approvals, Activity, Security, Diagnostics). No invented navigation labels or decorative
   re-framing of security data.
4. **Truthful system status.** Distinguish synthetic from live, configured from verified, and
   implemented from unimplemented. Never use visual polish to overstate capability.
5. **Flexible input.** Keyboard, reduced motion, dark theme, narrow viewports, and forced-colors
   rules are part of the foundation rather than afterthoughts.

## Guidance-to-implementation map

| Guidance area | Applied in the console | Evidence |
|---|---|---|
| Fluent 2 color and theming | Official cold-blue Fluent brand ramp (16 steps) and `createLightTheme` / `createDarkTheme`; component and composition colors use semantic variables, not raw hex in CSS | [theme.ts](../../apps/admin-console/src/theme.ts), [styles.css](../../apps/admin-console/src/styles.css), light/dark screenshots 01 and 09 |
| Typography | Fluent type roles with `Segoe UI Variable` / `Segoe UI` first, system fallbacks, and Cascadia Mono for identifiers/code | [theme.ts](../../apps/admin-console/src/theme.ts), `.mono-meta` and `code` treatments |
| Layout | 240 px navigation rail, 56 px topbar, 4 px spacing scale, 1440 px content cap, master-detail and split layouts, breakpoints at 1280, 1024, 720, and 520 px | [styles.css](../../apps/admin-console/src/styles.css), [LAYOUT_SYSTEM.md](LAYOUT_SYSTEM.md) |
| Elevation | Flat bordered panels in the flow; deeper Fluent elevation reserved for overlays, drawers, menus, and dialogs | [styles.css](../../apps/admin-console/src/styles.css), screenshots 05 and 12 |
| Motion | Short Fluent duration/curve tokens for control transitions; transform-only navigation drawer; motion reduced to near-zero under `prefers-reduced-motion` | [styles.css](../../apps/admin-console/src/styles.css) |
| Fluent UI components | Fluent v9 `Button`, `Input`, `Dropdown`, `Table`, `Dialog`, `Drawer`, `Menu`, `MessageBar`, `Badge`, `Tabs`-equivalent composition, `Skeleton`, and `Tooltip` | [COMPONENT_SYSTEM.md](COMPONENT_SYSTEM.md) |
| Accessibility | Fluent focus behavior plus explicit skip link, landmarks, labelled regions, roving tabindex, live regions, target-size-aware controls, forced-colors CSS, and axe checks | [ACCESSIBILITY_REVIEW.md](ACCESSIBILITY_REVIEW.md) |
| Microsoft 365 domain language | Admin terminology (tenant, client application ID, delegated vs application permissions, approval-gated writes, audit chain) and Microsoft Graph permission names are kept intact | Page sources under [pages](../../apps/admin-console/src/pages) |
| Security communication | Local-only control-plane boundaries, no secret display, credential readiness rather than values, explicit unverified/synthetic language, Entra/tenant security complement | [SecurityPage.tsx](../../apps/admin-console/src/pages/SecurityPage.tsx), [DiagnosticsPage.tsx](../../apps/admin-console/src/pages/DiagnosticsPage.tsx), [README.md](../../README.md) |

## Composition rules that keep it Microsoft-native

- **Brand is an anchor, not a wash.** Brand blue is used for primary actions, active navigation
  emphasis, links, and selection. Backgrounds stay neutral.
- **Status has text.** Colored badges always carry a word (`Active`, `Not metered`, `Unverified`);
  icons are supplementary and hidden from assistive technology.
- **Dense data is organized, not hidden.** Tables keep semantic headers, row-level summaries, and
  a labelled horizontal scroll region on narrow screens. Inspection detail is available through
  drawers or tabs instead of forcing every identifier into the main row.
- **System limits are part of the interface.** Diagnostics names "Reference live validated" versus
  "Not implemented", and cost surfaces show "Not metered" instead of implying Microsoft billing.
- **Dialogs are for focused decisions.** Creation, editing, and destructive confirmation use
  dialogs; investigation uses drawers or inline detail; policy structure uses tabs so the operator
  does not lose context.

## Deliberate deviations and limits

- **Local primitives.** `AdminTabs`, `CopyButton`, `ContextBar`, `InfoDisclosure` and table
  wrappers are local primitives built on Fluent tokens and ARIA patterns, not imported Fluent
  `TabList` or `Accordion` components. This keeps composition predictable within the strict asset
  budget, at the cost of owning those behaviors locally.
- **Mobile data tables scroll horizontally.** Wide identity, permission, and audit tables are not
  converted to cards. They live inside keyboard-focusable, labelled scroll regions, and the page
  itself does not overflow at 390 px. This is a deliberate enterprise-density tradeoff; adaptive
  column prioritization is on the [roadmap](DESIGN_ROADMAP.md).
- **No token-level automatic diff against the latest Fluent specification.** Colors, type,
  spacing, and radii come from the installed Fluent theme and official ramp, but a manual
  side-by-side spec audit of every property was not performed.
- **No Microsoft brand approval.** This is a self-hosted open-source preview and is not affiliated
  with or endorsed by Microsoft.

## Related documents

[FLUENT_2_COMPLIANCE.md](FLUENT_2_COMPLIANCE.md) records the component and principle coverage in
more detail. [ACCESSIBILITY_REVIEW.md](ACCESSIBILITY_REVIEW.md) separates automated evidence from
the unverified manual checks.
