# Design and engineering roadmap

## Operating constraints

The current emitted bundle leaves **20 bytes** in the CSS budget and **3,287 bytes** in the total
JavaScript budget. No new visual feature should be merged without first increasing headroom or
removing equivalent weight. Budget work should be intentional and reviewed; this roadmap does not
silently relax the limits.

## P0 — protect the baseline and close verification gaps

### 1. Add browser and visual regression coverage

- Run the Playwright workflows and axe scans in WebKit and Firefox in addition to Chrome.
- Capture per-surface screenshots for visual diffing (light, dark, narrow) rather than only
  human-reviewed documentation images.
- Include opened dialog, drawer, menu, validation, and empty/error states in visual snapshots.

**Done when:** CI executes the core workflows on all three engines and fails on meaningful visual
or accessibility regressions.

### 2. Manual accessibility validation

- Run NVDA and VoiceOver sessions through navigation, wizard completion, approval decisions,
  policy save, tool validation, and delegated-session revocation.
- Test Windows High Contrast/forced-colors and 200% zoom/reflow.
- Measure interactive target sizes; increase small icon-button hit areas where needed.
- Record findings with assistive-technology version, browser, and pass/fail notes.

**Done when:** the accessibility review contains dated manual results and fixed defects, not just
automated coverage.

### 3. Create CSS and chunk headroom

- Audit the 4,464-line stylesheet for duplicated/residual rules and split/scope styles where it
  does not increase total bytes.
- Move the login footer inline styles into the stylesheet after freeing space, if measured
  cleanup makes it possible.
- Investigate the >500 kB shared chunk: ensure page/vendor splits are intentional, tree-shake
  icon/component imports, and record before/after emitted bytes and gzip.
- Propose an explicit budget revision if design needs exceed 64 KiB CSS/950 KiB JS rather than
  hiding growth in inline styles or lazy chunks.

**Done when:** at least a few KiB of CSS headroom is available without breaking the grayscale,
themes, or tests, and Vite's large-chunk advisory is resolved or documented with a measured split.

## P1 — responsive and interaction depth

### 4. Adaptive narrow-screen data tables

- At ≤ 720 px, collapse secondary table columns into a compact priority set with a row
  disclosure/expanded detail, or provide a semantically equivalent list layout.
- Start with Agents (identity/status), Security permission exposure, and Diagnostics matrix.
- Preserve headers and associations; do not simply hide columns without an equivalent path.

**Done when:** those screens are usable at 390 px without horizontal table scrolling and pass
keyboard and axe checks.

### 5. Rich policy authoring improvements

- Version comparison for History (textual diff of rules/scope/bindings).
- Clearer separation of guidance from data in long rule cards; only if it does not compromise
  the structured single-screen workflow.
- Add explicit unsaved-change confirmation when switching policies, tabs, or routes with a dirty
  Builder/JSON draft.
- Consider a rule testing matrix against the current catalog, using saved-policy simulation
  semantics only.

**Done when:** dirty-state navigation is protected and policy reviewers can compare versions
without manually opening two JSON documents.

### 6. Help and onboarding polish

- Validate Help and account menus with the same axe/keyboard/visual-state coverage as pages.
- Add context-sensitive links from empty states to the relevant documentation.
- Review command palette result ordering/highlighting with representative command sets.

## P2 — evidence-led product research

### 7. Administrator usability study

- Recruit platform/identity administrators and security reviewers.
- Test representative tasks: find an agent's effective permissions, create an approval-gated
  policy, review why a call was denied, revoke a delegated session, and explain whether a dataset
  is live or synthetic.
- Measure task success, time, critical errors, and confidence; include disabled participants and
  assistive-technology users.

**Done when:** findings are recorded and prioritized separately from this self-assessment.

### 8. Content comprehension and trust study

- Verify whether `Synthetic demo data`, `Not configured`, `Live unverified`, `Reference live
  validated`, and cost disclaimer treatments are understood as intended.
- Test long Diagnostics evidence copy and exposure summaries for comprehension.
- Review terminology with Microsoft 365/identity practitioners; avoid drift from product terms.

### 9. Real-environment validation is out of scope here

The console shows the gateway's synthetic preview data. The maintainer validation held in
[LIVE_VALIDATION.md](../LIVE_VALIDATION.md) and the repository
[QUALITY_SCORECARD.md](../../QUALITY_SCORECARD.md) distinguish what was exercised in other
environments. Do not present this design scorecard as live Microsoft Graph, tenant-consent, or
production deployment validation.

## Suggested sequencing and effort

| Order | Item | Relative effort | Primary payoff |
|---|---|---|---|
| 1 | Browser matrix + visual snapshots | Medium | Prevent regressions and confirm cross-browser behavior |
| 2 | Manual accessibility validation | Medium | Closes the largest confidence gap |
| 3 | CSS/chunk reduction and budget decision | Medium | Restores ability to evolve safely |
| 4 | Mobile table treatment | Medium-high | Raises real small-screen usability |
| 5 | Dirty-state guard and version compare | Medium | Improves policy authoring safety |
| 6 | Usability + comprehension studies | High | Validates the design with real operators |

## Explicit non-goals for immediate follow-up

- No new charting library or decorative animation.
- No backend API or policy-engine semantic changes disguised as design work.
- No claim of WORM/legal archive, billing metering, or live tenant verification until the gateway
  provides those capabilities and they are validated on their own merits.
