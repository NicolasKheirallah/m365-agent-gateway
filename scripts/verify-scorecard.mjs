#!/usr/bin/env node
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { assert, fail, filesIn, read, root, walkFiles } from './lib/common.mjs';
import { labelledCountsAgree } from './lib/doc-assertions.mjs';

// G2.1: the scorecard is present, substantive, honest about readiness, tied to actual artifacts,
// and records critical self-review fixes plus gaps. It does not replace executing other gates.
const text = read('QUALITY_SCORECARD.md');
const issues = [];
const require = (condition, message) => {
  if (!condition) issues.push(message);
};

require(/Date:\*\*\s*2026-12-19/.test(text), 'Scorecard must be dated 2026-12-19');
require(/not production-ready/i.test(text), 'Scorecard must state the project is not production-ready');
require(/NOT\s+production-ready/i.test(text), 'Scorecard must prominently carry NOT production-ready');
require(/unverified/i.test(text) && /Not run \/ unverified/i.test(text), 'Scorecard must record unverified/not-run areas');

// Parse area score rows: | Area | Score | Evidence | Gaps |
const areaRows = [];
for (const line of text.split('\n')) {
  const match = line.match(/^\|\s*(\d+)\.\s*(.+?)\s*\|\s*([0-9]+(?:\.[0-9]+)?)\s*\/\s*10\s*\|(.*?)\|(.*?)\|\s*$/);
  if (!match) continue;
  areaRows.push({
    number: Number(match[1]),
    area: match[2].trim(),
    score: Number(match[3]),
    evidence: match[4].trim(),
    gaps: match[5].trim(),
  });
}
require(areaRows.length === 11, `Expected 11 scored area rows, parsed ${areaRows.length}`);
for (const row of areaRows) {
  require(row.score >= 0 && row.score <= 10, `Area ${row.number} score out of range: ${row.score}`);
  require(row.evidence.length >= 40, `Area ${row.number} has insufficient evidence text`);
  require(row.gaps.length >= 35, `Area ${row.number} has insufficient gaps/residual-risk text`);
}
const byNumber = new Map(areaRows.map((row) => [row.number, row]));
for (let i = 1; i <= 11; i += 1) require(byNumber.has(i), `Missing scored area ${i}`);
if (areaRows.length === 11) {
  const offline = areaRows.filter((row) => row.number >= 1 && row.number <= 8).reduce((sum, row) => sum + row.score, 0) / 8;
  const offlineRounded = Math.floor(offline * 10 + 0.5) / 10;
  require(text.includes(`**${offlineRounded.toFixed(1)} / 10**`), `Offline slice score summary does not match mean of areas 1-8 (${offlineRounded.toFixed(1)})`);
  require(byNumber.get(3)?.score < 9 && /offline/i.test(byNumber.get(3)?.area ?? ''), 'Identity area must be labelled offline and not over-scored');
  require(byNumber.get(9)?.score <= 4, 'Deployment score must reflect static-only runtime gaps');
  require(byNumber.get(10)?.score <= 5, 'Security assurance score must reflect missing independent review');
  require(/not (run|executed here)/i.test(byNumber.get(9)?.gaps ?? ''), 'Deployment gaps must explicitly say runtime assets were not run/executed here');
}
const liveMatch = text.match(/Live Microsoft integration\s*\|\s*\*\*([0-9.]+) \/ 10\*\*/);
const prodMatch = text.match(/Production readiness\s*\|\s*\*\*([0-9.]+) \/ 10\*\*/);
require(Boolean(liveMatch) && Number(liveMatch?.[1]) <= 3, 'Live integration readiness must be scored low (<=3.0) and explicit');
require(Boolean(prodMatch) && Number(prodMatch?.[1]) <= 3, 'Production readiness must be scored low (<=3.0) and explicit');

// Evidence table must cite observed checks, with counts matching actual artifacts.
for (const token of ['147 passed', '25 passed', '13 passed', '3 passed', '16/16 Rego PASS', '0 violations on 6 surfaces', '27 shared parity cases', '105 Security tests', '8 Mode A tests', '11 MCP tests', '274 checks passed']) {
  require(text.includes(token), `Evidence table missing observed check: ${token}`);
}
const researchCount = filesIn('docs/research').filter((name) => name.endsWith('.md') && name !== 'README.md').length;
const adrCount = filesIn('docs/adr').filter((name) => /^00\d\d-.*\.md$/.test(name)).length;
const screenshotCount = filesIn('docs/screenshots').filter((name) => name.endsWith('.png')).length;
require(researchCount === 9, `Expected 9 research briefs, found ${researchCount}`);
require(adrCount >= 10, `Expected at least 10 ADRs, found ${adrCount}`);
require(screenshotCount >= 13, `Expected at least 13 screenshots, found ${screenshotCount}`);
// AGW-OSS-005: each labelled count is read as a number and compared with the artifact count (every occurrence must agree).
require(labelledCountsAgree(text, /\*\*(\d+)\/(\d+)\*\* briefs/g, researchCount, [1, 2]), `Scorecard research evidence count differs from actual (${researchCount})`);
require(labelledCountsAgree(text, /\*\*(\d+) PNGs\*\*/g, screenshotCount, [1]), `Scorecard screenshot evidence count differs from actual (${screenshotCount})`);
require(labelledCountsAgree(text, /\b(\d+) ADRs\b/g, adrCount, [1]), `Scorecard ADR count differs from actual (${adrCount})`);

// Critical self-review and gaps must be recorded with the key findings.
const fixes = [
  'OPA parity could diverge',
  'ApprovalExpiryWorker',
  'indeterminate',
  'Production onboarding required enabling',
  'Client disconnect during an approved write',
  'Schema was created by `EnsureCreated`',
  'In-memory readiness catch',
  'Compose/Helm could misconfigure',
  'OPA/Helm bootstrap downloads',
  'Published MCP output schema wrapped tool data',
  'Mode A was a fail-closed placeholder',
  'Fluent `FluentProvider`',
  'Tool explorer argument reset',
  'Policy history reversed',
  'IProviderRegistry',
];
for (const phrase of fixes) require(text.includes(phrase), `Critical-review ledger missing fix: ${phrase}`);
for (const gap of ['Live Microsoft validation', 'Runtime validation', 'Security assurance', 'Durability/scale', 'Operability', 'Delegated OAuth']) {
  require(text.includes(gap), `Highest-priority gaps missing: ${gap}`);
}
require(/## Critical-review findings addressed/.test(text) && /## Highest-priority gaps before production/.test(text), 'Scorecard missing required review or gaps sections');

// Every relative Markdown link in the scorecard resolves.
let linkCount = 0;
for (const match of text.matchAll(/!?\[[^\]]*\]\(([^)\n]+)\)/g)) {
  const raw = match[1].trim();
  if (/^[a-z][a-z0-9+.-]*:/i.test(raw) || raw.startsWith('#') || raw.startsWith('<')) continue;
  const target = raw.replace(/\s+["'][^"']*["']\s*$/, '').split('#')[0];
  if (!target) continue;
  linkCount += 1;
  const resolved = path.resolve(root, target);
  require(existsSync(resolved), `Scorecard link does not resolve: ${raw}`);
}
require(linkCount >= 8, 'Scorecard should link its evidence (relative links)');

const gates = read('GATES.md');
require(gates.includes('Abandonments / explicit non-claims'), 'GATES.md missing explicit non-claims section');
require(/Live Microsoft.*unverified|unverified.*Live Microsoft/i.test(gates), 'GATES.md must keep live Microsoft validation explicitly unverified');

if (issues.length > 0) {
  console.error('Scorecard verification failed:');
  for (const issue of issues) console.error(`  ✗ ${issue}`);
  fail(`${issues.length} scorecard issue(s)`);
}

console.log(`Area rows: ${areaRows.length} scored, each with evidence and gaps`);
console.log(`Readiness: offline slice mean ${((areaRows.filter((r) => r.number <= 8).reduce((s, r) => s + r.score, 0) / 8)).toFixed(1)}/10; live ${liveMatch?.[1]}/10; production ${prodMatch?.[1]}/10 (NOT production-ready)`);
console.log(`Artifacts: ${researchCount} research briefs, ${adrCount} ADRs, ${screenshotCount} screenshots; ${fixes.length} critical fix markers; ${linkCount} relative links resolved`);
console.log('\nscorecard verification passed');
