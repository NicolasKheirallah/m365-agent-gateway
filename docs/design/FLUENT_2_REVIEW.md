# Fluent 2 compliance review

> **Historical baseline — superseded 2026-12-19.** This was the pre-redesign Fluent 2 gap review. Current alignment, evidence, and limitations are documented in [FLUENT_2_COMPLIANCE.md](FLUENT_2_COMPLIANCE.md) and [FIRST_PARTY_MICROSOFT_GUIDELINES.md](FIRST_PARTY_MICROSOFT_GUIDELINES.md).

**Date:** 2026-12-19. Scope: `apps/admin-console` (React 19, `@fluentui/react-components` v9).
Counts are from `grep` over `src/` on this date.

## Summary

| Area | Status | Evidence | Target |
|---|---|---|---|
| Component library | Fluent v9 components used for controls (Button, Dialog, Dropdown, MessageBar, Badge, Switch, Textarea, OverlayDrawer) | Page imports | Keep |
| Styling approach | **Mostly global CSS**: ~11 `makeStyles`/`tokens` uses vs 652 `className` uses; `styles.css` 3,169 lines | `src/styles.css` | Griffel `makeStyles` with Fluent tokens (AGW-UX-001) |
| Colour | Literal hex values (`#0f6cbd` ×6, `#b10e1c` ×6, others) | `styles.css` | Only `tokens.color*` aliases; no hex outside the theme |
| Theming | Light and dark via `FluentProvider` with web themes | `main.tsx`/`App.tsx` | Add `teamsHighContrastTheme`-equivalent behaviour via forced-colours (AGW-UX-002) |
| Typography | Mix of Fluent `Text`/`Title` and CSS font sizes | Source | Fluent type ramp only (`Title2` page, `Subtitle1` section, `Body1` text, `Caption1` meta) |
| Spacing | CSS pixel values | `styles.css` | `tokens.spacingHorizontal*/Vertical*` |
| Data display | 10 raw `<table>` | Pages | `Table`/`DataGrid` with `TableCellLayout`, sortable headers, column sizing (AGW-UX-003) |
| Loading | 4 `Spinner`, no `Skeleton` | Pages | `Skeleton` matching final layout (AGW-UX-007) |
| Empty / error | Custom `Feedback.tsx` + `MessageBar` | Components | Keep `Feedback.tsx`; standardise copy and actions |
| Icons | `@fluentui/react-icons` regular/filled | Pages | Keep; use `bundleIcon` for selected states |
| Motion | Minimal; 1 reduced-motion query | CSS | Fluent motion tokens (`durationNormal`, `curveEasyEase`) and global reduced-motion |
| Focus | Fluent default focus rings on components; custom elements unverified | — | `createFocusOutlineStyle` on custom interactive elements |
| Density | Comfortable only | — | Compact density toggle for tables (Fluent `size="small"`) |

## Specific deviations

1. **Shell built from CSS, not Fluent `Nav`.** The navigation rail is a custom list; the rail
   background stops part way down long pages (screenshots 02, 05). Use Fluent `NavDrawer` (exported by the installed `@fluentui/react-components` 9.75.3) inline, full height, with `NavCategory` for groups. Fixes AGW-UX-004.
2. **Pills and chips are styled spans.** Permission chips on Agents use monospace spans; use
   `Tag` (`appearance="outline"`, `size="small"`) or `InteractionTag` when removable.
3. **Info banners as layout.** Pages open with one or more `MessageBar intent="info"`. Fluent
   guidance reserves `MessageBar` for status that needs attention; move static explanation to an
   `InfoLabel` next to the page title or a collapsible "About this page" (AGW-UX-006).
4. **Detail panes as cards inside cards.** Approvals and Policies nest bordered regions three
   deep. Use one surface per pane (`tokens.colorNeutralBackground1`) and `Divider` between sections.
5. **Overview KPI cards.** Six equal cards compete; Fluent dashboards favour a few cards that show
   concrete actions, plus lists (AGW-UX-005).
6. **Monospace GUIDs as primary labels.** Show the friendly name with the ID as `Caption1` and a
   copy button (`Button appearance="transparent" icon={<Copy16Regular/>}`), never only the GUID.

## Forced colours (AGW-UX-002)

Required because the gateway’s audience is Windows administrators. Rules:

- Do not convey state only through background colour (badges, selected rows, chips).
- Under `@media (forced-colors: active)`: borders on badges and selected rows use `Highlight`/
  `CanvasText`; icons use `currentColor`; focus outlines use `Highlight`.
- Test with Windows High Contrast (Aquatic, Desert) and Playwright `forcedColors: 'active'`
  screenshots for each page.

## Migration plan (AGW-UX-001)

1. Add a lint rule (stylelint `color-no-hex`) that fails on new hex values outside `theme.ts`.
2. Move shell, page header and tables to `makeStyles` first (most reused).
3. Convert page by page, deleting CSS as you go; track `styles.css` line count in CI and require it
   to fall.
4. Visual regression via Playwright screenshots in light, dark and forced colours.

Expected effort L (2–4 weeks) for one front-end developer; can run alongside feature work if each
page is converted when it is next touched.
