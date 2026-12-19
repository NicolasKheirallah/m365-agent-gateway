# Admin console design system and audit set

This directory records the research, redesign, implementation rules, and verification evidence for
the Microsoft 365 Agent Gateway administration console. The redesign was implemented on
2026-12-19 in `apps/admin-console`, with screenshots regenerated from the built console.

## Current documents

| Document | Purpose |
|---|---|
| [DESIGN_VISION.md](DESIGN_VISION.md) | Product principles, audience, and the direction behind the redesign |
| [FIRST_PARTY_MICROSOFT_GUIDELINES.md](FIRST_PARTY_MICROSOFT_GUIDELINES.md) | How Microsoft and Fluent 2 guidance was researched and applied, including research limits |
| [FLUENT_2_COMPLIANCE.md](FLUENT_2_COMPLIANCE.md) | Component/token mapping, compliance claims, and honest gaps |
| [INFORMATION_ARCHITECTURE.md](INFORMATION_ARCHITECTURE.md) | Grouped navigation, task clusters, and preserved routes |
| [NAVIGATION_SPEC.md](NAVIGATION_SPEC.md) | Sidebar, topbar, mobile navigation, keyboard behavior, and command palette |
| [LAYOUT_SYSTEM.md](LAYOUT_SYSTEM.md) | Shell dimensions, grid, spacing, responsive breakpoints, and density |
| [COMPONENT_SYSTEM.md](COMPONENT_SYSTEM.md) | Fluent components, local primitives, and composition rules |
| [INTERACTION_PATTERNS.md](INTERACTION_PATTERNS.md) | Master-detail, dialogs, drawers, wizards, confirmation, validation, and feedback |
| [ACCESSIBILITY_REVIEW.md](ACCESSIBILITY_REVIEW.md) | WCAG 2.2 AA evidence, keyboard checks, and unverified accessibility work |
| [SCREEN_BY_SCREEN_AUDIT.md](SCREEN_BY_SCREEN_AUDIT.md) | Before/after assessment for every major surface |
| [UX_IMPROVEMENTS.md](UX_IMPROVEMENTS.md) | Implemented improvements, grouped by problem solved |
| [DESIGN_SCORECARD.md](DESIGN_SCORECARD.md) | Weighted design assessment, evidence, and confidence |
| [DESIGN_ROADMAP.md](DESIGN_ROADMAP.md) | Prioritized remaining design and engineering work |
| [DECISION_LOG.md](DECISION_LOG.md) | Dated design and implementation decisions with tradeoffs |

## Historical baseline documents

The following files were written before the redesign and are retained as a historical baseline, not
as current-state descriptions:

- [UX_AUDIT.md](UX_AUDIT.md)
- [DESIGN_IMPROVEMENTS.md](DESIGN_IMPROVEMENTS.md)
- [SCREEN_BY_SCREEN_REVIEW.md](SCREEN_BY_SCREEN_REVIEW.md)
- [FLUENT_2_REVIEW.md](FLUENT_2_REVIEW.md)

Each carries a supersession banner linking to the current replacement. The rebuilt screenshots in
[docs/screenshots](../screenshots/README.md) replace the pre-redesign captures.

## Verification snapshot

The official `node scripts/verify-ui.mjs` pipeline passed on 2026-12-19: strict TypeScript, 25 Vitest
tests, production Vite build, .NET Release build, 13 Playwright tests (workflows, axe scans, mobile,
and screenshot capture), 13 substantive PNGs, and asset budgets.

See [DESIGN_SCORECARD.md](DESIGN_SCORECARD.md) for exact sizes, the weighted assessment, and the
limits of that evidence. This set is a design review and engineering validation record, not a
certification or a live-tenant validation.
