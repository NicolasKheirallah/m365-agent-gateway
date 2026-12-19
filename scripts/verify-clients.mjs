#!/usr/bin/env node
// Optional real-CLI MCP compatibility smoke test. Starts an isolated Development gateway
// (mock provider, throwaway data directory) and configures installed CLIs using isolated
// home/config directories. No model/LLM call is made and no user CLI configuration is touched.
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const temp = mkdtempSync(path.join(os.tmpdir(), 'm365-clients-smoke-'));
const dataDir = path.join(temp, 'data');
const homeDir = path.join(temp, 'home');
const projectDir = path.join(temp, 'project');
const codexDir = path.join(temp, 'codex');
const xdgDir = path.join(temp, 'xdg');
let gateway = null;
let agentKey = '';
const results = [];
const failures = [];
const sanitize = (value) => String(value ?? '')
  .replaceAll(agentKey || '\u0000', '[REDACTED]')
  .replace(/Bearer\s+[A-Za-z0-9._~+/-]{12,}=*/g, 'Bearer [REDACTED]')
  .replace(/m365agt_[A-Za-z0-9_-]{12,}/g, 'm365agt_[REDACTED]');

function available(command) {
  const probe = spawnSync(command, ['--version'], {
    encoding: 'utf8',
    timeout: 15000,
    env: { ...process.env, HOME: homeDir, XDG_CONFIG_HOME: xdgDir, CODEX_HOME: codexDir, CLAUDE_CONFIG_DIR: path.join(temp, 'claude') },
  });
  return probe.status === 0;
}

function run(command, args, { env = {}, cwd = projectDir, timeout = 30000 } = {}) {
  const result = spawnSync(command, args, {
    cwd,
    env: { ...process.env, HOME: homeDir, ...env },
    encoding: 'utf8',
    timeout,
  });
  return {
    status: result.status,
    output: sanitize(`${result.stdout ?? ''}${result.stderr ?? ''}`.trim()),
    timedOut: Boolean(result.error && result.error.code === 'ETIMEDOUT'),
  };
}

async function freePort() {
  return await new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

async function waitForGateway(url) {
  const deadline = Date.now() + 25000;
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${url}/health/ready`);
      if (response.ok) return true;
    } catch {
      // still starting
    }
    await new Promise((resolve) => setTimeout(resolve, 250));
  }
  return false;
}

async function stopGateway() {
  if (!gateway) return;
  const child = gateway;
  gateway = null;
  try {
    if (process.platform !== 'win32') process.kill(-child.pid, 'SIGTERM');
    else child.kill('SIGTERM');
  } catch {
    // already stopped
  }
  await new Promise((resolve) => setTimeout(resolve, 500));
  try {
    if (process.platform !== 'win32') process.kill(-child.pid, 'SIGKILL');
    else child.kill('SIGKILL');
  } catch {
    // already stopped
  }
}

async function check(name, fn) {
  try {
    const detail = await fn();
    results.push(`${name}: PASS — ${detail}`);
  } catch (error) {
    failures.push(`${name}: FAIL — ${sanitize(error instanceof Error ? error.message : error)}`);
  }
}

try {
  for (const dir of [dataDir, homeDir, projectDir, codexDir, xdgDir]) {
    mkdirSync(dir, { recursive: true, mode: 0o700 });
  }
  const port = await freePort();
  const baseUrl = `http://127.0.0.1:${port}`;
  const serverProject = path.join(root, 'src/M365Gateway.Server/M365Gateway.Server.csproj');
  gateway = spawn('dotnet', ['run', '--project', serverProject, '-c', 'Release', '--no-build', '--no-launch-profile'], {
    cwd: root,
    env: {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: baseUrl,
      Gateway__DataDirectory: dataDir,
      Gateway__Policy__Engine: 'BuiltIn',
      Logging__LogLevel__Default: 'Warning',
    },
    stdio: ['ignore', 'ignore', 'pipe'],
    detached: process.platform !== 'win32',
  });
  let gatewayErrors = '';
  gateway.stderr.on('data', (chunk) => { gatewayErrors = (gatewayErrors + chunk.toString()).slice(-2000); });
  if (!(await waitForGateway(baseUrl))) {
    throw new Error(`isolated gateway did not become ready: ${sanitize(gatewayErrors).slice(0, 500)}`);
  }
  const keyPath = path.join(dataDir, 'dev-agent-key');
  if (!existsSync(keyPath)) throw new Error('isolated gateway did not write the Development agent key');
  agentKey = readFileSync(keyPath, 'utf8').trim();
  if (!agentKey.startsWith('m365agt_')) throw new Error('Development agent key has unexpected format');
  const mcpUrl = `${baseUrl}/mcp`;

  if (available('claude')) {
    await check('Claude Code', () => {
      const claudeDir = path.join(temp, 'claude');
      const env = { CLAUDE_CONFIG_DIR: claudeDir };
      const add = run('claude', ['mcp', 'add', '--transport', 'http', 'm365-gateway', mcpUrl, '--header', `Authorization: Bearer ${agentKey}`], { env });
      if (add.status !== 0) throw new Error(`mcp add failed: ${add.output.slice(0, 300)}`);
      const list = run('claude', ['mcp', 'list'], { env });
      if (list.status !== 0 || !/m365-gateway/.test(list.output) || !/(✔|healthy|Connected)/i.test(list.output)) {
        throw new Error(`mcp list did not report connected: ${list.output.slice(0, 400)}`);
      }
      const get = run('claude', ['mcp', 'get', 'm365-gateway'], { env });
      if (get.status !== 0 || !/(✔|Connected)/i.test(get.output)) throw new Error('mcp get did not report connected');
      const bridge = run('claude', [
        'mcp', 'add', '--transport', 'stdio', 'm365-gateway-bridge',
        '-e', `M365_GATEWAY_URL=${mcpUrl}`, '-e', `M365_GATEWAY_AGENT_KEY=${agentKey}`,
        '--', 'node', path.join(root, 'apps/mcp-stdio-bridge/bridge.mjs'),
      ], { env, timeout: 30000 });
      if (bridge.status !== 0) throw new Error(`stdio bridge add failed: ${bridge.output.slice(0, 300)}`);
      const bridgedList = run('claude', ['mcp', 'list'], { env, timeout: 60000 });
      if (bridgedList.status !== 0 || !/m365-gateway-bridge:[^\n]*(✔|Connected|healthy)/i.test(bridgedList.output)) {
        throw new Error(`stdio bridge mcp list did not report connected: ${bridgedList.output.slice(0, 400)}`);
      }
      return 'HTTP MCP and stdio-bridge MCP add accepted; mcp list/get health checks reported Connected';
    });
  } else {
    results.push('Claude Code: SKIPPED — CLI not installed');
  }

  if (available('opencode')) {
    await check('OpenCode', async () => {
      const env = { XDG_CONFIG_HOME: xdgDir };
      const addProject = run('opencode', ['mcp', 'add', '--url', mcpUrl, '--header', `Authorization=Bearer ${agentKey}`, 'm365-gateway'], { env });
      if (addProject.status !== 0) throw new Error(`project mcp add failed: ${addProject.output.slice(0, 300)}`);
      run('opencode', ['mcp', 'list'], { env, timeout: 40000 });
      const add = run('opencode', ['mcp', 'add', '--global', '--url', mcpUrl, '--header', `Authorization=Bearer ${agentKey}`, 'm365-gateway'], { env });
      if (add.status !== 0) throw new Error(`mcp add failed: ${add.output.slice(0, 300)}`);
      let list = run('opencode', ['mcp', 'list'], { env, timeout: 40000 });
      for (let attempt = 0; attempt < 12 && !(/m365-gateway/.test(list.output) && /connected/i.test(list.output)); attempt += 1) {
        await new Promise((resolve) => setTimeout(resolve, 750));
        list = run('opencode', ['mcp', 'list'], { env, timeout: 40000 });
      }
      if (list.timedOut || list.status !== 0 || !/m365-gateway/.test(list.output) || !/connected/i.test(list.output)) {
        const debug = run('opencode', ['debug', 'config'], { env, timeout: 20000 });
        throw new Error(`mcp list did not report connected: ${list.output.slice(0, 300)} | add=${add.output.slice(0, 200)} | config=${debug.output.slice(0, 300)}`);
      }
      return 'global remote MCP config accepted; mcp list reported connected';
    });
  } else {
    results.push('OpenCode: SKIPPED — CLI not installed');
  }

  if (available('codex')) {
    await check('Codex', () => {
      const env = { CODEX_HOME: codexDir };
      const add = run('codex', ['mcp', 'add', 'm365-gateway', '--url', mcpUrl, '--bearer-token-env-var', 'M365_AGENT_KEY'], { env });
      if (add.status !== 0) throw new Error(`mcp add failed: ${add.output.slice(0, 300)}`);
      const list = run('codex', ['mcp', 'list', '--json'], { env: { ...env, M365_AGENT_KEY: agentKey } });
      if (list.status !== 0) throw new Error(`mcp list failed: ${list.output.slice(0, 300)}`);
      let entries;
      try { entries = JSON.parse(list.output); } catch { throw new Error('mcp list --json did not return JSON'); }
      const configured = Array.isArray(entries) ? entries.find((entry) => entry?.name === 'm365-gateway') : null;
      if (!configured || configured.enabled !== true || configured.transport?.type !== 'streamable_http' ||
          configured.transport?.url !== mcpUrl || configured.transport?.bearer_token_env_var !== 'M365_AGENT_KEY') {
        throw new Error('mcp list --json did not contain the expected streamable HTTP bearer-env configuration');
      }
      return 'streamable HTTP config with bearer-token env var accepted; mcp list --json confirmed enabled (CLI exposes no health-check subcommand)';
    });
  } else {
    results.push('Codex: SKIPPED — CLI not installed');
  }

  results.push('Hermes Agent: NOT RUN — isolated live run requires modifying the user Hermes profile/install; config syntax remains documented, not CLI-executed');
} catch (error) {
  failures.push(`harness: FAIL — ${sanitize(error instanceof Error ? error.message : error)}`);
} finally {
  await stopGateway();
  rmSync(temp, { recursive: true, force: true });
}

for (const line of results) console.log(line);
for (const line of failures) console.error(line);
if (failures.length > 0) {
  console.error(`Client compatibility smoke verification failed (${failures.length} failure(s)).`);
  process.exit(1);
}
const executed = results.filter((line) => line.includes(': PASS —')).length;
console.log(`Client compatibility smoke verification passed: ${executed} CLI(s) exercised, ${results.length - executed} skipped/not run.`);
