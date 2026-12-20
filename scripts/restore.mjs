#!/usr/bin/env node
import { randomUUID } from 'node:crypto';
import { chmodSync, constants as fsConstants, copyFileSync, existsSync, mkdirSync, renameSync, rmSync } from 'node:fs';
import path from 'node:path';
import { fail, root } from './lib/common.mjs';
import {
  DB_FILE,
  DB_FORMAT,
  DB_MANIFEST,
  KEYRING_FORMAT,
  KEYRING_MANIFEST,
  MIGRATIONS_RELATIVE,
  fileProblem,
  integrityResult,
  isInside,
  isSafeKeyFileName,
  knownMigrations,
  openDatabase,
  parseCli,
  readAuditHead,
  readManifest,
  readMigrationHistory,
  timestampId,
} from './lib/state-backup.mjs';

// Restores a database bundle and its matching key ring bundle from backup.mjs into a data directory.
// Every input is verified before anything in the data directory changes: manifest pairing, SHA-256 of
// each file, SQLite integrity_check, and a migration guard against this checkout's migrations.
// Copies are staged inside the data directory and renamed into place. Existing gateway files are moved
// to pre-restore-<id>/ with --force; nothing is deleted. The gateway is not started or stopped here.

const USAGE = `Usage: node scripts/restore.mjs --db-backup <dir> --keyring-backup <dir> --data-dir <dir> [options]

  --db-backup <dir>        Database bundle written by backup.mjs. Required.
  --keyring-backup <dir>   Key ring bundle from the same backup run. Required.
  --data-dir <dir>         Gateway data directory to restore into. Required.
  --db <file>              Target database file inside --data-dir (default <data-dir>/gateway.db).
  --migrations-dir <dir>   Migrations of the build that will run the data (default: this checkout).
  --dry-run                Verify everything and print the plan. Changes nothing.
  --force                  Move existing gateway.db, -wal, -shm and keys/ into pre-restore-<id>/ first.

Stop the gateway before restoring. This script cannot detect a running gateway that holds no
sidecar files. Exit status: 0 success, 1 failure, 2 usage error.
`;

const args = parseCli(process.argv.slice(2), {
  'db-backup': { type: 'string' },
  'keyring-backup': { type: 'string' },
  'data-dir': { type: 'string' },
  db: { type: 'string' },
  'migrations-dir': { type: 'string' },
  'dry-run': { type: 'boolean' },
  force: { type: 'boolean' },
}, USAGE);
if (args.help) {
  console.log(USAGE);
  process.exit(0);
}
if (!args['data-dir'] || !args['db-backup'] || !args['keyring-backup']) {
  console.error(`Missing required option.\n\n${USAGE}`);
  process.exit(2);
}

const dataDir = path.resolve(args['data-dir']);
const dbBackup = path.resolve(args['db-backup']);
const keyBackup = path.resolve(args['keyring-backup']);
const dbTarget = path.resolve(args.db ?? path.join(dataDir, DB_FILE));
const keysTarget = path.join(dataDir, 'keys');
const migrationsDir = path.resolve(args['migrations-dir'] ?? path.join(root, MIGRATIONS_RELATIVE));
const force = args.force === true;
const dryRun = args['dry-run'] === true;

if (dbTarget === dataDir || !isInside(dbTarget, dataDir)) {
  fail('--db must name a file inside --data-dir, so the restore can rename it into place.');
}

// 1. Manifests: format, pairing, and file names that cannot escape the bundle.
const dbManifest = readManifest(path.join(dbBackup, DB_MANIFEST), DB_FORMAT);
const keyManifest = readManifest(path.join(keyBackup, KEYRING_MANIFEST), KEYRING_FORMAT);
if (dbManifest.pairId !== keyManifest.pairId) {
  fail('The database and key ring bundles come from different backup runs (pair id differs). Restore a matched pair.');
}
if (dbManifest.file?.name !== DB_FILE) fail(`Unexpected database file name in ${DB_MANIFEST}.`);
if (!Array.isArray(keyManifest.files) || keyManifest.files.length === 0) fail('The key ring manifest lists no files.');
const keyNames = new Set();
for (const entry of keyManifest.files) {
  if (!isSafeKeyFileName(entry?.name)) fail('The key ring manifest names a file outside the accepted pattern. Refusing to read it.');
  if (keyNames.has(entry.name)) fail('The key ring manifest lists the same file twice.');
  keyNames.add(entry.name);
}

// 2. Checksums of every file the restore will read.
const snapshot = path.join(dbBackup, DB_FILE);
const snapshotProblem = await fileProblem(snapshot, dbManifest.file, 'Database snapshot');
if (snapshotProblem) fail(snapshotProblem);
for (const entry of keyManifest.files) {
  const problem = await fileProblem(path.join(keyBackup, entry.name), entry, `Key ring file ${entry.name}`);
  if (problem) fail(problem);
}

// 3. The database itself: integrity, migration history, and the migration guard.
const knownIds = knownMigrations(migrationsDir);
let snap;
try {
  snap = openDatabase(snapshot, { readOnly: true });
} catch (error) {
  fail(`Backup database could not be opened: ${error.message}`);
}
let integrity;
let applied;
let auditHead;
try {
  integrity = integrityResult(snap);
  applied = readMigrationHistory(snap);
  auditHead = readAuditHead(snap);
} finally {
  snap.close();
}
if (integrity !== 'ok') fail(`Backup database failed integrity_check (${integrity}). Nothing was changed.`);
if (!applied || applied.length === 0) {
  fail('Backup has no EF Core migration history (__EFMigrationsHistory). It is a pre-migration alpha database; DEPLOYMENT.md says to recreate it or baseline a reviewed copy instead of restoring it.');
}
const newerMigrations = applied.filter((migration) => !knownIds.includes(migration));
if (newerMigrations.length > 0) {
  fail(`Backup was written by a newer build: ${newerMigrations.join(', ')} ${newerMigrations.length === 1 ? 'is' : 'are'} not in this checkout's ${MIGRATIONS_RELATIVE}. Restore with the scripts from the build that wrote it.`);
}
if (applied.some((migration, index) => migration !== knownIds[index])) {
  fail("Backup migrations are not an ordered prefix of this checkout's migrations. Refusing to restore.");
}
if (JSON.stringify(applied) !== JSON.stringify(dbManifest.migrationsApplied ?? [])) {
  fail('The manifest migration list does not match the snapshot. Refusing to restore.');
}

// 4. Existing gateway state in the target. Nothing is removed; --force only moves it aside.
const conflicts = [dbTarget, `${dbTarget}-wal`, `${dbTarget}-shm`, keysTarget].filter((target) => existsSync(target));
const relativeConflicts = conflicts.map((target) => path.relative(dataDir, target));
if (conflicts.length > 0 && !force) {
  fail(`Existing gateway state would be replaced: ${relativeConflicts.join(', ')}. Stop the gateway, then re-run with --force. --force moves these into pre-restore-<id>/; nothing is deleted. A -wal or -shm file means the gateway is running or did not shut down cleanly.`);
}

const plan = [
  `Database snapshot verified: ${dbManifest.file.sizeBytes} bytes, checksum and integrity_check ok, ${applied.length} migration(s) applied (newest ${applied.at(-1)}).`,
  `Target database: ${dbTarget}`,
  `Key ring: ${keyManifest.files.length} file(s) to ${keysTarget}`,
  `Certificate-protected key ring: ${keyManifest.certificateProtected
    ? 'yes. Restoring it also needs the matching PKCS#12 file and Gateway__DataProtection__CertificatePassword; neither is in the backup.'
    : 'no'}`,
  `Existing files moved aside: ${relativeConflicts.join(', ') || 'none'}`,
];

if (dryRun) {
  console.log('Dry run: nothing was changed.');
  for (const line of plan) console.log(`  ${line}`);
  process.exit(0);
}

// 5. Stage copies inside the data directory, verify the staged copies, then move them into place.
mkdirSync(dataDir, { recursive: true, mode: 0o700 });
const id = `${timestampId()}-${randomUUID().slice(0, 8)}`;
const staging = path.join(dataDir, `.restore-${id}`);
const stagedDb = path.join(staging, path.basename(dbTarget));
const stagedKeys = path.join(staging, 'keys');
mkdirSync(staging, { mode: 0o700 });
try {
  copyFileSync(snapshot, stagedDb, fsConstants.COPYFILE_EXCL);
  chmodSync(stagedDb, 0o600);
  mkdirSync(stagedKeys, { mode: 0o700 });
  for (const entry of keyManifest.files) {
    const destination = path.join(stagedKeys, entry.name);
    copyFileSync(path.join(keyBackup, entry.name), destination, fsConstants.COPYFILE_EXCL);
    chmodSync(destination, 0o600);
  }
  const stagedDbProblem = await fileProblem(stagedDb, dbManifest.file, 'Staged database');
  if (stagedDbProblem) throw new Error(stagedDbProblem);
  for (const entry of keyManifest.files) {
    const problem = await fileProblem(path.join(stagedKeys, entry.name), entry, `Staged key file ${entry.name}`);
    if (problem) throw new Error(problem);
  }
} catch (error) {
  rmSync(staging, { recursive: true, force: true });
  fail(`Restore staging failed: ${error.message}. The data directory was not changed.`);
}

let setAside = null;
try {
  if (conflicts.length > 0) {
    setAside = path.join(dataDir, `pre-restore-${id}`);
    mkdirSync(setAside, { mode: 0o700 });
    for (const target of conflicts) renameSync(target, path.join(setAside, path.basename(target)));
  }
  renameSync(stagedKeys, keysTarget);
  renameSync(stagedDb, dbTarget);
} catch (error) {
  fail(`Could not move files into place: ${error.message}. Check ${dataDir} and ${setAside ?? 'the data directory'} before retrying.`);
}
rmSync(staging, { recursive: true, force: true });

console.log('Restore complete. The gateway was not started and no existing file was deleted.');
for (const line of plan.slice(1)) console.log(`  ${line}`);
console.log(`  Moved aside: ${setAside ?? 'none'}`);
console.log(`  Audit head restored: ${auditHead?.eventCount ?? 'n/a'} event(s); last event id ${auditHead?.lastEventId ?? 'n/a'}. Compare with the head recorded when this backup was taken.`);
console.log('Next: start the gateway with the build that owns these migrations (it applies newer ones at startup), confirm GET /health/ready returns 200, then GET /api/admin/audit/verify.');
