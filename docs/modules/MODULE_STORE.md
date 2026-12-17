# Module store and package installer (B3)

> **Audience:** server operators and administrators installing modules from a `.dncpkg` package.
> Module authors and store operators start with [`MODULE_PACKAGING.md`](MODULE_PACKAGING.md).

## 1. What the installer does

The installer accepts packages from three sources:

- **a file** — `dotnetcloud module install --file ./org.example.receipts-1.0.0.dncpkg`, or an upload
  through the admin UI;
- **a local feed directory** — a directory holding an `index.json`, the signed package files and an
  optional `yanked.json` (`dotnetcloud module install --from-feed /srv/store-feed org.example.receipts`);
- **a remote signed index** — a published store (for example
  `https://modules.dotnetcloud.net/index/v1/index.json`) configured with `Modules:Store:IndexUrl`
  (`dotnetcloud module install --from-store org.example.receipts`).

Setting `IndexUrl` replaces the local feed rather than adding to it, so exactly one source is ever
active. All three sources funnel into the same verification and install path below: the remote client
only adds _acquisition_ (fetch, cache, download), never trust of its own.

### The remote index

- The index is fetched over HTTPS together with its detached signature `<IndexUrl>.sig`. The
  signature must verify against one of `Modules:Store:TrustedKeys`; an index signed by any other key
  — or whose bytes do not match the signed SHA-256 — is rejected outright and nothing is cached.
- The verified index is cached under `Modules:Store:CachePath` for `Modules:Store:IndexCacheTtl`
  (default one hour), so restarts do not refetch. A failed refresh keeps serving the cached copy and
  logs a warning; it never breaks the admin store page, and it does **not** renew the cache clock, so
  staleness keeps growing (see _Freshness and trust bounds_). The cache is tied to the index URL that
  produced it, so a changed configured source discards the previous source's catalogue instead of
  serving it. The Admin Settings store URL is fixed to the official index and is not modifiable.
- **The cache stores the signed byte pairs** (`index.json` + `.sig`, `publishers.json` + `.sig`) and
  their verifying key id, not a re-serialised model. Every cache read re-runs the same signature and
  pin check as the network path; a tampered or unverifiable cache is deleted and the document is
  refetched. This is what stops a writer inside the data directory (a module process runs as the
  same service account) from injecting an approved key. A cache written by an older build is
  discarded cleanly.
- An index whose `generatedAt` is **older** than the higher of the cached value and
  `Modules:Store:MinCatalogueGeneratedAt` is refused (replay protection), including on a cold cache.
  An operator who deliberately wants to undo a publish sets `Modules:Store:AllowIndexRollback`.
- A package is downloaded only when its `<id>/<version>` directory has no file with the published
  size and SHA-256. The download is size-capped, hashed after arrival, and compared with the signed
  index entry before it is moved into place.
- The signature file the installer verifies is written from the signed index itself, so a package is
  never installed on the strength of a signature that arrived separately from the catalogue.
- A relative `downloadUrl` resolves against `Modules:Store:DownloadBaseUrl` (default: the index
  origin), because published catalogues use site-root-relative paths such as
  `packages/<id>/<version>/<file>.dncpkg`. An absolute `downloadUrl` must be `https` **and** on the
  index's own origin or an origin listed in `Modules:Store:DownloadOrigins` — a compromised index
  cannot redirect installs to a third-party host.
- Index entries are validated before use: schema version 1, semver versions, 64-hex SHA-256, sane
  sizes, no duplicate `<id>@<version>`, and ids/versions that are safe path segments.
- A scheduled CI job (`store-catalogue-compat`) fetches the **published** index, registry and one real
  package and runs these same verifiers against the pinned key, so a store-side signing mistake is a
  red build rather than a support ticket.

### The signed publisher registry

The catalogue says _which key id_ signed a version; it does not carry the publisher's **public key**.
That key comes from the store's publisher registry (`publishers.json` beside the index, or
`Modules:Store:PublishersUrl`), which the store signs with the same key as the catalogue
(`publishers.json.sig`).

```
pinned store key → signed index + signed publisher registry → publisher key → package .sig
```

- The registry is accepted only when its detached signature verifies against
  `Modules:Store:TrustedKeys` and the served bytes match the signed SHA-256. Its `generatedAt` is
  replay-checked exactly like the index, and the verified byte pair is cached for `IndexCacheTtl` and
  re-verified on every read.
- `Modules:Store:TrustStoreApprovedKeys` (default **true**) makes the keys the registry lists —
  inside their `validFrom`/`validTo` window — count as trusted. This is what lets an instance an
  operator does not control install a third-party module without hand-copying a key into
  configuration.
- **`verified` is mandatory for a publisher that lists keys.** A registry that gives keys to an
  unverified publisher is rejected (fail closed: no store approval at all), and `official` implies
  `verified`. Store approval therefore means "signed by a publisher with an ownership proof", not
  "signed by anyone with a store account". Local pins remain the only way to trust an unverified
  key.
- **The signature's `file` must be `publishers.json`** (and `index.json` for the catalogue), and key
  validity is enforced even for locally pinned keys: a key listed before `validFrom` or after
  `validTo` cannot verify a package and is reported as `SIGNATURE_KEY_OUTSIDE_VALIDITY`. That is a
  _trust_ failure like an untrusted key, so an explicit `--allow-unverified` plus
  `Modules:Store:AllowUnverified` can still install it and record the install as unverified; only
  `SIGNATURE_KEY_REVOKED` is unoverridable. A small clock-skew tolerance (5 minutes) is applied so a
  host whose clock lags the store does not refuse a publish made at the edge of a window.
- The trust tier follows the registry's publisher flags (`official` / `verified-publisher` /
  community) when the catalogue has no entry for the version.
- **Revocation wins.** A key in `revokedKeys`, or a publisher key entry with `revokedAt`, is refused
  even when it is also pinned in `Modules:Store:TrustedKeys`. The review fails with the blocking
  `SIGNATURE_KEY_REVOKED` issue, which `--allow-unverified` cannot bypass. Revocation is enforced
  whenever the registry can be fetched, including when `TrustStoreApprovedKeys` is `false`; the local
  `Modules:Store:RevokedKeyIds` list keeps working when the store is unreachable.
- **A store signing key can be revoked through the registry.** When the verified registry is signed
  by a **different** pinned key and lists the key that signed the index in `revokedKeys`, the index
  is refused (and a cached one is dropped). A registry signed by the same key it revokes is ignored —
  a key cannot prove its own revocation. This is one hop only: a revocation of the revoking key is
  not resolved transitively. Registry unavailable ⇒ unchanged pinned-keys-only behaviour.
- **Publisher identity is bound to the verifying key.** When trust came from the registry, the
  manifest's `publisher.id` must match the publisher that owns the approving key; a mismatch is a
  blocking `SIGNATURE_PUBLISHER_MISMATCH`, because the store's own pipeline cannot produce it.
- **Fail closed.** If the registry cannot be fetched or verified, nothing is store-approved: only
  locally pinned keys verify packages, and an unpinned key is untrusted as before.
- Set `TrustStoreApprovedKeys` to `false` to require a local pin for every publisher key; keys the
  registry lists then only matter for revocation.

Inspect the store's answer without installing anything:

```bash
dotnetcloud module trust-check net-llabmik-2026   # APPROVED / REVOKED / NOT APPROVED
dotnetcloud module trust-list                     # every key the registry lists
```

### Freshness and trust bounds

Instances verify independently and the store has no push channel, so revocation is only as fast as
the slowest instance. Two bounds keep that predictable:

- **`Modules:Store:MinCatalogueGeneratedAt`** (nullable, default unset) is an absolute floor for both
  the index and the registry. A signature-valid but older document is refused, including on a cold
  cache — the case a new instance, a restored backup or a re-imaged host hits every time. Set it to
  the newest publication you know is current and raise it as the store publishes; a legitimate publish
  is always newer, so it never blocks one.
- **`Modules:Store:MaxRegistryStaleAge`** (default 24 hours) bounds how long a cached registry keeps
  granting store-approved key trust when the store cannot be reached. A failed refresh no longer renews
  the cache clock, so once the cached registry is older than this, store approval stops until a fresh
  registry arrives. Locally pinned keys keep working. Zero or negative disables the bound.

The fleet revocation SLA is therefore: `IndexCacheTtl` (default 1 h, lower it for faster revocation) plus
at most `MaxRegistryStaleAge` of tolerance when the store is unreachable. The window is measured from
the last successful refresh, not from process start, and a failed refresh is logged once, not per call.

## 2. The install state machine

Every entry point (CLI and admin API) runs the same sequence. Nothing is written until step 5, and a
failure after step 6 is undone.

| #   | Step               | What happens on failure                                                                                                                                                                                                                                                                                                     |
| --- | ------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1   | **Verify**         | Archive safety, required entries, manifest (core loader), compatibility, SHA-256, Ed25519 signature. Refused → `ModulePackageVerificationFailed` is audited and nothing changes.                                                                                                                                            |
| 2   | **Review**         | The manifest facts are returned to the caller: publisher, hash, key id, capabilities, consent scopes, events. Nothing changes.                                                                                                                                                                                              |
| 3   | **Acknowledge**    | The caller must echo the reviewed hash **and** the exact capability and scope lists. A package that changed, or that declares anything the reviewer did not see, is refused.                                                                                                                                                |
| 4   | **Provision**      | An isolated data store (schema + principal) is created _before_ any binary moves. A provisioning failure leaves the previous install untouched.                                                                                                                                                                             |
| 5   | **Stage**          | The package is extracted into `modules/.staging/<id>/<guid>/`, the host runtime's binaries are selected and flattened to the install root, and an `install-receipt.json` is written.                                                                                                                                        |
| 6   | **Swap**           | The live `modules/<id>` moves to `modules/.previous/<id>/<previous-version>`; the staged tree is promoted. On failure the previous tree is restored.                                                                                                                                                                        |
| 7   | **Record**         | `InstalledModules` is upserted: `TrustTier = Store`, publisher, signing key id, data-store mode, `Enabled` for a first install and `RestartPending` for an upgrade.                                                                                                                                                         |
| 8   | **Start + health** | The server starts the module and waits up to `Modules:Store:HealthCheckTimeout` (default 30 s). A module that never reports healthy is **rolled back**: the previous binaries are restored, the record is restored to the previous version and the module is left disabled. A first install that fails is removed entirely. |

Installing through the **CLI** stops after step 7: module processes belong to the running server, so
the CLI records the install and the supervisor's 30-second reconcile starts or restarts the module.
Health-check rollback therefore only happens for installs performed by the server itself (admin API).

### Rollback

The version replaced by an install is kept, so `dotnetcloud module rollback <id>` (or the admin API)
can restore it. A rollback refuses a version the store has **withdrawn** (`yanked.json`), because
restoring a revoked build is exactly the failure mode F16 describes.

The installer also retains the **verified `.dncpkg` and its `.sig`** for every installed version
(`modules/.packages/<id>/<version>/`). Rollback re-runs the normal verifier against that retained
package before promoting it, so a key revoked after install, an expired window, or tampered retained
bytes refuse the rollback with an actionable error. A version installed without a retained package (an
older install, or one whose package could not be copied) also refuses — reinstall it from the store to
enable a verified rollback. An install that was explicitly unverified keeps its unverified receipt and
is not re-checked.

A rollback swaps binaries only. Modules must ship **expand/contract** database migrations so that the
older binaries keep working against the newer schema; the installer never drops or rewinds a module's
data store.

### Restore

A backup contains the modules directory and the `InstalledModules` rows, so restoring one would
otherwise be an unverified install path. After a database restore, every store-tier module is held
back (`Disabled`) and re-checked against its install receipt and retained package; only modules that
still verify are promoted to `RestartPending` and started. A module whose package is missing, whose key
was revoked, or whose bytes no longer match stays stopped and is reported in the log — reinstall it
from the store to start it again. Unverified sideloads stay stopped after a restore.

### Unverified installs (sideload)

A package is only installed without an explicit override when its detached signature verifies against
one of:

- a key id in `Modules:Store:TrustedKeys` (a local pin), or
- a publisher key the store's **signed** registry approves, when
  `Modules:Store:TrustStoreApprovedKeys` is `true` (the default).

Otherwise:

- the CLI refuses unless `--allow-unverified` is passed (it prints the package SHA-256 first);
- the admin UI refuses unless the "not verified by a key this server trusts" box is ticked;
- the server refuses unless `Modules:Store:AllowUnverified` is `true`;
- the install is recorded with **no** `SignedByKeyId`, the receipt says `"unverified": true`, and
  `ModulePackageVerificationFailed` is audited with the hash.

### Trust tiers

Every catalogue entry carries the tier the store **derived** for it, and the client shows it: the
admin store list has a **Trust** column, the review panel repeats it, and the CLI prints it before
asking for confirmation.

| Tier                 | Meaning                                                                                                                 |
| -------------------- | ----------------------------------------------------------------------------------------------------------------------- |
| `official`           | Signed by the DotNetCloud project's publisher key — the project itself publishes it                                     |
| `verified-publisher` | Registered publisher whose identity the store has verified                                                              |
| `community`          | Registered publisher, published after review, identity not verified by the store                                        |
| `unverified`         | Not signed by a key this server pins or the store's signed registry approves — sideload only, with an explicit override |

`unverified` is never published in a catalogue; this server derives it from its own signature check.
A file or local-feed package that passes the key check is `community`, because there is no store
curation behind it to claim more. A catalogue value this client does not recognise is shown as
`Unspecified` rather than guessed at.

The tier is **informational** and deliberately distinct from `InstalledModule.TrustTier`
(`Required` / `Bundled` / `Store`): only the latter decides whether capabilities are auto-granted. A
community-tier package still needs explicit admin approval for every capability it declares.

The store recomputes the tier on every validation, so a hand-edited catalogue cannot promote itself;
the store-side rules are in `DotNetCloud-ModuleStore/policy/STORE_POLICY.md` §2.

### Revocation warnings for installed versions

Yanking never stops a running module, so the server has to tell an administrator when a version it
**already runs** has changed status. The admin store page (`/admin/store`) and `dotnetcloud module
list` compare every store-tier install with the configured catalogue and report:

| Severity      | Meaning                                                                       |
| ------------- | ----------------------------------------------------------------------------- |
| `security`    | Withdrawn for a vulnerability or malicious behaviour — upgrade or uninstall   |
| `deprecation` | Withdrawn as broken or superseded — it keeps working, but no update will come |
| `unlisted`    | The catalogue no longer lists the installed version at all (a takedown)       |

Each warning names the installed version, the store's reason and the newest **non-withdrawn**
version, which is what the admin store page's **Review upgrade** action fetches. The severity is
published in the catalogue (`yankedSeverity`) so the client never has to guess it, and
the endpoint (`GET api/v1/core/admin/modules/store/revocations`) returns nothing when the store cannot
be reached — "cannot check" is deliberately not reported as "all clear".

Bundle modules are never checked: only installs whose provenance is `Store` come from the catalogue.

## 3. Configuration

`config.json` (or environment variables using `__` as the separator):

```json
{
  "Modules": {
    "Store": {
      "IndexUrl": "https://modules.dotnetcloud.net/index/v1/index.json",
      "Mirrors": [],
      "CachePath": "store-cache",
      "IndexCacheTtl": "01:00:00",
      "MinCatalogueGeneratedAt": null,
      "MaxRegistryStaleAge": "1.00:00:00",
      "DownloadTimeout": "00:01:00",
      "DownloadBaseUrl": null,
      "DownloadOrigins": [],
      "AllowIndexRollback": false,
      "PublishersUrl": null,
      "LocalFeedPath": "/srv/dotnetcloud/store-feed",
      "AllowUnverified": false,
      "TrustStoreApprovedKeys": true,
      "HealthCheckTimeout": "00:00:30",
      "KeepPreviousVersion": true,
      "TrustedKeys": {
        "store-2027": "<base64 32-byte Ed25519 public key>"
      },
      "RevokedKeyIds": []
    }
  }
}
```

| Key                       | Default                                         | Meaning                                                                                                                    |
| ------------------------- | ----------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------- |
| `IndexUrl`                | _(unset)_                                       | Published store index. When set it **replaces** the local feed; must be `https` (loopback `http` for dev).                 |
| `Mirrors`                 | `[]`                                            | Additional index URLs tried in order when `IndexUrl` cannot be fetched or verified.                                        |
| `CachePath`               | `{DOTNETCLOUD_DATA_DIR}/store-cache`            | Where the verified index and downloaded packages are cached. Beside the application only when the data directory is unset. |
| `IndexCacheTtl`           | 1 hour                                          | How long a cached index is served before it is refetched. Lower it for a shorter revocation delay.                         |
| `MinCatalogueGeneratedAt` | _(unset)_                                       | Absolute floor for an index/registry `generatedAt`, including on a cold cache. ISO-8601; raises as the store publishes.    |
| `MaxRegistryStaleAge`     | 24 hours                                        | How long a cached registry keeps granting store-approved key trust while the store is unreachable. 0 disables.             |
| `DownloadTimeout`         | 60 s                                            | Per-request timeout for index and package downloads.                                                                       |
| `DownloadBaseUrl`         | the index origin                                | Base for relative `downloadUrl` values (`https://modules.dotnetcloud.net/`).                                               |
| `DownloadOrigins`         | `[]`                                            | Extra origins an absolute `downloadUrl` may use. Same-origin is always allowed.                                            |
| `AllowIndexRollback`      | `false`                                         | Accept an index older than the cached one (deliberate store rollback only).                                                |
| `PublishersUrl`           | `publishers.json` beside the index              | Store-signed publisher registry. Must be absolute `https`; its `.sig` must verify against `TrustedKeys`.                   |
| `LocalFeedPath`           | `store-feed` (sibling of the modules directory) | Feed directory used by `--from-feed` without an argument, `module verify` and the admin catalogue.                         |
| `AllowUnverified`         | `false`                                         | Whether this server **permits** unverified installs at all. Even when true, each install must opt in explicitly.           |
| `TrustStoreApprovedKeys`  | `true`                                          | Trust publisher keys the store's signed registry approves. Revocation is enforced even when this is `false`.               |
| `TrustedKeys`             | `{}`                                            | Key id → base64 public key. Keys are only trusted from configuration, never from a feed or an index.                       |
| `RevokedKeyIds`           | `[]`                                            | Key ids that must never verify again (rotation after compromise).                                                          |
| `HealthCheckTimeout`      | 30 s                                            | How long a fresh install has to become healthy before it is rolled back.                                                   |
| `KeepPreviousVersion`     | `true`                                          | Retain the replaced version for `module rollback`.                                                                         |

The configured key list is the only anchor of trust: a feed and an index are data, so keys they carry
are never trusted on their own. Pin the store's signing key(s); publisher keys are then verified
through the store's signed publisher registry (see §1). Pin a publisher key as well when you want that
publisher to keep working if the store is unreachable, or set `TrustStoreApprovedKeys` to `false` to
require local pins for every publisher.

### Store index URL in Admin Settings

The store index URL is fixed to the official module store index:

```text
https://modules.dotnetcloud.net/index/v1/index.json
```

**Admin → Settings → Module store** (`/admin/settings`) displays this URL read-only. The
`dotnetcloud.core`/`ModuleStoreIndexUrl` system setting is seeded with the official URL and a
description stating that it is fixed; the generic settings table does not offer **Edit** or
**Delete** for that row, and the settings API refuses to modify or delete it. A previously stored or
incorrect row is migrated to the official URL on startup and is never consulted by the store client,
so the official URL is always the effective source for the admin store page and
`dotnetcloud module install --from-store`.

Signing trust remains configuration-only: `TrustedKeys` stays in `Modules:Store`, so an
administrator (or a compromised browser session) can never change which signing keys are trusted.
`Modules:Store:IndexUrl` from server configuration is likewise superseded by the fixed official URL
on hosts using `ModuleStoreSettingsProvider`.

### Key rotation

Pin the **current and previous** index key ids while the store rotates:

```json
"TrustedKeys": {
  "store-2027": "<base64 current>"
}
```

The 2026 keys were retired on 2026-11-30 once every live version was signed with `store-2027`; only
the current id is pinned.

An index signed by either verifies, so servers do not have to move in lock-step with the store.
`RevokedKeyIds` wins over `TrustedKeys`, so a compromised key can be disabled without deleting its
entry. Drop the previous id once the overlap release has shipped.

Publisher keys rotate without a server release: add the new key to the registry, keep the old one
listed while packages are re-signed, then move the old id to `revokedKeys` with a reason. Every
instance picks the change up on its next registry refresh (at most `IndexCacheTtl`, default one hour)
and refuses the old key from then on — including instances that pinned it. The store-side procedure
(key generation, secret storage, offline backup, rotation, compromise response) is
`DotNetCloud-ModuleStore/docs/KEY_MANAGEMENT.md`.

### Prerequisites on the host

- **`/opt/dotnetcloud/modules` must be writable by the service account.** The hardened systemd unit
  (`ProtectSystem=strict`) only permits the paths in `ReadWritePaths`; an install started from the
  admin UI stages under `modules/.staging` and fails with `Read-only file system` when the unit lists
  only `server/logs`. `tools/install.sh` and `dotnetcloud setup` include the modules directory, and
  `dotnetcloud setup` repairs an existing hardened unit by appending any missing
  `ReadWritePaths` entries and reloading systemd. The `modules/` tree and the hidden
  `modules/.staging` / `modules/.previous` working roots must also be owned by the service account
  — a root-run CLI install or a manual tarball extraction can leave them `root:root`, after which
  an admin-UI install fails with `Access to the path ... is denied` (`scripts/deploy.sh` and
  `dotnetcloud setup` fix the ownership on every run; otherwise run
  `sudo chown -R dotnetcloud:dotnetcloud /opt/dotnetcloud/modules`). CLI installs are unaffected
  either way because they run outside the unit.
- **PostgreSQL `CREATEROLE`.** Installing a package whose manifest declares `dataStore: "isolated"`
  provisions a per-module principal, which needs the app role to hold `CREATEROLE`:
  `ALTER ROLE "<app-role>" CREATEROLE;` as a superuser, then restart the server. Without it the
  install stops with `DATASTORE_PROVISIONING_FAILED` and the remediation text naming the real role.
  Installs created by the current setup wizard already grant it; older ones do not.
- **SQL Server containment.** The equivalent prerequisite is contained-database authentication:
  `sp_configure 'contained database authentication', 1; RECONFIGURE;` (server admin, once) and the
  database at `CONTAINMENT = PARTIAL` — `ALTER DATABASE [<db>] SET CONTAINMENT = PARTIAL;`, which the
  app's `db_owner` can do itself and the provisioning service applies on first use. A contained user
  that owns a schema still lacks database-scoped DDL, so provisioning also grants
  `CREATE TABLE/VIEW/FUNCTION/PROCEDURE/TYPE/SYNONYM`; creation anywhere else stays denied.
  `dotnetcloud setup` and `dotnetcloud datastore preflight` print the exact statement when it is missing.
- **`CachePath` must be writable by the service account.** Under the systemd unit the application
  directory is read-only (`ProtectSystem=strict`), so the cache defaults to
  `{DOTNETCLOUD_DATA_DIR}/store-cache` (for example `/var/lib/dotnetcloud/store-cache`) and is created
  on first use; it falls back beside the application only for standalone runs. An explicit
  `CachePath` must still be writable — an unwritable root fails **Review** and install with a
  `not writable` message naming this key (the admin page shows the server's reason).
- **Packages ship portable RIDs** (`files/linux-x64`, `files/win-x64`). The installer matches a
  distro host such as `ubuntu.24.04-x64` by OS family plus architecture, so one `linux-x64` build
  serves every glibc distribution; Alpine/musl hosts need `linux-musl-<arch>`. An exact
  `files/<host-rid>` directory still wins when a package ships one, and a package that only carries
  a foreign OS is refused with `PACKAGE_NO_MATCHING_RUNTIME`.

## 4. Layout on disk

```
<modules>/
├── org.example.receipts/                     live install (discovered by the supervisor)
│   ├── org.example.receipts.dll              binaries of the selected runtime
│   ├── manifest.json
│   ├── LICENSE / README.md / CHANGELOG.md
│   └── install-receipt.json                  package hash, key id, unverified flag
├── .previous/org.example.receipts/1.0.0/     retained version, for rollback
└── .staging/org.example.receipts/<guid>/     in-flight extraction
```

Both working directories start with a dot and are skipped by module discovery, so a half-extracted
tree can never be registered as an installed module.

The remote client keeps its own state beside the application (or `Modules:Store:CachePath`):

```
<store-cache>/
├── index/
│   ├── index.json          verified index (rewritten atomically on refresh)
│   └── state.json          fetchedAt / generatedAt / source URL
└── packages/<id>/<version>/
    ├── <id>-<version>.dncpkg      downloaded, size- and SHA-256-checked
    └── <id>-<version>.dncpkg.sig  written from the signed index
```

A `.part` file never survives an attempt: downloads are staged, verified, then moved into place.

## 5. Command reference

```
dotnetcloud module install <module-id>                 # register a module already extracted on disk
dotnetcloud module install --file <package.dncpkg> [--allow-unverified] [--yes]
dotnetcloud module install --from-feed <dir> <module-id> [--version <ver>] [--allow-unverified] [--yes]
dotnetcloud module install --from-store <module-id> [--version <ver>] [--allow-unverified] [--yes]
dotnetcloud module verify <package.dncpkg>
dotnetcloud module info <module-id>
dotnetcloud module rollback <module-id>
dotnetcloud module list | start <id> | stop <id> | restart <id> | uninstall <id> [--destroy-data] [--keep-files]
```

`--from-store` uses whichever source is configured: the remote index when `Modules:Store:IndexUrl` is
set, otherwise the local feed. It resolves the package, downloads and verifies it, then runs the same
review and install flow as `--file`.

Admin API (all `RequireAdmin`):

| Method | Route                                                   | Purpose                                                                                                                                     |
| ------ | ------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------- |
| `GET`  | `api/v1/core/admin/modules/store`                       | List the configured source's packages with the installed version.                                                                           |
| `POST` | `api/v1/core/admin/modules/store/{id}/inspect?version=` | Fetch the listed package and return the review. Installs nothing.                                                                           |
| `POST` | `api/v1/core/admin/modules/store/{id}/install`          | JSON body: `version`, `expectedSha256`, `acknowledgedCapabilities` / `acknowledgedScopes`, `allowUnverified`, `startAfterInstall`.          |
| `POST` | `api/v1/core/admin/modules/install/inspect`             | Upload a package; returns the review. Installs nothing.                                                                                     |
| `POST` | `api/v1/core/admin/modules/install`                     | Multipart upload plus `expectedSha256`, repeated `acknowledgedCapabilities` / `acknowledgedScopes`, `allowUnverified`, `startAfterInstall`. |
| `POST` | `api/v1/core/admin/modules/{id}/rollback`               | Restore the retained version.                                                                                                               |

Admin UI: **Module Store** (`/admin/store`) — the configured catalogue is shown as one row per
module with the latest version the store still publishes (a withdrawn newest version is skipped so
an installable one is shown), and an **Other versions** button expands the remaining listed versions
(the one already shown is not repeated), each with a **Review** action that fetches and verifies the
package and shows the same approval step as an upload. Uploading a `.dncpkg` still works for
air-gapped installs.

## 6. Why these decisions

- **The review is two steps.** A single "install this file" call would make the administrator's
  approval apply to whatever bytes arrive; echoing the hash and the declared lists binds the approval
  to exactly what was shown.
- **The data store is provisioned before the swap.** Otherwise a failed provisioning would leave the
  new binaries on disk with no schema, or the old binaries with a half-created one.
- **A failed first install is removed entirely.** Leaving a `Failed` row and a directory behind would
  make the module appear installed and broken rather than absent.
- **Discovery skips dot-directories.** The installer needs working space inside the modules root, and
  the alternative (a temp directory on another filesystem) would make the promote step a copy instead
  of an atomic rename.
- **Manifest rules are not duplicated.** The installer runs the core's own `ModuleManifestLoader`, so
  a package cannot be installable but unstartable.
- **The index signature and the package signature are separate checks.** The index signature proves
  the catalogue came from the store; the package signature proves the publisher produced those bytes.
  Requiring both means a compromised index still cannot inject a package, and a compromised publisher
  key still cannot be installed unless the store published it.
- **An older index is refused by default.** Without the `generatedAt` monotonicity check, anyone who
  can replay an old signed index (a stale mirror, a cached CDN object, an on-path attacker) could roll
  the catalogue back to a version the store has already superseded.
- **Download URLs are origin-restricted.** A signed index is authoritative about _what_ to install,
  not about _where to fetch it from_; letting it point at any host would turn the store into an SSRF
  primitive and a cross-origin downgrade path.
