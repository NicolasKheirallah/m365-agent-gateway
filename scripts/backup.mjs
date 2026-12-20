#!/usr/bin/env node
import { randomUUID } from 'node:crypto';
import { existsSync, lstatSync, rmSync, statSync } from 'node:fs';
import path from 'node:path';
import { fail, root } from './lib/common.mjs';
import {
  DB_FILE,
  MIGRATIONS_RELATIVE,
  isInside,
  knownMigrations,
  listKeyRing,
  overlaps,
  parseCli,
  timestampId,
  writeBackupPair,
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
if (listKeyRing(keysDir).keyFiles.length === 0) {
  fail(`No key ring files (*.xml) in ${keysDir}. Refusing to back up a database without its key ring.`);
}
const knownIds = knownMigrations(migrationsDir);

const pairId = randomUUID();
const id = `${timestampId()}-${pairId.slice(0, 8)}`;
const dbBundle = path.join(outRoot, `gateway-${id}`);
const keyBundle = path.join(keyringRoot, `keyring-${id}`);
const dbPartial = `${dbBundle}.partial`;
const keyPartial = `${keyBundle}.partial`;

const plan = { dataDir, keysDir, dbPath, outRoot, keyringRoot, dbBundle, keyBundle, dbPartial, keyPartial, knownIds, pairId };

let result;
try {
  result = await writeBackupPair(plan);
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
