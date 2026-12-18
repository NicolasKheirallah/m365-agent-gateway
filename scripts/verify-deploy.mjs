#!/usr/bin/env node
import { existsSync, readFileSync } from 'node:fs';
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
check(/corepack prepare pnpm@12\.29\.0/.test(dockerfile), 'Dockerfile must activate the pinned pnpm version', 'Dockerfile pnpm');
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
      check(/@v\d+(\.\d+)*$/.test(step.uses), `${workflowPath}: action ${step.uses} should be pinned to a version tag (pin full SHA before production use)`, 'GitHub Actions');
    }
  }
  check(!/\$\{\{\s*secrets\.[^}]+\s*\}\}/.test(JSON.stringify(workflow?.on ?? {})), `${workflowPath}: must not reference secrets in event filters`, 'GitHub Actions');
}
const ci = read('.github/workflows/ci.yml');
check(/dotnet test M365AgentGateway\.sln -c Release/.test(ci), 'CI must run the full .NET test suite in Release', 'CI');
check(/verify-policies\.mjs/.test(ci), 'CI must run policy verification', 'CI');
check(/apps\/admin-console/.test(ci) && /pnpm/.test(ci), 'CI must typecheck/test/build the admin console with pnpm', 'CI');
check(/playwright/i.test(ci), 'CI must run Playwright E2E checks', 'CI');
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

const totalChecks = checks.length;
if (problems.length > 0) {
  console.error('Deployment asset verification failed:');
  for (const problem of problems) console.error(`  ✗ ${problem}`);
  fail(`${problems.length} deployment asset problem(s) found across ${totalChecks} checks`);
}
console.log(`Checked Dockerfile, .dockerignore, Compose, Helm chart (${expectedTemplates.length} templates + helpers + OPA policy), ${workflows.length} workflows, Dependabot, and example configs.`);
console.log(`${totalChecks} static checks passed. Runtime not exercised: Docker, Kubernetes/Helm, and GitHub Actions were not run by this verifier.`);
console.log('deployment asset verification passed');
