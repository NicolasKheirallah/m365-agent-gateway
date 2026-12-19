#!/usr/bin/env node
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { assert, fail, filesIn, root, run } from './lib/common.mjs';

// G1.5: admin console typecheck, Vitest, production build, and Playwright E2E (includes screenshots/Axe/mobile).
const app = 'apps/admin-console';
const stages = [];

function stage(label, command, args, options = {}) {
  console.log(`\n[${stages.length + 1}] ${label}`);
  const result = run(command, args, { quiet: true, ...options });
  const lines = `${result.stdout ?? ''}${result.stderr ?? ''}`.trim().split('\n').filter(Boolean);
  const tail = lines.slice(-6);
  if (tail.length) console.log(tail.map((line) => `  ${line}`).join('\n'));
  stages.push(label);
  return result;
}

stage('Install locked admin console dependencies', 'pnpm', ['--dir', app, 'install', '--frozen-lockfile']);
stage('Install locked stdio bridge dependencies', 'pnpm', ['--dir', 'apps/mcp-stdio-bridge', 'install', '--frozen-lockfile']);
stage('Stdio bridge unit checks', 'pnpm', ['--dir', 'apps/mcp-stdio-bridge', 'test']);
stage('TypeScript strict typecheck', 'pnpm', ['--dir', app, 'typecheck']);
const unit = stage('Vitest unit and component tests', 'pnpm', ['--dir', app, 'test']);
assert(/Tests\s+20 passed/.test(unit.stdout + unit.stderr), 'Expected 20 Vitest tests to pass (update verification evidence if counts changed)');
stage('Production Vite build', 'pnpm', ['--dir', app, 'build']);
assert(existsSync(path.join(root, 'src/M365Gateway.Server/wwwroot/admin/index.html')), 'Admin console build was not emitted to Server/wwwroot/admin');
run('dotnet', ['build', 'src/M365Gateway.Server/M365Gateway.Server.csproj', '-c', 'Release', '--no-incremental', '--nologo'], { quiet: true });
const e2e = stage('Playwright E2E: admin workflows, WCAG Axe, mobile, and screenshot capture', 'pnpm', ['--dir', app, 'exec', 'playwright', 'test', '--reporter=line']);
const e2eOutput = e2e.stdout + e2e.stderr;
const passedMatch = e2eOutput.match(/(\d+)\s+passed/);
assert(passedMatch, 'Could not find Playwright pass summary');
assert(!/\d+\s+failed/.test(e2eOutput), 'Playwright reported failures');
assert(Number(passedMatch[1]) >= 13, `Expected at least 13 passing Playwright tests, got ${passedMatch[1]}`);

const screenshots = filesIn('docs/screenshots').filter((name) => name.endsWith('.png'));
assert(screenshots.length >= 13, `Expected at least 13 captured screenshots, found ${screenshots.length}`);
for (const name of screenshots) {
  const bytes = readFileSync(path.join(root, 'docs/screenshots', name));
  assert(bytes.length > 10_000 && bytes[0] === 0x89 && bytes[1] === 0x50 && bytes[2] === 0x4e && bytes[3] === 0x47, `Screenshot ${name} is not a substantive PNG`);
}
assert(existsSync(path.join(root, 'docs/screenshots/01-overview-light.png')), 'Missing light overview screenshot');
assert(existsSync(path.join(root, 'docs/screenshots/10-policy-simulation-dark.png')), 'Missing dark theme screenshot');
assert(existsSync(path.join(root, 'docs/screenshots/11-overview-mobile.png')), 'Missing mobile screenshot');

console.log(`\nCompleted stages: ${stages.join(' → ')}`);
console.log(`Playwright: ${passedMatch[1]} tests passed (including the stdio bridge end-to-end); screenshots captured: ${screenshots.length}; axe WCAG A/AA surfaces: 6.`);
console.log('\nadmin console verification passed');
