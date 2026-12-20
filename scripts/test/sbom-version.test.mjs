// Tests for the version the SBOM names (AGW-SEC-007). Synthetic input only, except the last test, which reads the
// repository's own Directory.Build.props and checks its shape without naming a version.
// Run from the repository root: node --test scripts/test/sbom-version.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { buildVersionFromProps } from '../lib/build-version.mjs';

const scriptsDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const checkoutRoot = path.resolve(scriptsDir, '..');

const props = (version) => `<Project>\n  <PropertyGroup>\n    <Version>${version}</Version>\n  </PropertyGroup>\n</Project>\n`;

test('returns the version a release would use, with a prerelease suffix allowed', () => {
  assert.equal(buildVersionFromProps(props('1.2.3')), '1.2.3');
  assert.equal(buildVersionFromProps(props('2.0.0-rc.1')), '2.0.0-rc.1');
});

test('a bumped version is read from the file, not from a value kept in the generator', () => {
  assert.equal(buildVersionFromProps(props('9.9.9-beta')), '9.9.9-beta');
});

test('trims whitespace inside the element', () => {
  assert.equal(buildVersionFromProps('<Project><Version>  3.1.0  </Version></Project>'), '3.1.0');
});

test('refuses a file with no Version element', () => {
  assert.throws(() => buildVersionFromProps('<Project><VersionPrefix>1.0.0</VersionPrefix></Project>'), /exactly one <Version>; found 0/);
});

test('refuses a file with more than one Version element, because the choice would be ambiguous', () => {
  assert.throws(() => buildVersionFromProps(props('1.0.0') + props('1.0.1')), /exactly one <Version>; found 2/);
});

test('refuses a value that is not X.Y.Z or X.Y.Z-prerelease', () => {
  for (const bad of ['v1.2.3', '1.2', '1.2.3+build', '', 'latest']) {
    assert.throws(() => buildVersionFromProps(props(bad)), /is not X\.Y\.Z or X\.Y\.Z-prerelease/, bad);
  }
});

test('the repository Directory.Build.props declares a version the helper accepts', () => {
  const xml = readFileSync(path.join(checkoutRoot, 'Directory.Build.props'), 'utf8');
  assert.match(buildVersionFromProps(xml), /^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$/);
});
