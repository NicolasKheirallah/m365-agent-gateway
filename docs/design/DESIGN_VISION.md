# Design vision — Microsoft 365 Agent Gateway administration console

## Purpose

The console is the operator surface for a self-hosted gateway that binds Microsoft 365 agents to
connections, tools, policies, approvals, and an append-only audit chain. An administrator should be
able to answer four questions quickly:

1. Is the gateway healthy, and what is the provenance of the data on screen?
2. Who or what can call which Microsoft 365 capability, under which identity and policy?
3. What needs a human decision now?
4. What happened, and what evidence supports that claim?

The redesign replaces a generic six-KPI card wall and JSON-first administration experience with a
calm, Microsoft-native control plane. It does not add backend capability and does not hide the
gateway's synthetic or unverified states.

## Audience and context

- **Platform / identity administrators** who bind agents to connections and manage credential
  readiness without handling raw secrets in the browser.
- **Governance and security reviewers** who inspect policy scope, permission exposure, findings,
  and delegated sessions.
- **Operators responding to a request** who verify provenance, inspect audit events, and review an
  application approval against its exact canonical arguments.
- **Engineers evaluating the gateway** who need the synthetic, live-unverified, and not-implemented
  boundaries stated next to the data they describe.

The console is an enterprise control plane, not a marketing dashboard. The dominant task is
high-consequence review, so visual hierarchy favors status, identity, scope, and evidence over
decorative metrics.

## Design direction

### 1. Calm, first-party Microsoft surfaces

The visual language uses Fluent UI React v9 with a cold-blue Fluent brand ramp and
`createLightTheme` / `createDarkTheme`. The shell uses a compact 240 px navigation rail, a 56 px
topbar, quiet neutral surfaces, thin strokes, restrained shadows, and Segoe UI Variable / Segoe UI
typography with Cascadia Mono for identifiers. The result should feel at home beside Microsoft 365
administration surfaces rather than like a themed generic dashboard.

### 2. Action before instrumentation

Overview leads with a health strip, then the small number of metrics an operator can act on, then
provider provenance, usage limits, recent activity, and denials. Each panel names its source and
boundary. Repeated full-width promotional banners are replaced by one concise provenance line and
contextual notes where a decision needs them.

### 3. One place for list, context, and action

Managed objects use master-detail workspaces and contextual inspectors:

- Agents: sortable registry table with row menus and an overlay detail drawer.
- Connections: configured connection list plus a detail pane with readiness and test actions.
- Tools: catalog explorer with Contract, Schemas, and Test arguments tabs.
- Policies: versioned list plus a Policy Studio with Builder, Simulation, History, and JSON.
- Approvals: pending queue with decrypted arguments, identity/binding facts, and decisions.

Complex creation is progressive: a six-step agent wizard separates identity, client, connection,
access, policy, and review. Policy authoring starts from a structured builder, keeps raw JSON as an
explicit advanced mode, and lets operators run a side-effect-free simulation against the saved
policy.

### 4. Trust is a visible design material

The console repeats provenance at the point of use: synthetic data labels, local-throughput cost
boundaries, unverified credential status, exact approval binding, audit chain hashes, and the
Diagnostics matrix of what was actually exercised. Security copy explicitly says this console
complements rather than replaces Microsoft Entra and tenant security reviews. No UI treatment
should imply a live Microsoft Graph call, a tenant consent grant, or a signed/WORM audit export
where the gateway has not established one.

### 5. Inclusive and predictable interaction

The redesign targets WCAG 2.2 AA with Fluent components, keyboard-operable navigation, skip link,
visible focus, roving-tabindex tabs, labelled scrollable tables, logical dialog focus management,
mobile off-canvas navigation, reduced-motion support, and forced-colors CSS. Automated axe scans
and targeted keyboard E2E checks are part of the verification pipeline; manual assistive-technology
testing remains a roadmap item.

## Scope and non-goals

**In scope:** information architecture, shell, typography and tokens, all console pages, local
primitives, interaction patterns, responsive behavior, accessibility, tests, screenshots, and design
documentation.

**Out of scope for this work:** backend API contracts, policy-engine semantics, Microsoft Graph
integration, live tenant consent, signing or WORM storage, deployment topology, and new product
features. The console continues to show the gateway's own runtime evidence, including synthetic
demo mode.

## Success measures

Design quality is reviewed across ten weighted dimensions in
[DESIGN_SCORECARD.md](DESIGN_SCORECARD.md). The assessment requires every dimension at or above 9.0
and the weighted overall at or above 9.5. The 2026-12-19 review scores all dimensions from 9.1 to
9.7 with a weighted overall of 9.52. That number is an evidence-anchored design judgment, not a
substitute for manual accessibility testing, cross-browser testing, or administrator usability
research.

## Evidence anchors

- [Overview, light](../screenshots/01-overview-light.png)
- [Policy Studio builder, light](../screenshots/04-policy-studio-light.png)
- [Approval review, light](../screenshots/05-approvals-light.png)
- [Overview, dark](../screenshots/09-overview-dark.png)
- [Simulation result, dark](../screenshots/10-policy-simulation-dark.png)
- [Overview, mobile](../screenshots/11-overview-mobile.png)
- [Navigation drawer, mobile](../screenshots/12-navigation-mobile.png)
- [Underlying tokens](../../apps/admin-console/src/theme.ts) and
  [composition CSS](../../apps/admin-console/src/styles.css)
