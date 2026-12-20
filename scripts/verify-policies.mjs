#!/usr/bin/env node
import { existsSync } from 'node:fs';
import path from 'node:path';
import { assert, fail, root, run } from './lib/common.mjs';

// G1.4: OPA/Rego native tests, strict policy checks, and C# built-in/OPA parity & fail-closed tests.
function resolveOpa() {
  const candidates = [
    process.env.OPA_BINARY,
    path.join(root, '.tools/opa'),
    path.join(root, '.tools/opa.exe'),
    'opa',
  ].filter(Boolean);
  for (const candidate of candidates) {
    if (candidate !== 'opa' && !existsSync(candidate)) continue;
    const probe = run(candidate, ['version'], { quiet: true, allowFailure: true });
    if (probe.status === 0) return candidate;
  }
  fail('OPA binary not found. Run scripts/bootstrap-tools.sh or set OPA_BINARY. See DEVELOPMENT.md.');
  return undefined;
}

const opa = resolveOpa();
const version = run(opa, ['version'], { quiet: true }).stdout.trim().split('\n')[0];
console.log(`Using ${opa} (${version})`);

console.log('\n[1/4] OPA strict check (gateway.rego + tests)');
const check = run(opa, ['check', '--strict', 'policies/rego'], { quiet: true, allowFailure: true });
if (check.status !== 0) {
  // Some OPA versions treat a directory differently; fall back to explicit files.
  run(opa, ['check', '--strict', 'policies/rego/gateway.rego', 'policies/rego/gateway_test.rego']);
} else if (check.stderr.trim()) {
  console.log(check.stderr.trim());
}

console.log('\n[2/4] Rego unit tests');
const rego = run(opa, ['test', 'policies/rego', '-v'], { quiet: true });
console.log(rego.stdout.trim().split('\n').slice(-4).join('\n'));
assert(/PASS:\s*24\/24/.test(rego.stdout), 'Expected 24/24 Rego tests to pass');
assert(!/FAIL/.test(rego.stdout), 'Rego test output contained FAIL');

console.log('\n[3/4] C# built-in policy and OPA parity/fail-closed tests');
const dotnet = run(
  'dotnet',
  ['test', 'tests/M365Gateway.Tests/M365Gateway.Tests.csproj', '-c', 'Release', '--nologo', '--filter', 'Category=Policy|Category=OPA', '--logger', 'console;verbosity=minimal'],
  { quiet: true, env: { OPA_BINARY: opa } },
);
const dotnetSummary = dotnet.stdout.split('\n').find((line) => /Passed!|Failed!/.test(line)) ?? '';
console.log(dotnetSummary.trim());
assert(/Passed!.*Failed:\s+0/.test(dotnetSummary), 'C# policy tests did not pass');
assert(/Passed:\s+138\b/.test(dotnetSummary), `Expected 138 Policy/OPA tests, got: ${dotnetSummary}`);

console.log('\n[4/4] Shared case parity summary');
const sharedCases = (await import('node:fs')).readFileSync(path.join(root, 'tests/M365Gateway.Tests/TestSupport/PolicyTestData.cs'), 'utf8');
console.log(`Policy parity suite: shared built-in ↔ OPA decision cases exercised by both engines; fail-closed HTTP/timeout cases covered by OpaPolicyTests.`);
assert(sharedCases.includes('AllowReads') && sharedCases.includes('PolicyTestCase'), 'Shared parity case fixture missing');

console.log('\npolicy verification passed');
