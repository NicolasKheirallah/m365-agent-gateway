// Tests for the structure-based assertions that replaced exact-phrase checks in verify-docs.mjs and
// verify-scorecard.mjs (AGW-OSS-005). Each mutation below is one the old phrase check would have accepted and the new
// check must refuse. The example-file test reads the repository's real files.
// Run from the repository root: node --test scripts/test/doc-assertions.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { exampleChecks, jsonCheckProblem, labelledCountsAgree } from '../lib/doc-assertions.mjs';

const checkoutRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const checkFor = (file) => exampleChecks.find((check) => check.file === file);

test('every shipped example passes its structural check', () => {
  for (const check of exampleChecks) {
    const text = readFileSync(path.join(checkoutRoot, check.file), 'utf8');
    assert.equal(jsonCheckProblem(text, check), null, check.file);
  }
});

test('a client entry that only mentions the wanted values inside a string is refused', () => {
  const check = checkFor('examples/clients/claude-code.mcp.json');
  const text = JSON.stringify({
    mcpServers: { 'm365-agent-gateway': { type: 'stdio', url: 'http://localhost:5080/mcp' } },
    note: '"type": "http"',
  });
  assert.notEqual(jsonCheckProblem(text, check), null);
});

test('opencode example needs oauth to be the boolean false, not the text', () => {
  const check = checkFor('examples/clients/opencode.json');
  const shaped = (oauth) => JSON.stringify({ mcp: { servers: { 'm365-agent-gateway': { type: 'remote', url: 'x', oauth } } } });
  assert.equal(jsonCheckProblem(shaped(false), check), null);
  assert.notEqual(jsonCheckProblem(shaped('false'), check), null);
  assert.notEqual(jsonCheckProblem(shaped(true), check), null);
});

test('production example refuses a bootstrap key flag that is only present in a comment-like string', () => {
  const check = checkFor('examples/appsettings.Production.example.json');
  const text = JSON.stringify({ _comment: '"AllowBootstrapKey": false', Gateway: { Admin: { AllowBootstrapKey: true }, Entra: { GatewayAudience: 'x' } } });
  assert.notEqual(jsonCheckProblem(text, check), null);
});

test('policy example needs schemaVersion at the top level as a number and allowedTools as an array', () => {
  const check = checkFor('examples/policies/strict-internal.json');
  assert.equal(jsonCheckProblem(JSON.stringify({ schemaVersion: 1, allowedTools: [] }), check), null);
  assert.notEqual(jsonCheckProblem(JSON.stringify({ nested: { schemaVersion: 1, allowedTools: [] } }), check), null);
  assert.notEqual(jsonCheckProblem(JSON.stringify({ schemaVersion: '1', allowedTools: [] }), check), null);
  assert.notEqual(jsonCheckProblem(JSON.stringify({ schemaVersion: 1, allowedTools: 'm365_user_profile' }), check), null);
});

test('invalid JSON is a failure, not a pass', () => {
  const check = checkFor('examples/policies/strict-internal.json');
  assert.match(jsonCheckProblem('{"schemaVersion": 1,', check), /not valid JSON/);
});

test('labelled brief count must match the actual count in both places', () => {
  const pattern = /\*\*(\d+)\/(\d+)\*\* briefs/g;
  assert.equal(labelledCountsAgree('**9/9** briefs', pattern, 9, [1, 2]), true);
  assert.equal(labelledCountsAgree('**8/9** briefs', pattern, 9, [1, 2]), false);
  assert.equal(labelledCountsAgree('**9/8** briefs', pattern, 9, [1, 2]), false);
  assert.equal(labelledCountsAgree('9/9 briefs', pattern, 9, [1, 2]), false, 'bare text without the label');
});

test('a mismatched labelled count fails even when the right number appears elsewhere', () => {
  const pattern = /\*\*(\d+)\/(\d+)\*\* briefs/g;
  assert.equal(labelledCountsAgree('**9/9** briefs and **8/9** briefs', pattern, 9, [1, 2]), false);
});

test('ADR count must not be satisfied by a larger number that contains it', () => {
  const pattern = /\b(\d+) ADRs\b/g;
  assert.equal(labelledCountsAgree('19 ADRs', pattern, 19, [1]), true);
  assert.equal(labelledCountsAgree('119 ADRs', pattern, 19, [1]), false);
  assert.equal(labelledCountsAgree('no count here', pattern, 19, [1]), false);
});

test('screenshot count in bold is matched by its number', () => {
  const pattern = /\*\*(\d+) PNGs\*\*/g;
  assert.equal(labelledCountsAgree('**13 PNGs**', pattern, 13, [1]), true);
  assert.equal(labelledCountsAgree('**12 PNGs**', pattern, 13, [1]), false);
});

test('labelled count helper rejects a pattern that is not global', () => {
  assert.throws(() => labelledCountsAgree('x', /x/, 1, [1]), /global/);
});
