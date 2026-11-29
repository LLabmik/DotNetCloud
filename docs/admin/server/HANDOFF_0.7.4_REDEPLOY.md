# Handoff: redeploy DotNetCloud 0.7.4 to cloud.kimball.home

**Audience:** whoever runs the deploy on `cloud.kimball.home`.
**Status:** written 2026-11-29, immediately after `v0.7.4` was tagged and the module store changed under it. This is a point-in-time handoff, not standing documentation — `docs/admin/server/INSTALLATION.md` and `UPGRADING.md` remain the general guides.

---

## 1. What is being deployed

| | |
| --- | --- |
| Release | `v0.7.4`, commit `3f529819` |
| Host | `cloud.kimball.home` (Linux, systemd unit `dotnetcloud`) |
| Deploy method | `sudo ./scripts/deploy.sh` from a source checkout (not the tarball) |
| Install root | `/opt/dotnetcloud` — server in `server/`, CLI in `dotnetcloud`, modules in `modules/` (symlinked as `server/modules`) |
| Config | `/etc/dotnetcloud/config.json` — read by both the server and the CLI |
| Data | `/var/lib/dotnetcloud` |

`deploy.sh` never pulls code and never decides a version. **You check the tag out first**; the script then publishes what is in the working tree and writes `/opt/dotnetcloud/VERSION` from `git describe --tags --abbrev=0`. Deploying from `main` silently records the last tag while shipping later code — check out the tag.

## 2. Why this one is riskier than a patch bump

Thirteen commits, and three of them change runtime behaviour that an operator can *see*:

1. **Module lifecycle moved into the contract base** (`17dbb209`, `cd62ac6e`, `52b09228`, `79cfc99c`). Every host that ships from this repository now inherits `Stop` and `HealthCheck`. `Stop` calls `StopApplication()` synchronously, so a stop takes milliseconds instead of waiting out the 10 s `GracefulShutdownTimeout`; `HealthCheck` reports the host's own registered checks instead of a constant `Healthy`.
2. **`module start|stop|restart` now persist** (`c1c2cc7d`). `CoreDbContext` sets `QueryTrackingBehavior.NoTracking` globally, and those three commands loaded an untracked row, mutated it, saved nothing and printed success. They genuinely work now. Anything that "worked" *because* they quietly did nothing will now behave differently.
3. **The module store's signing and contents changed** (store side, same day). The catalogue index and every package are now signed by **`store-2027`**; `dotnetcloud-official-2026` is gone from the store's `publishers.json`, and six new module versions are published.

## 3. Before you start

```bash
# on cloud.kimball.home, as your normal user with sudo
cd /opt/dotnetcloud/server        # or wherever the source checkout lives
git fetch --tags --prune
git checkout v0.7.4
git describe --tags --abbrev=0    # must print v0.7.4
git status --short                # must be empty; deploy.sh deploys the working tree
```

Capture a baseline **before** touching anything — you will need it to tell "broken by the deploy" from "already like that":

```bash
sudo systemctl status dotnetcloud --no-pager
curl -s localhost:5080/health/ready | python3 -m json.tool > /tmp/health-before.json
sudo dotnetcloud module list  > /tmp/modules-before.txt
cat /opt/dotnetcloud/VERSION
```

Then:

```bash
# back up the two things a rollback cannot recreate
sudo cp -a /etc/dotnetcloud/config.json /root/config.json.$(date +%F)
# database: use whatever provider config.json declares; take a backup with its own tool
#   PostgreSQL: sudo -u postgres pg_dump <db> > /root/dnc-$(date +%F).sql
#   SQL Server: /opt/mssql-tools*/bin/sqlcmd ... BACKUP DATABASE
```

Disk: the publish writes a few GB under `artifacts/publish`. Check `df -h /opt` first.

Dry run is safe and worth it — it prints the plan and changes nothing:

```bash
sudo ./scripts/deploy.sh --dry-run
```

## 4. The deploy

```bash
sudo ./scripts/deploy.sh --verify
```

`--verify` md5-compares deployed assemblies against build output at the end. Add `--force` only if you want everything rebuilt; without it the script uses `/opt/dotnetcloud/server/.last-deploy-commit` and rebuilds what changed — which for this release is core, CLI and **all nine** in-repo module hosts.

What it does, in order (so you can tell where it stopped if it fails):

1. stops the `dotnetcloud` service
2. ensures the module layout (`server/modules` → `../modules` symlink)
3. publishes `Core.Server`
4. publishes the **CLI** — required before migrations, because `dotnetcloud migrate` must carry the new migration classes
5. runs `dotnetcloud migrate`, teeing to `/var/log/dotnetcloud/deploy-migrate.log`; **a migration failure aborts the deploy**
6. publishes the nine in-repo module hosts in parallel and rsyncs each into `/opt/dotnetcloud/modules/dotnetcloud.<id>`
7. fixes ownership on what it wrote
8. seeds the default user-content template
9. `systemctl restart dotnetcloud`
10. reports the **store-hosted** modules — it deliberately does not build or touch them — and compares each installed version with the catalogue, printing `installed 1.2.0, catalogue 1.2.1`

### Updating the store modules

`deploy.sh` will not update them unless you ask. Reported-but-not-updated is the default; to apply the updates in the same run:

```bash
sudo ./scripts/deploy.sh --verify --update-store-modules
```

That flag waits for `/health/ready` to report `Healthy` first, then installs one module at a time with `module install <id> --from-store`, stops at the first failure, and prints the rollback command for each module it touched. It only updates modules that are already installed — installing one that is deliberately absent stays an operator decision. Use it after this release: it is how the store-hosted modules pick up the 0.7.4 lifecycle fix.

## 5. What to look for once it is up

`0.7.4` contains no schema migration, so "no pending migrations" is the expected line. Work through this list; each item maps to one of the changes above.

| Check | Command | Expected |
| --- | --- | --- |
| Service | `systemctl status dotnetcloud` | `active (running)` |
| Readiness | `curl -s localhost:5080/health/ready \| jq '.status, .entries["modules-aggregate"]'` | `Healthy`; `modules-aggregate` healthy with one entry per running module |
| Startup log | `journalctl -u dotnetcloud -b --no-pager \| grep -Ei "warn\|error\|fail"` | no `ModuleTrustTier` default-value warning (see below); no `could not be resolved to a directory and executable` |
| Module versions | `sudo dotnetcloud module list` | nine in-repo modules; store modules at whatever is installed |
| Stop is fast | `sudo dotnetcloud module restart dotnetcloud.notes`, time it | sub-second stop for an **in-repo** module; 10 s means the old host binaries are still live |
| Store trust | `sudo dotnetcloud module install dotnetcloud.example --from-store` | installs `1.1.0`, shows tier **Official** |
| Store report | the deploy's step 10 output | `installed <x>, catalogue <y>` per store module; `✓` where they match |

### Things that will look like faults and are not

- **Store-hosted modules still stop slowly.** `deploy.sh` never rebuilds `Tracks`, `Photos`, `Bookmarks`, `Email`, `AI` or `Example` — they are installed from the store and their binaries keep the lifecycle code they were built with. Expect the old 10 s force-kill behaviour on those until they are reinstalled from the store at the new versions (`ai 2.0.2`, `bookmarks 1.2.1`, `email 1.2.1`, `example 1.1.0`, `photos 2.0.1`, `tracks 2.0.1`). The deploy prints `installed <x>, catalogue <y>` for each one, and `--update-store-modules` applies them; `module list` itself does not flag newer versions.
- **One `INF` line per enabled-but-not-installed module.** The reconcile loop used to warn every second (688 lines in 86 s on a dev box). It now reports once, at information level, unless a module that a store package installed has lost its directory — that case warns. Absence of warnings is the healthy state.
- **`dotnetcloud module log <id>` may 404.** The endpoint it reads (`GET /dev/modules/{id}/log`) is mapped only when the server runs in the `Development` environment. On this host that is expected; the module log tail exists for the dev loop, not production.
- **`module restart` now actually restarts.** Previously it updated nothing. If a restart takes a while for a *store* module, that is the lifecycle point above, not a hang.

### Things that are genuinely wrong

- Startup repeating `Module … is Enabled but has no binaries …` as **WRN** — a module was installed from a store package and its directory has gone. Reinstall or disable it.
- `SIGNATURE_UNTRUSTED_KEY` on `--from-store`: the pin list in `/etc/dotnetcloud/config.json` under `modules.store.trustedKeys` must contain **`store-2027`**. It should already; the index and every package now verify with that key. `dotnetcloud-official-2026` may stay pinned (harmless) or be dropped, since nothing in the catalogue is signed with it any more.
- `The store index signature does not verify`: check the pin value character-for-character against `publishers.json` from the store release. A hand-copied key that is one character short fails exactly like a wrong key.

## 6. Traps specific to this host and script

- **systemd drops `Environment=` names containing a hyphen**, so `Modules__Store__TrustedKeys__store-2027` never reaches the process. Key ids with hyphens must live in `/etc/dotnetcloud/config.json`, which both server and CLI read.
- **`dotnetcloud setup` may rewrite `config.json` and drop the `modules` section.** Re-check `jq '.modules.store' /etc/dotnetcloud/config.json` after any setup or upgrade.
- **`deploy.sh` must run as root** and uses `systemctl`; `server/modules` must remain a symlink to `/opt/dotnetcloud/modules` or store-installed modules disappear from discovery.
- **Migration failure aborts the deploy** and leaves the service stopped. The log is `/var/log/dotnetcloud/deploy-migrate.log`; the script prints provider-specific hints (postgres vs `mssql-server`).
- **A killed platform leaves module processes behind on Linux** — job-object containment is a Windows mechanism. If you kill the server, check `pgrep -af dotnetcloud.` before redeploying; leftover hosts hold their DLLs and the next rsync still succeeds but two copies briefly run.

## 7. Rollback

0.7.4 introduces **no database migration**, so rollback is a code rollback:

```bash
git checkout v0.7.3            # previous release
sudo ./scripts/deploy.sh --force --verify
```

`--force` matters: the incremental logic keys off `.last-deploy-commit`, and rolling *backwards* should not try to be clever. If the service does not come up, the fastest recovery is the previous release's published output, but note that `deploy.sh` owns `/opt/dotnetcloud/server` — re-publishing the old tag with `--force` is the supported path.

Store-side rollback is not needed for this release: the store's catalogue change (single `store-2027` key, new versions) is backwards compatible with 0.7.3, which already trusted that key.

## 8. If it goes wrong, capture this before retrying

```bash
sudo systemctl status dotnetcloud --no-pager > /tmp/dnc-fail-status.txt
sudo journalctl -u dotnetcloud -b --no-pager > /tmp/dnc-fail-journal.txt
curl -s localhost:5080/health/ready > /tmp/dnc-fail-health.json
sudo tail -200 /var/log/dotnetcloud/deploy-migrate.log > /tmp/dnc-fail-migrate.txt
sudo dotnetcloud module list > /tmp/dnc-fail-modules.txt
```

Plus the full `deploy.sh` output — it prints a numbered step per phase, and the last number printed is where it stopped.

## 9. Known open items after this deploy

- The store-hosted modules stay on their old lifecycle code until reinstalled at the new versions; that is the next piece of work, not a deploy failure.
- This workstation has no committed script for the *store* deployment; that side is documented in the store repository's memory, not here.
- The platform's optional modules in the 0.7.4 artefact are the pre-bump versions (`ai 2.0.1` etc.); the version bumps landed after the tag and ship with the next release.
