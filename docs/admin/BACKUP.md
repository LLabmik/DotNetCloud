# Files Module — Backup & Restore Procedures

> **Last Updated:** 2026-10-09

---

## Overview

Backing up the Files module requires two components:

1. **Database** — file metadata, versions, shares, tags, comments, quotas
2. **File storage** — actual file chunk data on disk

Both must be backed up together and restored together for a consistent state.

---

## What to Back Up

| Component            | Location                                                             | Contains                                                                     |
| -------------------- | -------------------------------------------------------------------- | ---------------------------------------------------------------------------- |
| **Database**         | PostgreSQL / SQL Server                                              | `files.*` schema (file_nodes, file_versions, file_chunks, file_shares, etc.) |
| **File storage**     | `{Files:StoragePath}` directory                                      | Binary chunk files, thumbnails                                               |
| **Configuration**    | `/etc/dotnetcloud/config.json`                                       | Database connection string, ports, TLS mode, module list                      |
| **TLS material**     | `/etc/dotnetcloud/certs/`                                            | `dotnetcloud-selfsigned.pfx` (server), `.pem` (Collabora), `dotnetcloud-root-ca.crt` |
| **Runtime env**      | `/etc/dotnetcloud/env`                                               | Collabora/WOPI settings (public origin, discovery/proxy URLs, signing key)    |
| **Service unit**     | `/etc/systemd/system/dotnetcloud.service`                            | Service definition — may contain operator-added `Environment=` secrets        |
| **Server settings**  | `/opt/dotnetcloud/appsettings.json`, `VERSION`                       | AllowedHosts, Kestrel, AI/email/ICE settings; deployed version                |
| **Collabora config** | `/etc/coolwsd/coolwsd.xml` (+ `cert.pem`, `ca-chain.cert.pem`)       | WOPI alias group added by the installer                                       |
| **Storage manifest** | Embedded by `dotnetcloud backup`; also `dotnetcloud backup manifest` | Index mapping every stored blob back to its file (see below)                 |
| **Module data**      | `database.sql` (one schema per module) + `{DataDirectory}/modules/<module-id>/` | Module-owned tables and private files; module *binaries* are not archived (see *Store-installed modules*) |

> **⚠️ Certificates and env are not optional.** `config.json` points at
> `/etc/dotnetcloud/certs/dotnetcloud-selfsigned.pfx`; if that file is missing the server throws
> `FileNotFoundException` at startup and the unit crash-loops. The root CA must also be re-installed
> into the system trust store or the server's own module gRPC clients fail TLS validation.

> **⚠️ The storage tree is not self-describing.** Content is content-addressed and stored _without_ a
> file extension — whole-file media blobs at `files/<xx>/<yy>/<sha256>`, chunked files at
> `chunks/<xx>/<yy>/<sha256>`. Nothing on disk records which blob belongs to which file, or in what
> order a chunked file's chunks concatenate, so a copy of the storage tree cannot be interpreted (or
> rebuilt) without the database. **Always generate a manifest alongside the storage backup.**

### Storage Manifest

Generates a tab-separated index of every content blob, keyed by the database rows that reference it.
It works with either database provider (it reads the database through the CLI, not through provider tools).

```bash
# Default: <backup directory>/dotnetcloud-manifest-<timestamp>.tsv
dotnetcloud backup manifest

# Explicit destination
dotnetcloud backup manifest --output /backup/dotnetcloud-manifest-2026-10-09.tsv

# File versions only (much smaller; omits chunk rows)
dotnetcloud backup manifest --no-chunks

# Stream to stdout (for piping into the backup archive)
dotnetcloud backup manifest --output -
```

Each data row is one `file` record (per file version) or one `blob` record (per chunk):

| record                    | meaning                                                                                     |
| ------------------------- | ------------------------------------------------------------------------------------------- |
| `file`, `isChunked=false` | the file's bytes are the single whole-file blob at `storagePath` — copy it as-is            |
| `file`, `isChunked=true`  | the bytes are the concatenation of that version's `blob` rows, in ascending `sequenceIndex` |

The trailing `#totals` line also reports `missingWholeFileBlobs` and `truncatedWholeFileBlobs`. Those
are the dangerous ones: a whole-file media version whose blob is gone still lists normally and only
fails when it is played or downloaded.

> **`dotnetcloud backup` does this for you.** Every backup run generates the manifest _before_ writing the
> archive and embeds it as `manifest/storage-manifest.tsv` (a standalone copy is left next to the archive).
> Use `dotnetcloud backup --no-manifest` to skip it, or run `dotnetcloud backup manifest` on its own for an
> ad-hoc index — e.g. to check for missing content without taking a backup.

---

## Backup Procedures

### Method 1: CLI Backup (Recommended)

DotNetCloud includes a built-in backup command that produces a **complete, cold-restorable** archive:

```bash
sudo dotnetcloud backup --output /var/backups/dnc/dotnetcloud-2026-11-03.zip
```

By default it includes:

| Archive path                     | Source                                                      |
| -------------------------------- | ----------------------------------------------------------- |
| `database.sql`                   | `pg_dump -Fp` (PostgreSQL) or `sqlcmd BACKUP DATABASE`       |
| `data/**`                        | `{DataDirectory}` minus the backup directory                |
| `config/config.json`             | `/etc/dotnetcloud/config.json`                              |
| `config/env`                     | `/etc/dotnetcloud/env`                                      |
| `config/certs/**`                | TLS PFX/PEM + root CA                                       |
| `system/systemd/dotnetcloud.service` | Service unit (includes locally-added env vars)          |
| `system/bin/dotnetcloud`         | CLI wrapper on `PATH`                                       |
| `system/coolwsd/**`              | Collabora config + certs (if present)                       |
| `opt/appsettings.json`, `opt/VERSION` | Server settings and deployed version                   |
| `manifest/storage-manifest.tsv`  | Blob → file index                                           |
| `backup-info.json`               | Machine-readable metadata for `dotnetcloud restore`         |

A `<archive>.sha256` sidecar is written next to the archive.

Behaviour guarantees:

- **The database dump is on by default** and `pg_dump`/`psql` read the password from the
  connection string in `config.json` via `PGPASSWORD`. If the dump fails, the backup **aborts** rather
  than silently producing a file-only archive.
- **Compression** defaults to `optimal`. Use `--compression store` for large media libraries — ZIP
  cannot shrink already-compressed photos/videos, so `store` is much faster. `--compression fastest`
  is a middle ground.
- `--no-db-dump` explicitly creates a file-only backup (archive is marked as unable to restore the DB).
- `--no-system` skips the system configuration (not recommended for disaster recovery).
- `--no-manifest` skips the storage manifest (e.g. when the database is unreachable).
- The backup directory and the in-progress archive are always excluded, so backups never nest.
- Files the current user cannot read are skipped and recorded in `backup-info.json` under `warnings`
  instead of aborting the whole backup.

#### Split sets (larger than the filesystem allows)

A single ZIP is a single file, so it can never exceed the filesystem's maximum file size — **ext4 caps
a file at 16 TiB**, which a 20 TB library exceeds once the archive grows past that. Use `--split-size`
to write a numbered part set instead:

```bash
sudo dotnetcloud backup --output /backups/dnc/weekly.zip --split-size 8TB --compression store
#   → /backups/dnc/weekly.part001.zip
#   → /backups/dnc/weekly.part002.zip
#   → /backups/dnc/weekly.part003.zip        (any number of parts)
#   → /backups/dnc/weekly.part00N.zip.sha256 (one sidecar per part)
#   → /backups/dnc/weekly.backupset.json     (manifest: parts, sizes, hashes, entry counts)
```

- No archive entry is ever split across parts, so any single file must be smaller than the part size.
- Choose a part size **below** the filesystem limit (8 TB on ext4, 60 TB on NTFS) and below the free
  space of the target volume.
- Keep the whole set together: `restore` opens the parts through the manifest and can verify every part
  hash first.
- Sizes accept `KB`/`MB`/`GB`/`TB` (binary multiples); a bare number means bytes.

#### Incremental snapshots (mirror mode)

For a 20 TB library a full archive every night is impractical: it re-writes 20 TB each time. `--mode
mirror` writes a **snapshot directory** instead, and hardlinks every unchanged content-addressed blob
from the previous snapshot, so only new blobs are actually written:

```bash
sudo dotnetcloud backup --mode mirror --output /backups/dnc/mirror
#   → /backups/dnc/mirror/20261103-020000/
#         database.sql
#         config/**  system/**  opt/**
#         data/**            (unchanged storage blobs hardlinked from the previous snapshot)
#         backup-info.json   (Mode=mirror, PreviousSnapshot, HardLinkedFiles, CopiedFiles)
```

- Only blobs named `storage/files/xx/yy/<sha256>` and `storage/chunks/xx/yy/<sha256>` are hardlinked —
  they are immutable and content-addressed. Keys, caches and mutable files are always copied.
- The target must be on **one volume** (hardlinks cannot cross volumes) and usually **on the server**, so
  a snapshot is not a substitute for an off-site copy.
- `backup-info.json` is written last, so an interrupted run leaves `<timestamp>.partial`, which the next
  run **resumes** instead of restarting.
- Old snapshots share blocks, so deleting one only frees space for blobs no other snapshot references.
  Keep a small number of them (`--mode mirror` output plus a weekly full ZIP for off-site copies).
- Restoring takes the newest complete snapshot by default: `sudo dotnetcloud restore /backups/dnc/mirror`
  (use `--snapshot 20261027-020000` to pick an older one).

The manifest is generated automatically, before the archive is written, so every backup explains its own
storage tree:

```bash
sudo dotnetcloud backup --output /var/backups/dnc/dotnetcloud-2026-11-03.zip
#   → archive gains manifest/storage-manifest.tsv
#   → standalone copy at /var/lib/dotnetcloud/backups/dotnetcloud-manifest-<timestamp>.tsv

sudo dotnetcloud backup --no-manifest      # opt out
sudo dotnetcloud backup --no-db-dump       # explicit file-only backup
```

> **Take the final pre-disaster backup with the service stopped** (`sudo systemctl stop dotnetcloud`).
> With the service running, a file uploaded mid-walk may be referenced by the database but absent from
> the archive. Content-addressed blobs are immutable, so the window is small — but a cold snapshot
> removes it entirely.

If the manifest cannot be written the backup still completes, with a warning — look for
`Storage manifest could not be written` and re-run `dotnetcloud backup manifest` afterwards.

The archive deliberately **excludes the backup directory itself** (`/var/lib/dotnetcloud/backups` on a
system install) and the archive file being written. Without that, every backup would nest all of its
predecessors — and, since the archive is created before the data directory is walked, a partial copy of
itself. Nothing is lost by excluding that directory: the database dump and the storage manifest are both
added explicitly at fixed paths (`database.sql`, `manifest/storage-manifest.tsv`).

#### Operating on a non-default configuration directory

The CLI reads its configuration from `/etc/dotnetcloud` unless told otherwise. These two forms are
equivalent, and `--config-dir` is accepted anywhere on the command line (including after a subcommand):

```bash
dotnetcloud --config-dir /etc/dotnetcloud backup --output /backup/dnc.zip
DOTNETCLOUD_CONFIG_DIR=/etc/dotnetcloud dotnetcloud backup --output /backup/dnc.zip
```

Commands that need root re-run themselves under `sudo`. Because `sudo` resets the environment, the resolved
configuration directory is passed to the elevated process on its command line — so a command aimed at a
custom directory always operates on **that** directory instead of silently falling back to
`/etc/dotnetcloud`.

⚠️ **Confirm the directory before starting a backup:** a path that does not contain a configuration file is
reported (`No configuration found. Run 'dotnetcloud setup' first.`) rather than assumed, so check the resolved
configuration first — a command run without `--config-dir` operates on the system configuration:

```bash
DOTNETCLOUD_CONFIG_DIR=/tmp/dnc-test dotnetcloud status   # confirm ports/paths match the test config
```

### Method 2: Admin UI / Scheduled Backup (server-side)

Admin → **Backup & Restore** → **Run Backup Now** (or the scheduled `BackupHostedService`) writes a
restore-complete archive to the configured directory (default `/var/lib/dotnetcloud/backups`). It contains:
- `database.sql` — `pg_dump` using the password from `config.json` (`PGPASSWORD`)
- `data/**` — the data directory, **excluding** the backup directory and the archive itself
- `config/config.json`, `config/env`, `config/certs/*` (PFX, PEM, root CA)
- `system/systemd/dotnetcloud.service`, `system/bin/dotnetcloud`
- `opt/appsettings.json`, `VERSION`
- `backup-info.json` and `<archive>.sha256`

The archive layout is identical to the CLI backup and is consumed by `dotnetcloud restore` unchanged
(verified end-to-end, including a scratch-database restore of `database.sql`).

**Large datasets:** the Admin button starts a **background job** (`POST backup/start`) and the page
polls `backup/status` — the HTTP request returns immediately, so the browser's 100-second timeout can
never cancel a multi-gigabyte backup. The page shows the current phase and file/byte progress, and a
**Cancel Backup** button requests cancellation. The **Compression** setting accepts `optimal`,
`fastest` or `store` (best for media).

Backup scope (database, file storage, module data) and the success/failure notification preferences are
always enabled and are no longer exposed in the page — saving the settings writes them as `true`, so an
older `false` value is corrected. The **Automated Backups** checkbox alone controls the schedule; there
is no separate "Manual Only" mode, and manual backups are always available.

Two differences from the CLI backup, recorded in `backup-info.json` → `warnings`:

1. **No storage manifest.** The core server cannot query the process-isolated Files module's database, so
   `manifest/storage-manifest.tsv` is CLI-only. It is **not required** for a restore: `database.sql` contains
   every storage path and version/chunk mapping.
2. **Collabora config needs a read ACL.** `/etc/coolwsd/coolwsd.xml` and the public certificate chain are
   `root:cool 640`. The installer grants the service account read-only access with
   `setfacl -m u:dotnetcloud:r` on exactly those three files — the `cool` group is deliberately **not** used,
   because it also owns the TLS private key (`/etc/coolwsd/key.pem`). A `coolwsd` package upgrade replaces
   `coolwsd.xml` and drops the ACL; re-run `install.sh` to re-apply it. If the ACL is missing, the archive
   records an explicit warning and the CLI backup (run as root) still captures the files.

> **Limitations:** the Admin page's *Encrypt Backups* and *Retention Count* settings are stored but not yet
> enforced by the server-side backup. Use the CLI/cron plus external retention/encryption if you need those.

### Method 3: Manual Backup

#### Step 1: Database Backup

**PostgreSQL:**

```bash
pg_dump -U dotnetcloud -d dotnetcloud --schema=files -F c -f /backup/files-db.dump
```

**SQL Server:**

```powershell
SqlPackage /Action:Export /SourceConnectionString:"..." /TargetFile:"D:\Backup\files-db.bacpac"
```

#### Step 2: File Storage Backup

Copy the entire storage root directory:

```bash
# Linux
rsync -a /var/lib/dotnetcloud/storage/ /backup/files-storage/
```

```powershell
# Windows
robocopy "C:\ProgramData\DotNetCloud\files" "D:\Backup\files-storage" /MIR /MT:8
```

#### Step 3: Configuration Backup

```bash
cp /etc/dotnetcloud/appsettings.json /backup/appsettings.json
```

### Consistency

For a consistent backup:

1. **Pause uploads** — stop accepting new uploads during backup (or accept minor inconsistency)
2. **Back up database first** — the database references chunks; a missing chunk is recoverable, but a missing database record means orphaned data
3. **Back up storage second** — extra chunks on disk waste space but don't cause errors

In practice, running the backup during low-activity periods is sufficient. The chunked architecture means partially-uploaded files are tracked as sessions and will be cleaned up automatically.

---

## Store-installed modules

Optional modules (module store or third-party) are **not** archived as binaries. A backup contains
their data and configuration, not their code:

| Part                                   | In the archive?                                                              | Where it comes from on restore |
| -------------------------------------- | ---------------------------------------------------------------------------- | ------------------------------ |
| Module data (database)                 | ✅ `database.sql` — every module owns a schema in the one database (e.g. `[tracks]`) | Restored with the database     |
| Module sandbox files                   | ✅ `data/modules/<module-id>/{config,data}/` under the data directory          | Restored with `data/**`        |
| Module settings / store registration   | ✅ `config/config.json` (`enabledModules`, store index + trusted keys) + the database | Restored as configuration |
| Module binaries (`dotnetcloud.<id>.dll`, …) | ❌ never archived                                                        | Re-installed from the signed module store |

Restoring binaries from a backup is deliberately avoided: they are signed, immutable and versioned in
the store, so re-installing the recorded version yields a verifiable deployment and never overwrites a
newer store-managed host with a stale copy. Required modules (`files`, `chat`, `contacts`, `calendar`,
`notes`, `about`, `extraction`) ship with the server and come back with `install.sh` /
`scripts/deploy.sh`.

`backup-info.json` records the installed inventory under `modules[]` (id, version, publisher, signing
key, trust tier, data-store mode, required flag). CLI and mirror backups write it directly; for an
admin-UI archive without the list, `dotnetcloud restore` reads the inventory from the restored
database instead. After restoring, it prints every recorded module whose host directory is missing:

```text
⚠ Module binaries are not part of a backup: 2 of 14 recorded module(s) are not installed under /opt/dotnetcloud/server/modules.
  store    dotnetcloud.tracks 2.0.0: sudo dotnetcloud module install dotnetcloud.tracks --version 2.0.0 --from-store --yes
  store    dotnetcloud.photos 1.4.2: sudo dotnetcloud module install dotnetcloud.photos --version 1.4.2 --from-store --yes
```

Then restart the service (`sudo systemctl restart dotnetcloud`). Module schemas are re-adopted at
startup, and isolated data-store principals are re-provisioned (with a fresh password) by the core if
the restored database lost them — which can happen after a logical `pg_dump` restore, because roles
are cluster-level objects rather than database content.

### Restore order on a machine that never had the modules

1. Fresh install (`install.sh`) — server binaries and the required modules.
2. `sudo dotnetcloud restore <archive>` — database, data and configuration.
3. Run the `dotnetcloud module install … --from-store --yes` commands the restore printed.
4. `sudo systemctl restart dotnetcloud`, then poll `/health/ready` — module hosts register over
   roughly two minutes and report `N module(s) — all healthy` when done.

---

## Restore Procedures

### Method 1: CLI Restore

```bash
sudo dotnetcloud restore /var/backups/dnc/dotnetcloud-2026-11-03.zip
```

`dotnetcloud restore` performs a **cold restore** in this order:

1. Reads `backup-info.json` and prints a plan (database dump / data / configuration / system files).
2. Stops `dotnetcloud` (unless `--skip-service`).
3. Restores `/etc/dotnetcloud` (`config.json`, `env`, `certs/`), the systemd unit, `/usr/local/bin/dotnetcloud`,
   Collabora config and `/opt/dotnetcloud/appsettings.json` + `VERSION`, fixing ownership and modes
   (secrets stay `640 root:dotnetcloud`, key directories stay `700`).
4. Installs the archived root CA into `/usr/local/share/ca-certificates/` and runs `update-ca-certificates`.
5. Ensures the PostgreSQL role exists, keeps its password **in sync with the restored `config.json`**, and
   verifies the target database is empty.
6. Applies `database.sql` with `psql -v ON_ERROR_STOP=1` — streamed from the archive into `psql` stdin.
7. Restores `data/**` — streamed straight to the destination, then `chown -R dotnetcloud:dotnetcloud` and
   re-applies `0600`/`0700` to secret material. **No full staging copy is made**: peak disk is the archive
   plus the restored tree (~2×, not 3×).
8. Reports recorded modules whose binaries are absent from this machine (see *Store-installed modules*).
9. `systemctl daemon-reload` / `enable` / `start` and waits for `/health/ready`.

Options:

| Option               | Effect                                                                                     |
| -------------------- | ------------------------------------------------------------------------------------------ |
| `--yes`              | Non-interactive (skip confirmation)                                                        |
| `--replace-database` | Drop and recreate the database when it already contains tables (otherwise the restore aborts) |
| `--skip-database`    | Restore files/configuration only                                                           |
| `--skip-system`      | Do not touch `/etc/dotnetcloud`, certs, env or the unit                                    |
| `--skip-service`     | Do not stop or start the systemd service                                                   |
| `--data-dir <path>`  | Restore data somewhere other than the path recorded in `config.json`                       |
| `--no-health-wait`   | Do not poll `/health/ready` after starting                                                 |
| `--snapshot <name>`  | When the path is a mirror root, restore this snapshot instead of the newest one            |
| `--verify-parts`     | Verify the SHA-256 of every part of a split set before restoring                           |

The `file` argument accepts all three backup shapes:

```bash
sudo dotnetcloud restore /var/backups/dnc/dotnetcloud-2026-11-03.zip   # single archive
sudo dotnetcloud restore /var/backups/dnc/weekly.part001.zip --verify-parts  # part set (manifest is found automatically)
sudo dotnetcloud restore /var/backups/dnc/mirror                      # newest mirror snapshot
```

#### Restoring onto a different machine (new host name)

A backup deliberately carries the **previous machine's identity**, because on identical hardware that is
exactly right: the TLS certificate, `selfSignedTlsHost` in `config.json`, and Collabora's WOPI alias
group all name the old host. Restoring onto replacement hardware with a different name would otherwise
produce a certificate-name mismatch in every browser and a Collabora that rejects the new origin.

`restore` detects this (it compares the restored identity with `hostname`) and, when the install uses
**self-signed TLS**, automatically:

1. Re-issues the server certificate for the new name — `CN=<new host>` with SANs `<new host>`, `localhost`,
   `127.0.0.1`, `::1` — **signed by the restored root CA**, so every device that already trusts that root
   keeps working with no client changes.
2. Rewrites `certs/dotnetcloud-selfsigned.pfx`, `certs/dotnetcloud-selfsigned.pem` and
   `certs/dotnetcloud-root-ca.crt` (ownership and `0640 root:dotnetcloud` re-applied).
3. Updates `selfSignedTlsHost` in `config.json`.
4. Repoints the `dotnetcloud-managed` block of `/etc/coolwsd/coolwsd.xml` at the new host, refreshes
   Collabora's `cert.pem`/`ca-chain.cert.pem` and restarts `coolwsd`.

It prints a warning naming both hosts so the change is never silent. Two exceptions:

- **The restored root CA has no private key** (for example a hand-built PFX containing only the leaf):
  a new root CA is generated and the restore says so — client devices must then install the new
  `dotnetcloud-root-ca.crt` (available at `/root-ca.crt`).
- **Let's Encrypt** (`useLetsEncrypt: true`): the certificate is bound to a DNS name, so it cannot be
  re-issued locally. The restore warns; point DNS for that name at the new machine (or run
  `dotnetcloud setup` for a new certificate).

Nothing else is machine-specific: the data directory, storage blobs, database and module data are
addressed by content and by `config.json`, not by host name.

> **Restoring onto a machine where `setup` already created a database:** `setup` generates a new random
> DB password. The restore updates the role password to the one in the archived `config.json`, so the
> service can connect. Do **not** restore `config.json` and then run `setup` again without checking it.

After the restore, validate the storage tree:

```bash
sudo dotnetcloud backup manifest --output -
# → final line reports missingWholeFileBlobs=0 truncatedWholeFileBlobs=0
```

`scripts/audit-whole-file-blobs.sh` reports the whole-file subset directly.

### Method 2: Manual Restore

#### Step 1: Stop DotNetCloud

```bash
sudo systemctl stop dotnetcloud
```

#### Step 2: Restore Database

**PostgreSQL:**

```bash
pg_restore -U dotnetcloud -d dotnetcloud --clean --schema=files /backup/files-db.dump
```

**SQL Server:**

```powershell
SqlPackage /Action:Import /TargetConnectionString:"..." /SourceFile:"D:\Backup\files-db.bacpac"
```

#### Step 3: Restore File Storage

```bash
# Linux
rsync -a /backup/files-storage/ /var/lib/dotnetcloud/storage/
chown -R dotnetcloud:dotnetcloud /var/lib/dotnetcloud/storage/
```

```powershell
# Windows
robocopy "D:\Backup\files-storage" "C:\ProgramData\DotNetCloud\files" /MIR /MT:8
```

#### Step 4: Restore Configuration

```bash
cp /opt/dotnetcloud/appsettings.json /backup/appsettings.json
```

#### Step 5: Start DotNetCloud

```bash
sudo systemctl start dotnetcloud
```

#### Step 6: Verify

1. Check health endpoint: `GET /health`
2. Browse files in the web UI
3. Verify quota values: `POST /api/v1/files/quota/{userId}/recalculate` for each user
4. Check that Collabora connects (if enabled)

---

## Scheduled Backups

### Using the CLI

```bash
sudo dotnetcloud backup schedule --interval daily
```

This prints the scheduler configuration. The server's `BackupHostedService` can also run scheduled
backups when `Backup:Enabled` is set in Admin → Backup Settings.

### Using cron (Linux)

```cron
# Daily cold backup at 2:00 AM (stop, back up, start)
0 2 * * * /usr/bin/systemctl stop dotnetcloud && /usr/local/bin/dotnetcloud backup --output /var/backups/dnc/dotnetcloud-$(date +\%Y-\%m-\%d).zip && /usr/bin/systemctl start dotnetcloud
```

### Using Task Scheduler (Windows)

```powershell
$action = New-ScheduledTaskAction -Execute "dotnetcloud.exe" -Argument "backup --output D:\Backup\dotnetcloud-$(Get-Date -Format 'yyyy-MM-dd').zip"
$trigger = New-ScheduledTaskTrigger -Daily -At 2am
Register-ScheduledTask -TaskName "DotNetCloudBackup" -Action $action -Trigger $trigger
```

### Windows Server notes

Backup and restore run on Windows Server with these differences:

- **System payload** — there is no systemd unit, CLI wrapper or Collabora config; the archive carries
  `config/**` (from `%APPDATA%\dotnetcloud` of the service account) and `opt/**` (from
  `DOTNETCLOUD_INSTALL_DIR`, defaulting to the CLI's own directory). Linux-only entries are skipped.
- **Database** — `pg_dump`/`psql` must be on `PATH`. Role and database creation needs superuser rights:
  set `DOTNETCLOUD_POSTGRES_ADMIN_CONNECTION` to an administrative connection string, or create the role
  and database beforehand. Without it the restore still applies the dump to an existing database.
- **Service control** — `restore` uses `sc.exe stop|start` and `sc.exe config <name> start= auto`.
  Override the service name with `DOTNETCLOUD_SERVICE_NAME` (default `dotnetcloud`).
- **Root CA** — installed with `certutil -addstore -f Root` instead of `update-ca-certificates`.
- **Hardlinks** — mirror snapshots use `CreateHardLinkW`, so the target must be an NTFS volume.
- **Paths** — keep the backup path short; very long paths can exceed the legacy 260-character limit for
  third-party tools.
- **Defaults** — without `DOTNETCLOUD_DATA_DIR` the data directory is
  `%ProgramData%\DotNetCloud\data` and backups default to `%ProgramData%\DotNetCloud\backups`.

---

## Backup Retention

Manage backup retention to avoid filling disk space:

```bash
# Keep only the last 30 days of backups
find /var/backups/dnc -name "dotnetcloud-*.zip" -mtime +30 -delete
```

```powershell
# Windows: delete backups older than 30 days
Get-ChildItem "D:\Backup\dotnetcloud-*.zip" | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-30) } | Remove-Item
```

---

## Disaster Recovery

### Complete Data Loss

1. Copy the backup **off** the machine first (the uninstaller removes `/opt/dotnetcloud`,
   `/etc/dotnetcloud` and `/var/lib/dotnetcloud`).
2. Reinstall the platform footprint on the same host (or a replacement) with the same hostname:

   ```bash
   sudo ./tools/install.sh
   ```

   This creates the `dotnetcloud` user, directories, `/opt/dotnetcloud` binaries, the systemd unit and
   the `/usr/local/bin/dotnetcloud` wrapper. **Do not run `dotnetcloud setup` yet** — the restore
   supplies the real configuration and database credentials.

3. Restore:

   ```bash
   sudo dotnetcloud restore /var/backups/dnc/dotnetcloud-<timestamp>.zip --yes
   ```

   The restore recreates the role/database, applies `database.sql`, restores `data/**`, installs the
   root CA, then starts the service and waits for health.

4. Verify: `/health/ready`, admin login, a file download, a chat with history, and a Collabora edit.
5. Re-take a backup and confirm `missingWholeFileBlobs=0` in a fresh manifest.

> If the **whole OS** is rebuilt, also install PostgreSQL (same major version), the .NET runtime,
> `pigz`, and `coolwsd` if Collabora is used. Keep the hostname unchanged: the self-signed certificate's
> SAN is the hostname configured during setup (plus localhost/loopback). Changing the hostname requires `dotnetcloud cert-renew`.

### Partial Data Loss (Storage Only)

If the database is intact but file storage is lost:

1. Restore file storage from backup
2. Start DotNetCloud — it will detect missing chunks
3. Users can re-upload affected files
4. The `QuotaRecalculationService` will correct quota values

### Partial Data Loss (Database Only)

If file storage is intact but the database is lost:

1. Restore the database from backup
2. Orphaned chunks on disk (not referenced by the restored database) waste space but cause no errors
3. Run a manual garbage collection to clean up orphaned chunks (future feature)

---

## Verification

After any restore operation, verify data integrity:

1. **Health check:** `GET /health` — should return healthy
2. **File listing:** Browse files in the web UI — verify files appear
3. **Download test:** Download a file and verify content integrity
4. **Quota check:** Recalculate quotas for a sample of users
5. **Share test:** Access a public link to verify shares work
6. **Collabora test:** Open a document for editing (if Collabora is enabled)

---

## Related Documentation

- [Admin Configuration](CONFIGURATION.md)
- [Collabora Administration](COLLABORA.md)
- [Files Module Architecture](../modules/ARCHITECTURE.md)
