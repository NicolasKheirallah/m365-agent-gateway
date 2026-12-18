import { spawnSync } from 'node:child_process';
import { existsSync, readFileSync, readdirSync, statSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');

export function fail(message) {
  console.error(`\n✗ ${message}`);
  process.exit(1);
}

export function assert(condition, message) {
  if (!condition) fail(message);
}

export function read(rel) {
  const full = path.join(root, rel);
  assert(existsSync(full), `Required file is missing: ${rel}`);
  return readFileSync(full, 'utf8');
}

export function readJson(rel) {
  try {
    return JSON.parse(read(rel));
  } catch (error) {
    fail(`Invalid JSON in ${rel}: ${error.message}`);
  }
}

export function exists(rel) {
  return existsSync(path.join(root, rel));
}

export function filesIn(rel) {
  const full = path.join(root, rel);
  if (!existsSync(full)) return [];
  return readdirSync(full).filter((name) => statSync(path.join(full, name)).isFile());
}

export function walkFiles(rel, extension) {
  const full = path.join(root, rel);
  const results = [];
  if (!existsSync(full)) return results;
  for (const entry of readdirSync(full, { withFileTypes: true })) {
    const child = path.join(rel, entry.name);
    if (entry.isDirectory()) results.push(...walkFiles(child, extension));
    else if (entry.isFile() && (!extension || child.endsWith(extension))) results.push(child);
  }
  return results;
}

export function run(command, args, options = {}) {
  const { cwd = root, env = {}, allowFailure = false, quiet = false } = options;
  const mergedEnv = { ...process.env };
  for (const [key, value] of Object.entries(env)) {
    if (value === undefined || value === null) delete mergedEnv[key];
    else mergedEnv[key] = String(value);
  }
  const result = spawnSync(command, args, {
    cwd,
    env: mergedEnv,
    encoding: 'utf8',
    maxBuffer: 64 * 1024 * 1024,
  });
  if (result.error) fail(`Could not execute ${command}: ${result.error.message}`);
  if (!quiet && result.stdout) process.stdout.write(result.stdout);
  if (!quiet && result.stderr) process.stderr.write(result.stderr);
  if (result.status !== 0 && !allowFailure) {
    if (quiet) {
      if (result.stdout) process.stderr.write(result.stdout);
      if (result.stderr) process.stderr.write(result.stderr);
    }
    fail(`Command failed (exit ${result.status}): ${command} ${args.join(' ')}`);
  }
  return result;
}

export function loadYaml() {
  try {
    const require = createRequire(path.join(root, 'apps/admin-console/package.json'));
    return require('yaml');
  } catch (error) {
    fail(`YAML parser unavailable (${error.message}). Run: pnpm --dir apps/admin-console install --frozen-lockfile`);
  }
}

export function countMatches(text, regex) {
  return [...text.matchAll(regex)].length;
}

export function stripFencedCode(markdown) {
  return markdown.replace(/```[\s\S]*?```/g, '').replace(/~~~[\s\S]*?~~~/g, '');
}
