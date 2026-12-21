#!/usr/bin/env node
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { assert, fail, loadYaml, read, readJson, root, walkFiles } from './lib/common.mjs';

// G1.6: static validation of Dockerfile, Compose, Helm chart, workflows, and example config.
// This script does NOT run Docker, Kubernetes, Helm rendering, or GitHub Actions; it checks structure
// and security defaults only and reports that limitation explicitly.
const yaml = loadYaml();
const problems = [];
const checks = [];
function check(condition, message, label = 'check') {
  checks.push(label);
  if (!condition) problems.push(message);
}
function parseYamlFile(rel, label) {
  const text = read(rel);
  if (text.includes('\t')) problems.push(`${rel}: contains a tab character (YAML indentation must use spaces)`);
  try {
    return yaml.parse(text);
  } catch (error) {
    fail(`${label}: YAML parse error in ${rel}: ${error.message}`);
  }
}

// ------------------------------------------------------------------ Dockerfile
const dockerfile = read('Dockerfile');
const instructions = dockerfile.split('\n').filter((line) => line.trim() && !line.trim().startsWith('#'));
const froms = instructions.filter((line) => /^FROM\s+/i.test(line));
check(froms.some((line) => /^FROM\s+node:22\b/.test(line) && /AS admin-console-build/i.test(line)), 'Dockerfile must build the admin console from node:22 in stage admin-console-build', 'Dockerfile multi-stage');
check(froms.some((line) => /^FROM\s+mcr\.microsoft\.com\/dotnet\/sdk:10\.0\b/.test(line) && /AS server-build/i.test(line)), 'Dockerfile must publish with dotnet/sdk:10.0 in stage server-build', 'Dockerfile multi-stage');
check(froms.some((line) => /^FROM\s+mcr\.microsoft\.com\/dotnet\/aspnet:10\.0\b/.test(line) && /AS runtime/i.test(line)), 'Dockerfile must use dotnet/aspnet:10.0 runtime stage', 'Dockerfile multi-stage');
check(!/FROM\s+\S+:latest\b/i.test(dockerfile), 'Dockerfile must not use :latest base images', 'Dockerfile base pin');
check(/corepack prepare pnpm@12\.30\.1/.test(dockerfile), 'Dockerfile must activate the pinned pnpm version', 'Dockerfile pnpm');
check(/pnpm install --frozen-lockfile/.test(dockerfile), 'Dockerfile must install admin console dependencies from the lockfile', 'Dockerfile pnpm');
check(/pnpm build/.test(dockerfile), 'Dockerfile must run pnpm build for the admin console', 'Dockerfile admin build');
check(/COPY --from=admin-console-build\b/.test(dockerfile), 'Dockerfile must copy admin build output into the server publish stage', 'Dockerfile admin artifact');
check(/dotnet restore\b/.test(dockerfile) && /dotnet publish\b/.test(dockerfile), 'Dockerfile must restore and publish the .NET server', 'Dockerfile .NET');
check(/COPY --from=server-build\s+--chown=\$APP_UID:\$APP_UID\b/.test(dockerfile), 'Runtime files must be copied with non-root ownership', 'Dockerfile ownership');
check(/^USER\s+\$APP_UID\s*$/m.test(dockerfile), 'Dockerfile must switch to the non-root APP_UID user', 'Dockerfile non-root');
check(/HEALTHCHECK[\s\S]*\/health\/ready/.test(dockerfile), 'Dockerfile must define a healthcheck against /health/ready', 'Dockerfile healthcheck');
check(/EXPOSE\s+8080/.test(dockerfile), 'Dockerfile must expose 8080', 'Dockerfile port');
check(/ENTRYPOINT\s+\["dotnet",\s*"M365Gateway\.Server\.dll"\]/.test(dockerfile), 'Dockerfile must start the built server DLL', 'Dockerfile entrypoint');
check(/Gateway__DataDirectory=\/data/.test(dockerfile), 'Dockerfile runtime must place SQLite and key ring in /data', 'Dockerfile data dir');

const dockerignore = read('.dockerignore');
for (const pattern of ['.git', '.env', 'node_modules', 'src/M365Gateway.Server/data', '**/*.db', '**/*.pfx', '**/*.key']) {
  check(dockerignore.split('\n').map((line) => line.trim()).includes(pattern), `.dockerignore must exclude ${pattern}`, '.dockerignore');
}

// ------------------------------------------------------------------ Compose
const compose = parseYamlFile('deploy/docker-compose.yml', 'Compose');
check(compose?.name === 'm365-agent-gateway', 'Compose project name must be m365-agent-gateway', 'Compose');
const gateway = compose?.services?.gateway;
const opa = compose?.services?.opa;
check(Boolean(gateway && opa), 'Compose must define gateway and opa services', 'Compose services');
if (gateway) {
  check(gateway.read_only === true, 'Compose gateway must run with a read-only root filesystem', 'Compose gateway');
  check(String(gateway.user) !== 'root' && !/^0(:0)?$/.test(String(gateway.user)), 'Compose gateway must run as non-root (UID 1654)', 'Compose gateway');
  check(Array.isArray(gateway.cap_drop) && gateway.cap_drop.includes('ALL'), 'Compose gateway must drop ALL capabilities', 'Compose gateway');
  check(Array.isArray(gateway.security_opt) && gateway.security_opt.includes('no-new-privileges:true'), 'Compose gateway must set no-new-privileges', 'Compose gateway');
  check(Array.isArray(gateway.ports) && gateway.ports.length === 1 && String(gateway.ports[0]).startsWith('127.0.0.1:'), 'Compose gateway must bind its host port to loopback (127.0.0.1) by default', 'Compose gateway');
  check(Array.isArray(gateway.volumes) && gateway.volumes.some((entry) => String(entry).includes(':/data')), 'Compose gateway must mount persistent storage at /data', 'Compose gateway');
  check(gateway.environment?.Gateway__DataProtection__CertificatePath === '/run/keyring/keyring.pfx' && gateway.volumes.some((entry) => String(entry).endsWith(':/run/keyring:ro')), 'Compose gateway must mount the key-ring certificate read-only', 'Compose gateway');
  check(gateway.depends_on?.opa?.condition === 'service_healthy', 'Compose gateway must wait for healthy OPA', 'Compose gateway');
  check(Boolean(gateway.healthcheck), 'Compose gateway must define a healthcheck', 'Compose gateway');
  check(gateway.environment?.ASPNETCORE_ENVIRONMENT === 'Production', 'Compose gateway should run Production environment', 'Compose gateway');
  check(Array.isArray(gateway.env_file) && gateway.env_file.some((entry) => typeof entry === 'object' && entry.path === '../.env' && entry.required === false), 'Compose gateway must load optional ../.env via env_file', 'Compose gateway');
  check(!/Gateway__Admin__BootstrapKey/.test(JSON.stringify(gateway.environment ?? {})), 'Compose must not embed a bootstrap admin key in environment (use .env/secret injection)', 'Compose gateway');
  check(gateway.environment?.Gateway__Admin__AllowBootstrapKey === undefined, 'Compose should leave bootstrap admin policy to explicit env injection (disabled by appsettings in Production)', 'Compose gateway');
}
check(Boolean(compose?.volumes?.['gateway-data']), 'Compose must declare a named gateway-data volume', 'Compose volumes');
if (opa) {
  check(opa.read_only === true && Array.isArray(opa.cap_drop) && opa.cap_drop.includes('ALL'), 'Compose OPA must be read-only with dropped capabilities', 'Compose OPA');
  check(opa.ports === undefined, 'Compose OPA must not be published to the host', 'Compose OPA');
  const policyMount = (opa.volumes ?? []).find((entry) => String(entry).includes('/policies/gateway.rego'));
  check(Boolean(policyMount) && String(policyMount).startsWith('../policies/rego/gateway.rego:'), 'Compose OPA must mount ../policies/rego/gateway.rego read-only', 'Compose OPA');
  check(Boolean(policyMount) && String(policyMount).endsWith(':ro'), 'Compose OPA policy mount must be read-only', 'Compose OPA');
  check(Boolean(opa.healthcheck), 'Compose OPA must define a healthcheck', 'Compose OPA');
}
check(!/\bprivileged:\s*true\b/.test(read('deploy/docker-compose.yml')), 'Compose must not enable privileged containers', 'Compose');
check(!/\bnetwork_mode:\s*host\b/.test(read('deploy/docker-compose.yml')), 'Compose must not use host networking', 'Compose');
check(!/m365(adm|agt)_[A-Za-z0-9_-]{24,}/.test(read('deploy/docker-compose.yml')), 'Compose must not contain literal gateway credentials', 'Compose secrets');

// ------------------------------------------------------------------ Helm chart
const chartDir = 'deploy/helm/m365-agent-gateway';
const chart = parseYamlFile(`${chartDir}/Chart.yaml`, 'Helm Chart.yaml');
const values = parseYamlFile(`${chartDir}/values.yaml`, 'Helm values.yaml');
check(chart?.apiVersion === 'v2', 'Chart apiVersion must be v2', 'Helm Chart.yaml');
check(chart?.type === 'application' && chart?.version === '0.1.0-alpha' && chart?.appVersion === '0.1.0-alpha', 'Chart version/appVersion must be 0.1.0-alpha application', 'Helm Chart.yaml');
check(values?.replicaCount === 1, 'values.replicaCount must be 1 (SQLite + process-local rate limiter)', 'Helm values');
check(/^m365-agent-gateway$/.test(values?.image?.repository ?? '') && Boolean(values?.image?.tag) && values.image.tag !== 'latest', 'Helm image repository/tag must be explicitly pinned and not latest', 'Helm values');
check(values?.persistence?.enabled === true && Boolean(values?.persistence?.size), 'Helm persistence must be enabled with a size for SQLite', 'Helm values');
check(values?.persistence?.accessMode === 'ReadWriteOnce', 'Helm persistence accessMode should be ReadWriteOnce for the single-node SQLite claim', 'Helm values');
check(values?.podSecurityContext?.runAsNonRoot === true && values?.podSecurityContext?.seccompProfile?.type === 'RuntimeDefault', 'Helm podSecurityContext must run non-root with RuntimeDefault seccomp', 'Helm values');
check(values?.securityContext?.readOnlyRootFilesystem === true && values?.securityContext?.allowPrivilegeEscalation === false, 'Helm container securityContext must be read-only and disallow privilege escalation', 'Helm values');
check(Array.isArray(values?.securityContext?.capabilities?.drop) && values.securityContext.capabilities.drop.includes('ALL'), 'Helm container must drop ALL capabilities', 'Helm values');
check(Boolean(values?.resources?.requests?.cpu && values?.resources?.requests?.memory && values?.resources?.limits?.cpu && values?.resources?.limits?.memory), 'Helm resources requests/limits must be set', 'Helm values');
check(values?.serviceAccount?.automountServiceAccountToken === false && values?.serviceAccount?.create === true, 'Helm service account should be created without automounted tokens', 'Helm values');
check(values?.service?.type === 'ClusterIP', 'Helm service should be ClusterIP (TLS at ingress)', 'Helm values');
check(values?.env?.ASPNETCORE_ENVIRONMENT === 'Production' && !/AllowBootstrapKey/i.test(JSON.stringify(values?.env ?? {})), 'Helm production env must not enable bootstrap admin keys', 'Helm values');
check(values?.opa?.enabled === true && values?.opa?.image?.tag === '1.23.3', 'Helm OPA sidecar should be enabled and version pinned', 'Helm values');
check(values?.delegatedOAuth?.enabled === false && values?.delegatedOAuth?.redirectUri === '', 'Helm Mode A delegated OAuth must default to disabled with no redirect URI', 'Helm values');
check(Array.isArray(values?.http?.trustedProxies) && values.http.trustedProxies.length === 0, 'Helm trusted proxy configuration must default to empty', 'Helm values');
const expectedTemplates = ['_helpers.tpl', 'serviceaccount.yaml', 'pvc.yaml', 'opa.yaml', 'deployment.yaml', 'service.yaml', 'ingress.yaml', 'networkpolicy.yaml', 'NOTES.txt'];
for (const name of expectedTemplates) {
  check(existsSync(path.join(root, chartDir, 'templates', name)), `Missing Helm template ${name}`, 'Helm templates');
}
const policyRoot = read('policies/rego/gateway.rego');
const policyChart = read(`${chartDir}/files/gateway.rego`);
check(policyRoot === policyChart, 'Helm chart files/gateway.rego must be byte-identical to policies/rego/gateway.rego', 'Helm OPA policy');
const allTemplateText = expectedTemplates.map((name) => read(`${chartDir}/templates/${name}`)).join('\n');
const definedHelpers = new Set([...allTemplateText.matchAll(/\{\{-?\s*define\s+"([^"]+)"/g)].map((match) => match[1]));
for (const match of allTemplateText.matchAll(/\binclude\s+"([^"]+)"/g)) {
  check(definedHelpers.has(match[1]), `Helm template includes undefined helper ${match[1]}`, 'Helm helpers');
}
for (const name of expectedTemplates) {
  const text = read(`${chartDir}/templates/${name}`);
  const opens = (text.match(/\{\{/g) ?? []).length;
  const closes = (text.match(/\}\}/g) ?? []).length;
  check(opens === closes, `Helm template ${name} has unbalanced {{ }} delimiters`, 'Helm syntax');
  check(!text.includes('\t'), `Helm template ${name} contains a tab character`, 'Helm syntax');
}
const deployment = read(`${chartDir}/templates/deployment.yaml`);
const opaTemplate = read(`${chartDir}/templates/opa.yaml`);
check(/replicas:\s*1/.test(deployment) && /type:\s*Recreate/.test(deployment), 'Helm gateway Deployment must pin replicas: 1 with Recreate strategy', 'Helm deployment');
check(/\/health\/ready/.test(deployment) && /\/health\/live/.test(deployment), 'Helm deployment must define readiness and liveness probes on gateway health endpoints', 'Helm deployment');
check(values?.podSecurityContext?.runAsNonRoot === true && values?.securityContext?.runAsNonRoot === true && values?.securityContext?.readOnlyRootFilesystem === true, 'Helm chart must enforce non-root and read-only root filesystem', 'Helm security');
check(/readinessProbe:/.test(opaTemplate) && /livenessProbe:/.test(opaTemplate), 'Helm OPA deployment must define probes', 'Helm OPA');
check(/\.Files\.Get\s+"files\/gateway\.rego"/.test(opaTemplate), 'Helm OPA ConfigMap must load files/gateway.rego', 'Helm OPA');
check(/allowPrivilegeEscalation:\s*false/.test(opaTemplate) && /readOnlyRootFilesystem:\s*true/.test(opaTemplate), 'Helm OPA container must be hardened', 'Helm OPA');
for (const unsafe of [/privileged:\s*true/, /hostNetwork:\s*true/, /hostPID:\s*true/]) {
  check(!unsafe.test(allTemplateText), `Helm templates must not enable privileged/host access (${unsafe})`, 'Helm security');
}
check(/existingSecret/.test(deployment) && /valueFrom|secretRef/.test(read(`${chartDir}/values.yaml`) + deployment), 'Helm deployment must support supplying secrets via existingSecret/extraEnv', 'Helm secrets');

// ------------------------------------------------------------------ GitHub Actions and Dependabot
const workflows = walkFiles('.github/workflows', '.yml').concat(walkFiles('.github/workflows', '.yaml'));
check(workflows.length >= 2, 'Expected at least two GitHub Actions workflows (ci.yml and security.yml)', 'GitHub Actions');
for (const workflowPath of workflows) {
  const workflow = parseYamlFile(workflowPath, 'GitHub Actions');
  const api = workflow?.on;
  check(Boolean(api && typeof api === 'object' && ('push' in api || 'pull_request' in api || 'workflow_dispatch' in api)), `${workflowPath}: must define push/pull_request/workflow_dispatch triggers`, 'GitHub Actions');
  check(!('pull_request_target' in (api ?? {})), `${workflowPath}: pull_request_target is forbidden for this repository`, 'GitHub Actions');
  check(workflow?.permissions && typeof workflow.permissions === 'object' && workflow.permissions.contents === 'read', `${workflowPath}: top-level permissions.contents must be read`, 'GitHub Actions');
  check(!JSON.stringify(workflow?.permissions ?? {}).includes('write-all'), `${workflowPath}: must not use write-all permissions`, 'GitHub Actions');
  check(workflow?.jobs && typeof workflow.jobs === 'object' && Object.keys(workflow.jobs).length > 0, `${workflowPath}: must define jobs`, 'GitHub Actions');
  for (const [jobId, job] of Object.entries(workflow?.jobs ?? {})) {
    check(Boolean(job?.['runs-on']), `${workflowPath}: job ${jobId} missing runs-on`, 'GitHub Actions');
    check(Array.isArray(job?.steps) && job.steps.length > 0, `${workflowPath}: job ${jobId} missing steps`, 'GitHub Actions');
    for (const step of job?.steps ?? []) {
      if (!step.uses) continue;
      check(!/@(main|master|latest)$/.test(step.uses), `${workflowPath}: step uses unpinned ref ${step.uses}`, 'GitHub Actions');
      check(/@(?:v\d+(?:\.\d+)*|[a-f0-9]{40})$/.test(step.uses), `${workflowPath}: action ${step.uses} should be pinned to a version tag or full commit SHA`, 'GitHub Actions');
    }
  }
  check(!/\$\{\{\s*secrets\.[^}]+\s*\}\}/.test(JSON.stringify(workflow?.on ?? {})), `${workflowPath}: must not reference secrets in event filters`, 'GitHub Actions');
}
const ci = read('.github/workflows/ci.yml');
check(/dotnet test M365AgentGateway\.sln -c Release/.test(ci), 'CI must run the full .NET test suite in Release', 'CI');
check(/verify-policies\.mjs/.test(ci), 'CI must run policy verification', 'CI');
check(/apps\/admin-console/.test(ci) && /pnpm/.test(ci), 'CI must typecheck/test/build the admin console with pnpm', 'CI');
check(/playwright/i.test(ci), 'CI must run Playwright E2E checks', 'CI');
check(/mcp-stdio-bridge/.test(ci), 'CI must install/test the stdio bridge used by E2E', 'CI');
check(/scripts\/bootstrap-tools\.sh/.test(ci), 'CI must bootstrap the OPA binary for policy tests', 'CI');
const dependabot = parseYamlFile('.github/dependabot.yml', 'Dependabot');
const ecosystems = (dependabot?.updates ?? []).map((entry) => `${entry['package-ecosystem']}:${entry.directory}`);
for (const expected of ['nuget:/', 'npm:/apps/admin-console', 'github-actions:/', 'docker:/']) {
  check(ecosystems.includes(expected), `Dependabot missing update entry ${expected}`, 'Dependabot');
}

// ------------------------------------------------------------------ Examples / env template
const envExample = read('.env.example');
check(!/m365(adm|agt)_[A-Za-z0-9_-]{24,}/.test(envExample), '.env.example must not contain literal long credential values', 'Examples');
check(/Gateway__Admin__BootstrapKey/.test(envExample) && /replace|generate|<.+>|changeme/i.test(envExample), '.env.example must document the bootstrap key with placeholder guidance', 'Examples');
for (const key of ['Gateway__DataDirectory', 'Gateway__Entra__GatewayAudience', 'Gateway__Entra__AllowedClientIds__0', 'Gateway__Policy__Engine']) {
  check(envExample.includes(key), `.env.example missing ${key}`, 'Examples');
}
const prodExample = readJson('examples/appsettings.Production.example.json');
check(prodExample?.Gateway?.Admin?.AllowBootstrapKey === false, 'Production appsettings example must keep AllowBootstrapKey=false', 'Examples');
check(prodExample?.Gateway?.Entra?.AdminTenantIds?.length > 0 && prodExample?.Gateway?.AgentKeys?.MaxAgeDays > 0 && Boolean(prodExample?.Gateway?.DataProtection?.CertificatePath), 'Production appsettings example must show the three protections required at startup', 'Examples');
check(Boolean(prodExample?.AllowedHosts) && !prodExample.AllowedHosts.includes('*'), 'Production appsettings example must not use a wildcard AllowedHosts (startup refuses it)', 'Examples');
check(!prodExample?.Gateway?.Admin?.BootstrapKey, 'Production appsettings example must not include a bootstrap key', 'Examples');
check(Boolean(prodExample?.Gateway?.Entra?.GatewayAudience && prodExample?.Gateway?.Entra?.AllowedClientIds?.length), 'Production appsettings example must show Entra audience and allowed clients placeholders', 'Examples');
const mcpExample = readJson('examples/mcp-client.http.example.json');
const mcpServer = mcpExample?.mcpServers?.['m365-agent-gateway'];
check(mcpServer?.url === 'http://localhost:5080/mcp' && Boolean(mcpServer?.headers?.Authorization), 'MCP client example must show the /mcp URL and Authorization header placeholder', 'Examples');
for (const policyFile of ['read-only-standard.json', 'standard-with-approvals.json', 'strict-internal.json']) {
  const policy = readJson(`examples/policies/${policyFile}`);
  check(policy?.schemaVersion === 1 && Array.isArray(policy?.rules) && Array.isArray(policy?.allowedTenants) && policy?.rateLimits, `Example policy ${policyFile} is missing required document fields`, 'Examples');
  check(policy?.allowedTenants?.every((tenant) => tenant !== '*' && tenant !== ''), `Example policy ${policyFile} must not contain wildcard tenants`, 'Examples');
  const hasWriteTool = policy?.allowedTools?.includes('m365_send_email') || policy?.allowedTools?.includes('m365_post_teams_message');
  if (hasWriteTool) {
    check(policy?.rules?.some((rule) => rule.effect === 'deny') || policy?.rules?.some((rule) => (rule.operations ?? []).includes('write')), `Example write policy ${policyFile} should explicitly gate writes`, 'Examples');
  }
}

// Client compatibility examples: no literal keys, URL /mcp, credential sourced from environment.
const literalCredential = /m365(?:adm|agt)_[A-Za-z0-9_-]{24,}/;
const claudeExample = readJson('examples/clients/claude-code.mcp.json');
const claudeServer = claudeExample?.mcpServers?.['m365-agent-gateway'];
check(claudeServer?.type === 'http' && claudeServer?.url === 'http://localhost:5080/mcp' && String(claudeServer?.headers?.Authorization).includes('${M365_GATEWAY_AGENT_KEY}'), 'Claude Code example must declare type http, /mcp URL, and env-expanded Authorization header', 'Examples');
const openCodeExample = readJson('examples/clients/opencode.json');
const openCodeServer = openCodeExample?.mcp?.servers?.['m365-agent-gateway'];
check(openCodeServer?.type === 'remote' && openCodeServer?.oauth === false && openCodeServer?.url === 'http://localhost:5080/mcp' && String(openCodeServer?.headers?.Authorization).includes('{env:M365_GATEWAY_AGENT_KEY}'), 'OpenCode V2 example must use remote/oauth:false and env-substituted header', 'Examples');
const codexExample = read('examples/clients/codex.config.toml');
check(codexExample.includes('[mcp_servers.m365-agent-gateway]') && codexExample.includes('url = "http://localhost:5080/mcp"') && codexExample.includes('bearer_token_env_var = "M365_GATEWAY_AGENT_KEY"'), 'Codex example must use mcp_servers table, url, and bearer_token_env_var', 'Examples');
const hermesExample = yaml.parse(read('examples/clients/hermes.config.yaml'));
const hermesServer = hermesExample?.mcp_servers?.['m365-agent-gateway'];
check(hermesServer?.url === 'http://localhost:5080/mcp' && String(hermesServer?.headers?.Authorization).includes('${M365_GATEWAY_AGENT_KEY}'), 'Hermes example must declare HTTP URL and env-resolved Authorization header', 'Examples');
const bridgeExample = readJson('examples/clients/stdio-bridge.mcp.json');
const bridgeServer = bridgeExample?.mcpServers?.['m365-agent-gateway'];
check(bridgeServer?.command === 'node' && Array.isArray(bridgeServer?.args) && bridgeServer.args[0].endsWith('/apps/mcp-stdio-bridge/bridge.mjs') && String(bridgeServer?.env?.M365_GATEWAY_URL).startsWith('https://') && bridgeServer?.env?.M365_GATEWAY_AGENT_KEY === '${M365_GATEWAY_AGENT_KEY}', 'Stdio bridge example must spawn bridge.mjs with HTTPS URL and env-only key placeholder', 'Examples');
for (const examplePath of ['examples/clients/claude-code.mcp.json', 'examples/clients/codex.config.toml', 'examples/clients/opencode.json', 'examples/clients/hermes.config.yaml', 'examples/clients/stdio-bridge.mcp.json', 'examples/mcp-client.http.example.json']) {
  check(!literalCredential.test(read(examplePath)), `${examplePath} must not contain a literal credential value`, 'Examples');
}

// ------------------------------------------------------------------ Helm rendering (offline, no cluster)
function findHelm() {
  const candidates = [
    process.env.HELM_BINARY,
    path.join(root, '.tools/helm'),
    path.join(root, '.tools/helm.exe'),
    'helm',
  ].filter(Boolean);
  for (const candidate of candidates) {
    const probe = spawnSync(candidate, ['version', '--short'], { encoding: 'utf8' });
    if (!probe.error && probe.status === 0) return { binary: candidate, version: probe.stdout.trim() };
  }
  fail('Helm CLI not found. Run scripts/bootstrap-tools.sh or set HELM_BINARY. See DEVELOPMENT.md.');
  return undefined;
}

const helm = findHelm();
const helmLint = spawnSync(helm.binary, ['lint', chartDir, '--strict'], { cwd: root, encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 });
check(helmLint.status === 0, `Helm lint --strict failed: ${(helmLint.stderr || helmLint.stdout || '').trim().slice(0, 800)}`, 'Helm lint');

function renderHelm(label, values, { expectSuccess = true } = {}) {
  let directory;
  let fileArgs = [];
  if (values !== undefined) {
    directory = mkdtempSync(path.join(tmpdir(), 'm365-helm-render-'));
    const valuesFile = path.join(directory, 'values.json');
    writeFileSync(valuesFile, JSON.stringify(values));
    fileArgs = ['-f', valuesFile];
  }
  const result = spawnSync(
    helm.binary,
    ['template', 'gateway', chartDir, '--namespace', 'm365-gateway', ...fileArgs],
    { cwd: root, encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 },
  );
  if (directory) rmSync(directory, { recursive: true, force: true });
  if (result.error) fail(`helm template failed to execute for ${label}: ${result.error.message}`);
  if (expectSuccess) {
    check(result.status === 0, `helm template failed for ${label}: ${(result.stderr || result.stdout || '').trim().slice(0, 800)}`, 'Helm render');
  }
  if (result.status !== 0) return { docs: [], output: result.stdout ?? '', error: result.stderr ?? '' };
  let parsed;
  try {
    parsed = yaml.parseAllDocuments(result.stdout).map((doc) => doc.toJSON()).filter(Boolean);
  } catch (error) {
    fail(`Rendered manifests for ${label} are not valid YAML: ${error.message}`);
  }
  return { docs: parsed, output: result.stdout, error: result.stderr ?? '' };
}

const defaultRender = renderHelm('default values', undefined);
const docs = defaultRender.docs;
check(docs.length === 7, `Default Helm render should produce 7 Kubernetes objects, found ${docs.length}`, 'Helm render default');
const byKind = (kind) => docs.filter((doc) => doc?.kind === kind);
const gatewayDeployment = byKind('Deployment').find((doc) => doc.spec?.template?.spec?.containers?.some((container) => container.name === 'gateway'));
const opaDeployment = byKind('Deployment').find((doc) => doc.spec?.template?.spec?.containers?.some((container) => container.name === 'opa'));
const gatewayContainer = gatewayDeployment?.spec?.template?.spec?.containers?.find((container) => container.name === 'gateway');
const renderedEnv = Object.fromEntries((gatewayContainer?.env ?? []).map((entry) => [entry.name, entry.value]));
const renderedOpaService = byKind('Service').find((doc) => doc.metadata?.name?.endsWith('-opa'));
const gatewayService = byKind('Service').find((doc) => doc.metadata?.name?.endsWith('-opa') !== true);
const renderedPvc = byKind('PersistentVolumeClaim')[0];
const renderedConfigMap = byKind('ConfigMap')[0];
const renderedServiceAccount = byKind('ServiceAccount')[0];

check(Boolean(gatewayDeployment && opaDeployment), 'Rendered manifests must include gateway and OPA Deployments', 'Helm render gateway+OPA');
check(Boolean(gatewayContainer), 'Rendered gateway Deployment must expose a gateway container', 'Helm render gateway container');
check(gatewayDeployment?.spec?.replicas === 1 && gatewayDeployment?.spec?.strategy?.type === 'Recreate', 'Rendered gateway Deployment must use one replica and Recreate strategy', 'Helm render single-node');
check(renderedEnv.Gateway__Policy__Engine === 'Opa', 'Default Helm render with OPA enabled must select policy engine Opa', 'Helm render policy');
check(renderedEnv.Gateway__DelegatedOAuth__Enabled === 'false' && renderedEnv.Gateway__DelegatedOAuth__RedirectUri === undefined, 'Default Helm render must leave Mode A delegated OAuth disabled without a callback URI', 'Helm render delegated OAuth');
check(renderedEnv.Gateway__Http__TrustedProxies__0 === undefined, 'Default Helm render must not trust any forwarded-client-IP proxy', 'Helm render trusted proxies');
check(Boolean(renderedOpaService) && renderedEnv.Gateway__Policy__OpaBaseUrl === `http://${renderedOpaService.metadata.name}:8181`, 'Rendered OPA base URL must point at the rendered OPA Service', 'Helm render policy URL');
check(renderedConfigMap?.data?.['gateway.rego']?.trimEnd() === policyRoot.trimEnd(), 'Rendered OPA ConfigMap policy must match policies/rego/gateway.rego', 'Helm render policy content');
check(gatewayContainer?.readinessProbe?.httpGet?.path === '/health/ready' && gatewayContainer?.livenessProbe?.httpGet?.path === '/health/live', 'Rendered gateway probes must target /health/ready and /health/live', 'Helm render probes');
check(gatewayContainer?.securityContext?.readOnlyRootFilesystem === true && gatewayContainer?.securityContext?.allowPrivilegeEscalation === false, 'Rendered gateway container must stay read-only and disallow privilege escalation', 'Helm render security');
check(gatewayDeployment?.spec?.template?.spec?.securityContext?.runAsNonRoot === true, 'Rendered gateway pod must run as non-root', 'Helm render security');
check(gatewayDeployment?.spec?.template?.metadata?.annotations?.['checksum/opa-policy']?.length === 64, 'Rendered gateway Deployment must carry an OPA policy checksum annotation', 'Helm render rollout');
check(renderedPvc?.spec?.accessModes?.includes('ReadWriteOnce') === true && gatewayDeployment?.spec?.template?.spec?.volumes?.some((volume) => volume.persistentVolumeClaim?.claimName === renderedPvc.metadata.name), 'Rendered gateway must mount its single-node ReadWriteOnce PVC', 'Helm render storage');
check(renderedServiceAccount?.automountServiceAccountToken === false, 'Rendered ServiceAccount must disable token automounting', 'Helm render service account');
check(gatewayDeployment?.spec?.template?.spec?.containers?.every((container) => (container.resources?.requests && container.resources?.limits)), 'Rendered gateway containers must declare resource requests and limits', 'Helm render resources');
check(Boolean(gatewayService?.spec?.selector) && Object.entries(gatewayService.spec.selector).every(([key, value]) => gatewayDeployment?.spec?.template?.metadata?.labels?.[key] === value), 'Rendered gateway Service selector must match the Deployment pod labels', 'Helm render selector');
const renderedOpaContainer = opaDeployment?.spec?.template?.spec?.containers?.find((container) => container.name === 'opa');
check(renderedOpaContainer?.securityContext?.readOnlyRootFilesystem === true && renderedOpaContainer?.securityContext?.allowPrivilegeEscalation === false && renderedOpaContainer?.securityContext?.capabilities?.drop?.includes('ALL'), 'Rendered OPA container must be read-only with dropped capabilities and no privilege escalation', 'Helm render OPA hardening');

// Alternative deployment: no sidecar, ingress/network policy/existing secret/existing claim.
const variant = renderHelm('sidecar disabled + ingress + external secret/claim', {
  opa: { enabled: false },
  policy: { engine: '' },
  delegatedOAuth: {
    enabled: true,
    redirectUri: 'https://gateway.example.test/oauth/delegated/callback',
    sessionTtlMinutes: 30,
    authorizationRequestTtlMinutes: 10,
  },
  http: { trustedProxies: ['10.244.0.0/16', '10.245.0.0/16'] },
  ingress: {
    enabled: true,
    className: 'nginx',
    hosts: [{ host: 'gateway.example.test', paths: [{ path: '/', pathType: 'Prefix' }] }],
  },
  networkPolicy: { enabled: true },
  production: {
    adminTenantIds: ['11111111-1111-4111-8111-111111111111'],
    agentKeyMaxAgeDays: 90,
    keyRingCertificate: { secretName: 'gateway-keyring' },
  },
  existingSecret: 'm365-gateway-secrets',
  persistence: { existingClaim: 'precreated-data' },
  extraEnv: [{ name: 'Gateway__Telemetry__OtlpEndpoint', value: 'http://otel-collector:4317' }],
});
const variantKinds = variant.docs.map((doc) => doc?.kind);
const variantGateway = variant.docs.find((doc) => doc?.kind === 'Deployment');
const variantContainer = variantGateway?.spec?.template?.spec?.containers?.find((container) => container.name === 'gateway');
const variantEnv = Object.fromEntries((variantContainer?.env ?? []).map((entry) => [entry.name, entry.value]));
check(!variant.docs.some((doc) => doc?.kind === 'ConfigMap') && variant.docs.filter((doc) => doc?.kind === 'Deployment').length === 1, 'Disabling OPA sidecar must omit OPA Deployment and ConfigMap', 'Helm render OPA disabled');
check(variantEnv.Gateway__Policy__Engine === 'BuiltIn' && variantEnv.Gateway__Policy__OpaBaseUrl === undefined, 'Disabling OPA sidecar with empty policy.engine must select BuiltIn without an OPA URL', 'Helm render OPA disabled');
check(variantKinds.includes('Ingress') && variantKinds.includes('NetworkPolicy'), 'Variant render must include Ingress and NetworkPolicy', 'Helm render ingress/network policy');
check(!variantKinds.includes('PersistentVolumeClaim') && variantGateway?.spec?.template?.spec?.volumes?.some((volume) => volume.persistentVolumeClaim?.claimName === 'precreated-data'), 'Existing-claim render must not create a PVC and must mount the provided claim', 'Helm render existing claim');
check(variantContainer?.envFrom?.some((entry) => entry.secretRef?.name === 'm365-gateway-secrets'), 'Rendered gateway must mount existingSecret via envFrom', 'Helm render secret');
check(variantEnv.Gateway__Telemetry__OtlpEndpoint === 'http://otel-collector:4317', 'Rendered gateway must include extraEnv entries', 'Helm render extraEnv');
check(variantEnv.Gateway__DelegatedOAuth__Enabled === 'true' && variantEnv.Gateway__DelegatedOAuth__RedirectUri === 'https://gateway.example.test/oauth/delegated/callback' && variantEnv.Gateway__DelegatedOAuth__SessionTtlMinutes === '30', 'Variant render must pass configured Mode A OAuth settings as environment values', 'Helm render delegated OAuth');
check(variantEnv.Gateway__Entra__AdminTenantIds__0 === '11111111-1111-4111-8111-111111111111' && variantEnv.Gateway__AgentKeys__MaxAgeDays === '90' && variantEnv.Gateway__DataProtection__CertificatePath === '/run/keyring/keyring.pfx', 'Variant render must pass the three required production protections', 'Helm render production requirements');
const keyRingPassword = variantContainer?.env?.find((entry) => entry.name === 'Gateway__DataProtection__CertificatePassword');
check(keyRingPassword?.value === undefined && keyRingPassword?.valueFrom?.secretKeyRef?.name === 'gateway-keyring' && keyRingPassword.valueFrom.secretKeyRef.key === 'password', 'Key-ring certificate password must come from the Secret', 'Helm render production requirements');
const keyRingVolume = variantGateway?.spec?.template?.spec?.volumes?.find((volume) => volume.name === 'keyring-certificate');
check(keyRingVolume?.secret?.secretName === 'gateway-keyring' && variantContainer?.volumeMounts?.some((mount) => mount.name === 'keyring-certificate' && mount.mountPath === '/run/keyring' && mount.readOnly === true), 'Key-ring certificate must be mounted read-only from the Secret', 'Helm render production requirements');
check(variantEnv.Gateway__Http__TrustedProxies__0 === '10.244.0.0/16' && variantEnv.Gateway__Http__TrustedProxies__1 === '10.245.0.0/16', 'Variant render must pass trusted proxy CIDRs as indexed environment values', 'Helm render trusted proxies');

// Schema guardrails must reject unsafe single-node/image overrides before rendering to a cluster.
const rejectedTenant = renderHelm('production.adminTenantIds must be GUIDs', { production: { adminTenantIds: ['contoso.onmicrosoft.com'] } }, { expectSuccess: false });
check(rejectedTenant.error.includes('adminTenantIds'), 'Helm values schema must reject an administrator tenant that is not a GUID', 'Helm schema guardrails');
const rejectedKeyAge = renderHelm('production.agentKeyMaxAgeDays=0 should fail schema', { production: { agentKeyMaxAgeDays: 0 } }, { expectSuccess: false });
check(rejectedKeyAge.error.includes('agentKeyMaxAgeDays'), 'Helm values schema must reject disabled agent key expiry', 'Helm schema guardrails');
const rejectedReplicas = renderHelm('replicaCount=2 should fail schema', { replicaCount: 2 }, { expectSuccess: false });
check(rejectedReplicas.error.includes('replicaCount'), 'Helm values schema must reject replicaCount other than 1', 'Helm schema guardrails');
const rejectedLatestTag = renderHelm('image.tag=latest should fail schema', { image: { repository: 'm365-agent-gateway', tag: 'latest' } }, { expectSuccess: false });
check(rejectedLatestTag.error.includes('latest') || rejectedLatestTag.error.includes('tag'), 'Helm values schema must reject the :latest image tag', 'Helm schema guardrails');
const rejectedHttpCallback = renderHelm('delegatedOAuth.redirectUri=http should fail schema', { delegatedOAuth: { enabled: true, redirectUri: 'http://gateway.example.test/oauth/delegated/callback' } }, { expectSuccess: false });
check(rejectedHttpCallback.error.includes('redirectUri') || rejectedHttpCallback.error.includes('pattern'), 'Helm values schema must reject a plain-HTTP Mode A callback URI', 'Helm schema guardrails');

// ------------------------------------------------------------------ CI kind install and Production startup (AGW-OPS-002)
// Mirrors ProductionRequirements and GatewayConfigurationValidator for the settings a Production pod receives.
// It inspects rendered environment variables only; it does not start the gateway.
function productionStartupGaps(env) {
  const value = (name) => env[name]?.value;
  const gaps = [];
  if (!/^https:\/\/[^/\s]+$/.test(value('Gateway__PublicBaseUrl') ?? '')) gaps.push('Gateway__PublicBaseUrl must be an absolute HTTPS origin');
  if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value('Gateway__Entra__AdminTenantIds__0') ?? '')) gaps.push('Gateway__Entra__AdminTenantIds__0 must be a tenant GUID');
  const maxAge = Number(value('Gateway__AgentKeys__MaxAgeDays'));
  if (!Number.isInteger(maxAge) || maxAge < 1 || maxAge > 3650) gaps.push('Gateway__AgentKeys__MaxAgeDays must be 1 to 3650');
  if (!value('Gateway__DataProtection__CertificatePath')) gaps.push('Gateway__DataProtection__CertificatePath is required');
  if (!env.Gateway__DataProtection__CertificatePassword?.valueFrom?.secretKeyRef?.name) gaps.push('Gateway__DataProtection__CertificatePassword must come from a Secret');
  if (['LocalDeveloper', 'Demo'].includes(value('Gateway__DeploymentMode'))) gaps.push('Gateway__DeploymentMode must be a production mode');
  const hosts = (value('AllowedHosts') ?? '').split(';');
  if (hosts.length === 0 || hosts.some((host) => host === '' || host.includes('*'))) gaps.push('AllowedHosts must list exact hostnames');
  if (env.Gateway__Admin__BootstrapKey || value('Gateway__Admin__AllowBootstrapKey') === 'true') gaps.push('the bootstrap administrator must stay off');
  return gaps;
}
const kindValues = parseYamlFile('deploy/helm/ci/kind-values.yaml', 'CI kind values');
const kindRender = renderHelm('CI kind install values', kindValues);
const kindDeployment = kindRender.docs.find((doc) => doc?.kind === 'Deployment' && doc.spec?.template?.spec?.containers?.some((container) => container.name === 'gateway'));
const kindGatewayContainer = kindDeployment?.spec?.template?.spec?.containers?.find((container) => container.name === 'gateway');
const kindEnv = Object.fromEntries((kindGatewayContainer?.env ?? []).map((entry) => [entry.name, entry]));
check(kindDeployment?.metadata?.name === 'gateway-m365-agent-gateway', 'Rendered gateway Deployment for release "gateway" must be named gateway-m365-agent-gateway (CI probes it by name)', 'CI kind install');
check(kindEnv.ASPNETCORE_ENVIRONMENT?.value === 'Production' && kindEnv.Gateway__DeploymentMode?.value === 'KubernetesSingleNode', 'CI kind render must run Production in KubernetesSingleNode mode', 'CI kind install');
check(productionStartupGaps(kindEnv).length === 0, `CI kind render must satisfy Production startup checks: ${productionStartupGaps(kindEnv).join('; ')}`, 'CI kind install');
check(kindDeployment?.spec?.template?.spec?.volumes?.some((volume) => volume.secret?.secretName === 'gateway-keyring'), 'CI kind render must mount the key ring Secret', 'CI kind install');
const defaultEnvEntries = Object.fromEntries((gatewayContainer?.env ?? []).map((entry) => [entry.name, entry]));
check(productionStartupGaps(defaultEnvEntries).length > 0, 'Default Helm values must not pass Production startup checks (no tenant, key ring, public origin or key expiry is configured by default)', 'CI kind install');
const ciWorkflow = read('.github/workflows/ci.yml');
const kindJob = parseYamlFile('.github/workflows/ci.yml', 'GitHub Actions')?.jobs?.['helm-kind-install'];
check(Boolean(kindJob), 'ci.yml must define the helm-kind-install job (AGW-OPS-002)', 'CI kind install');
check(/helm\/kind-action@a1b0e391336a6ee6713a0583f8c6240d70863de3 # v1\.12\.0/.test(ciWorkflow) && /azure\/setup-helm@2f5e7bc67f1f9972ab16657bb795f36d8f04de0e # v5\.1\.0/.test(ciWorkflow), 'ci.yml must pin helm/kind-action v1.12.0 and azure/setup-helm v5.1.0 to the commit SHAs verified with gh api', 'CI kind install');
check(ciWorkflow.includes('helm upgrade --install gateway deploy/helm/m365-agent-gateway') && ciWorkflow.includes('-f deploy/helm/ci/kind-values.yaml'), 'ci.yml must install the chart with deploy/helm/ci/kind-values.yaml', 'CI kind install');
check(ciWorkflow.includes('kubectl -n m365-gateway exec deploy/gateway-m365-agent-gateway -c gateway -- curl -fsS http://127.0.0.1:8080/health/ready'), 'ci.yml must probe /health/ready inside the gateway container', 'CI kind install');
check(/RUNNER_TEMP[\s\S]*openssl pkcs12 -export/.test(ciWorkflow) && !existsSync(path.join(root, 'deploy/helm/ci/keyring.pfx')), 'The CI key ring must be generated under RUNNER_TEMP and never committed', 'CI kind install');
check(!/--from-literal=password=(?!"\$password")/.test(ciWorkflow), 'ci.yml must not put a literal key-ring password in a command', 'CI kind install');

// ------------------------------------------------------------------ Reverse proxy and TLS references (AGW-OPS-006)
// Static rules only: nginx and Caddy are not run here. The files are examples with REPLACE_* placeholders.
const nginxConf = read('deploy/reverse-proxy/nginx.conf.example');
const caddyConf = read('deploy/reverse-proxy/Caddyfile.example');
const proxySecretPattern = /BEGIN (RSA |EC |OPENSSH |)?PRIVATE KEY|m365(adm|agt)_[A-Za-z0-9_-]{24,}/;
check(!proxySecretPattern.test(nginxConf) && !proxySecretPattern.test(caddyConf), 'Reverse-proxy examples must not contain private keys or gateway credentials', 'Reverse proxy');
check(/^\s*ssl_protocols TLSv1\.2 TLSv1\.3;$/m.test(nginxConf) && (nginxConf.match(/ssl_protocols/g) ?? []).length === 1, 'nginx example must allow only TLS 1.2 and 1.3', 'Reverse proxy TLS');
check(/return 308 https:\/\/\$host\$request_uri;/.test(nginxConf) && /listen 80;/.test(nginxConf), 'nginx example must redirect plain HTTP to HTTPS and serve nothing over HTTP', 'Reverse proxy TLS');
check(/add_header Strict-Transport-Security "max-age=31536000" always;/.test(nginxConf) && /Strict-Transport-Security/.test(caddyConf), 'Reverse-proxy examples must send Strict-Transport-Security', 'Reverse proxy TLS');
check(/server_tokens off;/.test(nginxConf) && /-Server/.test(caddyConf), 'Reverse-proxy examples must hide the server version header', 'Reverse proxy hardening');
check(/client_max_body_size 1m;/.test(nginxConf) && /max_size 1MB/.test(caddyConf), 'Reverse-proxy examples must cap request bodies', 'Reverse proxy hardening');
check(/proxy_set_header X-Forwarded-For \$remote_addr;/.test(nginxConf) && /header_up X-Forwarded-For \{remote_host\}/.test(caddyConf), 'Reverse-proxy examples must overwrite X-Forwarded-For with the connecting address', 'Reverse proxy forwarded headers');
check(/proxy_set_header X-Forwarded-Proto \$scheme;/.test(nginxConf) && /header_up X-Forwarded-Proto \{scheme\}/.test(caddyConf), 'Reverse-proxy examples must set X-Forwarded-Proto from the TLS listener', 'Reverse proxy forwarded headers');
check(/proxy_set_header Host \$host;/.test(nginxConf) && /header_up Host \{host\}/.test(caddyConf), 'Reverse-proxy examples must forward the public Host name (AllowedHosts must match it)', 'Reverse proxy forwarded headers');
for (const route of ['/mcp', '/oauth/delegated/', '/api/admin/', '/admin/']) {
  check(nginxConf.includes(route), `nginx example must route ${route}`, 'Reverse proxy routes');
}
for (const route of ['/mcp', '/oauth/delegated/*', '/api/admin', '/admin']) {
  check(caddyConf.includes(route), `Caddy example must route ${route}`, 'Reverse proxy routes');
}
check(/location = \/mcp \{\s*proxy_buffering off;/.test(nginxConf), 'nginx example must disable buffering for /mcp streams', 'Reverse proxy streaming');
check(/flush_interval -1/.test(caddyConf), 'Caddy example must disable response buffering for /mcp streams', 'Reverse proxy streaming');
check(/location \^~ \/health\/ \{\s*return 404;\s*\}/.test(nginxConf) && /handle \/health\/\* \{\s*respond 404\s*\}/.test(caddyConf), 'Reverse-proxy examples must not publish health probes', 'Reverse proxy routes');
check(/location \/ \{\s*return 404;\s*\}/.test(nginxConf) && /handle \{\s*respond 404\s*\}/.test(caddyConf), 'Reverse-proxy examples must return 404 for every path outside the gateway surface', 'Reverse proxy routes');
check(/location \^~ \/api\/admin\/ \{\s*allow [^;]+;\s*deny all;/.test(nginxConf) && /location \^~ \/admin\/ \{\s*allow [^;]+;\s*deny all;/.test(nginxConf), 'nginx example must restrict the administrator API and console by network', 'Reverse proxy admin');
check(/limit_req_zone \$binary_remote_addr zone=gateway_oauth/.test(nginxConf) && /limit_req zone=gateway_oauth/.test(nginxConf), 'nginx example must rate-limit /oauth/delegated at the edge', 'Reverse proxy OAuth');
check(/server \S*REPLACE_GATEWAY_ADDRESS:8080;/.test(nginxConf) && /reverse_proxy REPLACE_GATEWAY_ADDRESS:8080/.test(caddyConf), 'Reverse-proxy upstream must be a placeholder for a private gateway address on port 8080', 'Reverse proxy upstream');
check(!/proxy_pass https?:\/\/(?!m365_gateway)/.test(nginxConf), 'nginx example must proxy only to the gateway upstream', 'Reverse proxy upstream');

// ------------------------------------------------------------------ Gateway egress NetworkPolicy (AGW-OPS-008)
check(defaultRender.docs.every((doc) => doc?.kind !== 'NetworkPolicy'), 'Default Helm render must not create NetworkPolicy objects (egress restriction is opt-in)', 'Helm egress policy');
const egressRender = renderHelm('egress restricted to DNS, OPA and HTTPS ranges', { networkPolicy: { enabled: false, egress: { enabled: true, ipBlocks: ['192.0.2.0/24', '2001:db8:1::/48'] } } });
const egressPolicy = egressRender.docs.find((doc) => doc?.kind === 'NetworkPolicy' && String(doc.metadata?.name).endsWith('-egress'));
const egressRules = egressPolicy?.spec?.egress ?? [];
check(Boolean(egressPolicy) && JSON.stringify(egressPolicy.spec?.policyTypes) === '["Egress"]', 'Egress NetworkPolicy must exist and restrict only Egress', 'Helm egress policy');
check(egressPolicy?.spec?.podSelector?.matchLabels?.['app.kubernetes.io/component'] === 'gateway', 'Egress NetworkPolicy must select gateway pods only', 'Helm egress policy');
const dnsRule = egressRules.find((rule) => rule.ports?.some((port) => port.port === 53));
check(dnsRule?.to?.[0]?.namespaceSelector?.matchLabels?.['kubernetes.io/metadata.name'] === 'kube-system' && dnsRule.ports.some((port) => port.protocol === 'UDP'), 'Egress policy must allow DNS (UDP and TCP 53) to the configured resolver only', 'Helm egress policy');
const opaRule = egressRules.find((rule) => rule.ports?.some((port) => port.port === 8181));
check(opaRule?.to?.[0]?.podSelector?.matchLabels?.['app.kubernetes.io/component'] === 'opa', 'Egress policy must allow TCP 8181 to the OPA pods only', 'Helm egress policy');
const httpsRule = egressRules.find((rule) => rule.ports?.some((port) => port.port === 443));
check(JSON.stringify(httpsRule?.to?.map((target) => target.ipBlock?.cidr)) === '["192.0.2.0/24","2001:db8:1::/48"]', 'Egress policy must allow HTTPS only to the configured Entra and Graph ranges', 'Helm egress policy');
check(egressRules.every((rule) => (rule.ports ?? []).every((port) => [53, 8181, 443].includes(port.port))), 'Egress policy must not open any port beyond DNS, OPA and HTTPS', 'Helm egress policy');
check(egressRules.every((rule) => !(rule.to ?? []).some((target) => target.ipBlock?.cidr === '0.0.0.0/0' || target.ipBlock?.cidr === '::/0')), 'Egress policy must not contain an open ipBlock', 'Helm egress policy');
const noRanges = renderHelm('egress enabled with no ranges must fail', { networkPolicy: { egress: { enabled: true, ipBlocks: [] } } }, { expectSuccess: false });
check(noRanges.error.includes('networkPolicy.egress.ipBlocks must list'), 'Helm render must refuse egress restriction without Entra and Graph ranges', 'Helm egress guardrails');
const openRanges = renderHelm('egress enabled with 0.0.0.0/0 must fail', { networkPolicy: { egress: { enabled: true, ipBlocks: ['0.0.0.0/0'] } } }, { expectSuccess: false });
check(openRanges.error.includes('must not contain 0.0.0.0/0'), 'Helm render must refuse an open egress range', 'Helm egress guardrails');

// ------------------------------------------------------------------ Azure reference deployment (AGW-OPS-007)
// Static only: the Bicep compiler, az CLI and Azure were not used. Checks structure, secure defaults and the
// Production settings, and that no secret value is present in the template or the parameter example.
const bicep = read('deploy/azure/main.bicep');
const azureParameters = readJson('deploy/azure/main.parameters.example.json');
const azureReadme = read('deploy/azure/README.md');
const bicepCode = bicep.split('\n').map((line) => line.replace(/(^|\s)\/\/.*$/, '$1')).join('\n');
const requiredBicepTerms = [
  ['Microsoft.App/containerApps@', 'Container App resource'],
  ['Microsoft.App/managedEnvironments@', 'Container Apps environment'],
  ['Microsoft.ManagedIdentity/userAssignedIdentities@', 'user-assigned managed identity'],
  ['Microsoft.KeyVault/vaults@', 'Key Vault'],
  ['Microsoft.Authorization/roleAssignments@', 'role assignment for the identity'],
  ["'4633458b-17de-408a-b874-0445c86b69e6'", 'Key Vault Secrets User role definition'],
  ['enableRbacAuthorization: true', 'Key Vault RBAC authorization'],
  ['enablePurgeProtection: true', 'Key Vault purge protection'],
  ["defaultAction: 'Deny'", 'Key Vault deny-by-default network ACL'],
  ['allowInsecure: false', 'no plain-HTTP ingress'],
  ['minReplicas: 1', 'single replica minimum'],
  ['maxReplicas: 1', 'single replica maximum'],
  ["activeRevisionsMode: 'Single'", 'single active revision'],
  ['keyVaultUrl:', 'Key Vault secret reference'],
  ['@secure()\nparam storageAccountKey string', 'secure storage account key parameter'],
  ['Gateway__DataProtection__CertificatePassword', 'key-ring password from a secret'],
  ["secretRef: 'keyring-password'", 'key-ring password secret reference'],
  ["value: 'Production'", 'Production environment'],
  ['Gateway__PublicBaseUrl', 'public HTTPS origin'],
  ['Gateway__Entra__AdminTenantIds__0', 'administrator tenant pin'],
  ['Gateway__AgentKeys__MaxAgeDays', 'agent key expiry'],
  ['Gateway__DataProtection__CertificatePath', 'key-ring certificate path'],
  ["value: 'BuiltIn'", 'BuiltIn policy engine (no unmounted OPA dependency)'],
  ["path: '/health/ready'", 'readiness probe'],
  ["path: '/health/live'", 'liveness probe'],
  ["value: 'SingleNode'", 'single-node deployment mode'],
];
for (const [term, label] of requiredBicepTerms) {
  check(bicep.includes(term), `Azure reference must include ${label} (${term})`, 'Azure reference');
}
check((bicepCode.match(/listKeys\(\)/g) ?? []).length === 1 && /sharedKey: logs\.listKeys\(\)\.primarySharedKey/.test(bicepCode), 'Azure reference may read a key only for the Log Analytics shared key; no storage or vault key is listed', 'Azure reference secrets');
check(!/AccountKey=|password:\s*'[^']+'|m365(adm|agt)_[A-Za-z0-9_-]{24,}|BEGIN (RSA |EC )?PRIVATE KEY/.test(bicepCode), 'Azure reference must not contain a literal key, password or gateway credential', 'Azure reference secrets');
check(!/\bplaintext\b|\bsecureValue\b/i.test(bicepCode), 'Azure reference must not expose plaintext secret values', 'Azure reference secrets');
// Parameters without a default value must appear in the example; defaulted parameters may be omitted.
const bicepParams = [...bicep.matchAll(/^param (\w+) [^=\n]*$/gm)].map((match) => match[1]);
const secureParams = [...bicep.matchAll(/@secure\(\)\s*\nparam (\w+) /g)].map((match) => match[1]);
const exampleParams = Object.keys(azureParameters?.parameters ?? {});
check(bicepParams.filter((name) => !secureParams.includes(name)).every((name) => exampleParams.includes(name)), 'Every required non-secret Bicep parameter must appear in main.parameters.example.json', 'Azure parameters');
check(secureParams.every((name) => !exampleParams.includes(name)), 'Secure Bicep parameters must not appear in the parameter example', 'Azure parameters');
for (const [name, entry] of Object.entries(azureParameters?.parameters ?? {})) {
  const values = Array.isArray(entry.value) ? entry.value : [entry.value];
  for (const value of values) {
    if (typeof value !== 'string') continue;
    check(!/^[0-9a-f]{8}-[0-9a-f]{4}-/i.test(value), `main.parameters.example.json ${name} must be a placeholder, not a GUID`, 'Azure parameters');
    check(!/m365(adm|agt)_/.test(value), `main.parameters.example.json ${name} must not contain a gateway credential`, 'Azure parameters');
  }
}
const bicepBalance = (code, open, close) => (code.match(new RegExp(`\\${open}`, 'g')) ?? []).length - (code.match(new RegExp(`\\${close}`, 'g')) ?? []).length;
const strippedBicep = bicepCode.replace(/'[^'\n]*'/g, "''");
check(bicepBalance(strippedBicep, '{', '}') === 0 && bicepBalance(strippedBicep, '[', ']') === 0 && bicepBalance(strippedBicep, '(', ')') === 0, 'Azure reference Bicep braces, brackets and parentheses must balance', 'Azure reference syntax');
check(/NOT EXECUTED/.test(bicep) && /Not executed/.test(azureReadme) && /not verified/i.test(azureReadme), 'Azure reference files must state that nothing was executed and what was not verified', 'Azure reference');

// ------------------------------------------------------------------ Alerts and dashboard (AGW-SEC-009, AGW-OBS-006)
// Every metric name and label value in the alert rules and dashboard must come from the code: the metric must be
// an instrument declared in GatewayTelemetry.cs, and each label value must be one the gateway can emit.
const telemetrySource = read('src/M365Gateway.Infrastructure/Observability/GatewayTelemetry.cs');
const instruments = [...telemetrySource.matchAll(/Meter\.Create(Counter|Histogram)<\w+>\("([^"]+)"(?:[^)]*?unit: "([^"]+)")?/g)]
  .map((match) => ({ kind: match[1], name: match[2], unit: match[3] }));
const exportedMetrics = new Set();
for (const instrument of instruments) {
  let base = instrument.name.replace(/\./g, '_');
  if (instrument.unit === 'ms') base += '_milliseconds';
  if (instrument.kind === 'Counter') base += '_total';
  exportedMetrics.add(base);
  if (instrument.kind === 'Histogram') for (const suffix of ['_bucket', '_sum', '_count']) exportedMetrics.add(base + suffix);
}
check(instruments.length === 5, `GatewayTelemetry.cs should declare 5 instruments (found ${instruments.length})`, 'Alerts');
const toolContracts = read('src/M365Gateway.Core/Tools/ToolContracts.cs');
const statusBlock = toolContracts.slice(toolContracts.indexOf('class ToolResultStatuses'), toolContracts.indexOf('\n}', toolContracts.indexOf('class ToolResultStatuses')));
const emittableStatuses = new Set([...statusBlock.matchAll(/const string \w+ = "([^"]+)";/g)].map((match) => match[1]));
const policyModels = read('src/M365Gateway.Core/Policy/PolicyModels.cs');
const policyEnum = policyModels.slice(policyModels.indexOf('enum PolicyOutcome'), policyModels.indexOf('}', policyModels.indexOf('enum PolicyOutcome')));
const emittableOutcomes = new Set([...policyEnum.matchAll(/^\s+(\w+),?$/gm)].map((match) => match[1]).filter((name) => name !== 'enum').map((name) => name.toLowerCase()));
const authHandler = read('src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs');
const emittableCategories = new Set([...authHandler.matchAll(/RejectAsync\("[^"]*", "([^"]+)", "/g)].map((match) => match[1]));
const alertDocument = yaml.parse(read('deploy/observability/prometheus-alerts.yaml'));
const alertRules = (alertDocument?.groups ?? []).flatMap((group) => group.rules ?? []);
const dashboard = readJson('deploy/observability/grafana-dashboard.json');
const expressions = [
  ...alertRules.map((rule) => ({ where: `alert ${rule.alert}`, expr: String(rule.expr ?? '') })),
  ...(dashboard?.panels ?? []).flatMap((panel) => (panel.targets ?? []).map((target) => ({ where: `panel ${panel.title}`, expr: String(target.expr ?? '') }))),
];
check(alertRules.length >= 5, 'Alert rule file must define at least five rules', 'Alerts');
for (const family of ['AuthFailure', 'Denial', 'Approval']) {
  check(alertRules.some((rule) => String(rule.alert).includes(family)), `Alert rules must cover ${family} signals (AGW-SEC-009)`, 'Alerts');
}
for (const rule of alertRules) {
  check(Boolean(rule.labels?.severity) && Boolean(rule.annotations?.summary) && Boolean(rule.annotations?.description), `Alert ${rule.alert} must have severity, summary and description`, 'Alerts');
  check(typeof rule.expr === 'string' && rule.expr.trim().length > 0, `Alert ${rule.alert} must have an expression`, 'Alerts');
}
for (const { where, expr } of expressions) {
  for (const metric of expr.match(/\bgateway_[a-z_]+\b/g) ?? []) {
    check(exportedMetrics.has(metric), `${where} uses ${metric}, which is not an instrument in GatewayTelemetry.cs`, 'Alerts metrics');
  }
  for (const [, label, value] of expr.matchAll(/(\w+)="([^"]*)"/g)) {
    if (label === 'status') check(emittableStatuses.has(value), `${where} selects status="${value}", which ToolResultStatuses does not define`, 'Alerts labels');
    else if (label === 'outcome') check(emittableOutcomes.has(value), `${where} selects outcome="${value}", which PolicyOutcome does not produce`, 'Alerts labels');
    else if (label === 'category') check(emittableCategories.has(value), `${where} selects category="${value}", which the authentication handler never reports`, 'Alerts labels');
  }
  const pairs = { '(': ')', '[': ']', '{': '}' };
  const stack = [];
  let balanced = true;
  for (const char of expr.replace(/"[^"]*"/g, '""')) {
    if (pairs[char]) stack.push(pairs[char]);
    else if (Object.values(pairs).includes(char)) balanced = balanced && stack.pop() === char;
  }
  check(balanced && stack.length === 0, `${where} expression has unbalanced brackets`, 'Alerts syntax');
  check(!/approval_transitions/.test(expr), `${where} must not use gateway.approval.transitions, which these rules do not use`, 'Alerts metrics');
}
check((dashboard?.panels ?? []).length >= 8 && dashboard.panels.every((panel) => Array.isArray(panel.targets) && panel.targets.length > 0), 'Dashboard must have at least eight panels, each with at least one query', 'Dashboard');
check(new Set((dashboard?.panels ?? []).map((panel) => panel.title)).size === (dashboard?.panels ?? []).length, 'Dashboard panel titles must be unique', 'Dashboard');
check(dashboard?.templating?.list?.some((variable) => variable.name === 'datasource' && variable.type === 'datasource'), 'Dashboard must take its Prometheus data source as a variable', 'Dashboard');
const panelJson = JSON.stringify(dashboard?.panels ?? []);
check(panelJson.includes('"uid":"${datasource}"') && !/"uid":"(?!\$\{datasource\})/.test(panelJson), 'Dashboard panels must reference the data source variable, not a fixed UID', 'Dashboard');

// ------------------------------------------------------------------ Load and soak harness (AGW-PERF-001)
const harness = read('scripts/load/mcp-load.mjs');
const perfDoc = read('docs/PERFORMANCE.md');
const harnessImports = [...harness.matchAll(/from '([^']+)'/g)].map((match) => match[1]);
check(harnessImports.length > 0 && harnessImports.every((spec) => spec.startsWith('node:')), 'Load harness may import only Node built-in modules', 'Load harness');
check(/seconds: 10,/.test(harness) && /maxSeconds: 3600/.test(harness) && /concurrency: 4\b/.test(harness), 'Load harness default run must be short (10 s, 4 clients) with a bounded maximum', 'Load harness');
check(!/spawn\(\s*['"](docker|kind|az|helm|kubectl)['"]/.test(harness), 'Load harness must not start container, cluster or cloud commands', 'Load harness');
check(/sloPublished: false/.test(harness), 'Load harness output must state that no SLO is published', 'Load harness');
check(/ASPNETCORE_ENVIRONMENT: 'Development'/.test(harness) && /Gateway__Http__PreAuthRequestsPerMinute: '0'/.test(harness), 'Load harness must run the Development mock-provider server with the pre-authentication limiter disabled', 'Load harness');
check(/127\.0\.0\.1/.test(harness) && !/0\.0\.0\.0/.test(harness), 'Load harness must bind and target loopback only', 'Load harness');
check(perfDoc.includes('No service-level objective is published') && /not a benchmark claim/.test(perfDoc), 'docs/PERFORMANCE.md must state that no SLO is published and the numbers are not a benchmark claim', 'Load harness');
check(!/\bp(50|90|95|99)\s*(<|<=|≤|under|below)\s*\d/i.test(perfDoc), 'docs/PERFORMANCE.md must not state latency objectives', 'Load harness');
check(/scripts\/test\/load-harness\.test\.mjs/.test(ciWorkflow), 'CI must run the load harness helper tests', 'Load harness');
check(existsSync(path.join(root, 'scripts/test/load-harness.test.mjs')), 'Load harness helper tests must exist', 'Load harness');

const totalChecks = checks.length;
if (problems.length > 0) {
  console.error('Deployment asset verification failed:');
  for (const problem of problems) console.error(`  ✗ ${problem}`);
  fail(`${problems.length} deployment asset problem(s) found across ${totalChecks} checks`);
}
console.log(`Checked Dockerfile, .dockerignore, Compose, Helm chart (${expectedTemplates.length} templates + helpers + OPA policy), ${workflows.length} workflows, Dependabot, and example configs.`);
console.log(`${totalChecks} checks passed, including Helm ${helm.version} lint --strict and template/schema rendering for default and alternate values.`);
console.log('Not exercised by this verifier: Docker image build, Compose up, Kubernetes cluster install, GitHub Actions execution, Bicep compilation, Azure deployment, and nginx or Caddy.');
console.log('deployment asset verification passed');
