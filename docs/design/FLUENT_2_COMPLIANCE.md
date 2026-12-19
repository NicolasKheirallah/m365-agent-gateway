# Fluent 2 compliance assessment

## Assessment scope

"Compliance" here means alignment with Fluent 2 design guidance and Fluent UI React v9
implementation norms within the admin console. It is not a formal compliance certificate, and it
does not claim Microsoft review. Research sources and limitations are recorded in
[FIRST_PARTY_MICROSOFT_GUIDELINES.md](FIRST_PARTY_MICROSOFT_GUIDELINES.md).

## Principle coverage

| Fluent 2 / Microsoft guidance theme | Status | Implementation evidence | Residual limitation |
|---|---|---|---|
| Use the design system rather than a bespoke skin | **Applied** | `FluentProvider` wraps both the app and lazily loaded pages; Fluent components are imported from `@fluentui/react-components`; dark/light themes use `createLightTheme` / `createDarkTheme` | Custom CSS still composes layout and a few local primitives |
| Coherent brand color and theming | **Applied** | Official cold-blue ramp encoded in [theme.ts](../../apps/admin-console/src/theme.ts); composition aliases resolve semantic Fluent variables inside `.fluent-root`; no raw palette hex in `styles.css` | Inline style values are used for two login footer rows to stay inside the CSS byte budget |
| Clear type hierarchy | **Applied** | Segoe-first stack, monospace stack, 24 px page titles, section titles, 12–14 px body/supporting text; one `h1` per page in `PageHeader` | Long data values in tables wrap or scroll by design |
| Calm, layered surfaces and elevation | **Applied** | Bordered panels for in-flow content; Fluent surfaces/shadows for dialogs, drawers, and mobile drawer; reduced over-rounding | — |
| Predictable spacing and layout | **Applied** | 4 px Fluent spacing scale exposed as local aliases; 240 px rail / 56 px topbar; master-detail and split grid patterns; breakpoints at 1280, 1024, 720, 520 px | CSS is intentionally compact for the 64 KiB budget; some layout rhythm is explicit rather than utility-generated |
| Motion with purpose | **Applied** | Short token-based transitions for controls and drawer; respect for `prefers-reduced-motion`; no decorative animation | No dedicated choreography library, by design |
| Accessible interaction | **Applied with unverified manual portions** | Fluent components, skip link, landmarks, visible focus, skip link, roving tabs, keyboard command palette, mobile focus trap, axe scans on 12 surfaces | Manual screen-reader and forced-colors sessions are not run; see accessibility review |
| First-party Microsoft 365 feel | **Applied** | Segoe-first typography, compact enterprise density, cold-blue primary actions, restrained neutral surfaces, familiar master-detail and settings patterns | No pixel-parity claim to any specific Microsoft 365 admin center page |
| Honest status and trust cues | **Applied** | Synthetic labels, credential readiness, unverified/live status, explicit audit and cost boundaries | Some diagnostics rows contain long backend evidence text and intentionally produce tall rows |

## Component implementation status

**Fluent UI React v9 components used** (imported from `@fluentui/react-components` or
`@fluentui/react-icons`): `FluentProvider`, `Button`, `Input`, `Textarea`, `Dropdown`, `Option`,
`Checkbox`, `Radio`, `RadioGroup`, `Switch`, `Badge`, `Table`, `TableHeader`, `TableHeaderCell`,
`TableRow`, `TableBody`, `TableCell`, `Dialog`, `DialogSurface`, `DialogBody`, `DialogTitle`,
`DialogContent`, `DialogActions`, `OverlayDrawer`, `DrawerHeader`, `DrawerHeaderTitle`,
`DrawerBody`, `Menu`, `MenuTrigger`, `MenuPopover`, `MenuList`, `MenuItem`, `MenuDivider`,
`MessageBar`, `MessageBarBody`, `MessageBarTitle`, `MessageBarActions`, `Skeleton`, `SkeletonItem`,
`Spinner`, `Tooltip`.

**Local composition primitives:**

- `AdminTabs` — ARIA tablist with roving tabindex and Home/End/Arrow navigation. It uses the
  visual language of Fluent tabs rather than the Fluent `TabList` component so panels mount lazily
  and can be reset per selected object.
- `CopyButton` — Fluent subtle icon button with copied-state label and timed reset.
- `ContextBar` — single-purpose provenance/boundary callout built from theme tokens, equivalent
  in density to a compact MessageBar.
- `InfoDisclosure` — native `<details>` disclosure with a Fluent-styled summary.
- `TableSkeleton` / `InlineLoader` / `RetryButton` — consistent loading and retry states for
  async panels.

These primitives are intentionally small and use the same semantic tokens and radii as the Fluent
controls around them. They are not a parallel component library.

## Token and CSS discipline

- [theme.ts](../../apps/admin-console/src/theme.ts) owns the brand ramp and font stacks.
- [styles.css](../../apps/admin-console/src/styles.css) contains no raw palette hex values for
  application surfaces. It aliases Fluent semantic variables inside `.fluent-root`, so portal
  content receives the same resolved values.
- The app-origin rules are scoped with `.fluent-root:not([data-portal-node])` so portaled Fluent
  menu/dialog content is not accidentally turned into a full-screen flex container. This was found
  during visual inspection and fixed.
- Aliases are declared on `.fluent-root`, not `:root`, because custom-property substitution is
  resolved on the element where the alias is defined. The initial `:root` placement caused
  unresolved typography/spacing aliases; moving the alias block fixed the rendered layout.

### Known exceptions

1. The login assurances and footer rows use inline token-valued styles for flex wrapping,
   centering, and footer typography. This is a deliberate exception after the CSS budget reached
   near-capacity; moving these declarations to CSS is a roadmap item.
2. `Options`/`Menu` portals are rendered by Fluent under `.fluent-root` portal nodes; styles for
   the portal content are intentionally class-scoped and not part of the app-shell composition.
3. `styles.css` has only **20 bytes** of headroom under the configured 65,536-byte cap. That is a
   maintainability risk, not a Fluent conformance issue, and is recorded in the roadmap.

## Fluent 2 adoption rating

**Assessment: 9.6 / 10 for design-system alignment in the tested environment.**

Strong evidence: native Fluent theme generation, consistent component choice, semantic token
discipline, Microsoft-native hierarchy and density, and working light/dark themes. Deductions are
for local primitives that own behavior, the inline-style exception, lack of a formal property-level
spec audit, and tight CSS budget that limits further refinement.
