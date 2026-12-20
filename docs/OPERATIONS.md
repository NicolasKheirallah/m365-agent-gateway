# Operations runbook

This runbook reflects the implemented single-node gateway. Items marked **unverified** have not
been exercised in this environment.

## First response checks

1. `GET /health/live` returns process liveness. `GET /health/ready` must be `200` before routing
   traffic; it checks SQLite connectivity and the active policy engine.
2. Open `/admin/` and inspect Overview → Security → Diagnostics. Data mode, synthetic/live
   provenance, policy-engine health, and validations are shown there.
3. Verify the audit chain (`GET /api/admin/audit/verify` or Security page **Verify audit chain**).
   A failed chain means tampering or corruption: stop tool execution, preserve the database, and
   investigate before relying on audit records. `?mode=incremental` is a quicker check of the
   events after the latest checkpoint; use the default full check, which also covers archives.

## Common failure signatures

| Symptom | Likely cause | Safe action |
|---|---|---|
| `/health/ready` 503 `policyEngine: unavailable` | OPA engine configured but unreachable/unhealthy, or invalid response | Restore OPA; never bypass policy. Check `/api/admin/diagnostics` and OPA logs. |
| Calls denied with `opa_policy_outdated` | The policy document uses constraints or `requireApproval`, but OPA still runs an older `gateway.rego` | Deploy `policies/rego/gateway.rego` from the same release as the gateway, then retry. Update OPA before saving such a policy. |
| `/health/ready` 503 `database: unavailable` | Missing/unwritable data directory, volume full, SQLite busy | Check volume and file ownership (runtime UID 1654); restart after fixing storage. |
| `401`/`403` on `/api/admin` with an agent key | Agent keys are scoped to `/mcp`; admin API requires the administrator principal | Use an Entra administrator token (or temporary bootstrap key only for onboarding); agent keys only for `/mcp`. |
| Tool returns `denied` reason `tool_not_assigned_to_agent` / `auth_mode_not_allowed_by_policy` | Structural assignment/policy outer bound | Fix agent assignment or policy; do not widen casually. |
| Approval stays `pending` after one approval, or a decision returns `distinct_approver_required` | Two-approver rule is on (AGW-APR-008). The first approval is recorded; a second, different approver must approve. The same approver cannot give both | Ask a second approver to decide within the TTL. A request that expires must be re-requested. |
| Tool returns `approval_required` repeatedly | No human approval yet, or arguments/binding changed | Compare exact arguments, agent/policy version, and identity; approve deliberately or start a new action. |
| Approved request returns `denied` / approval unavailable | Approval expired (including approved-but-unconsumed), was rejected, consumed, superseded, or policy version changed | Submit a new request after review; never retry a completed write automatically. Expiry sweep marks both overdue pending and approved-unconsumed requests expired. |
| Write returns `indeterminate` | Provider timeout/cancel/transient error or invalid provider response after execution | **Do not auto-retry.** Verify the mailbox/Teams target manually, then record the verified outcome with `POST /api/admin/approvals/{id}/reconcile` (see [Reconciling indeterminate writes](#reconciling-indeterminate-writes-agw-apr-009)). A fresh approval is required for another attempt. |
| Admin console shows 404 `admin_console_not_built` | UI was not built into `src/M365Gateway.Server/wwwroot/admin` | Run `pnpm --dir apps/admin-console build`; in Docker the build stage does this. |
| Security findings: `connection_credential_missing` | Active Graph connection has no configured credential | Configure `Gateway:ConnectionCredentials:<id>` with explicit `Kind` and server-managed value, then restart/reload config per host. |
| Approvals show expired pending count that persists | Approval expiry worker not running / error | Check logs for "Approval expiry sweep failed". Expired requests remain non-approvable regardless; restart or inspect the hosted worker. |
| Tool returns `insufficient_permissions` / `consent_required` | Entra consent/app-role assignment incomplete | Review tenant consent for the scopes listed in the tool contract; gateway never falls back to another mode. |
| MCP request `406` | Client does not accept both `application/json` and `text/event-stream` | Use an MCP Streamable HTTP client; legacy SSE is disabled. |

## Data, backup, and recovery

- Persistent state is the SQLite database (`<DataDirectory>/gateway.db`, default
  `data/gateway.db`), the Data Protection key ring (`<DataDirectory>/keys`), and generated
  convenience key files for local demo use. Back up the database and key ring together; without the
  key ring, encrypted approval arguments cannot be decrypted and must be rejected/re-requested.
- Startup applies versioned EF Core migrations (`__EFMigrationsHistory`) and enables SQLite WAL.
  The generated connection uses a 30s busy timeout and foreign keys. Back up before upgrading and
  rehearse restore; no rollback automation exists. Pre-migration alpha databases created with
  `EnsureCreated` have no migration history. Recreate from configuration or manually baseline a
  reviewed copy instead of pointing a new build at them.
- Use SQLite's online backup or stop the single gateway before copying files to avoid a torn
  snapshot; include any `-wal`/`-shm` files if copying outside SQLite's backup API. Never copy
  `data/` into git; it is ignored and may contain dev-only raw keys.
- Restoring an old database restores old audit records; compare against any external copies you
  retain to detect rollback.

## Backup, restore, upgrade, and rollback

This section covers `scripts/backup.mjs` and `scripts/restore.mjs` (AGW-FND-006) and the upgrade
and rollback procedure (AGW-FND-007). The scripts are not run in CI, and no step below has been
executed against a Docker, Compose or Kubernetes deployment. Items marked **unverified** have not
been exercised.

The scripts use only Node built-ins (`node:sqlite`, Node 22). They are tested with synthetic data
by `scripts/test/backup-restore.test.mjs`. The gateway image has no Node runtime, so run the scripts
from a checkout of the same version, on a host or helper container that can read the data directory.

### What is backed up

- **Database:** `gateway.db` is copied with `VACUUM INTO` inside one read transaction. Committed
  pages that are still in `gateway.db-wal` are included, and uncommitted writes are not. Do not copy
  `gateway.db`, `-wal` or `-shm` by hand while the gateway can write: the main file alone can lack
  committed data.
- **Key ring:** `keys/*.xml` is listed and copied into a separate root (`--keyring-out`) with its own manifest.
  The listing happens after the database snapshot, so every key the snapshot references is included even if a key
  was created while the backup ran. Store that root with separate access control. It is key material.
- **Not copied:** `dev-admin-key`, `dev-agent-key` and `dev-readonly-agent-key` (local and demo
  bootstrap files), the PKCS#12 key-ring certificate and its password (keep these in your secret
  store), and any other file in the data directory.
- **Manifests:** each bundle records SHA-256 checksums, the applied migration IDs, the audit head
  (event count, last event ID and hash), and a pair ID shared by the database and key ring bundles.

```bash
# Back up (stop the gateway first for an upgrade; see below)
node scripts/backup.mjs --data-dir /srv/m365-gateway/data \
  --out /srv/m365-gateway-backups/db \
  --keyring-out /srv/m365-gateway-backups/keyring

# Verify a pair into an empty scratch directory without changing anything
node scripts/restore.mjs --db-backup <db-bundle> --keyring-backup <keyring-bundle> \
  --data-dir /srv/scratch/restore-check --dry-run

# Restore into the live data directory (gateway stopped)
node scripts/restore.mjs --db-backup <db-bundle> --keyring-backup <keyring-bundle> \
  --data-dir /srv/m365-gateway/data --force
```

Both outputs must be outside this checkout and outside the data directory. The two output roots
must not overlap. Neither script overwrites anything: backup creates new `gateway-<id>` and
`keyring-<id>` folders, and restore refuses to replace existing state unless `--force` is given.
With `--force`, existing `gateway.db`, `-wal`, `-shm` and `keys/` move to `pre-restore-<id>/`. Nothing
is deleted. Neither script prints file contents or key material. Exit status is 0 on success, 1 on
failure and 2 on a usage error.

A restore refuses a bundle when:

- a file's size or SHA-256 differs from its manifest, or a manifest names a file outside the
  `*.xml` pattern;
- the database fails `integrity_check`;
- the database and key ring come from different backup runs;
- the database has no EF Core migration history (a pre-migration alpha database; see DEPLOYMENT.md);
- the database records a migration that this checkout's `src/M365Gateway.Infrastructure/Migrations`
  does not contain (it was written by a newer build);
- the target already has `gateway.db`, `-wal`, `-shm` or `keys/` and `--force` is not given.

An older schema is accepted. The gateway applies the missing migrations when it starts.

Stop the gateway before a restore. The scripts cannot detect a running gateway that holds no
sidecar files. The backup script itself does not stop or pause the gateway, and a backup taken while
the gateway is writing is consistent only as a snapshot at that moment.

### Upgrade

Migrations are applied at startup. `Program.cs` calls `DevDataSeeder.EnsureDatabaseAsync`, which runs
`GatewayDatabaseBootstrapper.MigrateAsync`. There is no separate migration command, no dry run, and
no downgrade path.

1. List the migrations in the release:
   `ls src/M365Gateway.Infrastructure/Migrations/*.Designer.cs`. A new file means the next start
   changes the schema.
2. Stop the gateway, so no writes happen between the backup and the upgrade.
3. Back up with `backup.mjs`. Record the audit head that the script prints (event count and last
   event ID) outside the data directory.
4. Rehearse on a copy. Restore the bundle into a scratch data directory, start the new build against
   that copy on a different port, and check `GET /health/ready`. This step is manual and is not
   recorded by the scripts. **unverified** for this repository.
5. Deploy the new image or build. Startup applies the pending migrations.
6. Verify: `GET /health/ready` returns `200`; `GET /api/admin/audit/verify` reports the chain valid;
   the audit event count and last event ID are at least the recorded head.
7. Keep the pre-upgrade bundles and the previous image tag until the upgrade is accepted.

### Rollback

There is no automatic rollback. The gateway never runs a migration `Down()` method on its own. Each
`Down()` is rehearsed by the test suite (see "Migration rehearsal" below), but no operator runs one
against a live database. A rollback in production is the restore procedure below.

1. Stop the new gateway.
2. Run `restore.mjs` from the checkout of the build you are rolling back to, using the bundles taken
   before the upgrade, with `--force`. A bundle taken after the upgrade is refused by the older
   build's guard. That is intended.
3. Start the previous image tag with the same configuration, including the key-ring certificate and
   password if they are configured.
4. Verify as in the upgrade step.

Consequences to plan for:

- Everything written after the bundle was taken is absent from the live database: approvals and
  their decisions, agent and policy changes, audit events, and delegated sessions. The
  `pre-restore-<id>/` folder keeps the replaced files. Use it to review and reconcile. Do not copy
  it back over the rolled-back data.
- The audit chain proves internal consistency only. Compare the restored audit head with the head
  you recorded when the bundle was taken, and with any external copy, to detect dropped events.
- Writes that reached Microsoft 365 (email sent, Teams message posted) are not undone by a rollback.
  Reconcile them in the target system.
- Running an older build against a database that a newer build has already migrated, without a
  restore, is **unverified** and is not supported.
- If the new build migrated cleanly and the defect is in code, a forward fix is usually safer than a
  rollback. Restoring discards the data written since the bundle.

#### Migration rehearsal (AGW-FND-007)

`tests/M365Gateway.Tests/MigrationRehearsalTests.cs` runs on every test pass. It creates a SQLite install at the
first migration, writes a hash-linked audit chain, and then for each later migration applies the step, rolls it
back, and applies it again. After each step it checks:

- the schema (tables, columns, indexes, views and triggers, compared independently of column order) equals the
  schema recorded for that step, after a rollback and after a re-apply;
- every audit row is still there;
- at the head, `VerifyChainAsync` reports the full chain valid.

One rollback deviation is recorded on purpose. `RemoveAgentEnhancedAudit` restores `Agents.EnhancedAudit` with
`DEFAULT 0`. SQLite cannot add a NOT NULL column without a default to a populated table, and rebuilding `Agents`
to drop the default is riskier than the default. The previous build always writes the column, so its behaviour
does not change. Any other drift fails the test.

Not covered: PostgreSQL or SQL Server (not supported), a copy of a real production database (the rehearsal uses
generated data), and the `restore.mjs` bundle path. Run a restore rehearsal on a copy of real data before any
upgrade of a populated install.

### Compose, Helm and other hosts

- **Docker Compose** (`deploy/docker-compose.yml`): data is in the named volume `gateway-data`, mounted
  at `/data`. Stop the service first (`docker compose stop gateway`). Mount the volume into a helper
  container built from the same pinned Node image as the Dockerfile's admin-console stage, with the
  checkout mounted read-only, and write bundles to a directory outside the repository.
  The volume name is expected to be `m365-agent-gateway_gateway-data`; confirm it with
  `docker volume ls`. **unverified:** Docker was not run.
- **Helm** (`deploy/helm/m365-agent-gateway`): data is on the PVC when `persistence.enabled` is true.
  With persistence disabled, the data directory is an `emptyDir` and is lost with the pod. The chart
  has no backup job. Use storage snapshots or an operator-run procedure. **unverified.**
- **Other hosts:** the scripts need read access to the data directory and write access to the output
  roots. Windows ACLs must be set by the operator; the scripts apply `0700` and `0600` only on POSIX.

### Limits

- Single node only. Backups are not coordinated across replicas.
- A run that is killed (not failed) can leave a `*.partial` folder in a backup root, or a
  `.restore-<id>` folder in the data directory. Both hold copies of the database or key ring. Delete
  them by hand after checking that the gateway is stopped. The scripts remove them on ordinary
  failures.
- Backups are manual. The scripts do not schedule, retain, rotate or encrypt bundles. Encrypt the
  bundles at rest, restrict their access, and keep the key-ring bundle apart from the database bundle.
- `--data-dir` must be the directory the gateway uses. If `ConnectionStrings:Gateway` points
  elsewhere, pass the database file with `--db` (restore requires it to be inside `--data-dir`).
- Tested here: 13 synthetic tests on Node v22.23.2, including a writer holding an open transaction
  while the backup runs. **Not tested:** EF Core and the gateway process against these snapshots,
  behaviour under sustained gateway writes, Windows, large databases, and the restore path in a
  container.

## Policy scenarios, impact checks and explanations

- **Migration.** `AddPolicyScenarios` applies at startup like the other migrations (see [Upgrade](#upgrade)). It adds `ScenariosJson` to `Policies` and `PolicyRevisions` with the default `[]`, so existing policies have no scenarios and save as before until one is added. There is no downgrade path; roll back by restoring the pre-upgrade bundle. The upgrade of an install from before this migration is covered by `PolicyScenarioMigrationTests`.
- **Blocking scenarios are a control.** A blocking scenario for an agent that was deleted or disabled refuses every later save of its policy until it is edited or removed. Review blocking scenarios when an agent is retired.
- **Impact preview cost.** A preview only calls the policy engine. With the built-in engine it runs in process. With `Gateway:Policy:Engine` set to `Opa`, one preview issues up to about 4,100 evaluations to the OPA endpoint: at most 2,000 agent and tool comparisons, each evaluating the stored and the draft policy, plus two evaluations for each of at most 50 saved scenarios. Check OPA latency before relying on previews for a large policy.
- **Two-person review (AGW-POL-004)** is off unless `Gateway:Policy:TwoPersonReview` is `true`. With it on, saves and agent moves wait in the **Pending policy changes** panel on the Policies page until a different administrator approves them. Reviewers need a second administrator identity: the bootstrap key counts as one. Each pending update is checked against the policy version at approval, so an older proposal is refused with `version_conflict` until it is withdrawn or rejected. Review stale proposals regularly. A proposer can withdraw their own change; any other administrator can reject it.
- **Review migration.** `AddPolicyChangeReview` creates the `PolicyChanges` table and changes no existing row. It applies at startup like the other migrations. There is no downgrade path; roll back by restoring the pre-upgrade bundle.
- **Explanations under OPA are unavailable** by design. Use the built-in engine when an administrator needs the per-condition trace.
- **Document cache.** The gateway parses each policy document once per version and reuses the parsed form. The policy row is still read on every request, and the cache is matched by version and exact stored text, so a saved change takes effect on the next request on every instance. The cache is in memory, has no setting, and is emptied by a restart.

## Secrets and credential handling

- Agent keys are returned once by create/rotate. Store them in your MCP client secret store; only
  a SHA-256 hash and display prefix remain in the database.
- The bootstrap admin key is a local/evaluation and break-glass credential. Production requires
  `Gateway:Admin:AllowBootstrapKey=true` explicitly; preferred onboarding is an Entra administrator
  token with `Gateway.Administrator` in an explicitly configured
  `Gateway:Entra:AllowedTenants` tenant. Do not place keys in URLs, logs, or screenshots.
- Graph credentials belong in `Gateway:ConnectionCredentials:<connectionId>`: choose an explicit
  `Kind` and configure the matching secret/certificate/assertion or managed identity. The admin API
  only reports configured/not configured and never returns the credential. Rotate by updating the
  configured secret or certificate out of band; the next token request uses it, with no restart (AGW-AUTH-009).
  There is no UI credential-entry flow.
- **Check tool readiness before the first agent call.** On an application connection, run the connection
  test (Connections page, "Test configuration", or `POST /api/admin/connections/{id}/test`). Its
  `toolReadiness` lists each catalog tool with `ready`, `missing_permission` (naming the missing application
  permission), `unknown` or `not_supported`; see docs/API.md, "Connection test and tool readiness". For each
  `missing_permission` tool, grant admin consent for that app role in Microsoft Entra, then run the test again.
  The test requests one app-only token, reads its `roles` claim and makes no Graph call. It does not change consent.
  Delegated and On-Behalf-Of tools stay `unknown` because their consent is per user. Check those with a read-only
  tool run through a registered agent. A passing test does not prove that Conditional Access or a Graph call will succeed.
- **Sites.Selected application connections (opt-in, off by default).** Set `sitesSelected: true` when the connection is created with `POST /api/admin/connections`. It applies to application mode only and cannot be changed through the API afterwards; create a new connection to change it. The gateway grants no site. A Microsoft Entra and SharePoint administrator must do these steps out of band:
  1. Grant the app registration the `Sites.Selected` application permission in Microsoft Entra, with admin consent. The permissions reference lists admin consent as required.
  2. For each site the agent may use, grant the app access to that site with `POST https://graph.microsoft.com/v1.0/sites/{siteId}/permissions`, setting `roles` and `grantedToIdentities`. See [Overview of Selected Permissions](https://learn.microsoft.com/en-us/graph/permissions-selected-overview).
  3. Run the connection test. `m365_list_sites` shows `not_supported`, because Microsoft documents that site search does not support Sites.Selected. `m365_get_site`, `m365_list_drives` and `m365_get_file_metadata` show `unknown` with `sites_selected_grants_unverified`, since the test cannot see per-site grants. Confirm with a read of a granted site.
  Consent only `Sites.Selected` to this app registration. For these tools the gateway requires only `Sites.Selected`, so a registration that also holds a tenant-wide SharePoint role, such as `Sites.Read.All` or `Files.Read.All`, could reach every site that role covers. The flag narrows what the gateway offers; it does not limit the token.
  The gateway does not check per-site grants before a call. A site without a grant should fail at Microsoft Graph, and a 403 becomes `permission_denied`. This has not been verified against a tenant. The gateway also does not restrict calls to a list of approved sites; that allowlist is not implemented. Delegated connections are not affected.
- **Secret references (AGW-AUTH-010).** Instead of a literal `ClientSecret`, set
  `Gateway:ConnectionCredentials:<connectionId>:ClientSecretReference` (with `Kind` `ClientSecret`) to
  `env:NAME` to read an environment variable, or `file:/absolute/path` to read a file of at most 8 KB
  (surrounding white space is removed). The secret is read when the connection's credential is first
  built, so changing the variable or file takes effect after a restart, as with the literal value. A
  reference that cannot be read fails closed (`secret_reference_unavailable`, `secret_reference_invalid`);
  the connection test and the startup credential check report the same code and never the value. Set
  either `ClientSecret` or the reference, not both (`secret_source_ambiguous`).
  **Not covered:** Azure Key Vault, AWS or Google secret managers, and any other store. Those need a
  cloud SDK package this build does not reference, so they are refused with `secret_store_not_supported`.
  Use the platform's own mechanism to project a store secret into an environment variable or a file that is
  readable only by the gateway process.
- Data Protection keys are persisted to `<DataDirectory>/keys`. Restrict directory permissions;
  losing or exposing this key ring affects encrypted approval arguments and Mode A delegated session
  caches.
- Mode A delegated sessions are high-value bearer credentials. The raw `m365dlg_…` value is shown
  once in the `no-store`, frame-denied callback page and only its SHA-256 hash is stored; never ask
  users to paste it into tickets/chat or log it. The per-session MSAL user cache (upstream access
  and refresh material) is encrypted with Data Protection under purpose `delegated-token-cache-v1`;
  protect the key ring as you would Graph credentials. Active sessions (max 200 shown) and
  revocations are on the Security console page and `GET /api/admin/delegated-sessions`; revoke via
  `POST /api/admin/delegated-sessions/{id}/revoke` or the confirmed dialog. Revocation blocks the
  gateway session on the next request, clears the encrypted upstream cache/account identifier in
  the same update, writes `delegated.session_revoked`, and leaves only redacted lifecycle metadata.
  The 1-minute `DelegatedSessionMaintenanceWorker` clears caches/account identifiers from expired
  sessions; expired sessions are rejected immediately regardless of sweep timing. Revocation does
  not sign the user out of Microsoft Entra; revoke sessions/app consent there for offboarding.
  Disabling the agent or connection, disabling `DelegatedOAuth`, or expiry also fails closed. OAuth endpoint
  limits are in-process per resolved client IP; behind ingress set
  `Gateway:Http:TrustedProxies` (`Gateway__Http__TrustedProxies__0`, Helm `http.trustedProxies`) to
  the proxy peer IP/CIDR range, otherwise all users share one bucket. Untrusted clients cannot
  spoof the header. Add ingress/proxy rate limits too.

## Production hardening checklist (opt-in controls)

These controls are verified offline or in production-mode integration tests. They do not replace
tenant-side Conditional Access, network policy, backups, monitoring or an independent review.

1. **Review `/api/admin/security` findings.** In Production the gateway reports high
   `bootstrap_admin_production` when a local bootstrap administrator is enabled, low
   `agent_key_source_restriction_disabled` when `AllowedSourceCidrs` is empty, and low
   `agent_concurrency_limit_disabled` when `Concurrency:MaxInFlightPerAgent=0`. Resolve or record
   a time-bounded risk acceptance for each finding. A missing administrator tenant, key-ring
   certificate or agent key lifetime is not a finding: Production refuses to start without them
   ([DEPLOYMENT.md](../DEPLOYMENT.md#required-in-production)).
2. **Protect the Data Protection key ring with a PKCS#12 certificate.** Mount a secret containing
   an RSA private-key certificate and set `Gateway__DataProtection__CertificatePath` and
   `Gateway__DataProtection__CertificatePassword`. Startup rejects missing, expired,
   wrong-password or non-private-key certificate configurations without echoing the password.
   Linux/Windows use ephemeral key-store flags; macOS uses its default key store. New key-ring
   elements use `encryptedKey`; existing items are not automatically re-encrypted. Before retiring
   an old key, expire/revoke protected token caches and plan re-encryption of any still-needed
   protected values.
3. **Verify data-directory permissions.** The gateway applies owner-only `0700` only when it
   creates the Unix data directory. It never chmods a pre-existing or mounted directory; startup
   warns when an existing Unix directory allows group/other access or cannot be inspected. Restrict
   the directory, SQLite database, WAL/SHM files, keys and backups to the service account and
   authorized backup operators. Windows ACLs are always operator-managed.
4. **Bound local agent keys.** Set `Gateway__AgentKeys__MaxAgeDays` to a bounded rotation interval
   (`1..3650` in Production; `0` disables expiry elsewhere) and, where agents have stable egress, configure sorted
   `Gateway__AgentKeys__AllowedSourceCidrs__0`, `__1`, etc. with exact IPv4/IPv6 addresses or CIDR
   prefixes. Expired keys fail `agent_key_expired`; disallowed sources fail
   `agent_source_not_allowed`; both return generic `401` and persist `auth.failure` audit events.
   Rotate through the administrator API: replacement keys authenticate and old keys remain `401`.
   Each key also has its own expiry (`keyExpiresAt`), chosen by the administrator at create and rotate
   (`keyLifetimeDays`, `1..3650`; 90 days by default; never beyond `MaxAgeDays` when it is set). An expired
   key fails `agent_key_expired`. Keys issued before this version have no per-key expiry, so only the global
   limit applies to them until the agent is rotated. The security overview lists keys that expire within
   14 days (`agent_key_expiring_soon`) and keys that have expired (`agent_key_expired`); rotate them before
   they lapse, so the agent keeps working. Per-agent source CIDRs are not implemented.
5. **Bound concurrent work per agent.** Set `Gateway__Concurrency__MaxInFlightPerAgent` to a small
   positive value (accepted `0..1000`; default `0` disabled). Excess concurrent MCP requests fail
   fast with `rate_limited` / `agent_concurrency_limited` and `retryAfterSeconds=1`; the lease is
   released after completion, failure or cancellation. The limiter and policy rate limiter are
   process-local, fixed-minute counters are not distributed, and Graph retries apply only to reads
   (item 12). Multi-replica deployments need a distributed limiter/front door.
6. **Restrict outbound email recipients where required.** Configure lowercase exact domains in
   `Gateway__Email__AllowedRecipientDomains__0`, `__1`, etc. When nonempty, `m365_send_email`
   recipients outside the list are denied (`recipient_domain_not_allowed`, category `policy`)
   before approval creation and before consuming a rate-limit slot. Subdomains must be listed
   separately; matching is exact/case-insensitive on the recipient domain. A preexisting pending or
   approved binding for a now-disallowed recipient is also denied and remains unconsumed. This global guard is
   not part of BuiltIn/OPA policy parity and covers only the email send tool.
7. **Restrict interactive delegated users if required.** For Mode A deployments set
   `Gateway__DelegatedOAuth__AllowedUserObjectIds__0`, `__1`, etc. to normalized GUID user object
   IDs. Empty allows any validated tenant user. Nonmatching callbacks return `400`, issue no token or
   session row and audit `delegated_user_not_allowed` before consent-completeness is evaluated;
   invalid GUIDs fail startup. Existing sessions are re-checked against the list on every MCP
   authentication after restart; tightening it rejects removed users' unexpired sessions with `401`
   and `delegated_session_user_not_allowed` audit. Production overview reports medium
   `delegated_user_allowlist_disabled` while Mode A is enabled with an empty list; the same finding names active
   Mode A agents with no per-agent list. The global list and per-agent lists both apply. Setting
   `Gateway__DelegatedOAuth__RequireAgentUserAssignment=true` refuses agents with no per-agent list. Mode B/OBO is
   not affected.
8. **Use least-privilege Entra roles.** Keep `Gateway.Administrator` limited to dedicated operator
   identities. For approval decisions, assign fixed `Gateway.Approver` only to dedicated approver
   identities: they can list approvals, open decrypted detail and approve/reject, but receive `403`
   for policies, keys, audit, security, settings, diagnostics and other admin views. For audit
   metadata review, assign fixed `Gateway.Auditor` only to dedicated audit identities: it can
   query/export/verify audit and list approval metadata, but receives `403` for decrypted approval
   detail, decisions, mutations and other admin views. `AdminTenantIds` pins all three roles.
   Custom administrator role aliases are canonicalized internally; blank, padded or case-variant
   reserved (`Gateway.Agent`/`Gateway.Auditor`/`Gateway.Approver`) aliases fail startup. Roles are
   global and optional: a single administrator can still edit policy and approve, and there is no
   per-tenant/per-approval grant model. The console shows each role only the views its endpoints allow. The
   approver token's `oid` is compared with the initiating approval user, so an approver cannot
   approve an action they initiated (403 `self_approval_forbidden`; request remains pending).
   Approval decisions and self-denial audits identify dedicated approver tokens with
   `actorType=Approver` and `actorId=<object id>`; admin token decisions remain `Administrator`.
10. **Size the pending approval queue.** A new approval request is refused with `denied` and
   `approval_queue_full` when the agent already holds 20 pending requests, or when the requesting
   user already holds `Gateway__Approvals__MaxPendingPerUser` pending requests across all agents
   (accepted `1..1000`; default `10`). Only pending, unexpired requests count, so decisions and
   expiry release capacity. Application-mode calls and calls without a signed-in user are subject
   only to the per-agent cap. Identical requests reuse the existing pending approval and do not
   consume capacity.
11. **Keep the pre-authentication limit on.** Requests to `/mcp`, `/api/admin` and
   `/oauth/delegated/*` are limited per resolved client IP (per `/64` for IPv6) to `Gateway__Http__PreAuthRequestsPerMinute`
   requests per minute (default `600`; `0` disables) before any credential is checked. Excess requests
   return `429` with `Retry-After`, so an invalid-token flood no longer reaches the database or token
   validation for every request. Tracked clients are capped at 10,000; beyond that, new addresses share
   one overflow budget. Behind a load balancer, list its addresses in `Gateway__Http__TrustedProxies`;
   otherwise every user shares the balancer's budget. The limit is process-local and is not distributed
   across replicas.
12. **Expect bounded Graph read retries and no write retries.** The Graph provider retries only
   `GET` reads that return `429`, `503` or `504`: at most two retries, honouring `Retry-After`
   (seconds or HTTP-date) or a jittered backoff, with a total wait capped at 10 seconds. If the next
   wait would exceed the cap, or the retry limit is reached, the throttled result is returned with
   `error.details.retryAfterSeconds` when Graph sent one. Writes (`m365_send_email`,
   `m365_post_teams_message`) are sent exactly once; a `429`, `503` or `504` on a write returns
   `indeterminate` as before and must be checked in the target mailbox or channel before any manual
   retry. These retries are not live-verified; throttling behaviour depends on tenant and workload.
13. **List cursors are sealed, time-limited and stateless.** List tools return `nextCursor` and accept
   `cursor` (see API.md, Pagination). A cursor lasts 15 minutes and is valid only for the same agent,
   user, tenant, tool and arguments. Cursors are protected with the deployment's ASP.NET Data Protection
   key ring, the same ring used for approval payloads. Rotating or losing that ring invalidates outstanding
   cursors; clients then get `invalid_cursor` and must start the list again. No pagination state is stored
   in the database, so replicas need the shared key ring and nothing else. The mock provider pages the same
   way over synthetic data.
9. **Re-run verification after changes.** Restart in the target environment, inspect the findings
   again and exercise only scoped synthetic or approved live checks. Offline hardening evidence does
   not establish live Entra/Microsoft 365 behavior, managed identity acquisition, HSM/KMS custody,
   multi-node coordination or production approval.

## Emergency controls

Use these to stop agent activity without a deploy. They need an Administrator credential
(`Authorization: Bearer <admin key or Entra admin token>`) and work while OPA is down. See
[API.md](API.md#emergency-controls).

1. Read the current state and its `version`: `GET $GATEWAY/api/admin/controls`.
2. Change it with that version: `PUT $GATEWAY/api/admin/controls` with
   `{ "frozen": true, "readOnly": false, "disabledTools": [], "expectedVersion": <version> }`.
   A `409 version_conflict` means someone else changed it; read again before retrying.
3. Lift the freeze the same way with `"frozen": false`. A saved state equal to the current one changes nothing.

| Goal | Setting |
|---|---|
| Stop every tool call | `frozen: true` |
| Allow reads, refuse writes | `readOnly: true` |
| Stop one tool only | add its name to `disabledTools` (see `GET /api/admin/tools`) |

Each real change is audited as `gateway.controls_changed` with the resulting state and the previous version.
A refused call is audited with `reasonCode` `gateway_frozen`, `gateway_read_only`, `tool_disabled`, or
`gateway_controls_unavailable`. Other gateway processes apply a change within 2 seconds. If the stored
control state cannot be parsed, the gateway treats itself as frozen until an administrator saves a valid
state.

Related signals: `Agents.LastUsedAt` is recorded on successful agent authentication, at most once per
5 minutes per agent. It is a last-seen indicator for finding idle agents, not a usage counter. Per-agent
user assignment (Mode A and on-behalf-of) is set with `allowedUserObjectIds` on the agent and is refused with
`user_not_assigned` at sign-in, on existing sessions and on
on-behalf-of tokens.

## Approval notifications (AGW-APR-004)

Notifications are off by default. Turn them on only when a receiver is ready to verify signatures.

1. Create the receiver: a generic HTTPS endpoint that verifies `X-Gateway-Signature`, or a Microsoft Teams Workflows webhook URL (`Format` = `teamsWorkflow`). Generate a random secret of at least 32 characters and store it in your secret store.
2. Set `Gateway__ApprovalWebhook__Enabled=true`, `Url`, `Secret`, and `Format`, then restart. Startup refuses invalid settings and names the setting, never the value.
3. Trigger an approval that needs review and confirm the receiver gets one POST. `GET /api/admin/diagnostics` shows `approvalWebhook.delivered` increase.

When notifications do not arrive, read `approvalWebhook` in the diagnostics response first:

| What you see | Likely cause and action |
|---|---|
| `queued` and `delivered` stay at 0 | Notifications are off, or the approval reused an existing pending request (only new requests notify). Check `enabled`. |
| `lastFailureCategory` = `address_refused` | The host resolves to a loopback, private, link-local or reserved address. Fix DNS. Set `AllowPrivateAddresses=true` only for a trusted internal receiver. |
| `http_status` with `lastFailureStatus` 3xx | The URL redirects, and redirects are not followed. Configure the final URL. |
| `http_status` with 401, 403 or 404 | The receiver rejects the request. Check the URL and its signature check. |
| `timeout` or `transport_error` | Check egress firewall rules, DNS, and TLS trust on the receiver. Proxies are not used. |
| `dropped` keeps rising | The receiver is slower than approvals are created. Investigate the receiver, then raise `QueueCapacity` and restart. |
| `unexpected_error` | Read the gateway log for the delivery worker error. |

Operational limits: the queue is in memory, so a restart loses queued notifications that were not yet sent. Use one replica,
as the rest of this deployment already requires; each replica would send its own notifications. To rotate the secret, update
the receiver, then change `Secret` and restart. The gateway reads settings once at startup, so the new secret applies after the restart.

## Reconciling indeterminate writes (AGW-APR-009)

An `indeterminate` write may or may not have reached the provider. The gateway never retries it, so the decision
belongs to an operator:

1. List the approval with `GET /api/admin/approvals?status=history` and note the agent, tool, arguments and time.
2. Check the target directly in Exchange, the calendar or the Teams channel, and keep the evidence.
3. Record the verdict with `POST /api/admin/approvals/{id}/reconcile`, body `{ "outcome": "confirmedExecuted" | "confirmedNotExecuted", "note": "<what you checked and where>" }`.
   The note is required (1 to 500 characters). Use a different approver or administrator from the person who requested the write.
4. Confirm the record: the approval shows `confirmedExecuted` or `confirmedNotExecuted` with `reconciledBy` and `reconciliationNote`, and `approval.reconciled` appears in `GET /api/admin/audit`.

Reconciliation records a verdict only. It does not run, retry or cancel the write. Once recorded, a verdict cannot be
changed through the gateway, and the gateway has no correction path for a verdict recorded in error. Document any
correction through your change process. A second attempt needs a new approval request. Only the approver and
administrator roles can record a verdict, and the admin console does not offer this action yet; use the API.

## Two-approver rule for high-risk tools (AGW-APR-008)

Use this when a tenant requires two people to approve high-risk writes. It is off by default, and nothing changes until you enable it.

1. Make sure two approver identities exist, each a Microsoft Entra account with the `Gateway.Approver` role (or the administrator role). The bootstrap key counts as one identity, so it cannot satisfy the rule alone.
2. Set `Gateway__Approvals__TwoApprover__Enabled=true`. Set `Gateway__Approvals__TwoApprover__MinimumRisk` to `High` (the default) or `Critical`. Restart. Startup refuses any other `MinimumRisk` and names the setting.
3. Verify with one high-risk write. Its approval shows `requiredApprovals: 2` in `GET /api/admin/approvals?status=pending`. The first approver's decision returns `reasonCode: first_approval_recorded` and leaves the status `pending`. A second approver's decision moves it to `approved`. `GET /api/admin/audit` shows `approval.first_approved`, then `approval.approved`. Both name their approver.

What operators should expect:

- A high-risk write waits for two decisions. Each pending request still expires at its TTL (15 minutes by default), so plan for the second approver to act in that window. An expired partly approved request must be re-requested.
- The same person cannot give both approvals. Their repeat is refused with `403 distinct_approver_required`. The requesting user cannot give either approval.
- The rule is stored on each request when it is created. Turning it on or off changes only requests created afterwards. A request that is already pending keeps its count.
- A rejection by any approver ends the request, even after the first approval.
- The rule is one global setting. It is not scoped by tenant, agent or policy. Medium-risk and lower writes keep one approval.

Delegation and escalation of pending approvals (AGW-APR-007) are not implemented.

## Agent owners (AGW-AGT-004)

Each agent has a free-text `owner` and can also record an owner and a backup owner by Entra object ID. Use the
object IDs when you need to know who to contact about an agent; they are optional and change nothing else.

- Set `ownerObjectId` and `backupOwnerObjectId` through the admin API (`POST /api/admin/agents` or
  `PUT /api/admin/agents/{id}`). The admin console has no field for them yet. Each must be a GUID from Entra. A backup
  needs an owner and must differ from it.
- Recording an owner grants that person nothing. Permissions come from gateway roles only, so review who holds the
  approver and administrator roles separately from the agent's owner fields.
- Existing agents keep their free-text owner and have both object IDs unset after the upgrade. Migration
  `AddAgentOwnerObjectIds` adds two nullable columns and changes no other data.

## Call budgets (AGW-AGT-005)

Use a budget to cap how much one agent can do in a UTC day or UTC month, for example to limit the reach of a
misbehaving or compromised agent key. Budgets are off for every agent until an administrator sets one.

- **Set a budget.** `PUT /api/admin/agents/{id}` with `dailyCallQuota` and/or `monthlyCallQuota` (1 to 10000000).
  Send the other fields as you normally would; an omitted quota field is left unchanged.
- **Remove a budget.** Send `0` for the field. Removing a budget takes effect on the next call.
- **Raising or lowering a budget** takes effect immediately. The counters already recorded in the period are kept, so
  lowering a budget below the current count refuses the next call. Raising it does not reset the count.
- **Reading a refusal.** Filter `GET /api/admin/audit` by `agentId` and `outcome=rate_limited`. A budget refusal has
  `reasonCode` `quota_exceeded`. The response to the agent names the budget (`daily` or `monthly`) and the reset time.
- **Resets** happen automatically at 00:00:00 UTC each day and at 00:00:00 UTC on the first day of each month. There
  is no manual reset; to lift a limit now, remove the budget.
- **Counter growth.** `AgentQuotaCounters` gets one row per budgeted agent per day and per month. Old rows are not
  removed automatically; prune them with the database tools in your backup procedure only after the periods have
  ended.
- **Upgrade.** Migration `AddAgentCallQuotas` adds the columns and the table. Every existing agent starts with no
  budget, so upgrading changes no agent's behaviour until a budget is set.

## Change management

- Policies are versioned. Save a new version with a change note; old versions stay in history and
  are not reactivated. Policy version changes invalidate prior approval bindings.
- Agent tool/policy/Entra-binding changes take effect on the next call. Key rotation invalidates the
  prior key immediately. Revocation is terminal and cannot be undone.
- Connections are immutable for tenant, client ID, and auth mode; create a replacement connection
  to change those. Disabling a connection makes its agents' requests fail closed.
- The built-in policy and Rego implementation share a parity case table; any policy-language change
  must update both and run `node scripts/verify-policies.mjs`.

## Observability

- OpenTelemetry traces/metrics use service name `m365-agent-gateway`; OTLP export is enabled only
  when `Gateway:Telemetry:OtlpEndpoint` is configured. Counters include tool invocations, policy
  evaluations, approval transitions, authentication failures, and tool duration. Unknown tool
  names are collapsed to an `unknown` metric/span label to avoid client-controlled cardinality.
- **`gateway.approval.transitions`** counts human approval decisions that committed. It has one tag,
  `transition`, with four values: `approved` (the final approval of a request), `partially_approved` (the first
  of two approvals under the two-approver rule, AGW-APR-008), `rejected`, and `reconciled` (an operator recorded
  the outcome of an Indeterminate write, AGW-APR-009). A refused decision (self-approval, a repeated approver, a
  reconciliation the requester tried to make), an expiry, and an execution outcome record nothing, because none of
  them is a human transition. Use `rate(gateway_approval_transitions_total[5m])` by `transition` to see approval
  throughput. To see refused decisions, use the audit log: `approval.self_approval_denied`,
  `approval.second_approval_denied` and `approval.self_reconciliation_denied`.
- Logs are JSON console logs. Safe codes are logged; tokens, assertions, raw credentials, and
  arguments are not logged. Audit is in the database, not the log stream.
- No built-in cost metering: gateway request counts are local observations, not Microsoft billing.
- **Microsoft support identifiers.** Each Graph exchange sends one `client-request-id` (a GUID) on
  every attempt and records the upstream `request-id` of the last response. They appear as
  `meta.providerRequestId` and `meta.providerClientRequestId` in the tool envelope, and as audit
  metadata keys `providerRequestId`, `providerClientRequestId` and `providerAttempts` on the
  `tool.invocation` event. Quote them when opening a Microsoft support case. Only short
  letter/digit/hyphen values are kept; tokens, headers and response bodies are never recorded.

## Audit export

- **Choose the export by size.** `GET /api/admin/audit/export` returns at most 5,000 rows, newest first, and reports `truncated` when more matched. `GET /api/admin/audit/export/stream` (AGW-OBS-007) returns every matching row as NDJSON, oldest first, for retention pulls. Use the stream for anything larger than a few thousand rows. If retention has archived older events, the stream marks that range with a `gap` line (AGW-OBS-004).
- **Resume, do not restart.** Save the `id` of the last `event` line you wrote. If the transfer fails, request the stream again with `cursor` set to that `id`, the same filters and the header's `through`. The stream is complete only when the `trailer` line arrives.
- **Each page is a separate read.** The stream does not hold a database read transaction open while a slow client downloads, so long exports do not block the gateway. Memory use is one page (`pageSize`, default 500).
- **Filters are not stored.** Keep the filters with the saved cursor. A resume with different filters returns a different set of rows.

## Admin API description

- **The OpenAPI document is internal.** `GET /api/admin/openapi.json` describes every admin route and its request shape. Serve it only to administrators; do not publish it outside the organization, because it maps the full admin surface.
- **It is generated from the running build,** so it matches the deployed version. Regenerate client code from the document of the version you deploy.

## Console accessibility under Windows high contrast (AGW-UX-002)

- **What is automated.** `apps/admin-console/e2e/forced-colors.spec.ts` runs the console with Playwright's `forcedColors: 'active'` emulation. It checks that the focus outline, sidebar status dots, selected table rows, severity tiles, the Fluent buttons, badges and switches, and banner styles remain drawn, that warning banners differ from information banners, and that axe reports no WCAG A or AA violation on the main views.
- **What emulation does not prove.** Emulation applies Chromium's forced-colors rules on macOS. It does not show how Windows renders its own high contrast themes (White, Black, and the custom themes), how Edge or Firefox on Windows paints system colours, or how a real screen reader announces the views.
- **Manual check before you rely on it for a Windows customer.** On Windows 11, turn on a High contrast theme (Settings > Accessibility > Contrast themes), open the console in Edge, and confirm on each main view: the focus ring, the selected agent row, the severity tiles, the sidebar status dot, the warning and danger banners, badges and the emergency-control switches are all visible; text is readable; nothing relies on colour alone. Record the Windows build and theme with the result.
- **Not in scope of this change.** Hard-coded colours in `styles.css` and the Fluent token migration (AGW-UX-001) are unchanged.

## Agent effective access (AGW-ADM-005, AGW-AGT-010)

Open an agent and read **Effective access** to see every catalog tool for that agent in one table. The API is in
[docs/API.md](API.md#agent-effective-access-agw-adm-005-agw-agt-010).

- **Reading the summary.** The line above the table counts assigned tools, the ones the policy allows with nothing
  blocking them, and the ones a blocking reason stops. Unassigned tools are never counted as allowed.
- **Example arguments.** Each policy decision uses the catalog's example arguments. A row marked "Depends on arguments"
  has a policy rule that constrains that tool's arguments, so a real call with other arguments can be decided
  differently. Run a policy simulation with the real arguments before relying on the row.
- **Permission is never "Ready" here.** This view reads stored configuration and the policy only. It acquires no token,
  so it cannot see consent: delegated and On-Behalf-Of consent is per user, and granted application roles are checked
  only by the connection test. A permission shows as unknown, with the reason beside it, until that check is run.
  Unknown is not a failure. To confirm application roles, run the connection test from the Connections page.
- **Blocking reason.** The reason shown is the first check that fails, in the same order as the policy simulation.
  Fix that one and the next reason, if any, shows on the next read. A blocking reason covers assignment and policy only;
  it says nothing about Microsoft 365 permission, which is shown separately.
- **Cost.** Each read makes one policy evaluation per catalog tool. With the built-in engine that runs in process. With
  `Gateway:Policy:Engine` set to `Opa`, each read sends 15 decision requests to the OPA endpoint, so check OPA latency
  before opening this view on a busy gateway. Explanations are not available under OPA, and this view does not need them.
- **Unavailable, not empty.** If the read fails, the section shows "Effective access unavailable" with a retry. It never
  shows an empty table as if the agent had no tools.
- **Not in this view.** Delegated sign-in sessions and each user's consent are not shown. The recent activity list on
  the same agent view shows the agent's events.

## Graph outage circuit breaker (AGW-PERF-005)

Each real provider connection (Microsoft Graph) has its own circuit. Five consecutive outage failures
(`provider_unavailable` or `provider_timeout` after the gateway's own retries) open it for 30 seconds.
While it is open, a call is refused before anything is sent: the envelope has status `provider_error`,
error code `provider_circuit_open` and `retryAfterSeconds`, and the audit event has reason code
`graph_circuit_open`. When the period ends, one probe call is admitted. Its success closes the circuit;
its outage failure opens it for another 30 seconds. A probe with no verdict within 60 seconds is abandoned.

- **Healthy connections are unaffected.** A circuit only opens after consecutive outage failures. A
  success clears the count. Throttling (`throttled`), cancellation and other errors are neutral.
- **Writes are never retried** by the breaker. A refused write is not sent, and an approved write keeps
  its approval, so the identical call can run after the circuit closes. A write that was sent and failed
  is still `indeterminate` and is handled as before (AGW-APR-009).
- **Approvals and quotas are untouched by a refusal.** The check runs before the quota is reserved and
  before the approval is consumed.
- **Per process.** Each replica keeps its own circuit. The state is in memory and resets on restart.
- **Not configurable in this change.** The thresholds are the defaults above. Entra token-acquisition
  outages are not counted; they fail as before.
- **Not covered:** the breaker does not make a whole-gateway outage faster to detect, does not replace
  the bounded read retries in `GraphRetryPolicy`, and has no metric yet. Verify a live outage behaviour before relying on it.

## Graceful shutdown (AGW-FND-003)

On `SIGTERM` (`docker stop`, a Kubernetes rollout, `systemctl stop`) the gateway does this, in order:

1. **Refuses new tool calls at once.** The drain starts when the host begins stopping, so a call that arrives
   during the drain gets `denied` with `error.code` `gateway_shutting_down`. Nothing is evaluated or run, and the
   refusal is audited with `reasonCode` `gateway_shutting_down`. The admin API keeps answering during the drain.
2. **Waits for in-flight calls** for `Gateway:Shutdown:DrainSeconds` (default 20). A write that is already running
   usually finishes inside that window and records `completed` as normal.
3. **Cancels what is still running** after the drain. The cancellation reaches the provider call. A write that
   was running then ends `indeterminate` with `error.code` `gateway_shutdown_deadline`, and its approval is recorded
   `indeterminate` with failure code `shutdown_deadline`. A read ends `cancelled`. An approval that was not yet
   consumed stays `approved`, is not spent, and can be used after the restart.
4. **Gives cancelled calls** `Gateway:Shutdown:ForceStopGraceSeconds` (default 10) to write their audit records, then
   the host stops.

Nothing is re-executed. The gateway never retries a write during shutdown or after a restart.

### After an unclean stop

A process killed before step 3 (`SIGKILL`, power loss, a crash) leaves any approved write it was running in status
`consumed`. At the next start, before it accepts calls, the gateway records each such approval `indeterminate` with
failure code `interrupted_by_restart` and audits it as `approval.execution_failed`. Check the target resource, then
record the verified outcome as described in "Reconciling indeterminate writes (AGW-APR-009)". Startup logs a warning
with the count when this happens.

### Budgets and orchestration

| Setting | Default | Range | Meaning |
|---|---|---|---|
| `Gateway:Shutdown:DrainSeconds` | 20 | 1 to 60 | Step 2: time in-flight calls may run after new ones are refused |
| `Gateway:Shutdown:ForceStopGraceSeconds` | 10 | 1 to 30 | Step 4: time cancelled calls get to record their outcome |

The host's shutdown timeout is set to the sum plus 10 seconds. The container runtime must wait at least that long:
Compose sets `stop_grace_period: 60s`, and the Helm chart sets `terminationGracePeriodSeconds: 60`. Docker's own
default is 10 seconds, which would kill the process during the drain; a process killed that way is handled by the
startup recovery above.

### Limits

- The drain covers tool calls (`/mcp`). Admin requests are not refused during shutdown.
- Cancellation reaches a call at its provider step and at approval consumption. Policy evaluation, quota and token
  acquisition run to their own bounds (for example the OPA timeout) and are stopped before any write.
- The gateway is single-node (ADR-0006). A second process on the same database would see its own in-flight writes
  recorded `indeterminate` at its startup; that is conservative, and nothing is re-executed.
- Background workers (approval expiry, webhook delivery, delegated session maintenance) stop with the host and do not
  wait for the drain.

## Registry cache and invalidation (AGW-PERF-003)

Agent, connection and policy rows used to authorize a call are cached in process. The cache is never trusted
on its own: every decision first reads a registry version from the database, and the cached rows are used
only when that version equals the one they were loaded under.

- **Version.** Migration `AddRegistryVersionTriggers` creates a one-row `RegistryVersion` table and nine
  SQLite triggers. Any insert or delete on `Agents`, `Connections` or `Policies` bumps the version, and so
  does an update of any of their columns. Only `Agents.LastUsedAt` is exempt: it feeds a throttle, never a
  decision. The version bump is part of the same transaction as the write, so a change is visible to the
  next decision once it commits, whichever code path wrote it, including raw SQL.
- **What is cached.** The agent-key authentication path, the delegated-session authentication path, and the
  tool pipeline's agent, connection and policy lookups, including the late check that runs after a wait.
  Time-based checks, such as `KeyExpiresAt`, the key age limit and the source allow-list, are evaluated on
  every request against the cached row.
- **What is not cached.** The Entra token path, admin endpoints, approvals, policy changes and the audit
  trail read the database as before.
- **Cost.** Each decision costs one primary-key read of the version. A reload happens only after a change,
  and reads all agent, connection and policy rows. A change made by another gateway process is seen the same way.
- **Requires a migrated database.** The cache reads `RegistryVersion`, so a database created with
  `EnsureCreated` instead of migrations cannot serve authorization. The gateway migrates at startup.
- **Rollback.** Migration `AddRegistryVersionTriggers` drops the triggers and the table. Rolling back leaves
  the cache with no version to read, so roll back only with the previous release.

## Audit append concurrency (AGW-PERF-002)

Ordinary audit appends no longer queue behind one process-wide lock. Each append reads the chain tail,
links to it, and writes. The unique index on `AuditEvents.PreviousHash` refuses a second event on the same
tail, so the append that loses re-reads the tail and retries. After three conflicts, and always inside a
caller's database transaction, the append takes the gate exclusively and cannot fail from contention.

Serialized operations (retention, checkpoints, approval and policy changes, and similar) still take the gate
exclusively. They wait for appends already in flight, block new appends until they finish, and queue
first-in, first-out among themselves. A cancelled wait leaves the queue without holding the gate.

- **Ordering.** Chain order is the event Id. Timestamps are clamped so they never decrease along it, even
  when the clock steps back or concurrent appends read it out of order. Hashes and existing events are unchanged.
- **Verification.** `VerifyChainAsync` checks the same links and hashes as before. Concurrent appends do not
  change what it verifies.
- **Not changed.** Multiple gateway processes writing to one database are not coordinated by the gate. SQLite
  still serializes writers, and the unique index still prevents a fork, so a fork is refused rather than
  written. Deployments that share one database across processes should run the chain verifier after a restart.

## Audit identity minimisation and clearing (AGW-SEC-011)

Audit events record the directory user object identifier (`UserObjectId`). Two settings reduce what is kept.
Both are off by default, and with both off the audit trail is written exactly as before.

```json
"Gateway": { "Audit": { "Identity": {
  "Pseudonymize": true,
  "PseudonymKeyFile": "/run/secrets/audit-pseudonym.key",
  "ClearAfterDays": 90
} } }
```

- **Pseudonymize.** New events store `hmac-sha256:` plus the HMAC-SHA256 of the identifier under the key in
  `PseudonymKeyFile`. The key is a base64 value of at least 32 bytes, read at startup. A missing or short key
  stops startup. The identifier itself is not written to any audit column. To search for a user, compute the
  same pseudonym with the key. Events written before this was enabled keep their identifier.
- **ClearAfterDays.** Each event written while this is above 0 records `UserObjectDigest`, a SHA-256 of the
  stored identifier. The maintenance worker then clears `UserObjectId` on events older than the value, provided
  they carry a digest and the chain verifies in full. It writes one `audit.identity_cleared` event per run that clears anything.
  The digest stays, so the chain and archive segments still verify. A change to a retained identifier, or to a
  cleared one, fails verification with "identity no longer matches its recorded digest".
- **Chain and approvals.** The hash uses the digest in place of the identifier for events that have one, so
  clearing does not change any hash. Self-approval checks read the approval record, not the audit trail, and are unaffected.
- **Pseudonymize with ClearAfterDays.** Recommended together. With clearing alone, the digest is an unkeyed
  SHA-256 of the directory identifier, so anyone holding the identifier list can confirm a match. With
  pseudonymization on, the digest is taken over the pseudonym and cannot be matched without the key.
- **Not covered.** `ActorId` (an administrator or agent identifier) is not changed. Archive segments already
  written keep the identifier they captured, and they are not rewritten. Audit exports and SIEM deliveries already
  made keep what they contained. Logs, metrics and the approval record are not changed.

## Audit checkpoints and retention (AGW-OBS-002, AGW-OBS-004)

**Checkpoints.** Every `Gateway:Audit:Checkpoints:IntervalMinutes` (default 60) the gateway records a checkpoint once at least `EveryEvents` (default 5,000) new events exist. A checkpoint stores the id and hash of the newest event it covers, in the `AuditCheckpoints` table. Checkpoints are on by default and add no audit events.

**Signing.** A checkpoint is signed with HMAC-SHA256 only when `Gateway:Audit:Checkpoints:SigningKeyFile` names a file that holds a base64 key of at least 32 bytes. The gateway never generates a key. Keep the key in a read-only secret outside the database. The gateway refuses to start if the file cannot be read or the key is too short. Without a key, checkpoints are unsigned and verification says so. With a key, an unsigned or wrongly signed checkpoint fails verification. The gateway uses one key at a time, and `SigningKeyId` labels its signatures. Changing the key or the id makes older checkpoints fail verification, and there is no re-signing tool, so do not change the key while the chain must verify from its start.

**Verification.** `GET /api/admin/audit/verify` runs the full check by default. It checks:
- every checkpoint signature;
- every retention archive segment: file SHA-256, header, each event's link and hash, first and last event, and count;
- every live event: its link to the previous hash and its own hash;
- every checkpoint pin: the event a checkpoint names must still have the hash the checkpoint recorded.

`?mode=incremental` checks the signatures and the events after the latest checkpoint. It is quicker, but it does not examine anything before that checkpoint, so use the full check after an incident.

**Retention.** Off by default. With `Gateway:Audit:Retention:Enabled` set to true, every `IntervalHours` (default 24) the gateway may archive and remove up to `MaxEventsPerRun` (default 5,000) of the oldest events, those older than `RetainDays` (default 365). A run:
1. runs the full verification. If the chain is not valid it stops, removes nothing, and records `audit.retention_failed` with `chain_verification_failed`;
2. takes the oldest events in id order. It stops at the first event that is newer than the cutoff, or that is tied to an approval still `pending`, `approved`, `consumed` or `indeterminate`. Only that prefix is removed;
3. never removes the newest event, so the chain always has a retained tip;
4. writes the selected events to an archive segment: NDJSON in `ArchiveDirectory`, named `audit-<first id>-<last id>-<UTC time>.ndjson`. Each line carries every stored field, including both hashes;
5. re-reads the segment and checks it against the chain before removing anything;
6. in one transaction, inserts a `retention` checkpoint that records the segment's file name and SHA-256, removes the selected rows, and appends `audit.retention_pruned` with the counts.

Any failure leaves every row in place, deletes the partial segment, and records `audit.retention_failed`. Reason codes: `chain_verification_failed`, `archive_directory_not_configured`, `archive_write_failed`, `archive_verification_failed`, `retention_error`. The worker logs the failure and tries again at the next interval.

**Readers after a prune.** The JSON export and the admin audit list show only rows that were kept. The NDJSON stream header carries `archivedThroughId` and `retainedFromId`. A cursor below `archivedThroughId` gets a `gap` line that names the archived range.

**Operating the archive.**
- Put `ArchiveDirectory` on persistent storage and back it up with the database. `scripts/lib/state-backup.mjs` backs up only the database and the keyring, so copy the archive directory separately, or archives that were removed from the database cannot be recovered.
- An archive that is missing, changed or cut short makes full verification fail, and the message names the retention checkpoint. Do not delete archive files while the chain must verify.
- Use an absolute path on the data volume. A relative path resolves against the application content root, which is not a persistent volume in the container image.

**What this does not guarantee.** Checkpoints and archives make removal and alteration visible to someone who checks. They do not protect against a person who can write to the database and read or write the key file. Without a signing key, that person can recompute every hash and every checkpoint, and the full check reports the chain valid. With a key, that person can re-sign checkpoints if they hold the key. The gateway keeps no copy outside the database. Record verification results and archive hashes somewhere the database writer cannot reach if you need evidence that survives such a person. See [THREAT_MODEL.md](../THREAT_MODEL.md), rows T10 and T30.

## Streaming audit events to a SIEM (AGW-OBS-003)

Off by default. With `Gateway:AuditSiem:Enabled` set to true, a background worker sends new audit events to a collector that accepts OTLP/HTTP JSON logs (`POST` of an `ExportLogsServiceRequest`), for example an OpenTelemetry Collector `/v1/logs` receiver or a SIEM ingest that accepts that format. The gateway adds no package for this; it uses its own HTTP client, and TLS is the `https` scheme.

**What is sent.** Each event is one log record. Its body is the redacted JSON that `/api/admin/audit/export` returns for that event, built from the same projection in code (`AuditEventRecord`): the allowlisted fields and the stored metadata. Tool arguments, keys and tokens are not stored in the audit table and are not sent. Attributes carry `audit.event_id`, `audit.event_type`, `audit.outcome` and `audit.event_hash`. Nothing else leaves the gateway.

**Settings.**

| Setting | Default | Range | Meaning |
|---|---|---|---|
| `Gateway:AuditSiem:Enabled` | `false` | | Turns streaming on |
| `Gateway:AuditSiem:Url` | none | | Full HTTPS URL of the logs endpoint, for example `https://collector.example/v1/logs`. Same rules as the approval webhook: HTTPS only, no credentials or fragment, and a public host unless `AllowPrivateAddresses` is set |
| `Gateway:AuditSiem:BearerToken` | none | 16 to 512 printable characters, no spaces | Sent as `Authorization: Bearer`. Supply it from a secret store. It is never logged or returned |
| `Gateway:AuditSiem:AllowPrivateAddresses` | `false` | | Permits loopback, private and link-local destinations |
| `Gateway:AuditSiem:TimeoutSeconds` | 10 | 1 to 30 | Per request |
| `Gateway:AuditSiem:BatchSize` | 200 | 1 to 1,000 | Events per request. Bounds memory and request size |
| `Gateway:AuditSiem:PollSeconds` | 5 | 1 to 60 | Pause between passes while the sink is healthy |

**Delivery.** Events go in id order. A persisted cursor (table `AuditSiemCursors`, sink `otlp-logs`) moves past a batch only after the sink answers 2xx. A timeout, a refused connection, a non-2xx response or a refused private address leaves the cursor where it was, and the next pass sends again from there. Nothing is dropped, so a sink that stays down makes events accumulate in the database. Delivery is at least once: if the sink stores a batch but its 2xx is lost, the batch is sent again, and the collector may see the same `audit.event_id` twice. Use `audit.event_id` to de-duplicate.

**Failures.** A failed pass is logged with its reason (`transport_error`, or `http_` and the status code) and retried after a backoff that doubles from 2 seconds to a maximum of 60 seconds. The log never contains the token or a payload.

**What it does not block.** Recording an audit event never waits for the sink. The worker reads committed rows in bounded batches and holds no audit gate during a request, so a slow or hanging collector delays only the stream. Tool calls are not affected.

**Destinations.** The gateway does not follow redirects and does not use a proxy. Each connection checks every resolved address against the approval webhook's policy at connect time, so a name that resolves to a private address is refused.

**Retention interaction.** When streaming is on, retention (AGW-OBS-004) does not remove an event the sink has not acknowledged. A long sink outage therefore keeps events in the database and retention waits. Watch the table size during an outage.

**Enabling later.** A gateway that starts streaming after retention has already removed older events sends only the events it still holds; the removed range is not sent and is not replayed from the archive.

**Limits.** Each record carries its event's previous and own hash, as the export does, but not the checkpoints or archive hashes. The collector cannot check the chain by itself, and a SIEM copy is not a verified copy. Use `/api/admin/audit/verify` on the gateway for that. The collector's storage, retention and access control are outside the gateway.

## Incident response (high level)

1. Preserve evidence: snapshot database/key ring, container logs, OTel traces.
2. Halt traffic or disable the affected connection/agent through admin API; revoke compromised keys.
3. Rotate gateway client secrets/keys out of band; rotate agent keys; investigate OBO/app consent.
4. For `indeterminate` writes, reconcile the target mailbox/channel manually, then record the verdict with `POST /api/admin/approvals/{id}/reconcile` (AGW-APR-009) so the approval and the audit log show it.
5. For audit-chain failure, do not "repair" history in place; preserve and investigate.
