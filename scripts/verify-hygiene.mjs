#!/usr/bin/env node
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { assert, fail, root, run } from './lib/common.mjs';

// G2.2: requires an existing commit and a clean working tree. Checks that secrets, local runtime
// data, dependency/build caches, generated UI, and databases are neither tracked nor staged.
const issues = [];
const check = (condition, message) => {
  if (!condition) issues.push(message);
};

if (!existsSync(path.join(root, '.git'))) fail('Not a git repository (missing .git)');

const porcelain = run('git', ['status', '--porcelain'], { quiet: true }).stdout;
check(porcelain.trim() === '', `Working tree is not clean; commit and clean untracked/staged files before G2.2:\n${porcelain}`);
const head = run('git', ['rev-parse', '--verify', 'HEAD'], { quiet: true, allowFailure: true });
const hasCommit = head.status === 0 && /^[0-9a-f]{40}/.test(head.stdout.trim());
check(hasCommit, 'No git commit exists (HEAD is unborn); create a commit before G2.2');
const headHash = hasCommit ? head.stdout.trim() : '';

const tracked = run('git', ['ls-files', '-z'], { quiet: true }).stdout.split('\0').filter(Boolean);
check(tracked.length > 50, `Suspiciously few tracked files (${tracked.length})`);

const forbiddenPath = [
  [/^\.tools\//, '.tools binaries'],
  [/^\.env$/, 'real .env file'],
  [/^\.env\.(?!example$).+/, 'environment file other than .env.example'],
  [/(^|\/)node_modules\//, 'node_modules'],
  [/(^|\/)(bin|obj)\//, '.NET bin/obj build output'],
  [/^src\/M365Gateway\.Server\/wwwroot\//, 'generated admin console web root'],
  [/(^|\/)data\//, 'runtime data directory'],
  [/(^|\/)(TestResults|test-results|playwright-report)\//, 'test output'],
  [/\.(dll|pdb|exe|nupkg|trx|db|db-shm|db-wal|sqlite|sqlite3|pfx|p12|pem|key|snk|cer)$/i, 'binary/key/database artifact'],
];
for (const file of tracked) {
  for (const [pattern, label] of forbiddenPath) {
    if (pattern.test(file)) issues.push(`Tracked file must not be committed (${label}): ${file}`);
  }
}

const lockfiles = ['apps/admin-console/pnpm-lock.yaml', 'apps/mcp-stdio-bridge/pnpm-lock.yaml', 'dotnet-tools.json', 'Directory.Packages.props', 'global.json', 'GATES.md', 'LICENSE', 'NOTICE'];
for (const file of lockfiles) check(tracked.includes(file), `Expected tracked baseline file missing: ${file}`);
check(tracked.some((file) => file.endsWith('apps/admin-console/package.json')), 'Admin console package.json should be tracked');
check(tracked.some((file) => file === '.env.example'), '.env.example template should be tracked');

// .gitignore must actually exclude sensitive/generated paths.
const gitignore = readFileSync(path.join(root, '.gitignore'), 'utf8');
for (const pattern of ['node_modules/', '.env', '.env.*', '.tools/', '/data/', 'src/M365Gateway.Server/data/', 'test-results/', 'src/M365Gateway.Server/wwwroot/', 'playwright-report/', 'bin/', 'obj/']) {
  check(gitignore.split('\n').map((line) => line.trim()).includes(pattern), `.gitignore missing expected pattern: ${pattern}`);
}
for (const required of ['src/M365Gateway.Infrastructure/Data/GatewayDbContext.cs', 'src/M365Gateway.Infrastructure/Data/Entities.cs']) {
  check(tracked.includes(required), `Source data model file must be tracked: ${required}`);
}
const ignoredPaths = ['.env', '.tools/opa', 'src/M365Gateway.Server/wwwroot/admin/index.html', 'src/M365Gateway.Server/data/gateway.db', 'apps/admin-console/node_modules/', 'apps/admin-console/test-results/'];
for (const rel of ignoredPaths) {
  const result = spawnSync('git', ['check-ignore', '-q', '--no-index', rel], { cwd: root });
  check(result.status === 0, `git does not ignore sensitive/generated path: ${rel}`);
}
for (const rel of ['docs/screenshots/01-overview-light.png', 'examples/policies/read-only-standard.json', 'apps/admin-console/pnpm-lock.yaml', '.env.example']) {
  const result = spawnSync('git', ['check-ignore', '-q', '--no-index', rel], { cwd: root });
  check(result.status !== 0, `Required deliverable is unexpectedly git-ignored: ${rel}`);
}
if (existsSync(path.join(root, 'src/M365Gateway.Server/wwwroot/admin/index.html'))) {
  check(!tracked.some((file) => file.startsWith('src/M365Gateway.Server/wwwroot/')), 'Generated admin UI in wwwroot must not be tracked');
}

// Local Development secret files (if present) must not appear in any tracked text file.
const localKeyPaths = ['src/M365Gateway.Server/data/dev-admin-key', 'src/M365Gateway.Server/data/dev-agent-key', 'src/M365Gateway.Server/data/dev-readonly-agent-key'];
let checkedLocalKeys = 0;
const trackedTextFiles = tracked.filter((file) => /\.(md|json|ya?ml|mjs|js|ts|tsx|css|html|cs|csproj|props|sln|sh|txt|example)$|^NOTICE$|^LICENSE$|^Dockerfile$|^\.gitignore$|^\.dockerignore$/.test(file));
const contents = trackedTextFiles.map((file) => ({ file, bytes: readFileSync(path.join(root, file)) }));
for (const keyPath of localKeyPaths) {
  const full = path.join(root, keyPath);
  if (!existsSync(full)) continue;
  checkedLocalKeys += 1;
  const key = readFileSync(full, 'utf8').trim();
  if (key.length < 24) {
    issues.push(`${keyPath}: local key file is unexpectedly short; inspect manually`);
    continue;
  }
  for (const { file, bytes } of contents) {
    if (bytes.includes(Buffer.from(key))) issues.push(`Local Development key (${keyPath}) appears in tracked file ${file}`);
  }
}

// Known fixture keys are allowed only in explicitly labelled test/fixture files.
let allowedFixtureOccurrences = 0;
for (const { file, bytes } of contents) {
  if (file.endsWith('.png') || file.endsWith('pnpm-lock.yaml')) continue;
  const text = bytes.toString('utf8');
  const matches = text.match(/m365(?:adm|agt|dlg)_[A-Za-z0-9_-]{24,}/g) ?? [];
  for (const match of matches) {
    const fixtureContext = /fixture|e2e_/.test(match) && (/^(tests\/|apps\/admin-console\/e2e\/|apps\/admin-console\/e2e-server\.mjs$|docs\/|examples\/)/.test(file));
    if (fixtureContext) allowedFixtureOccurrences += 1;
    else issues.push(`Potential real/prefixed credential literal in tracked file ${file}: prefix ${match.slice(0, 12)}… (value redacted)`);
  }
  for (const pattern of [/-----BEGIN [A-Z ]*PRIVATE KEY-----/, /\bAKIA[0-9A-Z]{16}\b/, /\bgh[pousr]_[A-Za-z0-9]{36}\b/]) {
    if (pattern.test(text)) issues.push(`Tracked file matches suspicious secret pattern ${pattern}: ${file}`);
  }
}

// E2E fixture constants must carry explicit non-real naming.
for (const rel of ['apps/admin-console/e2e/fixtures.ts', 'apps/admin-console/e2e-server.mjs']) {
  if (!existsSync(path.join(root, rel))) {
    issues.push(`Missing E2E fixture file ${rel}`);
    continue;
  }
  const text = readFileSync(path.join(root, rel), 'utf8');
  check(/not_a_real_credential/.test(text) || /fixture/i.test(text), `${rel}: E2E keys should be clearly labelled fixture/test-only`);
}

if (!hasCommit) issues.push('Cannot finish hygiene verification without an existing commit');
if (issues.length > 0) {
  console.error('Repository hygiene verification failed:');
  for (const issue of issues) console.error(`  ✗ ${issue}`);
  fail(`${issues.length} hygiene issue(s)`);
}

const stat = run('git', ['show', '--stat', '--oneline', '--format=%h %s', 'HEAD'], { quiet: true }).stdout.trim().split('\n');
console.log(`HEAD: ${stat[0]}`);
console.log(`Tracked files: ${tracked.length}; tracked text files scanned: ${contents.length}`);
console.log(`Local Development key files checked against tracked content: ${checkedLocalKeys} (values never printed)`);
console.log(`Labelled E2E/test fixture credential occurrences allowed: ${allowedFixtureOccurrences}`);
console.log(`Working tree clean; secrets, runtime data, build outputs, .env, wwwroot and databases are not tracked.`);
console.log(`Latest commit summary: ${stat[stat.length - 1]?.trim()}`);
console.log('\nrepository hygiene verification passed');
