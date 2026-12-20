#!/usr/bin/env node
import { randomUUID } from 'node:crypto';
import { existsSync, lstatSync, mkdirSync, readdirSync, readFileSync, renameSync, rmSync, statSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fail, root } from './lib/common.mjs';
import {
  DB_FILE,
  DB_FORMAT,
  DB_MANIFEST,
  FORMAT_VERSION,
  KEYRING_FORMAT,
  KEYRING_MANIFEST,
  MIGRATIONS_RELATIVE,
  integrityResult,
  isCertificateProtected,
  isInside,
  knownMigrations,
  listKeyRing,
  openDatabase,
  overlaps,
  parseCli,
  readAuditHead,
  readMigrationHistory,
  sha256,
  sha256File,
  timestampId,
  writeNewJson,
} from './lib/state-backup.mjs';

// Creates a consistent online backup of the gateway SQLite database and, separately, a copy of its
// Data Protection key ring. Order matters: the database snapshot is taken first and the key ring is
// read afterwards. Key files are only ever added, so every key the snapshot references already exists
// when the ring is listed. Nothing is overwritten: each run creates new directories and refuses to
// reuse existing ones. File contents, key material and secrets are never printed.

const USAGE = `Usage: node scripts/backup.mjs --data-dir <dir> --out <dir> --keyring-out <dir> [options]

  --data-dir <dir>         Gateway data directory (holds gateway.db and keys/). Required.
  --out <dir>              Root for the database backup. Required.
  --keyring-out <dir>      Root for the key ring copy. Required; must not overlap --out.
  --db <file>              Database file, when ConnectionStrings:Gateway points elsewhere.
  --migrations-dir <dir>   Override the migrations directory (tests and rehearsals only).

Outputs must be outside this checkout and outside --data-dir. The database is copied with
VACUUM INTO inside one read transaction. WAL and SHM sidecar files are never copied.
Exit status: 0 success, 1 failure, 2 usage error.
`;

const args = parseCli(process.argv.slice(2), {
  'data-dir': { type: 'string' },
  out: { type: 'string' },
  'keyring-out': { type: 'string' },
  db: { type: 'string' },
  'migrations-dir': { type: 'string' },
}, USAGE);
if (args.help) {
  console.log(USAGE);
  process.exit(0);
}
if (!args['data-dir'] || !args.out || !args['keyring-out']) {
  console.error(`Missing required option.\n\n${USAGE}`);
  process.exit(2);
}

const dataDir = path.resolve(args['data-dir']);
const keysDir = path.join(dataDir, 'keys');
const dbPath = path.resolve(args.db ?? path.join(dataDir, DB_FILE));
const outRoot = path.resolve(args.out);
const keyringRoot = path.resolve(args['keyring-out']);
const migrationsDir = path.resolve(args['migrations-dir'] ?? path.join(root, MIGRATIONS_RELATIVE));

if (overlaps(outRoot, keyringRoot)) {
  fail('--out and --keyring-out must not overlap. The key ring copy has to be stored separately from the database backup.');
}
for (const [flag, target] of [['--out', outRoot], ['--keyring-out', keyringRoot]]) {
  if (isInside(target, root)) fail(`${flag} must be outside this repository checkout.`);
  if (overlaps(target, dataDir)) fail(`${flag} must not contain, or sit inside, the data directory.`);
}

const dbStat = lstatSync(dbPath, { throwIfNoEntry: false });
if (!dbStat?.isFile()) fail(`Database file not found or not a regular file: ${dbPath}`);
if (!existsSync(keysDir) || !statSync(keysDir).isDirectory()) {
  fail(`Key ring directory not found: ${keysDir}. Pass the data directory the gateway actually uses.`);
}
const { keyFiles, skipped: skippedKeyEntries } = listKeyRing(keysDir);
if (keyFiles.length === 0) {
  fail(`No key ring files (*.xml) in ${keysDir}. Refusing to back up a database without its key ring.`);
}
const knownIds = knownMigrations(migrationsDir);

const pairId = randomUUID();
const id = `${timestampId()}-${pairId.slice(0, 8)}`;
const dbBundle = path.join(outRoot, `gateway-${id}`);
const keyBundle = path.join(keyringRoot, `keyring-${id}`);
const dbPartial = `${dbBundle}.partial`;
const keyPartial = `${keyBundle}.partial`;

async function createBackup() {
  for (const dir of [outRoot, keyringRoot]) mkdirSync(dir, { recursive: true, mode: 0o700 });
  mkdirSync(dbPartial, { mode: 0o700 });
  mkdirSync(keyPartial, { mode: 0o700 });

  // 1. Database first: one read transaction, committed WAL frames included, uncommitted ones excluded.
  // The source handle is read-write only so that, when this is the last connection, SQLite removes the
  // -wal/-shm files it created on close. A read-only handle leaves empty sidecars behind. VACUUM INTO
  // does not modify the source database.
  const snapshot = path.join(dbPartial, DB_FILE);
  const source = openDatabase(dbPath, { readOnly: false });
  try {
    source.prepare('VACUUM INTO ?').run(snapshot);
  } finally {
    source.close();
  }
  const copy = openDatabase(snapshot, { readOnly: true });
  let integrity;
  let applied;
  let auditHead;
  try {
    integrity = integrityResult(copy);
    applied = readMigrationHistory(copy);
    auditHead = readAuditHead(copy);
  } finally {
    copy.close();
  }
  if (integrity !== 'ok') throw new Error(`snapshot failed integrity_check (${integrity})`);
  const migrationsApplied = applied ?? [];
  const unknownToThisCheckout = migrationsApplied.filter((migration) => !knownIds.includes(migration));
  const snapshotBytes = statSync(snapshot).size;
  const snapshotSha256 = await sha256File(snapshot);
  writeNewJson(path.join(dbPartial, DB_MANIFEST), {
    format: DB_FORMAT,
    formatVersion: FORMAT_VERSION,
    pairId,
    createdAt: new Date().toISOString(),
    file: { name: DB_FILE, sizeBytes: snapshotBytes, sha256: snapshotSha256 },
    method: 'VACUUM INTO inside one read transaction; WAL and SHM sidecars are not copied',
    integrityCheck: 'ok',
    migrationHistoryPresent: applied !== null,
    migrationsApplied,
    migrationsUnknownToThisCheckout: unknownToThisCheckout,
    auditHead,
  });

  // 2. Key ring second, copied as its own artifact with its own manifest.
  const keyEntries = [];
  let certificateProtected = false;
  for (const name of keyFiles) {
    const bytes = readFileSync(path.join(keysDir, name));
    if (isCertificateProtected(bytes)) certificateProtected = true;
    writeFileSync(path.join(keyPartial, name), bytes, { flag: 'wx', mode: 0o600 });
    keyEntries.push({ name, sizeBytes: bytes.length, sha256: sha256(bytes) });
  }
  writeNewJson(path.join(keyPartial, KEYRING_MANIFEST), {
    format: KEYRING_FORMAT,
    formatVersion: FORMAT_VERSION,
    pairId,
    createdAt: new Date().toISOString(),
    certificateProtected,
    files: keyEntries,
    note: 'Contains Data Protection key material. A certificate-protected ring also needs the matching PKCS#12 file and password, which are not part of this backup.',
  });

  renameSync(dbPartial, dbBundle);
  renameSync(keyPartial, keyBundle);

  const excluded = [
    ...skippedKeyEntries,
    ...readdirSync(dataDir).filter((name) => name !== DB_FILE && name !== 'keys').sort(),
  ];
  return { snapshotBytes, snapshotSha256, migrationsApplied, unknownToThisCheckout, auditHead, keyEntries, certificateProtected, excluded };
}

let result;
try {
  result = await createBackup();
} catch (error) {
  // Every path here was created by this run (the names carry a random pair id), so removing them is safe.
  for (const created of [dbPartial, keyPartial, dbBundle, keyBundle]) rmSync(created, { recursive: true, force: true });
  fail(`Backup failed: ${error.message}. Output from this run was removed; no existing backup was changed.`);
}

const unknownNote = result.unknownToThisCheckout.length > 0
  ? `, not recognised by this checkout: ${result.unknownToThisCheckout.length}`
  : '';
console.log(`Backup ${pairId} written.`);
console.log(`Database snapshot: ${dbBundle}`);
console.log(`  ${DB_FILE}: ${result.snapshotBytes} bytes, sha256 ${result.snapshotSha256}`);
console.log(`  integrity_check: ok; migrations applied: ${result.migrationsApplied.length}${unknownNote}`);
console.log(`  audit events: ${result.auditHead?.eventCount ?? 'n/a'}; last audit event id: ${result.auditHead?.lastEventId ?? 'n/a'}`);
console.log(`Key ring copy: ${keyBundle}`);
console.log(`  ${result.keyEntries.length} file(s); certificate-protected: ${result.certificateProtected ? 'yes' : 'no'}`);
console.log(`Not copied: ${result.excluded.join(', ') || 'none'}`);
console.log(`Restore with: node scripts/restore.mjs --db-backup "${dbBundle}" --keyring-backup "${keyBundle}" --data-dir "${dataDir}"`);
