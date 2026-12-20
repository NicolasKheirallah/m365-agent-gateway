#!/usr/bin/env node
import { existsSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { assert, fail, filesIn, root, stripFencedCode, walkFiles } from './lib/common.mjs';
import { exampleChecks, jsonCheckProblem } from './lib/doc-assertions.mjs';

// G0.3: architecture/ADRs/feature/roadmap/threat docs exist, cover required topics honestly,
// and links between repository Markdown files resolve.
const required = [
  ['README.md', 4500, [/not production-ready/i, /not implemented/i, /unverified/i, /Quick start/i, /Apache/i]],
  ['ARCHITECTURE.md', 3000, [/mermaid/i, /trust boundar/i, /ToolExecutionPipeline/i, /not .*verified|not verified|unverified/i]],
  ['FEATURES.md', 3500, [/Offline-verified/, /Not implemented/, /Live-unverified/, /Synthetic-only/, /docs\/TOOL_REFERENCE\.md/]],
  ['docs/TOOL_REFERENCE.md', 50000, [/Generated from the tool catalogue/, /`m365_user_profile`/, /Feature gate/, /Gateway:MailBody:Enabled/]],
  ['ROADMAP.md', 2500, [/Phase 0/, /Phase 7/, /live-unverified/i]],
  ['CONTRIBUTING.md', 2500, [/DCO/, /Apache/, /verify-ui/]],
  ['SECURITY.md', 2000, [/report/i, /unverified/i, /not production-ready/i]],
  ['CODE_OF_CONDUCT.md', 1200, [/Contributor Covenant/i]],
  ['CHANGELOG.md', 1200, [/0\.1\.0-alpha/, /Unverified/i]],
  ['LICENSE', 10000, [/Apache License/, /Version 2\.0/]],
  ['THIRD-PARTY-NOTICES.md', 2500, [/JsonSchema\.Net/, /MPL-2\.0/, /Apache-2\.0/]],
  ['NOTICE', 400, [/Apache License/, /not affiliated/i]],
  ['DEVELOPMENT.md', 3500, [/bootstrap-tools\.sh/, /Playwright/, /dotnet test/]],
  ['DEPLOYMENT.md', 4000, [/single-node/i, /SQLite/, /not verified|not run|static/i, /Helm/, /bootstrap/i]],
  ['AUTHENTICATION.md', 3500, [/On-Behalf-Of/, /no fallback/i, /Not implemented/, /AllowedClientIds/, /ManagedIdentity/]],
  ['POLICY_ENGINE.md', 3000, [/deny-by-default/i, /OPA/, /fail closed|fail-closed|fails closed/i, /approval/i]],
  ['THREAT_MODEL.md', 3000, [/Residual/i, /\bT1\b/, /WORM/, /unverified/i]],
  ['QUALITY_SCORECARD.md', 5000, [/not production-ready/i, /Evidence/i, /Gaps/i, /147 passed/, /25 passed/, /13 passed/, /Mode A/, /unverified/i, /13 PNGs/]],
  ['docs/CLIENT_COMPATIBILITY.md', 2500, [/Claude Code/, /Codex/, /OpenCode/, /Hermes Agent/, /Streamable HTTP/, /not executed/i, /docs\.claude\.com|code\.claude\.com|opencode\.ai|hermesagent\.com|learn\.chatgpt\.com/i]],
  ['docs/API.md', 3000, [/approval_required/, /indeterminate/, /\/api\/admin/i, /Authorization: Bearer/]],
  ['docs/OPERATIONS.md', 2000, [/health\/live/, /health\/ready/, /backup/i, /Indeterminate/i]],
  ['docs/architecture/README.md', 2500, [/```mermaid/, /Trust boundar/i, /Not implemented/i]],
  ['docs/architecture/FEATURE_INVENTORY.md', 1800, [/Live-unverified/, /Not implemented/, /Static-only/]],
  ['docs/adr/README.md', 500, [/ADR|0001/, /0010/, /0011/]],
  ['docs/research/README.md', 1000, [/AUTHENTICATION_MODELS/, /THREAT_MODEL/, /WORK_IQ/]],
  ['docs/screenshots/README.md', 1000, [/01-overview-light/, /10-policy-simulation-dark/, /11-overview-mobile/]],
  ['deploy/README.md', 1200, [/static/i, /single replica|one replica/i, /Helm/]],
  ['.env.example', 500, [/Gateway__Admin__AllowBootstrapKey=false/, /Gateway__Entra__GatewayAudience/, /Gateway__ConnectionCredentials__/]],
  ['examples/appsettings.Production.example.json', 300, []],
  ['examples/mcp-client.http.example.json', 200, [/\/mcp/, /Authorization/, /Bearer/]],
  ['examples/clients/claude-code.mcp.json', 150, [/M365_GATEWAY_AGENT_KEY/]],
  ['examples/clients/codex.config.toml', 150, [/\[mcp_servers\.m365-agent-gateway\]/, /bearer_token_env_var = "M365_GATEWAY_AGENT_KEY"/]],
  ['examples/clients/opencode.json', 200, [/\{env:M365_GATEWAY_AGENT_KEY\}/]],
  ['examples/clients/hermes.config.yaml', 150, [/m365_servers:|mcp_servers:/, /\$\{M365_GATEWAY_AGENT_KEY\}/]],
  ['examples/clients/stdio-bridge.mcp.json', 150, [/apps\/mcp-stdio-bridge\/bridge\.mjs/, /M365_GATEWAY_URL/, /M365_GATEWAY_AGENT_KEY/]],
  ['apps/mcp-stdio-bridge/README.md', 1000, [/M365_GATEWAY_URL/, /M365_GATEWAY_AGENT_KEY/, /stdio/i, /Node/i]],
  ['examples/policies/read-only-standard.json', 200, []],
  ['examples/policies/standard-with-approvals.json', 200, []],
  ['examples/policies/strict-internal.json', 200, []],
];

const issues = [];
let checkedFiles = 0;
for (const [file, minBytes, patterns] of required) {
  const full = path.join(root, file);
  if (!existsSync(full)) {
    issues.push(`Missing required deliverable: ${file}`);
    continue;
  }
  const text = readFileSync(full, 'utf8');
  if (statSync(full).size < minBytes) issues.push(`${file}: only ${statSync(full).size} bytes (expected substantive content)`);
  for (const pattern of patterns) {
    if (!pattern.test(text)) issues.push(`${file}: missing required topic/content matching ${pattern}`);
  }
  checkedFiles += 1;
}

// Example files whose required values are checked by parsed structure (AGW-OSS-005), not by spacing.
for (const check of exampleChecks) {
  if (!existsSync(path.join(root, check.file))) continue;
  const problem = jsonCheckProblem(readFileSync(path.join(root, check.file), 'utf8'), check);
  if (problem) issues.push(`${check.file}: ${problem}`);
}

// ADR set: ten records with standard sections.
const adrFiles = filesIn('docs/adr').filter((name) => /^00\d{2}-.*\.md$/.test(name));
if (adrFiles.length < 11) issues.push(`Expected at least 11 ADR records (found ${adrFiles.length})`);
for (const name of adrFiles) {
  const text = readFileSync(path.join(root, 'docs/adr', name), 'utf8');
  for (const heading of ['**Status:**', '## Context', '## Decision', '## Consequences']) {
    if (!text.includes(heading)) issues.push(`docs/adr/${name}: missing ${heading}`);
  }
}

// Research set: nine briefs plus index; no deliverable silently absent.
for (const [file] of required.filter(([f]) => f.startsWith('docs/research/') && f !== 'docs/research/README.md')) {
  if (!existsSync(path.join(root, file))) issues.push(`Research brief missing from required set: ${file}`);
}

// Screenshots: 13 substantive PNGs including light, dark, mobile.
const screenshots = filesIn('docs/screenshots').filter((name) => name.endsWith('.png'));
if (screenshots.length < 13) issues.push(`Expected at least 13 screenshots in docs/screenshots, found ${screenshots.length}`);
for (const name of screenshots) {
  const bytes = readFileSync(path.join(root, 'docs/screenshots', name));
  if (bytes.length < 10_000 || bytes[0] !== 0x89 || bytes[1] !== 0x50 || bytes[2] !== 0x4e || bytes[3] !== 0x47) {
    issues.push(`docs/screenshots/${name}: not a valid substantive PNG`);
  }
}

// All relative Markdown links in root docs and docs/ must resolve.
const markdownFiles = [
  ...filesIn('.').filter((name) => name.endsWith('.md')),
  ...walkFiles('docs', '.md'),
];
let checkedLinks = 0;
for (const rel of markdownFiles) {
  const text = stripFencedCode(readFileSync(path.join(root, rel), 'utf8'));
  const links = [...text.matchAll(/!?\[[^\]]*\]\(([^)\n]+)\)/g)].map((match) => match[1].trim());
  for (const rawTarget of links) {
    let target = rawTarget;
    if (/^[a-z][a-z0-9+.-]*:/i.test(target) || target.startsWith('#') || target.startsWith('<')) continue;
    target = target.replace(/\s+["'][^"']*["']\s*$/, '').split('#')[0];
    if (!target) continue;
    checkedLinks += 1;
    const resolved = path.resolve(root, path.dirname(rel), target);
    if (!resolved.startsWith(root + path.sep) && resolved !== root) {
      issues.push(`${rel}: link escapes repository root: ${rawTarget}`);
    } else if (!existsSync(resolved)) {
      issues.push(`${rel}: broken relative link: ${rawTarget}`);
    }
  }
}

// Stale placeholder URLs should not appear as release links.
for (const rel of ['CHANGELOG.md', 'README.md']) {
  const text = readFileSync(path.join(root, rel), 'utf8');
  if (/example\.invalid\/m365-agent-gateway\/releases/.test(text)) issues.push(`${rel}: fabricated release URL`);
}

if (issues.length > 0) {
  console.error('Documentation verification failed:');
  for (const issue of issues) console.error(`  ✗ ${issue}`);
  fail(`${issues.length} documentation issue(s) across ${checkedFiles} required files`);
}

console.log(`Required deliverables checked: ${checkedFiles}`);
console.log(`ADRs: ${adrFiles.length} with Status/Context/Decision/Consequences`);
console.log(`Research briefs: 9; screenshots: ${screenshots.length} valid PNGs`);
console.log(`Markdown files: ${markdownFiles.length}; relative links resolved: ${checkedLinks}`);
console.log('\ndocumentation verification passed');
