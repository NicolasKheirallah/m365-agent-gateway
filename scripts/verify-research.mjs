#!/usr/bin/env node
import { existsSync, statSync } from 'node:fs';
import path from 'node:path';
import { assert, fail, root } from './lib/common.mjs';

// G0.2: all nine Phase 0 research deliverables exist, cite primary sources, and classify status.
const deliverables = [
  ['docs/research/AUTHENTICATION_MODELS.md', ['On-Behalf-Of', 'Entra'], 'identity modes'],
  ['docs/research/MICROSOFT_PERMISSIONS.md', ['Calendars.ReadBasic', 'Files.Read', 'Sites.Read.All'], 'Graph/Work IQ permissions'],
  ['docs/research/API_CAPABILITIES.md', ['Work IQ', 'Graph'], 'API capability inventory'],
  ['docs/research/WORK_IQ_LIMITATIONS.md', ['Work IQ'], 'Work IQ limitations'],
  ['docs/research/MCP_SECURITY.md', ['2026-07-28', 'OAuth'], 'MCP security baseline'],
  ['docs/research/EXISTING_SOLUTIONS.md', ['Agent 365', 'gateway'], 'build-vs-adopt landscape'],
  ['docs/research/LICENSING_AND_COST.md', ['License', 'JsonSchema.Net'], 'dependency licenses and cost'],
  ['docs/research/THREAT_MODEL.md', ['Threat', 'Entra'], 'prospective threat model'],
  ['docs/research/TECHNICAL_FEASIBILITY.md', ['Feasibility', 'OBO'], 'technical feasibility'],
];

const issues = [];
const summary = [];
for (const [file, requiredTerms, label] of deliverables) {
  const full = path.join(root, file);
  if (!existsSync(full)) {
    issues.push(`${file}: missing research deliverable`);
    continue;
  }
  const text = (await import('node:fs')).readFileSync(full, 'utf8');
  const bytes = statSync(full).size;
  if (bytes < 5000) issues.push(`${file}: is only ${bytes} bytes (expected substantive research)`);
  if (!text.includes('2026-12-18')) issues.push(`${file}: missing research/access date 2026-12-18`);
  const urls = new Set(text.match(/https?:\/\/[^\s)\]>"']+/g) ?? []);
  if (urls.size < 5) issues.push(`${file}: only ${urls.size} unique source URLs`);
  for (const term of requiredTerms) {
    if (!text.toLowerCase().includes(term.toLowerCase())) issues.push(`${file}: expected subject term "${term}"`);
  }
  if (!/(unverified|not verified|not tested|not established|remaining unknown|limitations?|tenant-dependent|preview)/i.test(text)) {
    issues.push(`${file}: no explicit verification status or limitation classification`);
  }
  if (!/(status|classified|label)/i.test(text)) {
    issues.push(`${file}: no status taxonomy/classification`);
  }
  summary.push(`  ✓ ${file} (${label}; ${bytes.toLocaleString()} bytes, ${urls.size} source URLs)`);
}

// The research index should make the nine deliverables discoverable.
if (existsSync(path.join(root, 'docs/research/README.md'))) {
  const index = (await import('node:fs')).readFileSync(path.join(root, 'docs/research/README.md'), 'utf8');
  for (const [file] of deliverables) {
    const base = path.basename(file);
    if (!index.includes(base)) issues.push(`docs/research/README.md: does not link ${base}`);
  }
} else {
  issues.push('docs/research/README.md: missing research index');
}

if (issues.length > 0) {
  console.error('Research verification failed:');
  for (const issue of issues) console.error(`  ✗ ${issue}`);
  fail(`${issues.length} research deliverable check(s) failed`);
}

console.log('Research deliverables:');
console.log(summary.join('\n'));
console.log(`\nVerified ${deliverables.length} research briefs with primary-source citations and explicit status classifications.`);
console.log('research verification passed');
