#!/usr/bin/env node
import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { assert, fail, root } from './lib/common.mjs';
import { buildVersionFromProps } from './lib/build-version.mjs';

// Generates a deterministic CycloneDX 1.5 JSON inventory from the resolved NuGet and pnpm graphs.
// This is a local inventory check, not a substitute for schema/signature validation by a dedicated SBOM tool.
const outputDirectory = path.join(root, 'artifacts');
const outputPath = path.join(outputDirectory, 'sbom.cdx.json');

function runJson(command, args) {
  const output = execFileSync(command, args, { cwd: root, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 });
  assert(output.trim().length > 0, `${command} ${args.join(' ')} returned no output`);
  return JSON.parse(output);
}

function quoteSegment(segment) {
  return encodeURIComponent(segment).replace(/^%40/, '%40');
}

function npmPurl(name, version) {
  const [scope, rest] = name.startsWith('@') ? name.split('/') : [null, name];
  const packagePath = scope ? `${quoteSegment(scope)}/${quoteSegment(rest)}` : quoteSegment(rest);
  return `pkg:npm/${packagePath}@${encodeURIComponent(version)}`;
}

const components = new Map();
function addComponent(ecosystem, name, version, license) {
  if (!name || !version) return;
  const purl = ecosystem === 'nuget' ? `pkg:nuget/${encodeURIComponent(name)}@${encodeURIComponent(version)}` : npmPurl(name, version);
  if (components.has(purl)) return;
  const component = { type: 'library', 'bom-ref': purl, name, version, purl };
  if (license) component.licenses = [{ license: { name: license } }];
  components.set(purl, component);
}

const nuget = runJson('dotnet', ['list', 'M365AgentGateway.sln', 'package', '--include-transitive', '--format', 'json']);
for (const project of nuget.projects ?? []) {
  for (const framework of project.frameworks ?? []) {
    for (const key of ['topLevelPackages', 'transitivePackages']) {
      for (const entry of framework[key] ?? []) {
        addComponent('nuget', entry.id, entry.resolvedVersion);
      }
    }
  }
}

for (const app of ['apps/admin-console', 'apps/mcp-stdio-bridge']) {
  const inventory = runJson('pnpm', ['--dir', app, 'licenses', 'list', '--json']);
  for (const [licenseGroup, entries] of Object.entries(inventory)) {
    for (const entry of entries) {
      for (const version of entry.versions ?? []) addComponent('npm', entry.name, version, entry.license ?? licenseGroup);
    }
  }
}

const sorted = [...components.values()].sort((a, b) => a.purl.localeCompare(b.purl));
const nugetCount = sorted.filter((component) => component.purl.startsWith('pkg:nuget/')).length;
const npmCount = sorted.filter((component) => component.purl.startsWith('pkg:npm/')).length;
assert(nugetCount >= 20, `Expected at least 20 NuGet components, found ${nugetCount}`);
assert(npmCount >= 20, `Expected at least 20 npm components, found ${npmCount}`);
assert(new Set(sorted.map((component) => component['bom-ref'])).size === sorted.length, 'Duplicate component bom-ref');

const bom = {
  bomFormat: 'CycloneDX',
  specVersion: '1.5',
  version: 1,
  metadata: {
    tools: { components: [{ type: 'application', name: 'm365-agent-gateway-verify-sbom', version: '1.0.0' }] },
    component: {
      type: 'application',
      name: 'm365-agent-gateway',
      version: buildVersionFromProps(readFileSync(path.join(root, 'Directory.Build.props'), 'utf8')),
    },
  },
  components: sorted,
};
const serialized = `${JSON.stringify(bom, null, 2)}\n`;
assert(!serialized.includes(root) && !serialized.includes('/Users/'), 'SBOM must not contain local filesystem paths');
if (!existsSync(outputDirectory)) mkdirSync(outputDirectory, { recursive: true });
writeFileSync(outputPath, serialized);
assert(JSON.stringify(JSON.parse(readFileSync(outputPath, 'utf8'))) === JSON.stringify(bom), 'SBOM readback mismatch');
console.log(`SBOM generated: ${sorted.length} components (${nugetCount} NuGet, ${npmCount} npm); CycloneDX 1.5 JSON written to ignored artifacts/sbom.cdx.json`);
