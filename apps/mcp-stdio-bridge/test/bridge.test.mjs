import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

// Static checks supplement the stdio E2E in apps/admin-console/e2e/stdio-bridge.spec.ts.
const source = readFileSync(new URL('../bridge.mjs', import.meta.url), 'utf8');

test('bridge never prints credentials or writes diagnostics to stdout', () => {
  assert.doesNotMatch(source, /console\.log\(/);
  assert.doesNotMatch(source, /process\.stdout\.write\(/);
  assert.match(source, /M365_GATEWAY_AGENT_KEY/);
  assert.doesNotMatch(source, /stderr\.write\([^)]*apiKey/);
});

test('bridge requires HTTPS for non-loopback URLs and rejects URL userinfo', () => {
  assert.match(source, /LOOPBACK_HOSTS/);
  assert.match(source, /url\.username \|\| url\.password/);
  assert.match(source, /url\.protocol === 'http:'/);
  assert.match(source, /url\.protocol !== 'https:'/);
});

test('bridge does not implement policy, approvals, or credential persistence client-side', () => {
  assert.doesNotMatch(source, /localStorage|sessionStorage|writeFile|appendFile/);
  assert.doesNotMatch(source, /m365adm_|refresh_token|client_secret/);
  assert.match(source, /server\.setRequestHandler\(CallToolRequestSchema/);
  assert.match(source, /client\.callTool\(request\.params/);
});
