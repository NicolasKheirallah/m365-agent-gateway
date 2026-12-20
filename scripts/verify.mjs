#!/usr/bin/env node
/**
 * Unified repository verification entrypoint (AGW-OSS-005).
 * Runs the individual verification scripts in sequence or a selected subset via --suite.
 *
 * Usage:
 *   node scripts/verify.mjs                     # runs fast offline suites (docs, deploy, research, sbom, scorecard)
 *   node scripts/verify.mjs --suite docs,deploy
 *   node scripts/verify.mjs --all               # includes policies, ui, and hygiene
 */
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import process from 'node:process';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SUITES = {
  docs: 'scripts/verify-docs.mjs',
  deploy: 'scripts/verify-deploy.mjs',
  research: 'scripts/verify-research.mjs',
  sbom: 'scripts/verify-sbom.mjs',
  scorecard: 'scripts/verify-scorecard.mjs',
  policies: 'scripts/verify-policies.mjs',
  ui: 'scripts/verify-ui.mjs',
  hygiene: 'scripts/verify-hygiene.mjs',
};

const args = process.argv.slice(2);
const suiteFlagIdx = args.indexOf('--suite');
let selected;
if (args.includes('--all')) {
  selected = Object.keys(SUITES);
} else if (suiteFlagIdx >= 0 && args[suiteFlagIdx + 1]) {
  selected = args[suiteFlagIdx + 1].split(',').map((s) => s.trim()).filter(Boolean);
} else {
  selected = ['docs', 'deploy', 'research', 'sbom', 'scorecard'];
}

for (const name of selected) {
  const script = SUITES[name];
  if (!script) {
    console.error(`Unknown suite '${name}'. Available: ${Object.keys(SUITES).join(', ')}`);
    process.exit(1);
  }
  console.log(`\n=== [${name}] ${script} ===`);
  const res = spawnSync(process.execPath, [path.join(root, script)], { cwd: root, stdio: 'inherit' });
  if (res.status !== 0) {
    console.error(`\nSuite '${name}' failed with exit code ${res.status}.`);
    process.exit(res.status ?? 1);
  }
}

console.log(`\nAll requested verification suites passed: ${selected.join(', ')}`);
