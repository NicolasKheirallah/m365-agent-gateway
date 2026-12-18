// Isolated local gateway for Playwright. Uses a temporary SQLite database and synthetic demo data.
// Fixed keys below are test-only fixtures, never deployment credentials.
import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';

const ADMIN_KEY = 'm365adm_e2e_admin_fixture_not_a_real_credential_0123456789';
const AGENT_KEY = 'm365agt_e2e_standard_fixture_not_a_real_credential_0123456789';
const READONLY_KEY = 'm365agt_e2e_readonly_fixture_not_a_real_credential_0123456789';

const root = path.resolve(import.meta.dirname, '../..');
const serverDir = path.join(root, 'src/M365Gateway.Server');
const dll = path.join(serverDir, 'bin/Release/net10.0/M365Gateway.Server.dll');
const port = process.env.M365_E2E_PORT ?? '5091';
const baseUrl = `http://127.0.0.1:${port}`;

if (!existsSync(dll)) {
  console.error(`Gateway Release build not found at ${dll}. Run: dotnet build src/M365Gateway.Server/M365Gateway.Server.csproj -c Release`);
  process.exit(1);
}

const dataDir = mkdtempSync(path.join(tmpdir(), 'm365-gateway-e2e-'));
const child = spawn('dotnet', [dll, '--contentRoot', serverDir, '--urls', baseUrl], {
  cwd: root,
  env: {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Development',
    DOTNET_ENVIRONMENT: 'Development',
    Gateway__DataDirectory: dataDir,
    ConnectionStrings__Gateway: `Data Source=${path.join(dataDir, 'gateway.db')};Pooling=False`,
    Gateway__Admin__BootstrapKey: ADMIN_KEY,
    Gateway__DevSeedAgentKey: AGENT_KEY,
    Gateway__DevSeedReadOnlyAgentKey: READONLY_KEY,
    Gateway__Policy__Engine: 'BuiltIn',
    Logging__LogLevel__Default: 'Warning',
    'Logging__LogLevel__Microsoft.AspNetCore': 'Error',
  },
  stdio: ['ignore', 'pipe', 'pipe'],
});

let logs = '';
child.stdout.on('data', (chunk) => {
  logs += chunk.toString();
  if (process.env.M365_E2E_VERBOSE) process.stdout.write(chunk);
});
child.stderr.on('data', (chunk) => {
  logs += chunk.toString();
  if (process.env.M365_E2E_VERBOSE) process.stderr.write(chunk);
});

let stopping = false;
function cleanup() {
  try {
    rmSync(dataDir, { recursive: true, force: true });
  } catch {
    // Temp cleanup is best effort.
  }
}
function stop(signal) {
  if (stopping) return;
  stopping = true;
  if (!child.killed) child.kill('SIGTERM');
  setTimeout(() => {
    if (!child.killed) child.kill('SIGKILL');
    cleanup();
    process.exit(0);
  }, 1500).unref();
}
process.on('SIGTERM', () => stop('SIGTERM'));
process.on('SIGINT', () => stop('SIGINT'));
process.on('exit', () => {
  if (child.exitCode === null) child.kill('SIGTERM');
  cleanup();
});
child.on('exit', (code) => {
  cleanup();
  if (!stopping) {
    console.error(`Gateway exited before Playwright finished (code ${code}).\n${logs.slice(-4000)}`);
    process.exit(code ?? 1);
  }
});

const started = Date.now();
while (Date.now() - started < 40000) {
  if (child.exitCode !== null) break;
  try {
    const response = await fetch(`${baseUrl}/health/ready`, { signal: AbortSignal.timeout(1000) });
    if (response.ok) {
      console.log(`E2E gateway ready at ${baseUrl} (isolated data directory).`);
      await new Promise(() => {});
    }
  } catch {
    // Not listening yet.
  }
  await new Promise((resolve) => setTimeout(resolve, 200));
}
if (!stopping) {
  console.error(`Gateway did not become ready at ${baseUrl}.\n${logs.slice(-4000)}`);
  if (child.exitCode === null) child.kill('SIGTERM');
  cleanup();
  process.exit(1);
}
