import { createHash } from 'node:crypto';
import { createReadStream, existsSync, lstatSync, mkdirSync, readdirSync, readFileSync, renameSync, statSync, writeFileSync } from 'node:fs';
import { parseArgs } from 'node:util';
import path from 'node:path';
import { fail } from './common.mjs';

// Shared helpers for scripts/backup.mjs and scripts/restore.mjs. Node built-ins only.
// Manifest formats are versioned: change FORMAT_VERSION when a manifest field changes meaning.

export const DB_FILE = 'gateway.db';
export const DB_MANIFEST = 'backup-manifest.json';
export const KEYRING_MANIFEST = 'keyring-manifest.json';
export const DB_FORMAT = 'm365-agent-gateway/database-backup';
export const KEYRING_FORMAT = 'm365-agent-gateway/keyring-backup';
export const FORMAT_VERSION = 1;
export const MIGRATIONS_RELATIVE = 'src/M365Gateway.Infrastructure/Migrations';

const HISTORY_TABLE = '__EFMigrationsHistory';

let DatabaseSync;
try {
  ({ DatabaseSync } = await import('node:sqlite'));
} catch (error) {
  fail(`The built-in node:sqlite module is not available (${error.message}). Run these scripts with Node 22 (tested here with 22.23.2).`);
}

// Parses flags with node:util. A usage error prints the message and usage text, then exits with status 2.
export function parseCli(argv, options, usage) {
  try {
    return parseArgs({
      args: argv,
      options: { ...options, help: { type: 'boolean', short: 'h' } },
      strict: true,
      allowPositionals: false,
    }).values;
  } catch (error) {
    console.error(`${error.message}\n\n${usage}`);
    process.exit(2);
  }
}

export function timestampId(date = new Date()) {
  return date.toISOString().replace(/\.\d{3}Z$/, 'Z').replace(/[-:]/g, '');
}

// True when child equals parent or lies beneath it.
export function isInside(child, parent) {
  const relative = path.relative(parent, child);
  return relative === '' || (relative !== '..' && !relative.startsWith(`..${path.sep}`) && !path.isAbsolute(relative));
}

export function overlaps(a, b) {
  return isInside(a, b) || isInside(b, a);
}

export function openDatabase(file, { readOnly = true } = {}) {
  const db = new DatabaseSync(file, { readOnly });
  db.exec('PRAGMA busy_timeout = 30000;');
  return db;
}

// Returns 'ok' or the first integrity message. Messages describe pages and rows, never values.
export function integrityResult(db) {
  const rows = db.prepare('PRAGMA integrity_check').all().map((row) => String(row.integrity_check));
  if (rows.length === 1 && rows[0] === 'ok') return 'ok';
  return rows[0] ?? 'no result';
}

// Applied EF Core migration IDs in EF order, or null when the history table does not exist.
export function readMigrationHistory(db) {
  const present = db.prepare("SELECT 1 AS found FROM sqlite_master WHERE type = 'table' AND name = ?").get(HISTORY_TABLE);
  if (!present) return null;
  return db.prepare(`SELECT MigrationId FROM "${HISTORY_TABLE}" ORDER BY MigrationId`)
    .all()
    .map((row) => String(row.MigrationId));
}

// Audit chain head for rollback comparison: record it outside the backup, then compare after restore.
export function readAuditHead(db) {
  const columns = db.prepare('PRAGMA table_info("AuditEvents")').all().map((column) => column.name);
  if (!columns.includes('Id') || !columns.includes('EventHash')) return null;
  const total = db.prepare('SELECT COUNT(*) AS total FROM "AuditEvents"').get();
  const head = db.prepare('SELECT Id, EventHash FROM "AuditEvents" ORDER BY Id DESC LIMIT 1').get();
  return {
    eventCount: Number(total.total),
    lastEventId: head ? Number(head.Id) : null,
    lastEventHash: head ? String(head.EventHash) : null,
  };
}

// Migration IDs declared by the EF Core Designer files. Sorted, which matches EF's ordering for these IDs.
export function knownMigrations(migrationsDir) {
  if (!existsSync(migrationsDir) || !statSync(migrationsDir).isDirectory()) {
    fail(`Migrations directory not found: ${migrationsDir}`);
  }
  const ids = [];
  for (const name of readdirSync(migrationsDir)) {
    if (!name.endsWith('.Designer.cs')) continue;
    const match = /\[Migration\("([^"]+)"\)\]/.exec(readFileSync(path.join(migrationsDir, name), 'utf8'));
    if (match) ids.push(match[1]);
  }
  if (ids.length === 0) fail(`No EF Core [Migration] declarations found in ${migrationsDir}`);
  return ids.sort();
}

export function sha256(bytes) {
  return createHash('sha256').update(bytes).digest('hex');
}

export async function sha256File(file) {
  const hash = createHash('sha256');
  for await (const chunk of createReadStream(file)) hash.update(chunk);
  return hash.digest('hex');
}

// Key files the gateway writes are named key-<guid>.xml. Anything else is not copied.
export function isSafeKeyFileName(name) {
  return typeof name === 'string' && /^[A-Za-z0-9][A-Za-z0-9._-]*\.xml$/.test(name) && !name.includes('..');
}

export function listKeyRing(keysDir) {
  const keyFiles = [];
  const skipped = [];
  for (const name of readdirSync(keysDir).sort()) {
    const info = lstatSync(path.join(keysDir, name));
    if (info.isFile() && isSafeKeyFileName(name)) keyFiles.push(name);
    else skipped.push(`keys/${name}`);
  }
  return { keyFiles, skipped };
}

// ASP.NET Core writes <encryptedKey> only when the ring is protected by a certificate. Only the
// presence of the element is checked; its content is never read out or printed.
export function isCertificateProtected(bytes) {
  return /<encryptedKey[\s>]/.test(bytes.toString('utf8'));
}

export function writeNewJson(file, value) {
  writeFileSync(file, `${JSON.stringify(value, null, 2)}\n`, { flag: 'wx', mode: 0o600 });
}

export function readManifest(file, expectedFormat) {
  let manifest;
  try {
    manifest = JSON.parse(readFileSync(file, 'utf8'));
  } catch {
    fail(`Missing or unreadable manifest: ${file}`);
  }
  if (manifest?.format !== expectedFormat || manifest.formatVersion !== FORMAT_VERSION || typeof manifest.pairId !== 'string') {
    fail(`Manifest is not a version ${FORMAT_VERSION} ${expectedFormat} file: ${file}`);
  }
  return manifest;
}

// Returns null when the file matches its manifest entry, otherwise a message. Never throws on mismatch.
export async function fileProblem(file, expected, label) {
  const info = lstatSync(file, { throwIfNoEntry: false });
  if (!info?.isFile()) return `${label} is missing: ${path.basename(file)}`;
  if (info.size !== expected?.sizeBytes) return `${label} size does not match its manifest.`;
  if ((await sha256File(file)) !== expected.sha256) return `${label} checksum does not match its manifest; the backup may be damaged or altered.`;
  return null;
}

// Writes one database snapshot and one key ring copy, each in its own bundle with its own manifest.
// plan: { dataDir, keysDir, dbPath, outRoot, keyringRoot, dbBundle, keyBundle, dbPartial, keyPartial, knownIds, pairId }.
// The key ring is listed after the database snapshot, never before it.
// hooks.beforeSnapshot runs once the output directories exist and before the database snapshot. Only tests pass hooks.
export async function writeBackupPair(plan, hooks = {}) {
  const { dataDir, keysDir, dbPath, outRoot, keyringRoot, dbBundle, keyBundle, dbPartial, keyPartial, knownIds, pairId } = plan;
  for (const dir of [outRoot, keyringRoot]) mkdirSync(dir, { recursive: true, mode: 0o700 });
  mkdirSync(dbPartial, { mode: 0o700 });
  mkdirSync(keyPartial, { mode: 0o700 });
  hooks.beforeSnapshot?.();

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

  // 2. Key ring second, copied as its own artifact with its own manifest. The ring is listed only now, after the
  // snapshot: a key the snapshot references was created before the snapshot, so it is in this listing.
  const { keyFiles, skipped: skippedKeyEntries } = listKeyRing(keysDir);
  if (keyFiles.length === 0) {
    throw new Error(`No key ring files (*.xml) in ${keysDir} after the database snapshot.`);
  }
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
