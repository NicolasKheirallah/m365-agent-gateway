// Generates table-heavy planning docs from inventory.mjs plus handwritten templates.
// Edit inventory.mjs or a *.tpl.md template, then run: node scripts/inventory/generate.mjs
// Writes docs/product/FEATURE_INVENTORY.md, docs/product/MOSCOW_PRIORITIZATION.md,
// docs/planning/ESTIMATES.md and docs/planning/QUICK_WINS.md. Do not edit those four by hand.
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ITEMS, DOMAINS, STATUS, MILESTONES } from './inventory.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const repo = process.argv[2] ?? path.resolve(here, "..", "..");

const EFF_SCORE = { XS: 10, S: 8, M: 6, L: 4, XL: 2 };
const EFF_DAYS = { XS: 0.5, S: 2, M: 7, L: 15, XL: 30 };
const W = { sec: 0.25, user: 0.20, strat: 0.15, feas: 0.15, rel: 0.10, diff: 0.10, eff: 0.05 };

const items = ITEMS.map(([id, name, status, moscow, effort, s, milestone, deps, evidence, rationale]) => {
  const [sec, user, strat, feas, rel, diff] = s;
  const eff = EFF_SCORE[effort];
  const score = Math.round(10 * (W.sec * sec + W.user * user + W.strat * strat + W.feas * feas + W.rel * rel + W.diff * diff + W.eff * eff));
  const domain = id.split('-')[1];
  if (!DOMAINS[domain]) throw new Error(`bad domain ${id}`);
  if (!STATUS[status]) throw new Error(`bad status ${id}`);
  if (!MILESTONES[milestone]) throw new Error(`bad milestone ${id}`);
  return { id, name, status, moscow, effort, sec, user, strat, feas, rel, diff, eff, score, milestone, deps, evidence, rationale, domain };
});

const ids = new Set(items.map((i) => i.id));
if (ids.size !== items.length) throw new Error('duplicate ids');
for (const i of items) for (const d of i.deps.split(',').map((x) => x.trim()).filter(Boolean)) {
  if (!ids.has(d)) throw new Error(`${i.id} depends on unknown ${d}`);
}

const esc = (t) => String(t).replace(/\|/g, '\\|');
const statusLabel = (s) => `${s} · ${STATUS[s]}`;
const ms = (m) => (m === 'Shipped' || m === 'Never' ? MILESTONES[m] : `${m} (${MILESTONES[m]})`);
const byScore = (a, b) => b.score - a.score || a.id.localeCompare(b.id);

function table(rows, cols) {
  const head = `| ${cols.map((c) => c[0]).join(' | ')} |\n|${cols.map((c) => (c[2] === 'r' ? '---:' : '---')).join('|')}|\n`;
  return head + rows.map((r) => `| ${cols.map((c) => esc(c[1](r))).join(' | ')} |`).join('\n') + '\n';
}

const link = (r) => `[${r.id}](FEATURE_INVENTORY.md#${r.id.toLowerCase()})`;

// ---------- FEATURE_INVENTORY ----------
const counts = {};
for (const i of items) {
  counts[i.domain] ??= { total: 0 };
  counts[i.domain].total++;
  counts[i.domain][i.status] = (counts[i.domain][i.status] ?? 0) + 1;
}
const statusKeys = Object.keys(STATUS);
let summary = `| Domain | Items | ${statusKeys.join(' | ')} |\n|---|---:|${statusKeys.map(() => '---:').join('|')}|\n`;
for (const [d, label] of Object.entries(DOMAINS)) {
  const c = counts[d] ?? { total: 0 };
  summary += `| ${label} | ${c.total} | ${statusKeys.map((k) => c[k] ?? 0).join(' | ')} |\n`;
}
const totals = statusKeys.map((k) => items.filter((i) => i.status === k).length);
summary += `| **Total** | **${items.length}** | ${totals.map((t) => `**${t}**`).join(' | ')} |\n`;

let domainTables = '';
for (const [d, label] of Object.entries(DOMAINS)) {
  const rows = items.filter((i) => i.domain === d);
  domainTables += `\n### ${label}\n\n`;
  domainTables += `| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |\n|---|---|---|---|---|---:|---|---|---|---|\n`;
  domainTables += rows.map((r) => `| <a id="${r.id.toLowerCase()}"></a>${r.id} | ${esc(r.name)} | ${r.status} | ${r.moscow} | ${r.effort} | ${r.score} | ${r.milestone} | ${esc(r.deps || '—')} | ${esc(r.evidence)} | ${esc(r.rationale)} |`).join('\n') + '\n';
}

// ---------- MoSCoW tables ----------
const cols = [
  ['ID', link], ['Feature', (r) => r.name], ['Status', (r) => r.status], ['Effort', (r) => r.effort],
  ['Score', (r) => r.score, 'r'], ['Milestone', (r) => r.milestone], ['Depends on', (r) => r.deps || '—'], ['Rationale', (r) => r.rationale],
];
const mustT = table(items.filter((i) => i.moscow === 'Must').sort(byScore), cols);
const shouldT = table(items.filter((i) => i.moscow === 'Should').sort(byScore), cols);
const couldT = table(items.filter((i) => i.moscow === 'Could').sort(byScore), cols);
const wontT = table(items.filter((i) => i.moscow === 'Wont').sort((a, b) => a.id.localeCompare(b.id)), [
  ['ID', link], ['Feature', (r) => r.name], ['Why not now', (r) => r.rationale], ['Revisit when', (r) => (r.id.startsWith('AGW-WONT-005') ? 'Argument constraints and two-approver rules are in production use' : r.id === 'AGW-ADM-008' ? 'Never: keep configuration in code' : 'A concrete user need and a safe design are documented in DECISION_LOG.md')],
]);
const doneT = table(items.filter((i) => i.moscow === 'Done').sort((a, b) => a.id.localeCompare(b.id)), [
  ['ID', link], ['Capability', (r) => r.name], ['Status', (r) => statusLabel(r.status)], ['Evidence', (r) => r.evidence],
]);

const moscowCounts = ['Must', 'Should', 'Could', 'Wont', 'Done'].map((m) => `${m === 'Wont' ? "Won't" : m === 'Done' ? 'Shipped baseline' : m}: ${items.filter((i) => i.moscow === m).length}`).join(' · ');

// ---------- Estimates ----------
const sumDays = (rows) => rows.reduce((a, r) => a + EFF_DAYS[r.effort], 0);
const msKeys = ['M1', 'M2', 'M3', 'M4', 'M5', 'M6', 'M7', 'M8', 'M9'];
// Discipline split per domain (research, backend, frontend, security, testing, docs, deployment) in percent.
const SPLIT = {
  FND: [5, 50, 5, 10, 20, 5, 5], AUTH: [15, 40, 5, 15, 20, 5, 0], AGT: [5, 40, 25, 5, 20, 5, 0], MCP: [15, 45, 0, 10, 25, 5, 0],
  TOOL: [10, 45, 5, 10, 25, 5, 0], GRAPH: [15, 45, 0, 5, 25, 10, 0], WIQ: [25, 40, 0, 10, 20, 5, 0], SPO: [15, 45, 0, 10, 25, 5, 0],
  TMO: [10, 45, 5, 10, 25, 5, 0], POL: [5, 45, 15, 10, 20, 5, 0], APR: [5, 40, 20, 10, 20, 5, 0], SEC: [10, 30, 5, 30, 15, 5, 5],
  OBS: [5, 45, 5, 10, 20, 5, 10], ADM: [10, 20, 45, 5, 15, 5, 0], UX: [10, 0, 65, 0, 20, 5, 0], OPS: [5, 15, 0, 10, 20, 15, 35],
  WONT: [0, 0, 0, 0, 0, 100, 0], PERF: [10, 45, 0, 0, 40, 5, 0], DX: [5, 35, 5, 0, 15, 30, 10], OSS: [0, 10, 0, 10, 10, 50, 20], INNO: [15, 35, 30, 5, 10, 5, 0],
};
const DISC = ['Research', 'Backend', 'Frontend', 'Security', 'Testing', 'Docs', 'Deployment'];
const planned = items.filter((i) => ['Must', 'Should', 'Could'].includes(i.moscow));
let estRows = `| Milestone | Must | Should | Could | Items | Must+Should days | All planned days | ${DISC.join(' | ')} |\n|---|---:|---:|---:|---:|---:|---:|${DISC.map(() => '---:').join('|')}|\n`;
let grand = { ms: 0, all: 0, disc: DISC.map(() => 0) };
for (const m of msKeys) {
  const rows = planned.filter((i) => i.milestone === m);
  const msDays = sumDays(rows.filter((r) => r.moscow !== 'Could'));
  const all = sumDays(rows);
  const disc = DISC.map((_, k) => rows.reduce((a, r) => a + EFF_DAYS[r.effort] * SPLIT[r.domain][k] / 100, 0));
  grand.ms += msDays; grand.all += all; disc.forEach((v, k) => (grand.disc[k] += v));
  estRows += `| ${m} ${MILESTONES[m]} | ${rows.filter((r) => r.moscow === 'Must').length} | ${rows.filter((r) => r.moscow === 'Should').length} | ${rows.filter((r) => r.moscow === 'Could').length} | ${rows.length} | ${msDays.toFixed(1)} | ${all.toFixed(1)} | ${disc.map((v) => v.toFixed(1)).join(' | ')} |\n`;
}
estRows += `| **Total** | | | | **${planned.length}** | **${grand.ms.toFixed(1)}** | **${grand.all.toFixed(1)}** | ${grand.disc.map((v) => `**${v.toFixed(1)}**`).join(' | ')} |\n`;

const estDetail = table(planned.sort((a, b) => a.milestone.localeCompare(b.milestone) || byScore(a, b)), [
  ['ID', (r) => `[${r.id}](../product/FEATURE_INVENTORY.md#${r.id.toLowerCase()})`], ['Feature', (r) => r.name], ['MoSCoW', (r) => r.moscow], ['Size', (r) => r.effort],
  ['Days (mid)', (r) => EFF_DAYS[r.effort], 'r'], ['Milestone', (r) => r.milestone],
]);
const mustShouldDays = grand.ms;
const allDays = grand.all;
// Scenario model, documented in the template.
const scen = (days) => ({
  solo: days / (0.75 * 21), // 75% focus, 21 working days a month
  // 55% of effort is implementation that coding agents accelerate (x0.6); 45% is research, review,
  // security analysis and live integration testing, which they do not shorten.
  agents: (days * 0.55 * 0.6 + days * 0.45) / (0.75 * 21),
  team: days / (3 * 0.7 * 21) * 1.15, // 3 devs, 70% focus, 15% coordination overhead
});
const sMS = scen(mustShouldDays);
const sAll = scen(allDays);
const mustOnly = sumDays(planned.filter((r) => r.moscow === 'Must'));
const sMust = scen(mustOnly);
const core = planned.filter((r) => r.moscow === 'Must' || (r.moscow === 'Should' && ['M1', 'M2', 'M3', 'M4'].includes(r.milestone)));
const coreDays = sumDays(core);
const sCore = scen(coreDays);

// ---------- Quick wins & top lists ----------
const quick = items.filter((i) => ['Must', 'Should', 'Could'].includes(i.moscow) && ['XS', 'S'].includes(i.effort) && i.score >= 60).sort(byScore);
const quickT = table(quick, [['ID', (r) => `[${r.id}](../product/FEATURE_INVENTORY.md#${r.id.toLowerCase()})`], ['Change', (r) => r.name], ['MoSCoW', (r) => r.moscow], ['Size', (r) => r.effort], ['Score', (r) => r.score, 'r'], ['Why it pays off', (r) => r.rationale]]);

const fill = (tpl, map) => tpl.replace(/\{\{([A-Z_]+)\}\}/g, (_, k) => {
  if (!(k in map)) throw new Error(`unknown placeholder ${k}`);
  return map[k];
});
const map = {
  INVENTORY_SUMMARY: summary, DOMAIN_TABLES: domainTables, ITEM_COUNT: String(items.length),
  MUST_TABLE: mustT, SHOULD_TABLE: shouldT, COULD_TABLE: couldT, WONT_TABLE: wontT, DONE_TABLE: doneT, MOSCOW_COUNTS: moscowCounts,
  EST_MILESTONES: estRows, EST_DETAIL: estDetail,
  MS_DAYS: mustShouldDays.toFixed(0), ALL_DAYS: allDays.toFixed(0), MUST_DAYS: mustOnly.toFixed(0),
  SOLO_MUST: sMust.solo.toFixed(1), AGENT_MUST: sMust.agents.toFixed(1), TEAM_MUST: sMust.team.toFixed(1),
  SOLO_MS: sMS.solo.toFixed(1), AGENT_MS: sMS.agents.toFixed(1), TEAM_MS: sMS.team.toFixed(1),
  SOLO_ALL: sAll.solo.toFixed(1), AGENT_ALL: sAll.agents.toFixed(1), TEAM_ALL: sAll.team.toFixed(1),
  QUICK_TABLE: quickT,
  CORE_DAYS: coreDays.toFixed(0), CORE_COUNT: String(core.length),
  SOLO_CORE: sCore.solo.toFixed(1), AGENT_CORE: sCore.agents.toFixed(1), TEAM_CORE: sCore.team.toFixed(1),
};
for (const [tplName, out] of [
  ['FEATURE_INVENTORY.tpl.md', 'docs/product/FEATURE_INVENTORY.md'],
  ['MOSCOW_PRIORITIZATION.tpl.md', 'docs/product/MOSCOW_PRIORITIZATION.md'],
  ['ESTIMATES.tpl.md', 'docs/planning/ESTIMATES.md'],
  ['QUICK_WINS.tpl.md', 'docs/planning/QUICK_WINS.md'],
]) {
  const tpl = readFileSync(path.join(here, tplName), 'utf8');
  const target = path.join(repo, out);
  mkdirSync(path.dirname(target), { recursive: true });
  writeFileSync(target, fill(tpl, map));
  console.log('wrote', out);
}
console.log(moscowCounts, '| items', items.length, '| M+S days', mustShouldDays, '| all', allDays, '| must', mustOnly);
console.log('top scores:', items.filter((i) => i.moscow !== 'Done' && i.moscow !== 'Wont').sort(byScore).slice(0, 25).map((i) => `${i.id}=${i.score}`).join(' '));
