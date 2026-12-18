# ADR 0007: Fluent UI React v9 admin console with labelled evidence states

**Status:** Accepted for alpha.

## Context

The primary operator is a Microsoft 365 administrator. The console must make synthetic versus live
data, pending approvals, policy decisions, and what was actually verified obvious, instead of
presenting a generic dashboard that obscures gaps.

## Decision

Build a Vite + React 19 + TypeScript admin console under `apps/admin-console` using
`@fluentui/react-components` and `@fluentui/react-icons`. It is served from `/admin/` by the gateway
and uses the read-only admin API. It includes Overview, Agents, Connections, Tools, Policies
(document, simulation, history), Approvals, Activity, Security, Diagnostics, and Settings.

Accessibility and responsiveness are acceptance criteria: labelled controls, keyboard-accessible
scrollable tables and command palette, Fluent light/dark themes, reduced-motion handling, a mobile
off-canvas navigation, and no horizontal page overflow. Automated Axe checks with WCAG A/AA tags
run in the Playwright suite. Screenshots in [docs/screenshots](../screenshots/README.md) come from
the built console against the isolated E2E gateway.

## Consequences

- The initial bundle is split by lazy-loaded page routes; Fluent UI remains the main chunk.
- Automated Axe checks are not a full manual WCAG audit; keyboard and screen-reader verification on
  additional browsers and locales remains future work.
- On narrow screens, data tables are horizontally scrollable inside labelled regions rather than
  fully card-adapted.
