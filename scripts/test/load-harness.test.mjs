// Offline unit checks for the load harness helpers (AGW-PERF-001). No server is started.
import assert from 'node:assert/strict';
import test from 'node:test';
import { buildBody, classify, extractJsonRpc, percentile, summarizeLatencies } from '../load/mcp-load.mjs';

test('extractJsonRpc reads a Streamable HTTP SSE event and plain JSON, and rejects other text', () => {
  assert.deepEqual(extractJsonRpc('event: message\ndata: {"result":{"ok":true}}\n\n'), { result: { ok: true } });
  assert.deepEqual(extractJsonRpc('{"error":{"code":-32601}}'), { error: { code: -32601 } });
  assert.equal(extractJsonRpc('not json'), null);
});

test('classify maps transport, HTTP, JSON-RPC and tool outcomes to labels', () => {
  assert.equal(classify('tools-list', { transportError: 'ECONNRESET' }), 'transport_ECONNRESET');
  assert.equal(classify('tools-list', { status: 401, text: '' }), 'http_401');
  assert.equal(classify('tools-list', { status: 200, text: 'data: {"result":{"tools":[]}}' }), 'ok');
  assert.equal(classify('tools-list', { status: 200, text: 'data: {"error":{"code":-32601}}' }), 'jsonrpc_error_-32601');
  assert.equal(classify('tools-list', { status: 200, text: 'garbage' }), 'unparsed_response');
  const completed = { result: { structuredContent: { ok: true, status: 'completed' } } };
  const limited = { result: { structuredContent: { ok: false, status: 'rate_limited' } } };
  assert.equal(classify('tool-call', { status: 200, text: `data: ${JSON.stringify(completed)}` }), 'tool_completed');
  assert.equal(classify('tool-call', { status: 200, text: `data: ${JSON.stringify(limited)}` }), 'tool_rate_limited');
});

test('percentile uses nearest rank and returns null for no samples', () => {
  const values = Array.from({ length: 100 }, (_, index) => index + 1);
  assert.equal(percentile(values, 50), 50);
  assert.equal(percentile(values, 95), 95);
  assert.equal(percentile(values, 99), 99);
  assert.equal(percentile([], 50), null);
  const summary = summarizeLatencies([3, 1, 2]);
  assert.equal(summary.min, 1);
  assert.equal(summary.max, 3);
  assert.equal(summary.p50, 2);
});

test('buildBody sends the read tool with empty arguments for tool-call mode only', () => {
  assert.equal(buildBody('tools-list', 7).method, 'tools/list');
  const call = buildBody('tool-call', 8);
  assert.equal(call.method, 'tools/call');
  assert.equal(call.params.name, 'm365_user_profile');
  assert.deepEqual(call.params.arguments, {});
});
