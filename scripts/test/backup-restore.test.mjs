// Synthetic-data tests for scripts/backup.mjs and scripts/restore.mjs.
// Every database row, key, marker and migration ID below is invented. Nothing reads the gateway's data.
// Run from the repository root: node --test scripts/test/backup-restore.test.mjs
import { after, test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash, randomBytes, randomUUID } from 'node:crypto';
import {
  appendFileSync,
  copyFileSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { DatabaseSync } from 'node:sqlite';
import { timestampId, writeBackupPair } from '../lib/state-backup.mjs';

const scriptsDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const checkoutRoot = path.resolve(scriptsDir, '..');
const BACKUP = path.join(scriptsDir, 'backup.mjs');
const RESTORE = path.join(scriptsDir, 'restore.mjs');

const OLD = ['20990101000000_SyntheticInitial', '20990102000000_SyntheticSecond'];
const NEWER = [...OLD, '20990103000000_SyntheticFuture'];
const SHIPPED = [
  '20261218230202_InitialCreate',
  '20261218233004_AddDelegatedOAuthSessions',
  '20261219183623_M1EmergencyControlsAndAgentCredentials',
];
const KEY_NAME = 'key-11111111-aaaa-4bbb-8ccc-000000000001.xml';

const sandboxes = [];
after(() => {
  for (const dir of sandboxes) rmSync(dir, { recursive: true, force: true });
});

function layout(migrationIds = OLD) {
  const root = mkdtempSync(path.join(tmpdir(), 'gateway-backup-test-'));
  sandboxes.push(root);
  const migrations = path.join(root, 'migrations');
  mkdirSync(migrations);
  for (const id of migrationIds) {
    writeFileSync(path.join(migrations, `${id}.Designer.cs`), `namespace Synthetic;\n    [Migration("${id}")]\n    public partial class Synthetic { }\n`);
  }
  writeFileSync(path.join(migrations, 'SyntheticSnapshot.cs'), '// not a designer file, must be ignored\n');
  return {
    root,
    dataDir: path.join(root, 'data'),
    out: path.join(root, 'backups'),
    keyOut: path.join(root, 'keyring'),
    migrations,
  };
}

function backupArgv(s, extra = []) {
  return ['--data-dir', s.dataDir, '--out', s.out, '--keyring-out', s.keyOut, '--migrations-dir', s.migrations, ...extra];
}

function restoreArgv(bundles, target, extra = [], migrationsDir) {
  const argv = ['--db-backup', bundles.db, '--keyring-backup', bundles.keys, '--data-dir', target];
  if (migrationsDir) argv.push('--migrations-dir', migrationsDir);
  return [...argv, ...extra];
}

function run(script, argv) {
  const result = spawnSync(process.execPath, ['--disable-warning=ExperimentalWarning', script, ...argv], { encoding: 'utf8' });
  return { status: result.status, output: `${result.stdout}${result.stderr}` };
}

function keyXml(marker) {
  return [
    '<?xml version="1.0" encoding="utf-8"?>',
    '<key id="synthetic-1" version="1">',
    '  <creationDate>2026-12-01T00:00:00.0000000Z</creationDate>',
    `  <encryptedKey xmlns="http://schemas.asp.net/2015/03/dataProtection"><value>${marker}</value></encryptedKey>`,
    '</key>',
    '',
  ].join('\n');
}

function makeKeys(dataDir, marker) {
  const keys = path.join(dataDir, 'keys');
  mkdirSync(keys, { recursive: true });
  writeFileSync(path.join(keys, KEY_NAME), keyXml(marker));
  return keys;
}

function createGatewayDb(file, { migrations = OLD, notes = [], walOnly = false } = {}) {
  const db = new DatabaseSync(file);
  db.exec('PRAGMA journal_mode = WAL;');
  if (walOnly) db.exec('PRAGMA wal_autocheckpoint = 0;');
  if (migrations !== null) {
    db.exec('CREATE TABLE "__EFMigrationsHistory" (MigrationId TEXT NOT NULL PRIMARY KEY, ProductVersion TEXT NOT NULL);');
    const insert = db.prepare('INSERT INTO "__EFMigrationsHistory" (MigrationId, ProductVersion) VALUES (?, ?)');
    for (const id of migrations) insert.run(id, 'synthetic');
  }
  db.exec('CREATE TABLE "AuditEvents" (Id INTEGER PRIMARY KEY AUTOINCREMENT, Note TEXT NOT NULL, EventHash TEXT NOT NULL);');
  addAuditRows(db, notes);
  return db;
}

function addAuditRows(db, notes) {
  const insert = db.prepare('INSERT INTO "AuditEvents" (Note, EventHash) VALUES (?, ?)');
  for (const note of notes) insert.run(note, createHash('sha256').update(note).digest('hex'));
}

function readOnly(file, query) {
  const db = new DatabaseSync(file, { readOnly: true });
  try {
    return db.prepare(query).all();
  } finally {
    db.close();
  }
}

const notesOf = (file) => readOnly(file, 'SELECT Note FROM "AuditEvents" ORDER BY Id').map((row) => row.Note);
const migrationsOf = (file) => readOnly(file, 'SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId').map((row) => row.MigrationId);
const sha = (file) => createHash('sha256').update(readFileSync(file)).digest('hex');

function bundleIn(dir, prefix) {
  const hits = readdirSync(dir).filter((name) => name.startsWith(prefix) && !name.endsWith('.partial'));
  assert.equal(hits.length, 1, `expected one ${prefix}* bundle in ${dir}, found ${hits.length}`);
  return path.join(dir, hits[0]);
}

// Creates a gateway-shaped database and key ring, then runs backup.mjs and returns the bundle paths it printed.
function makeBackup(s, { notes = ['synthetic-a'], migrations = OLD, marker = `SYNTHETIC-KEY-MARKER-${randomBytes(6).toString('hex')}` } = {}) {
  rmSync(s.dataDir, { recursive: true, force: true });
  mkdirSync(s.dataDir, { recursive: true });
  createGatewayDb(path.join(s.dataDir, 'gateway.db'), { migrations, notes }).close();
  makeKeys(s.dataDir, marker);
  const result = run(BACKUP, backupArgv(s));
  assert.equal(result.status, 0, result.output);
  return {
    db: /^Database snapshot: (.+)$/m.exec(result.output)[1],
    keys: /^Key ring copy: (.+)$/m.exec(result.output)[1],
    marker,
    output: result.output,
  };
}

test('backup snapshot is consistent under an open writer and excludes uncommitted rows', () => {
  const s = layout();
  mkdirSync(s.dataDir, { recursive: true });
  makeKeys(s.dataDir, 'SYNTHETIC-KEY-MARKER-WAL');
  const writer = createGatewayDb(path.join(s.dataDir, 'gateway.db'), {
    notes: ['synthetic-committed-1', 'synthetic-committed-2'],
    walOnly: true,
  });
  try {
    writer.exec('BEGIN IMMEDIATE');
    addAuditRows(writer, ['synthetic-uncommitted']);

    // Committed rows exist only in the -wal file here, so a raw copy of the main file misses them.
    const rawCopy = path.join(s.root, 'raw-copy.db');
    copyFileSync(path.join(s.dataDir, 'gateway.db'), rawCopy);
    const rawTables = readOnly(rawCopy, "SELECT name FROM sqlite_master WHERE type = 'table'").map((row) => row.name);
    assert.ok(!rawTables.includes('AuditEvents'), 'a raw copy of the main file should not contain committed WAL content');

    const result = run(BACKUP, backupArgv(s));
    assert.equal(result.status, 0, result.output);
    const snapshot = path.join(bundleIn(s.out, 'gateway-'), 'gateway.db');
    assert.deepEqual(notesOf(snapshot), ['synthetic-committed-1', 'synthetic-committed-2']);
  } finally {
    writer.exec('ROLLBACK');
    writer.close();
  }
});

test('key ring is a separate bundle, demo files are excluded, and key material is never printed', () => {
  const s = layout();
  const marker = `SYNTHETIC-KEY-MARKER-${randomBytes(6).toString('hex')}`;
  const devMarker = `SYNTHETIC-DEV-KEY-${randomBytes(6).toString('hex')}`;
  makeBackupPrep(s, { notes: ['synthetic-a'] });
  makeKeys(s.dataDir, marker);
  writeFileSync(path.join(s.dataDir, 'dev-admin-key'), `${devMarker}\n`);

  const result = run(BACKUP, backupArgv(s));
  assert.equal(result.status, 0, result.output);
  assert.ok(!result.output.includes(marker) && !result.output.includes(devMarker), 'key material must not be printed');
  assert.match(result.output, /Not copied: .*dev-admin-key/);

  const keyBundle = bundleIn(s.keyOut, 'keyring-');
  assert.deepEqual(readdirSync(keyBundle).sort(), [KEY_NAME, 'keyring-manifest.json']);
  const keyManifest = JSON.parse(readFileSync(path.join(keyBundle, 'keyring-manifest.json'), 'utf8'));
  assert.equal(keyManifest.certificateProtected, true);
  if (process.platform !== 'win32') {
    assert.equal(statSync(path.join(keyBundle, KEY_NAME)).mode & 0o777, 0o600);
  }
  const dbBundle = bundleIn(s.out, 'gateway-');
  assert.deepEqual(readdirSync(dbBundle).sort(), ['backup-manifest.json', 'gateway.db']);
  assert.equal(readdirSync(s.out).some((name) => name.endsWith('.partial')), false);
  // The backup must not leave sidecar files behind in the live data directory.
  assert.deepEqual(readdirSync(s.dataDir).sort(), ['dev-admin-key', 'gateway.db', 'keys']);
});

function makeBackupPrep(s, { notes }) {
  mkdirSync(s.dataDir, { recursive: true });
  createGatewayDb(path.join(s.dataDir, 'gateway.db'), { notes }).close();
}

test('unsafe output locations and a missing key ring are refused before anything is written', () => {
  const s = layout();
  makeBackupPrep(s, { notes: ['synthetic-a'] });
  makeKeys(s.dataDir, 'SYNTHETIC-KEY-MARKER-REFUSE');

  const same = run(BACKUP, ['--data-dir', s.dataDir, '--out', s.out, '--keyring-out', s.out, '--migrations-dir', s.migrations]);
  assert.equal(same.status, 1);
  assert.match(same.output, /must not overlap/);

  const inside = run(BACKUP, ['--data-dir', s.dataDir, '--out', path.join(s.dataDir, 'backups'), '--keyring-out', s.keyOut, '--migrations-dir', s.migrations]);
  assert.equal(inside.status, 1);
  assert.match(inside.output, /data directory/);

  const inRepo = path.join(checkoutRoot, 'synthetic-never-created');
  const insideCheckout = run(BACKUP, ['--data-dir', s.dataDir, '--out', inRepo, '--keyring-out', s.keyOut, '--migrations-dir', s.migrations]);
  assert.equal(insideCheckout.status, 1);
  assert.match(insideCheckout.output, /outside this repository checkout/);
  assert.equal(existsSync(inRepo), false);
  assert.equal(existsSync(s.out), false);
  assert.equal(existsSync(s.keyOut), false);

  rmSync(path.join(s.dataDir, 'keys'), { recursive: true });
  const noKeys = run(BACKUP, backupArgv(s));
  assert.equal(noKeys.status, 1);
  assert.match(noKeys.output, /Key ring directory not found/);
});

test('restore --dry-run verifies the pair and creates nothing', () => {
  const s = layout();
  const bundles = makeBackup(s, { notes: ['synthetic-a', 'synthetic-b'] });
  const target = path.join(s.root, 'fresh-data');
  const result = run(RESTORE, restoreArgv(bundles, target, ['--dry-run'], s.migrations));
  assert.equal(result.status, 0, result.output);
  assert.match(result.output, /Dry run: nothing was changed/);
  assert.equal(existsSync(target), false);
});

test('restore refuses existing state without --force, and --force keeps the replaced files aside', () => {
  const s = layout();
  const bundles = makeBackup(s, { notes: ['synthetic-committed-1', 'synthetic-committed-2'] });
  const target = path.join(s.root, 'target-data');
  mkdirSync(target, { recursive: true });
  createGatewayDb(path.join(target, 'gateway.db'), { notes: ['synthetic-old-target'] }).close();
  makeKeys(target, 'SYNTHETIC-OLD-KEY-MARKER');
  const before = sha(path.join(target, 'gateway.db'));

  const refused = run(RESTORE, restoreArgv(bundles, target, [], s.migrations));
  assert.equal(refused.status, 1);
  assert.match(refused.output, /--force/);
  assert.equal(sha(path.join(target, 'gateway.db')), before);

  const forced = run(RESTORE, restoreArgv(bundles, target, ['--force'], s.migrations));
  assert.equal(forced.status, 0, forced.output);
  assert.ok(!forced.output.includes(bundles.marker), 'key material must not be printed');
  assert.deepEqual(notesOf(path.join(target, 'gateway.db')), ['synthetic-committed-1', 'synthetic-committed-2']);
  assert.equal(sha(path.join(target, 'keys', KEY_NAME)), sha(path.join(bundles.keys, KEY_NAME)));

  const setAside = bundleIn(target, 'pre-restore-');
  assert.deepEqual(notesOf(path.join(setAside, 'gateway.db')), ['synthetic-old-target']);
  assert.ok(existsSync(path.join(setAside, 'keys', KEY_NAME)));
  assert.equal(existsSync(path.join(target, 'keys', KEY_NAME)), true);
  assert.equal(readdirSync(target).some((name) => name.startsWith('.restore-')), false);
});

test('restore refuses a tampered database snapshot or key file before touching the target', () => {
  const dbTampered = layout();
  const first = makeBackup(dbTampered, { notes: ['synthetic-a'] });
  appendFileSync(path.join(first.db, 'gateway.db'), 'synthetic-tamper');
  const targetA = path.join(dbTampered.root, 'target-a');
  const badDb = run(RESTORE, restoreArgv(first, targetA, [], dbTampered.migrations));
  assert.equal(badDb.status, 1);
  assert.match(badDb.output, /checksum|size/);
  assert.equal(existsSync(path.join(targetA, 'gateway.db')), false);

  const keyTampered = layout();
  const second = makeBackup(keyTampered, { notes: ['synthetic-b'] });
  appendFileSync(path.join(second.keys, KEY_NAME), '<!-- synthetic-tamper -->');
  const targetB = path.join(keyTampered.root, 'target-b');
  const badKey = run(RESTORE, restoreArgv(second, targetB, [], keyTampered.migrations));
  assert.equal(badKey.status, 1);
  assert.match(badKey.output, /checksum|size/);
  assert.equal(existsSync(path.join(targetB, 'gateway.db')), false);
  assert.equal(existsSync(path.join(targetB, 'keys')), false);
});

test('a backup from a newer build is recorded but refused by an older checkout; the matching checkout restores it', () => {
  const s = layout(OLD);
  const newerCheckout = layout(NEWER).migrations;
  const bundles = makeBackup(s, { notes: ['synthetic-newer'], migrations: NEWER });
  assert.match(bundles.output, /not recognised by this checkout: 1/);
  const manifest = JSON.parse(readFileSync(path.join(bundles.db, 'backup-manifest.json'), 'utf8'));
  assert.deepEqual(manifest.migrationsUnknownToThisCheckout, ['20990103000000_SyntheticFuture']);

  const target = path.join(s.root, 'target');
  const refused = run(RESTORE, restoreArgv(bundles, target, [], s.migrations));
  assert.equal(refused.status, 1);
  assert.match(refused.output, /newer build/);
  assert.equal(existsSync(target), false);

  const accepted = run(RESTORE, restoreArgv(bundles, target, [], newerCheckout));
  assert.equal(accepted.status, 0, accepted.output);
  assert.deepEqual(migrationsOf(path.join(target, 'gateway.db')), NEWER);
});

test('an older schema restores and is left for the gateway to migrate forward at startup', () => {
  const s = layout(OLD);
  const bundles = makeBackup(s, { notes: ['synthetic-older'], migrations: [OLD[0]] });
  const target = path.join(s.root, 'target');
  const result = run(RESTORE, restoreArgv(bundles, target, [], s.migrations));
  assert.equal(result.status, 0, result.output);
  assert.deepEqual(migrationsOf(path.join(target, 'gateway.db')), [OLD[0]]);
});

test('a database without EF Core migration history is backed up with a note but never restored', () => {
  const s = layout(OLD);
  mkdirSync(s.dataDir, { recursive: true });
  createGatewayDb(path.join(s.dataDir, 'gateway.db'), { migrations: null, notes: ['synthetic-alpha'] }).close();
  makeKeys(s.dataDir, 'SYNTHETIC-KEY-MARKER-ALPHA');
  const backup = run(BACKUP, backupArgv(s));
  assert.equal(backup.status, 0, backup.output);
  const bundles = {
    db: /^Database snapshot: (.+)$/m.exec(backup.output)[1],
    keys: /^Key ring copy: (.+)$/m.exec(backup.output)[1],
  };
  const target = path.join(s.root, 'target');
  const result = run(RESTORE, restoreArgv(bundles, target, [], s.migrations));
  assert.equal(result.status, 1);
  assert.match(result.output, /pre-migration alpha/);
  assert.equal(existsSync(target), false);
});

test('a database and a key ring from different backup runs are refused', () => {
  const s = layout(OLD);
  const first = makeBackup(s, { notes: ['synthetic-first'] });
  const second = makeBackup(s, { notes: ['synthetic-second'] });
  const target = path.join(s.root, 'target');
  const mixed = run(RESTORE, restoreArgv({ db: first.db, keys: second.keys }, target, [], s.migrations));
  assert.equal(mixed.status, 1);
  assert.match(mixed.output, /different backup runs/);
  assert.equal(existsSync(target), false);
});

test('a manifest that names a file outside the accepted pattern is refused without reading it', () => {
  const s = layout(OLD);
  const bundles = makeBackup(s, { notes: ['synthetic-a'] });
  const manifestPath = path.join(bundles.keys, 'keyring-manifest.json');
  const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
  manifest.files[0].name = '../escape.xml';
  writeFileSync(manifestPath, JSON.stringify(manifest));
  const target = path.join(s.root, 'target');
  const result = run(RESTORE, restoreArgv(bundles, target, [], s.migrations));
  assert.equal(result.status, 1);
  assert.match(result.output, /accepted pattern/);
  assert.equal(existsSync(path.join(s.root, 'escape.xml')), false);
  assert.equal(existsSync(target), false);
});

test('a -wal sidecar in the target blocks the restore unless --force moves it aside', () => {
  const s = layout(OLD);
  const bundles = makeBackup(s, { notes: ['synthetic-a'] });
  const target = path.join(s.root, 'target');
  mkdirSync(target, { recursive: true });
  writeFileSync(path.join(target, 'gateway.db-wal'), 'synthetic-wal-frames');

  const blocked = run(RESTORE, restoreArgv(bundles, target, [], s.migrations));
  assert.equal(blocked.status, 1);
  assert.match(blocked.output, /Stop the gateway/);
  assert.equal(existsSync(path.join(target, 'gateway.db')), false);

  const forced = run(RESTORE, restoreArgv(bundles, target, ['--force'], s.migrations));
  assert.equal(forced.status, 0, forced.output);
  const setAside = bundleIn(target, 'pre-restore-');
  assert.equal(readFileSync(path.join(setAside, 'gateway.db-wal'), 'utf8'), 'synthetic-wal-frames');
});

test('the default migrations directory of this checkout recognises the shipped migrations', () => {
  const s = layout(OLD);
  mkdirSync(s.dataDir, { recursive: true });
  createGatewayDb(path.join(s.dataDir, 'gateway.db'), { migrations: SHIPPED, notes: ['synthetic-shipped'] }).close();
  makeKeys(s.dataDir, 'SYNTHETIC-KEY-MARKER-SHIPPED');
  const result = run(BACKUP, ['--data-dir', s.dataDir, '--out', s.out, '--keyring-out', s.keyOut]);
  assert.equal(result.status, 0, result.output);
  const manifest = JSON.parse(readFileSync(path.join(bundleIn(s.out, 'gateway-'), 'backup-manifest.json'), 'utf8'));
  assert.deepEqual(manifest.migrationsApplied, SHIPPED);
  assert.deepEqual(manifest.migrationsUnknownToThisCheckout, []);
});

test('a key created after the ring is listed but before the snapshot is still copied (regression)', async () => {
  const s = layout();
  mkdirSync(s.dataDir, { recursive: true });
  const keysDir = makeKeys(s.dataDir, 'SYNTHETIC-KEY-MARKER-EARLY');
  const dbPath = path.join(s.dataDir, 'gateway.db');
  createGatewayDb(dbPath, { notes: ['synthetic-before-late-key'] });
  const lateKey = 'key-22222222-bbbb-4ccc-8ddd-000000000002.xml';
  const id = `${timestampId()}-regression`;
  const plan = {
    dataDir: s.dataDir,
    keysDir,
    dbPath,
    outRoot: s.out,
    keyringRoot: s.keyOut,
    dbBundle: path.join(s.out, `gateway-${id}`),
    keyBundle: path.join(s.keyOut, `keyring-${id}`),
    dbPartial: path.join(s.out, `gateway-${id}.partial`),
    keyPartial: path.join(s.keyOut, `keyring-${id}.partial`),
    knownIds: [...OLD],
    pairId: randomUUID(),
  };

  // The late key exists before the snapshot is taken, so the snapshot may reference it.
  await writeBackupPair(plan, {
    beforeSnapshot: () => writeFileSync(path.join(keysDir, lateKey), keyXml('SYNTHETIC-KEY-MARKER-LATE')),
  });

  assert.ok(existsSync(path.join(plan.keyBundle, lateKey)), 'the key ring copy omits a key that existed before the snapshot');
  assert.ok(existsSync(path.join(plan.keyBundle, KEY_NAME)));
});
