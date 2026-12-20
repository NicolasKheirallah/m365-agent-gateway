#!/usr/bin/env node
// Load and soak harness for the gateway MCP endpoint (AGW-PERF-001).
//
// Built-ins only (node:http, node:child_process, node:fs, node:os, node:net, node:util, node:perf_hooks).
// Default run: starts the Release server on 127.0.0.1 in Development mode (synthetic mock provider and seeded
// demo agents) with a temporary data directory, runs a short bounded load, prints the measured numbers with their
// conditions, stops the server and deletes the data. It never asserts or publishes an SLO.
//
// Usage:
//   node scripts/load/mcp-load.mjs [--mode tools-list|tool-call|auth-failure] [--seconds 10] [--warmup 1]
//                                  [--concurrency 4] [--base-url http://127.0.0.1:5080 --key-file <path>]
//                                  [--server-dll <path>]
// Limits: seconds 1..3600, concurrency 1..32, warmup 0..seconds-1. The default run is 10 seconds at concurrency 4.
// Soak runs are the same command with a longer --seconds; nothing here runs them by default.
//
// The Development seed policy caps read tools at 60 calls per minute per agent, so tool-call runs longer than about
// a minute mostly measure the rate-limited path. The harness reports that outcome mix rather than hiding it.

import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import http from 'node:http';
import { createServer } from 'node:net';
import { arch, cpus, platform, release, tmpdir, totalmem } from 'node:os';
import path from 'node:path';
import { performance } from 'node:perf_hooks';
import { parseArgs } from 'node:util';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
export const repoRoot = path.resolve(here, '../..');
export const DEFAULTS = Object.freeze({ mode: 'tools-list', seconds: 10, warmup: 1, concurrency: 4 });
export const LIMITS = Object.freeze({ maxSeconds: 3600, maxConcurrency: 32, requestTimeoutMs: 30_000, startupSeconds: 60 });
export const MODES = Object.freeze(['tools-list', 'tool-call', 'auth-failure']);
const DEFAULT_DLL = path.join(repoRoot, 'src/M365Gateway.Server/bin/Release/net10.0/M365Gateway.Server.dll');
const MCP_HEADERS = {
  'Content-Type': 'application/json',
  Accept: 'application/json, text/event-stream',
  'MCP-Protocol-Version': '2025-06-18',
};
const SEED_READ_KEY_FILE = 'dev-readonly-agent-key';
const HELP = `Usage: node scripts/load/mcp-load.mjs [options]
  --mode         tools-list (default), tool-call (m365_user_profile), or auth-failure (invalid key)
  --seconds      measured run length, 1..3600 (default 10)
  --warmup       seconds excluded from the statistics, 0..seconds-1 (default 1)
  --concurrency  parallel closed-loop clients, 1..32 (default 4)
  --base-url     target an existing gateway instead of starting one; needs --key-file or M365_GATEWAY_AGENT_KEY
  --key-file     file holding an agent key for --base-url
  --server-dll   path to the Release server DLL when the harness starts the gateway
Output is JSON on stdout and a one-line summary on stderr. No SLO is asserted.`;

// Extracts the JSON-RPC message from a Streamable HTTP body (an SSE "data:" event, or plain JSON).
export function extractJsonRpc(text) {
  for (const line of text.split('\n')) {
    if (line.startsWith('data:')) {
      try {
        return JSON.parse(line.slice(5));
      } catch {
        return null;
      }
    }
  }
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

// Maps one HTTP exchange to a short outcome label. Labels are counts only; no tool data is kept.
export function classify(mode, response) {
  if (response.transportError) return `transport_${response.transportError}`;
  if (response.status !== 200) return `http_${response.status}`;
  const message = extractJsonRpc(response.text);
  if (!message) return 'unparsed_response';
  if (message.error) return `jsonrpc_error_${message.error.code}`;
  if (mode === 'tool-call') return `tool_${message.result?.structuredContent?.status ?? 'unknown'}`;
  return message.result?.tools ? 'ok' : 'unexpected_result';
}

// Nearest-rank percentile over an ascending-sorted array.
export function percentile(sorted, p) {
  if (sorted.length === 0) return null;
  const index = Math.min(sorted.length - 1, Math.max(0, Math.ceil((p / 100) * sorted.length) - 1));
  return Math.round(sorted[index] * 1000) / 1000;
}

export function summarizeLatencies(values) {
  const sorted = [...values].sort((a, b) => a - b);
  const mean = sorted.length ? sorted.reduce((sum, value) => sum + value, 0) / sorted.length : null;
  return {
    min: sorted.length ? Math.round(sorted[0] * 1000) / 1000 : null,
    p50: percentile(sorted, 50),
    p90: percentile(sorted, 90),
    p95: percentile(sorted, 95),
    p99: percentile(sorted, 99),
    max: sorted.length ? Math.round(sorted[sorted.length - 1] * 1000) / 1000 : null,
    mean: mean === null ? null : Math.round(mean * 1000) / 1000,
  };
}

export function buildBody(mode, id) {
  if (mode === 'tool-call') {
    return { jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'm365_user_profile', arguments: {} } };
  }
  return { jsonrpc: '2.0', id, method: 'tools/list' };
}

function postMcp(agent, baseUrl, key, payload) {
  return new Promise((resolve) => {
    const started = performance.now();
    const url = new URL('/mcp', baseUrl);
    const request = http.request(
      url,
      {
        method: 'POST',
        agent,
        headers: { ...MCP_HEADERS, Authorization: `Bearer ${key}`, 'Content-Length': Buffer.byteLength(payload) },
      },
      (response) => {
        const chunks = [];
        response.on('data', (chunk) => chunks.push(chunk));
        response.on('end', () => resolve({ status: response.statusCode, text: Buffer.concat(chunks).toString('utf8'), ms: performance.now() - started }));
        response.on('error', (error) => resolve({ transportError: error.code ?? error.name, ms: performance.now() - started }));
      },
    );
    request.setTimeout(LIMITS.requestTimeoutMs, () => {
      request.destroy(Object.assign(new Error('request timed out'), { code: 'HARNESS_TIMEOUT' }));
    });
    request.on('error', (error) => resolve({ transportError: error.code ?? error.name, ms: performance.now() - started }));
    request.end(payload);
  });
}

async function runLoad({ mode, seconds, warmup, concurrency, baseUrl, key }) {
  const agent = new http.Agent({ keepAlive: true, maxSockets: concurrency });
  const started = performance.now();
  const measureFrom = started + warmup * 1000;
  const endAt = started + seconds * 1000;
  const latencies = [];
  const latenciesByOutcome = {};
  const outcomes = {};
  let requestId = 0;
  let transportErrors = 0;

  async function worker() {
    while (performance.now() < endAt) {
      requestId += 1;
      const payload = JSON.stringify(buildBody(mode === 'auth-failure' ? 'tools-list' : mode, requestId));
      const response = await postMcp(agent, baseUrl, key, payload);
      if (performance.now() < measureFrom) continue;
      const outcome = classify(mode, response);
      if (outcome.startsWith('transport_')) transportErrors += 1;
      outcomes[outcome] = (outcomes[outcome] ?? 0) + 1;
      latencies.push(response.ms);
      (latenciesByOutcome[outcome] ??= []).push(response.ms);
    }
  }

  await Promise.all(Array.from({ length: concurrency }, () => worker()));
  agent.destroy();
  const measuredSeconds = Math.round(((performance.now() - measureFrom) / 1000) * 1000) / 1000;
  return {
    requests: latencies.length,
    measuredSeconds,
    requestsPerSecond: Math.round((latencies.length / measuredSeconds) * 100) / 100,
    latencyMs: summarizeLatencies(latencies),
    latencyMsByOutcome: Object.fromEntries(Object.entries(latenciesByOutcome).map(([name, values]) => [name, summarizeLatencies(values)])),
    outcomes,
    transportErrors,
  };
}

function freePort() {
  return new Promise((resolve, reject) => {
    const server = createServer();
    server.unref();
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

async function waitForReady(baseUrl, child, getLog) {
  const deadline = performance.now() + LIMITS.startupSeconds * 1000;
  while (performance.now() < deadline) {
    if (child.exitCode !== null) throw new Error(`server exited during startup (code ${child.exitCode}): ${getLog().slice(-800)}`);
    const ready = await new Promise((resolve) => {
      const request = http.get(new URL('/health/ready', baseUrl), (response) => {
        response.resume();
        resolve(response.statusCode === 200);
      });
      request.setTimeout(2000, () => request.destroy());
      request.on('error', () => resolve(false));
    });
    if (ready) return;
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  throw new Error(`server did not report ready within ${LIMITS.startupSeconds} seconds`);
}

async function stopChild(child) {
  if (!child || child.exitCode !== null) return;
  child.kill('SIGTERM');
  const exited = await Promise.race([
    new Promise((resolve) => child.once('exit', () => resolve(true))),
    new Promise((resolve) => setTimeout(() => resolve(false), 15_000)),
  ]);
  if (!exited) child.kill('SIGKILL');
}

function environmentConditions() {
  const dotnet = spawnSync('dotnet', ['--version'], { encoding: 'utf8' });
  return {
    node: process.version,
    dotnet: dotnet.status === 0 ? dotnet.stdout.trim() : 'unavailable',
    platform: `${platform()} ${release()}`,
    arch: arch(),
    cpuCount: cpus().length,
    cpuModel: cpus()[0]?.model ?? 'unknown',
    totalMemoryGiB: Math.round((totalmem() / 1024 ** 3) * 10) / 10,
  };
}

function parseOptions(argv) {
  const { values } = parseArgs({
    args: argv,
    options: {
      mode: { type: 'string', default: DEFAULTS.mode },
      seconds: { type: 'string', default: String(DEFAULTS.seconds) },
      warmup: { type: 'string', default: String(DEFAULTS.warmup) },
      concurrency: { type: 'string', default: String(DEFAULTS.concurrency) },
      'base-url': { type: 'string' },
      'key-file': { type: 'string' },
      'server-dll': { type: 'string', default: DEFAULT_DLL },
      help: { type: 'boolean', default: false },
    },
    strict: true,
  });
  const integer = (name, raw, min, max) => {
    if (!/^\d+$/.test(raw)) throw new Error(`--${name} must be an integer`);
    const value = Number(raw);
    if (value < min || value > max) throw new Error(`--${name} must be between ${min} and ${max}`);
    return value;
  };
  if (!MODES.includes(values.mode)) throw new Error(`--mode must be one of ${MODES.join(', ')}`);
  const seconds = integer('seconds', values.seconds, 1, LIMITS.maxSeconds);
  const warmup = integer('warmup', values.warmup, 0, seconds - 1);
  const concurrency = integer('concurrency', values.concurrency, 1, LIMITS.maxConcurrency);
  if (values['base-url'] && !values['key-file'] && !process.env.M365_GATEWAY_AGENT_KEY) {
    throw new Error('--base-url needs --key-file or M365_GATEWAY_AGENT_KEY');
  }
  return { ...values, seconds, warmup, concurrency };
}

export async function main(argv = process.argv.slice(2)) {
  const options = parseOptions(argv);
  if (options.help) {
    console.log(HELP);
    return 0;
  }
  let child;
  let dataDirectory;
  let logText = '';
  let baseUrl = options['base-url'];
  let key;
  const external = Boolean(baseUrl);
  try {
    if (external) {
      key = options['key-file'] ? readFileSync(options['key-file'], 'utf8').trim() : process.env.M365_GATEWAY_AGENT_KEY;
    } else {
      if (!existsSync(options['server-dll'])) {
        throw new Error(`server build not found at ${options['server-dll']}. Build it first: dotnet build src/M365Gateway.Server/M365Gateway.Server.csproj -c Release`);
      }
      dataDirectory = mkdtempSync(path.join(tmpdir(), 'm365-gw-load-'));
      const port = await freePort();
      baseUrl = `http://127.0.0.1:${port}`;
      const environment = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/^(Gateway__|Gateway:|ConnectionStrings__|ASPNETCORE_)/.test(name)));
      Object.assign(environment, {
        ASPNETCORE_ENVIRONMENT: 'Development',
        ASPNETCORE_URLS: baseUrl,
        Gateway__DataDirectory: dataDirectory,
        // Disables the pre-authentication limiter (600 per minute per address) so it does not hide the measurement.
        Gateway__Http__PreAuthRequestsPerMinute: '0',
      });
      child = spawn('dotnet', [options['server-dll']], { env: environment, stdio: ['ignore', 'pipe', 'pipe'] });
      child.stdout.on('data', (chunk) => { logText = (logText + chunk).slice(-4000); });
      child.stderr.on('data', (chunk) => { logText = (logText + chunk).slice(-4000); });
      await waitForReady(baseUrl, child, () => logText);
      key = readFileSync(path.join(dataDirectory, SEED_READ_KEY_FILE), 'utf8').trim();
    }
    if (options.mode === 'auth-failure') key = `m365agt_${'0'.repeat(40)}`;
    if (!key) throw new Error('no agent key available');

    const result = await runLoad({ ...options, baseUrl, key });
    const report = {
      harness: 'AGW-PERF-001',
      mode: options.mode,
      target: external ? 'external base URL (not controlled by this harness)' : 'Release build started by the harness',
      seconds: options.seconds,
      warmupSeconds: options.warmup,
      concurrency: options.concurrency,
      ...result,
      conditions: {
        ...environmentConditions(),
        serverEnvironment: external ? 'unknown' : 'Development (mock provider, seeded demo agents)',
        preAuthRateLimit: external ? 'unknown' : 'disabled for this run (Gateway__Http__PreAuthRequestsPerMinute=0)',
        dataDirectory: external ? 'unknown' : 'temporary, deleted at exit',
        seedPolicyNote: 'pol_read_only allows 60 read calls per minute per agent; calls beyond that return rate_limited',
        baseUrl: baseUrl.replace(/^http:\/\/127\.0\.0\.1:\d+/, 'http://127.0.0.1:<port>'),
      },
      sloPublished: false,
    };
    console.log(JSON.stringify(report, null, 2));
    console.error(`mode=${report.mode} requests=${report.requests} rps=${report.requestsPerSecond} p50=${report.latencyMs.p50}ms p95=${report.latencyMs.p95}ms p99=${report.latencyMs.p99}ms outcomes=${JSON.stringify(report.outcomes)}`);
    return 0;
  } catch (error) {
    console.error(`load harness failed: ${error.message}`);
    return 1;
  } finally {
    await stopChild(child);
    if (dataDirectory && existsSync(dataDirectory)) rmSync(dataDirectory, { recursive: true, force: true });
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  const code = await main();
  process.exitCode = code;
}

