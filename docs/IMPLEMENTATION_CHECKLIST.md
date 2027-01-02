# DotNetCloud Implementation Planning Checklist

> **Document Version:** 1.0  
> **Purpose:** Comprehensive task breakdown for implementing the DotNetCloud architecture  
> **Scope:** All phases from Foundation (Phase 0) through Auto-Updates (Phase 11)  
> **Last Updated:** 2026-12-30
> **Audience:** Development team, project managers, technical leads

---

## Recent Fix — Music "Fetch Art → Use This Art" did not show the selected art (2027-01-01, `fix/music-fetch-art-stale-album`)

- ✓ **Root cause** — the album was already tracked in the circuit-scoped `MusicDbContext` (page-load
  list read), and EF Core identity resolution returned that stale `CanonicalAlbum` instance to the
  post-apply re-read, so `HasCoverArt` stayed `false` in the DTO until a hard refresh.
- ✓ **Fix** — `AsNoTracking()` on the DTO-only album reads in `MusicAlbumService`: `GetAlbumAsync`,
  `ListAlbumsAsync`, `GetRecentAlbumsAsync`, `ListAlbumsByArtistAsync`, `GetStarredAlbumsAsync`,
  plus the `MapToDtoAsync` primary-artist / primary-genre reads.
  `DeleteAlbumAsync` / `GetCoverArtPathAsync` (mutating) stay tracked; `SearchAsync` is host-only.
- ✓ **Tests** — `MusicAlbumServiceTests.AlbumReads_AfterAnotherContextAppliesCoverArt_ReturnFreshCoverArtFlag`
  (second context writes the cover art; reads through the tracking context must see it; fails without
  `AsNoTracking()`). `Music.Tests` **472 pass / 0 fail**; `dotnet build DotNetCloud.CI.slnf` clean.
- ☐ Live verification on the running deployment (Fetch Art → Use This Art, then a tab switch).

---

## Recent Feature — Built-in plain-text editor for when Collabora is not installed (2026-12-30, `feat/simple-text-editor`)

- ✓ **Shared `TextEditor` component** (`DotNetCloud.UI.Shared/Components/Editors`) — text-only editor
  borrowed from `MarkdownEditor`'s patterns: monospaced textarea, line-number gutter, undo/redo
  (`TextEditorHistory`), find (`TextEditorEditing.Find`), indent/outdent, word-wrap toggle,
  Ctrl+Z/Y/F/S and Tab shortcuts; JS interop `wwwroot/js/text-editor.js` (`dotnetcloudTextEditor`)
  registered in `App.razor`.
- ✓ **Monospaced font with a dotted zero** — JetBrains Mono (OFL) bundled as woff2 for the web
  (`UI.Shared/wwwroot/fonts/jetbrains-mono`) and TTF for Android (`Resources/Fonts`); fallback stack
  of slashed/dotted-zero monospace fonts + `font-feature-settings: "zero" 1`; new Material icon paths
  for the toolbar (`redo`, `format_indent_increase/decrease`, `wrap_text`, `keyboard_arrow_up/down`).
- ✓ **Blazor Files UI** — full-screen `TextFileEditor` modal (loads/saves through
  `GET`/`PUT /api/v1/files/{id}/content`, dirty indicator, discard confirm); `.txt` opens in the text
  editor by default **even when Collabora is installed**; `.md` opens in the markdown editor; any
  other writable **text** file offers "Edit" (context menu) and the preview's Edit button hands off
  to the text editor. Binary files are never offered to the text editor.
- ✓ **Android client** — `TextEditorViewModel`/`TextEditorPage` (JetBrains Mono editor, Save/Undo/Redo,
  discard confirm), `TextEditHistory`, `TextFileEditability`, `IFileRestClient.GetTextContentAsync`/
  `SaveTextContentAsync`, route `TextEditor`; `.txt` opens in the editor by default (same rule as the
  web UI), other text files offer "Open in text editor" / "Download & open", binary files download.
- ✓ **Size limits** — `TextEditorLimits` (web module + server + Android): open limit **2 MB**
  (`MaxEditableBytes`), save limit **10 MB** (`MaxSaveBytes`, now also the controller's
  `[RequestSizeLimit]`). Oversized files show a clear message instead of loading.
- ✓ **Review fixes** — save race (text typed during a save stays dirty), cancellation not shown as an
  error, Tab escapes a read-only editor, extensionless config names (`Dockerfile`, `.gitignore`,
  `.editorconfig`, …), drift-guard test comparing the web and Android classifier lists.
- ✓ **Tests** — UI.Shared (`TextEditor*`) **410 pass**; Files (`TextFileTypes`, `TextEditorLimits`)
  **1164 pass / 2 skip**; Android (`TextEditHistory`, `TextFileEditability`, `TextEditorLimits`,
  `TextEditorViewModel`, `HttpFileRestClient` text content) **616 pass / 1 skip**; CI solution +
  Android arm64 Debug builds clean (0 warnings).
- ☐ Live browser/device verification (awaiting approval).

---

## Recent Fix — Music import from a shared mount crawled per file (2026-12-27, `fix/music-ogg-import`)

- ✓ **Root cause** — the shared-mount media scan (`FilesGrpcService.ScanMediaFolders` →
  `WalkFilesystemForMediaAsync`) builds candidate ids with `VirtualMountedNodeRegistry.GetMountedNodeId`
  but never records the descriptors. On import, `DownloadService.DownloadCurrentAsync` →
  `TryDownloadMountedFileAsync` found no registry/DB entry and fell back to `TryRecoverMountedNodeAsync`,
  a breadth-first walk of the **entire shared folder** (two SHA-256 ids per entry) for **every imported
  file** — one full tree walk per file on the mounted drive, so new files (e.g. an OGG batch) crawled
  per file while already-indexed FLAC/MP3 were skipped.
- ✓ **Subfolder source id bug** — with `MediaLibrarySource.RelativePath` set, candidate ids were derived
  from the source-relative path instead of the shared-folder-relative path Files uses, so the recovery
  walk could never resolve them: download failed and the track imported with no metadata and
  `DurationTicks = 0` (re-imported every scan after the 7-day retry window).
- ✓ **Fix** — the walk carries the shared-folder-relative prefix for ids (`SubFolderPath` stays
  source-relative) and persists descriptors for every candidate file and its folders into
  `core.MountedNodeEntries` in batches (existing ids skipped after one lookup), so import resolves each
  file with a single indexed lookup.
- ✓ **OGG metadata hardening** — `MusicMetadataService.TryReadFirstPicture` now catches picture-parse
  failures (Ogg Vorbis stores art as base64 `METADATA_BLOCK_PICTURE`; ffmpeg-style records that keep
  the FLAC metadata-block header or truncated base64 make TagLib throw). Previously that exception
  discarded the tags and duration; now only the artwork is lost.
- ✓ **Tests** — Files: scan persists candidate + folder descriptors, repeated scans insert nothing,
  subfolder source uses the shared-folder-relative id (`Files.Tests` **1101 pass / 2 skip / 0 fail**).
  Music: Ogg with foreign picture record keeps title/artist/duration; valid picture record returns art
  (`MusicMetadataServiceTests` **11 pass**).
- ☐ Live re-measure of the shared-mount library import (awaiting approval).

---

## Recent Fix — Admin module store page showed no packages while the store was reachable (2026-12-20, `fix/ai-start-bookmarks-widget`)

- ✓ **Root cause** — server-side Blazor `DotNetCloudApiClient` was registered with `AddHttpClient<T>()`, so its
  `CookieForwardingHandler` was built in `IHttpClientFactory`'s own DI scope with a fresh, empty
  `CookieCaptureStore`. Admin pages run `InteractiveAuto(prerender: false)`; on the server circuit the loopback
  call to `https://localhost:5443/api/v1/core/admin/modules/store` went out without the auth cookie → `401` →
  `ListStorePackagesAsync` swallowed it into `[]` and the page blamed the store.
- ✓ **Fix** — `DotNetCloudApiClient`, `IContactsApiClient`, `ICalendarApiClient` and `INotesApiClient` are now
  registered scoped with a loopback `HttpClient` built by `CreateLoopbackApiHttpClient(sp, httpsPort)` using the
  caller scope's `CookieForwardingHandler`, so the circuit's cookie is forwarded. `ListStorePackagesAsync` no
  longer swallows errors; `Store.razor` shows the failure (`_catalogueError`) instead of the empty-store text.
- ✓ **Tests** — `DotNetCloud.Core.Server` builds 0 warnings; `Core.Server.Tests` **2010 pass / 2 skip / 0 fail**.
- ✓ **Deployed and live-verified** — `deploy.sh --force --verify` 10/10 targets, assembly hashes verified; the admin module store page lists the live catalogue.

---

## Recent Fix — AI Assistant parked in terminal `Failed` after a transient Ollama outage (2026-12-20, `fix/ai-start-bookmarks-widget`)

- ✓ **Root cause** — `AiHealthCheck` reports `Degraded` when Ollama is unreachable (the module and its
  database are healthy). `ProcessSupervisor.CheckModuleHealthAsync` treated any non-`Healthy` answer as
  a failed probe, so it force-killed the AI host every 3 probes, exhausted the 5-restart budget, and
  parked the module in terminal `Failed` even after Ollama recovered. Every 15s tick then logged
  `process has exited unexpectedly` + `exceeded max restart attempts`, forever.
- ✓ **Supervisor fix** — `ProbeHealthAsync` now returns the real tri-state health (`Healthy` /
  `Degraded` / `Unhealthy`). `Degraded` records `RecordDegradedCheck` (clears failure count, keeps
  status `Degraded`) and **never** restarts the process; only an unreachable host or `Unhealthy`
  counts toward `UnhealthyThreshold`. Startup also accepts `Degraded` instead of waiting the full
  60s `StartupTimeout`.
- ✓ **Terminal `Failed` modules** are skipped by the health monitor and `CheckModuleHealthAsync`, so no
  per-tick crash/log spam until an operator starts them.
- ✓ **Tests** — `ProcessSupervisorHealthTests` (Degraded stays running across 4 probes; Unhealthy still
  restarts at 3/3 and hands to its restart policy; Failed module is not re-probed) +
  `ModuleProcessHandleTests.RecordDegradedCheck_ResetsFailuresAndLeavesStatusDegraded`.
  `Core.Server.Tests` **2010 pass / 3 skip / 0 fail**.
- ✓ **Deployed and live-verified** — `deploy.sh --force --verify` 10/10 targets, all assembly hashes
  verified; after the restart `dotnetcloud.ai` is `Running` (PID 89142) and reports `Healthy` in
  `/health/ready` (`modules-aggregate`), with no new restart/exit lines.

---

## Recent Fix — Bookmarks Home widget showed "Unable to load bookmarks." while the module app worked (2026-12-20, `fix/ai-start-bookmarks-widget`)

- ✓ **Root cause** — the installed store package `dotnetcloud.bookmarks` 1.2.2 (built 2026-11-30)
  still shipped `widget/widget.js` with `fetch(..., { credentials: "include" })`. The widget frame is
  an opaque-origin sandbox and the module proxy deliberately answers `Access-Control-Allow-Origin:
  null` without `Access-Control-Allow-Credentials`, so the browser rejected the response and the
  widget fell back to its generic error text (no bookmark API request ever reached the module).
- ✓ **Source** — `credentials: "include"` was already removed in commit `33355376` (2026-12-15), but
  the store package version was never bumped. Bookmarks manifest/assembly version now **1.2.3**
  (`src/Modules/Bookmarks/manifest.json`, `BookmarksModuleManifest.cs`) with a 1.2.3 CHANGELOG entry.
- ✓ **Guards** — `Sdk.Tests.WidgetFrameAssetsTests.EveryWidgetScript_UsesNoCredentialedFetch` scans
  every module widget script; `Bookmarks.Tests.BookmarksUiAssetsTests.WidgetScript_DoesNotUseCredentialedFetch`
  stays module-local. `Sdk.Tests` **77/77**, `Bookmarks.Tests` **73/73**.
- ☐ **Publish Bookmarks 1.2.3 and install from the store**, then verify the Home card renders
  bookmarks (requires the module-store release flow — source change is on `fix/ai-start-bookmarks-widget`).

---

## Recent Feature — Module platform Phase E integration (2026-12-15, `fix/improve-whiteboard`)

- ✓ Manifest v2 `fileHandlers` (including `acceptsFileNodeId`) and module-owned Files nodes with
  create/update SDK + gRPC/REST APIs, availability resolution, download/copy refusal and
  rename/delete events.
- ✓ Uninstall lifecycle: `DestroyData = true` removes module-owned nodes; false retains metadata
  tombstones for reinstall resolution. Missing/disabled/stopped modules show install/enable hints
  and plain exported files remain ordinary JSON preview/download.
- ✓ Manifest v2 `embeds` + core `ModuleEmbed` component, read-scoped frame tickets (`ui-read`),
  theme/read-only bridge support and resize messages.
- ✓ Core-issued revocable anonymous module share links (`IModuleShareLinks`, `/s/{token}`),
  `X-Dnc-Anonymous-Share` proxy assertion + SDK validator, per-share rate limits, audit and
  erasure/uninstall revocation.
- ✓ Mobile direct-editing endpoint `POST /api/v1/direct-editing/{moduleId}/{documentId}` returning
  a 15-minute signed module editor URL; offline editing documented as unsupported.
- ✓ PostgreSQL + SQL Server migrations for `ModuleShareLinks` and Files `AddModuleFileNodes`.
- ✓ Tests added for manifest parsing/validation (core + SDK), scoped/share frame tickets,
  module share service lifecycle, module file availability and anonymous assertion validation.
- ✓ Phase E drift follow-ups (D1–D8): `GetNodeInfoAsync`/`GetFileInfo` node lookup across
  core/proto/gRPC/REST/SDK; narrow module file-sharing surface (`CreateModuleFileShare`/
  `DeleteModuleFileShares` + SDK/REST) with shared-board attachment download tests and
  `ForbiddenException` → `PermissionDenied` mapping; uninstall cleanup/retention + reinstall tests;
  shared-folder module-file idempotency fix; manifest `fileHandlers` MIME enforcement on
  `CreateModuleFile`; dangling-external-id docs split; multipart CSRF boundary docs/tests;
  read-only frame `POST .../negotiate` allowance with module hub-enforcement docs.

---

## Recent Fix — Module-host flapping after supervisor thread retirement (2026-12-14, `fix/sync-client`)

- ✓ Root cause: Linux `PR_SET_PDEATHSIG` is bound to the creating thread, not the parent process.
  Module hosts spawned by retiring thread-pool threads received `SIGTERM` while the core was alive,
  burning past `MaxRestartAttempts` into `Failed`.
- ✓ `ModuleProcessSpawner` starts every module host from one dedicated, long-lived
  `DotNetCloud.ModuleSpawner` thread. The core passes `DOTNETCLOUD_CORE_PROCESS_ID`; hosts arm
  `prctl` first and verify `getppid()` against it to close the fork→prctl race.
- ✓ Shutdown diagnostics (`ModuleShutdownDiagnostics` / `ModuleShutdownTraceHostedService`) are
  retained to attribute any future unrequested graceful stop.
- ✓ Tests: `ModuleProcessSpawnerTests` + `ModuleShutdownDiagnosticsTests` **4 pass / 0 fail**.
- ✓ Deployed (`deploy.sh --force --verify`, 10/10 targets); all 16 modules `Active`;
  `/health/ready` 200 `Healthy`; 15 module-host PIDs unchanged across 20 samples over 10 minutes;
  no unexplained shutdown or failure logs in the window.

---

## Recent Fix — Files On-Demand: no 0-byte uploads, no hanging `ls` (2026-12-14, `fix/sync-client`)

- ✓ FUSE callbacks no longer touch paths inside their own mount. `File.Exists`/`ReadAllBytes`/
  `Move`/`WriteAllBytes` on the mount re-entered the kernel and blocked the single-threaded daemon
  in `request_wait_answer` — every `ls`/`stat` hung. New `VfsContentStore`
  (`Client.Core/Platform/Linux`) stores hydrated/edited content in
  `<DataDirectory>/vfs-content` (node-id key or path hash) with a path-containment guard.
- ✓ `GetAttr` reports the recorded `FileSize` and sync mtime (no more size 0 / mtime now); `Read`
  hydrates when content is not cached, regardless of `HydrationState`.
- ✓ Hydration uses the context's authenticated transfer client (`SyncContext.TransferClient`,
  `ISyncContextManager.GetTransferClientAsync`) instead of the DI client with no base address.
- ✓ `StaleMountCleanup.TryDetach` runs before engines start (and in the provider): a mount left by
  a killed daemon is lazily unmounted and its FUSE connection aborted, so `CreateDirectory` no
  longer fails with "already exists". Mount requests `auto_unmount`; unmount falls back to `-uz`.
- ✓ Tests: Client.Core **339 pass / 0 fail** (new `VfsContentStoreTests` + FUSE regression tests).
- ✓ Version 0.8.2; live-verified: `ls` returns, `cat README.md` = 794 bytes via hydration,
  `Videos/` lists real sizes, sync pass `LocalQueued=0`, SIGKILL → restart self-heals the mount.

---

## Recent Fix — SyncTray Linux FUSE mount restored (2026-12-13, `fix/sync-client`)

- ✓ `FuseNativeLibrary` (`Client.Core/Platform/Linux`) registers a `DllImportResolver` for the
  FuseDotNet assembly, mapping `fuse3` / `libfuse3.so` to the installed `libfuse3.so.3` soname. Hosts
  that carry only the `libfuse3-3` runtime package (no `libfuse3-dev` symlink) no longer fail the
  mount with `DllNotFoundException: Unable to load shared library 'fuse3'`.
- ✓ FUSE mount arguments follow the native command line again (program name first, mountpoint last);
  the mountpoint-first list made libfuse treat the mountpoint as `argv[0]` and fail with ENOENT.
  `allow_other` removed (it needs `user_allow_other` in `/etc/fuse.conf`; the mount is per-user).
- ✓ `fsname` is sanitized (account display names can contain commas/control characters).
- ✓ Startup log no longer claims "initialized successfully" after a failed mount.
- ✓ Tests: `FuseNativeLibraryTests` (4: name matching, idempotent resolver, versioned-soname
  resolution). Client.Core **325 pass / 0 fail**; SyncTray and Client.Core publish 0 warnings.
- ✓ Installed 0.8.1 locally and live-verified: `fuse` mount live at `~/synctray`
  (`dotnetcloud-Ben-Kimball---cloud.dotnetcloud.net`), protocol 7.39, directory listable.
- ✓ Server side: supervisor health-loop fix implemented, tested, deployed and live-verified — both
  loops catch per-iteration failures and are restarted if they end, so a database blip can no longer
  leave the supervisor dead. `deploy.sh --force --verify` 10/10 targets; `/health/ready` 200 with
  every module `Running`; `/api/v1/files/sync/tree` 401 (not 503). Record:
  `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md` (completed handoff, 2026-12-13).

---

## Recent Fix — Repository audit, second pass: twenty findings fixed (2026-12-11, `chore/ponytail-audit`)

Report: `docs/audits/2026-12-11-ponytail-audit-2.md`.

- ✓ Chat message reads require channel membership (REST and gRPC); chat images no longer accept SVG
  and the fetch endpoint requires authentication.
- ✓ Files: a copy gets its own version and chunk references; chunk upload no longer allocates from
  `Content-Length`; repeated chunk hashes complete and count every reference.
- ✓ Files: retention purge releases quota, clears starter tombstones and publishes the delete;
  folder listing computes subtree sizes in one query; gRPC copy/delete delegate to `FileService`.
- ✓ MFA: the setup endpoint refuses to return a live secret; the policy now blocks `/api/` and
  `/connect/` with 403 and covers the admin policy; a wrong TOTP code counts toward lockout; a form
  password change revokes OpenIddict tokens.
- ✓ Email: rule actions carry the message's folder instead of assuming INBOX.
- ✓ Sync client: a vanished sync root no longer deletes the server library; downloads are written to a
  temp file and renamed; a name the OS rejects no longer stops the pass; FUSE writes reach disk and
  rename works.
- ✓ Lean: one shared `ApiControllerBase.TryGetUserId`; four one-off Python repair scripts removed.
- ✓ Tests: chat read authorisation (3), chat SVG rejection, MFA secret guard, MFA API policy
  integration, copy version/chunk reference, repeated-chunk upload, folder recursive size, trash purge
  quota/event, email rule folder, sync mass-delete guard.
- ✓ Build: `DotNetCloud.CI.slnf`, SyncTray and Client.Core build with 0 errors. Tests: Core.Server
  1879, Core.Auth 199, Chat 1506, Files 1028, Email 110, Client.Core 313, SyncTray 149, MFA integration 8.

---

## Recent Fix — Repository audit: ten findings fixed (2026-12-11, `chore/ponytail-audit`)

Report: `docs/audits/2026-12-11-ponytail-audit.md`.

- ✓ Public-link download counter now counts one transfer, ignores ranged continuations and does an
  atomic check-and-increment (`PublicShareController`, `ShareService.TryIncrementDownloadCountAsync`).
- ✓ Admin restart no longer binds the delayed shutdown to `HttpContext.RequestAborted`.
- ✓ Gmail OAuth refresh uses one shared `HttpClient` with a 15 s timeout and the caller's token.
- ✓ Video temp sweep runs once at a time, not once per stream request.
- ✓ Tracks sprint velocity loads in 3 queries instead of 31.
- ✓ The three Files settings providers share one cache helper and no longer cache a failed read over
  the administrator's values.
- ✓ `TracksGrpcApiClient` split into nine partial-class files by job (largest 23 KB, was 158 KB).
- ✓ Dead `tests/SignalRPayloadValidator.cs` (99 lines, in no project) removed.
- ✓ New tests: `PublicShareControllerTests`, `PublicShareDownloadCountTests`.
- ✓ Build: every affected project 0 errors. Tests: Core.Server 1879/1882, Files 1024/1024, Tracks
  303/303, Video 227/227, Email 109/109.

---

## Recent Fix — Music import: FLAC tracks import far faster (2026-12-10, `fix/multiple-issues`)

> Importing a FLAC library was dominated by per-track tag work, not by the database or the download. Every new
> track opened the audio file with TagLib **twice** (once for tags, once for the cover), each open reading and
> base64-decoding every FLAC `PICTURE` block. Worse, when TagLib rejected a FLAC (a malformed embedded-art frame
> is common in real libraries) the fallback walked the file looking for **MPEG** frame syncs, buffering up to
> 256 MB into a `byte[]` — twice per track, because the stream retry repeated it. Those tracks were then stored
> with `DurationTicks = 0`, so **every later scan paid the same cost again**.

- ✓ **One TagLib pass per file** — new `MusicMetadataService.ExtractMetadataAndArt(path|stream)` returns the
  metadata and the first embedded picture from a single open; `LibraryScanService` caches that art directly
  (`AlbumArtService.CacheEmbeddedArt`) instead of re-opening the file. The FLAC `PICTURE` block is now read once
  per track instead of twice.
- ✓ **MPEG frame walking refuses non-MPEG containers** — `CouldContainMpegAudio` sniffs the container magic
  (`fLaC`, `OggS`, `RIFF`, `FORM`, `MAC `, MP4 `ftyp`) before the 256 MB buffer is allocated, so a FLAC TagLib
  rejected is never scanned as MPEG audio.
- ✓ **FLAC STREAMINFO fallback** — `TryReadFlacStreamInfo` reads sample rate / channels / total samples from the
  first metadata block, so a FLAC whose tags cannot be parsed still gets a correct duration, bitrate and format.
  This stops the repeated "zero duration" re-backfill on every scan.
- ✓ **Cheaper canonical album resolution** — the existing-canonical-track path now looks up the album from an
  existing `UserTrack` row before falling back to a full TagLib parse of the file.
- ✓ **Fewer DB round trips in the scan loop** — already-indexed file nodes are pre-loaded in one query instead of
  one query per file just to decide added-vs-updated.
- ✓ **Tests** — `MusicMetadataServiceTests` gains the FLAC STREAMINFO parse, the truncated-FLAC end-to-end
  fallback, the "MPEG walker ignores FLAC" guard and the single-pass art assertion; `MusicIndexingCallbackTests`
  gains an importer test proving the embedded cover is cached on the canonical album. Music.Tests
  **463 pass / 0 fail**; the test project builds with 0 warnings.
- ☐ Deploy and re-measure a live FLAC library import (awaiting approval).

---

## Recent Work — Shared-mount video 404: accounts missing default organization membership (2026-12-03, `fix/ferg-video-issues`)

**Symptom:** every `GET /api/v1/videos/{id}/stream` and `/download` for an account returned `404`, while the video library
page and thumbnails rendered normally.

- ✓ **Log diagnosis** — `Failed to reconstruct video file … FileNode with ID … was not found`. That id is not a
  `core.FileNodes` row: it is a virtual `core.MountedNodeEntries` node inside the `Movies` admin shared folder
  (`/mnt/movies`), so resolution runs through `DownloadService.TryDownloadMountedFileAsync` →
  `IShareAccessMembershipResolver` → `GetGroupsForUser`.
- ✓ **Root cause** — the affected account (and one other) had **no `OrganizationMembers` row**. `Groups`/`GroupMembers` are
  empty by design; the built-in "All Users" group is derived from _active organization membership_, so `GetGroupsForUser`
  returned zero groups, the `All Users` grant on the shared folder was not applied, and Files failed closed → `404`. The
  media file itself is intact (size on `/mnt/movies` matches `canonical_videos.SizeBytes`).
- ✓ **Code fix** — new `IOrganizationMembershipProvisioner` (`Core.Auth`): `AuthService.RegisterAsync` adds each new
  account to the default organization (best-effort), and `Program.InitializeDatabaseAsync` runs a convergence backfill for
  existing accounts on every start. Deliberately inactive memberships are never reactivated.
- ✓ **Tests** — `OrganizationMembershipProvisionerTests` (default membership, already-member, inactive not reactivated,
  no organization, backfill + idempotency) plus `AuthServiceTests.RegisterAsync_ValidRequest_AddsNewUserToDefaultOrganization`
  (registration actually calls the provisioner) and `…WhenOrganizationMembershipFails_StillReturnsSuccess` (best-effort);
  `Core.Auth.Tests` 187/187.
- ✓ **Verified live** — deploy logged `Organization membership backfill: added 2 active user(s)`; both accounts now
  resolve the `All Users` group that is granted on `Movies` (`/mnt/movies`).
- ✓ **Second defect — admin organization members panel returned `500`.** `OrganizationsController.ListMembersAsync` joined
  `_db.OrganizationMembers` against `UserManager.Users`; `CoreDbContext` is registered **transient**, so the join spanned
  two context instances and EF threw _Cannot use multiple context instances within a single query execution_. The join
  now uses `_db.Users` (same context), matching `ListNonMembersAsync`; `OrganizationsControllerTests` (2 tests) pins it.

---

## Recent Work — Module install denied by the hardened unit's missing modules path (2026-12-17, `fix/module-install-permissions`; follow-up `fix/store-module-install-ownership`)

- ✓ **Symptom** — installing Email 1.2.4 from the admin store failed with
  `INSTALL_SWAP_FAILED: Access to the path '/opt/dotnetcloud/server/modules/dotnetcloud.email' is denied.`
- ✓ **Unit repair** — `SystemdServiceHelper.ApplyHardening` no longer early-returns on an already-hardened
  unit: `EnsureRequiredReadWritePaths` appends any missing required `ReadWritePaths` entry (preserving
  operator entries) and reloads systemd, so units written before the modules directory gain
  `/opt/dotnetcloud/modules`.
- ✓ **Ownership repair** — `dotnetcloud setup` creates the hidden `modules/.staging` and `modules/.previous`
  roots and re-owns `/opt/dotnetcloud/modules` to `dotnetcloud:dotnetcloud` when run as root.
- ✓ **Actionable failure** — `INSTALL_SWAP_FAILED` now names the service-account ownership and
  `ReadWritePaths` requirement.
- ✓ **Tests** — `SystemdServiceHelperTests` 21/21; Core.Server packaging suite 163 passed / 1 skipped;
  Core.Server builds 0 warnings / 0 errors.
- ✓ **Follow-up root cause** — the retry still failed with `INSTALL_SWAP_FAILED`: the store module
  directories (`email`, `ai`, `bookmarks`, `photos`, `tracks`) were `root:root` from root-run CLI
  installs, and Linux refuses to rename a directory the service account cannot write, so
  `ModuleInstallLayout.ArchiveCurrent`'s `Directory.Move` failed with `EACCES`.
- ✓ **CLI re-owns after root-run install/rollback** — `ModuleCommands` calls
  `SystemdServiceHelper.EnsureModuleDirectoriesWritable(ResolveModulesDirectory())` (optional path
  overload) when `Environment.IsPrivilegedProcess`.
- ✓ **Deploy self-heal** — `deploy.sh` Phase 5 re-owns any child of the modules root not owned by the
  service account.
- ✓ **Actionable failure** — `INSTALL_SWAP_FAILED` appends the `chown -R` repair command.
- ✓ **Host verification** — deployed (`--force --verify`): 5 module directories re-owned; Email 1.2.4
  installed from the store, `.previous` slot owned by `dotnetcloud`, 15/15 modules healthy, Blazor
  asset 200; CLI `SystemdServiceHelperTests` 23/23.

---

## Recent Work — Email startup sync race, new-mail chime, Email 1.2.7 (2026-12-24, `fix/email-sync`)

- ✓ **Startup sync no longer lost** — `EmailSyncScheduler` treated a just-spawned module process as
  ready, so `ListSyncCandidates` hit a gRPC endpoint that was not listening yet, the Debug-level
  failure was swallowed and `nextCycleAt` jumped a full 5 minutes. The cycle now reports whether the
  module answered; the sync-all stays pending and retries every 2 s until it does. Live: module
  started `15:17:59`, `ListSyncCandidates` `15:18:03`, cycle complete `15:18:09`.
- ✓ **Sync failures propagate** — `EmailSyncService.SyncAccountAsync` returns `false` for a missing
  provider or a thrown sync (was always `true`), `TriggerSync` replies generically and REST
  `POST /accounts/{id}/sync` returns `502 EMAIL_SYNC_FAILED`.
- ✓ **New-mail chime** — `sounds/email_received.mp3` + `js/email-sound.js` in the Email UI,
  `IEmailSoundPlayer`/`JsEmailSoundPlayer`, and `EmailState` detection of new threads or higher
  message counts in incoming folders (inbox polled from other views; baseline on folder open; no
  chime for Sent/Drafts/Trash/Spam/Archive).
- ✓ **Frame proxy audio assets** — `.mp3/.wav/.ogg/.m4a` added to
  `ModuleAppProxy.AnonymousAssetExtensions`; `Audio` cannot attach the frame ticket header, so the
  mp3 was 401ing while the JS loaded. Live: `sounds/email_received.mp3` 200 `audio/mpeg` 33,062 bytes.
- ✓ **Tests** — Email **130**, `Core.Server.Tests` proxy + scheduler **97**.
- ✓ **Store release 1.2.7** — packed and signed with `store-2027` (sha256 `b802aaed…`), catalogue
  rebuilt (`index.json` `bf9cdbcb…`), pushed and uploaded; live index, package, signature and
  `store.json` hashes verified; installed on the instance (`1.2.4 → 1.2.7`).
- ✓ **Follow-up 1.2.8 (`fix/email-sync2`)** — a message still waited for the 5-minute core cycle
  until the user pressed **Sync now**, and that manual reload reset the chime baseline. The 30 s
  poll now starts a background sync when the account's newest mailbox sync is older than
  `SyncIfStaleAfter` (default 2 min → 1 min), `LoadThreadsAsync` chimes when a reload brings new
  mail, and the Help page shows the module version (`api/info` now reads the manifest instead of
  the hard-coded `1.1.0`). Email tests **133**. Packed/signed (sha256 `563c0aee…`), published
  (index `5c8e5e45…`, `all-hashes-ok`), installed (`1.2.7 → 1.2.8`); module healthy.
- ✓ **IMAP IDLE, Email 1.2.9 (`fix/email-sync2`)** — `ImapIdleWatcher` keeps one IDLE connection per
  IMAP account (MailKit `IdleAsync`, re-issued every 9 min, 5 s → 5 min reconnect backoff), watches
  the INBOX count and pushes `NewMailSignal` over a new `WatchNewMail` gRPC stream. The core
  validates the owner, mints an assertion and runs `TriggerSync` (shared `SyncAccountForUserAsync`);
  IDLE-watched accounts are excluded from the poller (`ListSyncCandidatesAsync`: pending flag or
  15-minute safety pass only) and the UI skips its poll-sync (`EmailAccount.IsIdleWatched`); servers
  without IDLE stay on polling. Email tests **141**; `Core.Server` proxy/scheduler **97**. Packed/
  signed (sha256 `f0cb8066…`), published (index `f5c3263c…`, `all-hashes-ok`), installed
  (`1.2.8 → 1.2.9`); core deployed; live: `IMAP IDLE listener started` for the account and the
  60-second poll returned no candidate (no `TriggerSync`).
- ✓ **60-second poll cadence (runtime config)** — `Email:Sync.ScanIntervalSeconds = 60`,
  `MinAgeSeconds = 30` in `/etc/dotnetcloud/config.json` for servers without IDLE (cycles ~60 s
  apart verified).
- ✓ **5-second UI refresh, Email 1.2.10 (`fix/email-sync2`)** — the IDLE sync reached the module
  in seconds, but the open frame re-read its folder only every 30 s, so a new message waited for
  the next tick (or **Sync now**). `EmailState.AutoRefreshInterval` lowered 30 s → 5 s (a local
  database read; IMAP is not polled). Email tests **142**. Packed/signed (sha256 `367ec8a7…`),
  published (index `5f8d35e5…`, `all-hashes-ok`), installed (`1.2.9 → 1.2.10`); live: the new
  message appeared in the list on the next 5 s poll with no click.
- ✓ **Chime without a prior click, Email 1.2.11 (`fix/email-sync2`)** — the chime is invoked, but
  the module UI runs in a sandboxed iframe with an opaque origin, which gets no autoplay
  permission: Chrome rejected `play()` with `NotAllowedError` unless the user had already clicked
  inside the frame (which is why the chime worked after **Sync now** but not on the automatic
  poll). `ModuleAppHost` now delegates `allow="autoplay"` to the iframe, and `email-sound.js`
  unlocks the shared audio element (muted) on the first `pointerdown`/`keydown` for browsers that
  ignore the delegation (Safari). Email tests **143**, `Core.Server` `ModuleAppHost` **11**.
  Packed/signed (sha256 `1058edcf…`), published (index `2bd6ebda…`, `all-hashes-ok`), installed
  (`1.2.10 → 1.2.11`); core deployed (`--force --verify` 10/10).

---

## Recent Work — Email module: delete to Trash, server-side removal reconciliation (2026-12-17, `fix/email-delete`)

- ✓ **Delete button** — **Delete** next to Reply and Forward in the thread header.
- ✓ **List trashcan** — red trashcan icon on the right of each thread card; clicking it deletes that conversation.
- ✓ **Move to Trash** — `DELETE api/v1/email/threads/{threadId}` moves the thread's messages to the account's Trash folder on the provider (IMAP move to Trash; Gmail `messages.trash`) and re-points the local rows at the local Trash mailbox (soft-deletes when already in Trash or the account has no Trash folder). New `EmailRuleActionType.Delete`.
- ✓ **Server-side deletions reconcile** — IMAP sync compares the folder's current UID set with the local rows (a message deleted, expunged or moved away by another client, or flagged `\Deleted`, leaves the local folder), even when no new mail arrived; Gmail sync lists the label's message ids and marks local rows missing from the label deleted. A message the UI moved is re-pointed at its new IMAP UID on the next sync instead of being duplicated.
- ✓ **Tests** — Email **119** (new `EmailControllerDeleteTests` 3, API-client and `EmailState` delete cases).
- ✓ **Store release 1.2.4** — Email `1.2.4` packed and signed with `store-2027` and published to modules.dotnetcloud.net (live index hash, package hash and signature bytes verified).

---

## Recent Work — Documentation truth pass (2026-12-01, `update/docs`)

Every reference document plus the top-level project docs were compared against the current code and
corrected.

- ✓ **Reference docs reviewed** — `docs/{architecture,api,admin,user,modules,clients,development,security,guides}`,
  `README.md`, `CLAUDE.md` and `docs/README.md`.
- ✓ **Stale claims fixed (~200)** — `Files:StoragePath` and the derived `Files:Storage:RootPath`; the
  all-interfaces Kestrel default; `AccessTokenLifetimeMinutes`/`RefreshTokenLifetimeDays`; the real
  `setup`/`backup`/`component` flags; PostgreSQL+SQL Server only; API payloads, status codes and error
  codes; Tracks v2 product/work-item routes; Chat/RPC/route counts and manifest events; SyncTray's
  Connect/Choose Folders flow and `~/synctray` default; Search as a core capability; password policy,
  Data Protection (not AES-GCM), unencrypted backups, 14 modules and the current advisory suppressions.
- ✓ **Docs added/reclassified** — new `docs/modules/tracks/REST_API.md`; the legacy boards/cards
  `docs/modules/tracks/API.md` and `USER_GUIDE.md` are marked historical; stale planning records are
  marked historical rather than rewritten.
- ✓ **Links** — every relative Markdown link in `docs/` resolves (0 missing).
- ☐ **Not changed** — historical plan/handoff documents still record their original environments and
  deployment topology.

---

## Recent Work — Email module: icon, navigation, auto-refresh, sync cadence, folders, timestamps (2026-12-01, `fix/email-module`)

Implementation of `docs/EMAIL_MODULE_FIXES_PLAN.md` (v1.3). Unit-verified; the live click-through and the
signed `.dncpkg` re-pack remain for the deployment environment.

- ✓ **Drafts icon** — `drafts` (+ `draft` alias) added to `MaterialSvgIcons`; the sidebar emits `drafts`;
  `GetPath_IconUsedByEmailSidebar_ReturnsPathData` guards every dynamic icon name.
- ✓ **Back / Discard / Welcome navigation** — every panel transition is an `EmailState` method that
  notifies (`CloseThreadAsync`, `DiscardComposeAsync`, `ShowAddAccount`, `ShowHelp`, `DismissConfirm`), so the
  page that owns the panel switch re-renders. The empty thread panel now says _No message selected_.
- ✓ **Auto-refresh** — the visible folder is re-read every 30 s with change detection
  (`RefreshVisibleFolderAsync`); the poll never toggles `Busy`, clears the banner, or re-renders an unchanged
  list.
- ✓ **Sync cadence** — `EmailSyncOptions` binds `Email:Sync` (`ScanIntervalSeconds`, `MinAgeSeconds`,
  `StartupDelaySeconds`, `SyncCallTimeoutSeconds`); defaults unchanged at 5 min / 45 s / 2 min. Opening an
  account syncs it when the newest mailbox is older than 2 min. `EmailMailbox.LastSyncedAt` is now written
  after each successful mailbox sync.
- ✓ **Folder creation** — `CreateMailboxAsync` on `IEmailProvider` (IMAP `CreateAsync`, Gmail `Labels.Create`),
  the account service and `POST api/v1/email/accounts/{id}/mailboxes` (201 / 400 / 404 / 409); `Depth` column
  with PostgreSQL + SQL Server migrations; sidebar `+` button, parent picker and indentation.
- ✓ **Timestamps** — `ModuleTimeFormatter` + `LocalTimestamp` format stored UTC instants with the viewer's
  zone (per-instant offset from the browser) and clock preference (delivered in the `dnc:init`/`dnc:theme`
  payload); the thread count is labelled and hidden for single-message threads.
- ✓ **Tests** — Email 109, UI.Shared 301, SDK 56, Core.Server scheduler/host-theme 14; `DotNetCloud.CI.slnf`
  0 warnings / 0 errors; Blazor standards gate clean. SDK re-packed as **0.7.6**.
- ✓ **Live verified 2026-12-01** — deployed click-through confirmed by the user ("working good");
  Email `1.2.3` packed and signed with `store-2027` and published to modules.dotnetcloud.net (live index hash, package hash and signature bytes verified).

---

## Recent Work — Database audit: 56 GB transaction log + unbounded retention tables (2026-11-25, `chore/db-cleanup`)

Live audit of the production `DotNetCloud` database (SQL Server) found 58.7 GB total, of which **57.7 GB was the
transaction log** (`.mdf` 995 MB, `.ldf` 57,736 MB) — recovery model `FULL`, `log_reuse_wait_desc = LOG_BACKUP`, and only
full backups in `msdb.dbo.backupset`, so the log had never truncated. Real user-table data is **864.6 MB**.

- ✓ **Retention gap closed — upload sessions.** `UploadSessionCleanupService` only flipped stale `InProgress` sessions to
  `Expired`; nothing ever deleted rows, leaving **15,771** finished sessions (23 MB) on the live instance. It now deletes
  finished sessions 7 days past `ExpiresAt` (`TerminalSessionRetention`, batched `RemoveRange`).
- ✓ **Retention gap closed — identity tokens.** New `ExpiredTokenPurgeHostedService` (Core.Server, daily) deletes
  `core.OpenIddictTokens` rows whose `ExpirationDate` has passed — **8,126 of 8,733** rows were expired. An expired token
  can never be redeemed, so active sessions and refresh-token reuse detection are unaffected.
- ✓ **Dead schema.** Music migration `DropLegacyMusicTables` (SQL Server + PostgreSQL) drops the pre-canonical-library
  tables `Tracks`, `Albums`, `Artists`, `Genres`, `TrackArtists`, `TrackGenres` — all zero-row and absent from the model.
  Guarded (`IF OBJECT_ID` / `IF EXISTS`), no-op `Down`.
- ✓ **Operator runbook.** New `docs/admin/DATABASE_MAINTENANCE.md`: log-growth diagnosis, SIMPLE vs FULL + log-backup
  decision, shrink procedure, the automatic-retention matrix, legacy-schema cleanup (the `contacts` schema still holds
  pre-move rows and needs an operator decision) and post-change verification.
- ✓ **Scope respected.** Module schemas owned by the module-store repository (`dnc_dotnetcloud_photos/ai/bookmarks/email/
tracks/example_*`) were left untouched; the local `src/Modules/<module>` folders are untracked leftovers from the move.
- ✓ **Tests.** `UploadSessionCleanupServiceTests` 8/8 (3 new: purged past retention, kept inside the window, `InProgress`
  only flipped to `Expired`); `ExpiredTokenPurgeHostedServiceTests` 3/3; `DotNetCloud.CI.slnf` build 0 warnings / 0
  errors. Pre-existing failures on this host, verified identical at HEAD in a clean worktree: Files
  `BuildManifestAsync_HiddenAndIllegalEntries_AreSkipped`; Core.Server 6 (`ProgramRootCa` path, Unix shared-directory
  transport, `TryBuild` user scope, 3 × backup/restore).
- ☐ **Live verification pending** — apply the Music migration and let the two purge services run against the live database;
  reclaim the 57 GB log per the runbook (operator decision: SIMPLE, or FULL + scheduled log backups).

---

## Recent Work — SQL Server `text` columns eliminated across modules (2026-11-14, `fix/more-things`)

Follow-up to the Contacts 500: **27** `HasColumnType("text")` sites in **21** entity-configuration files pinned columns to
SQL Server's deprecated, non-comparable `text` LOB type, so any `DISTINCT`/`GROUP BY`/`ORDER BY`/`=` over them would have
failed the same way.

- ✓ **Every explicit `text` mapping removed** (Notes, Email, Photos, Bookmarks, AI, Tracks). Leaving the type unconfigured
  is correct on both engines: EF maps an unbounded `string` to `nvarchar(max)` on SQL Server and `text` on PostgreSQL, so
  the PostgreSQL schema is unchanged. PostgreSQL-native types with no SQL Server equivalent (`jsonb`, `bytea`, …) stay
  explicit and keep going through `ModelBuilderExtensions.FixColumnTypesForSqlServer`.
- ✓ **Six SQL Server migrations** — `UseNvarcharMaxForTextColumns`, one per module: Notes (`core.Notes`, `core.NoteVersions`),
  Email (`BodyPreview`, `BodyHtml`, `EncryptedCredentialBlob`), Photos (`ParametersJson`, `Albums.Description`), Bookmarks
  (`Bookmarks.Notes`), AI (`Content`, `SystemPrompt`), Tracks (17 columns across work items/comments/goals/sprints/
  templates/automation/webhooks/poker/activity). Each emits `ALTER TABLE … ALTER COLUMN … nvarchar(max)` with a matching
  `Down`.
- ✓ **Six PostgreSQL migrations, intentionally empty** — PostgreSQL already stores unbounded strings as comparable `text`;
  they exist only so the model snapshots stay in step with the model. Each carries a comment saying exactly that.
- ✓ **Live DDL rehearsal on the production database** — `core.Notes.Content` was altered to `nvarchar(max)` inside a
  transaction, all **39** rows (**143,669** characters) read back afterwards, then `ROLLBACK` restored `text`. Nothing was
  left changed.
- ✓ **Guard** — new `CrossProviderColumnTypeTests` scans every non-migration source file and fails on `HasColumnType("text"|"ntext"|
"image")`, naming file and line. Proved red by re-adding one mapping.
- ✓ **Tests** — AI **63**, Bookmarks **47**, Email **73**, Notes **166**, Photos **225**, Tracks **302**, Core.Data
  provider guard **1/1**; `DotNetCloud.CI.slnf` build 0 warnings / 0 errors.
- ☐ **Live verification pending** — the deploy applies the six SQL Server migrations (module hosts migrate themselves;
  Notes is migrated by the core) and the existing pages must keep working.

---

## Recent Work — Opening a contact answered 500 (SQL Server cannot DISTINCT over a `text` column) (2026-11-14, `fix/more-things`)

Opening any contact whose e-mail matched an invited event, or that had a linked note, returned **500**. The contacts host
logged `Microsoft.Data.SqlClient.SqlException (0x80131904): The text data type cannot be selected as DISTINCT because it is
not comparable.`

- ✓ **Root cause** — `ContactRelatedEntitiesService.GetRelatedAsync` de-duplicated by selecting the **whole entity**
  (`.Select(a => a.Event!).Distinct()` and `.Select(l => l.Note!).Distinct()`). EF emits `SELECT DISTINCT` with every
  column, and `core.Notes.Content` is a `text` column on SQL Server (`NoteConfiguration` hard-codes `HasColumnType("text")`), which
  SQL Server refuses to compare in `DISTINCT`, `GROUP BY`, `ORDER BY` or `=`. The events branch only survived because no
  `CalendarEvents` column happens to be `text` yet.
- ✓ **Fix** — both branches now project the values the card renders (4 for an event, 3 for a note), `Distinct()` over those
  scalars, then order and `Take(50)`; the note body is no longer selected at all. The result is identical (one row per
  event/note even when a contact matches two attendee rows) and cheaper.
- ✓ **Evidence on the live SQL Server** — replaying the old shape reproduces `Msg 421` ("The text data type cannot be
  selected as DISTINCT…"); both new shapes execute cleanly.
- ✓ **Tests** — new `ContactRelatedEntitiesServiceTests` (5): one event invited to two of the contact's addresses collapses
  to one entry, newest-first ordering, duplicate note links collapse to one entry with a 5 000-character body, unknown
  contact and contact-without-email return empty. `Contacts.Tests` **159/159**, CI build clean.
- ✓ **Follow-up done (same branch)** — all **27** `HasColumnType("text")` sites across the six modules were removed and each module
  got a SQL Server migration altering the columns to `nvarchar(max)`; see _SQL Server `text` columns eliminated across
  modules_ below. The column type is no longer a landmine for any future query.
- ☐ **Live verification pending** — needs a redeploy of the contacts host; opening a contact must render the page.

---

## Recent Work — Module widgets loaded the SDK bridge from a path that 404s (2026-11-14, `fix/more-things`)

The Bookmarks home-page widget showed **"Unable to load bookmarks."** The widget document loaded the SDK bridge as
`../dncModuleBridge.js`, which resolves to `/apps/dotnetcloud.bookmarks/dncModuleBridge.js` — a **404** (probed live).
Without the bridge the frame carries no `dnc-frame-ticket`, so its `api/v1/bookmarks` call is rejected as anonymous and
the widget falls back to its generic error text.

- ✓ **Root cause** — the bridge is published at `wwwroot/js/dncModuleBridge.js` by each module's `.Web` project; only
  Bookmarks and Tracks lack the SDK package's incidental `contentFiles` copy at the wwwroot root, so the short path
  `../dncModuleBridge.js` happened to work for Photos/Email/AI and failed for Bookmarks. Probed live:
  `/apps/dotnetcloud.bookmarks/dncModuleBridge.js` **404**, `/apps/dotnetcloud.bookmarks/js/dncModuleBridge.js` **200**.
- ✓ **Fix** — all four affected widget documents (Bookmarks, Photos, Email, AI) now load `../js/dncModuleBridge.js`, the
  one path every module publishes; Tracks already did. Photos/Email/AI keep working but no longer depend on the
  accidental root copy.
- ✓ **Guard** — new `WidgetFrameAssetsTests` (SDK tests) walks every `src/Modules/*/*.Host/wwwroot/widget/index.html`, and
  for each one requires the bridge at `../js/dncModuleBridge.js`, every other reference relative, and a matching
  `wwwroot/js/dncModuleBridge.js` content item in that module's `.Web` project. Proved red against the pre-fix Bookmarks
  document (reported exactly that file and path) and green after.
- ✓ **Verification** — `DotNetCloud.CI.slnf` build 0 warnings / 0 errors; `Sdk.Tests` **52/52**; UI asset tests
  Bookmarks **8/8**, Photos **7/7**, Email **8/8**, AI **7/7**, Tracks **8/8**.
- ☐ **Live verification pending** — needs a redeploy of the module hosts; the Bookmarks card must render bookmarks
  instead of the error text.

---

## Recent Work — Extraction worker promoted to a required module (2026-11-14, `fix/more-things`)

`dotnetcloud.extraction` (the out-of-process content-extraction worker) is now in `RequiredModules.ModuleIds`,
so the core search capability cannot lose its parser half.

- ✓ **Promoted** — `RequiredModules.ModuleIds` gains `dotnetcloud.extraction`. Required status is derived from this
  list only (never from a manifest id claim), and it now buys the worker: no stop/disable from the admin UI
  (`AdminModuleService.StopModuleAsync` throws) or the CLI (`module disable`/`module uninstall` refuse), a
  `TrustTier = Required` + `SandboxStatus = Active` registry row on every reconcile, no quota/data-store provisioning,
  and `MODULE_REQUIRED` rejection if a package claims that id.
- ✓ **Manifest stays legal** — the v1 manifest declares neither `dataStore` nor `ui`, which are exactly the two things a
  required module may not declare; the loader's required-module rules pass unchanged. `ModuleLegacySchema.TryResolve`
  now short-circuits it with "Required module — its schema stays core-managed" (moot: the worker has no DbContext).
- ✓ **Tests** — new `RequiredModulesTests` pins the required set exactly (7 ids), proves `extraction` resolves in full,
  short and mixed-case form, and keeps the seven optional modules optional. Core.Tests **626/626**, CLI.Tests
  **240/240** (incl. `OptionalModules_ExcludesAllRequiredModules`), Core.Server.Tests ModuleLoading + Supervisor +
  Sandbox + AdminModuleService **334/334**.
- ✓ **Docs/comment truth pass** — the stale `setup` comment ("Files, Chat, Search, …") no longer names the removed Search
  module and now states the list is driven by `RequiredModules.ModuleIds`; `ARCHITECTURE.md` §25 and the sandbox plan
  §3.3 record the promotion and why a required module can legitimately own no schema.
- ☐ **Live verification pending** — after deploy, `dotnetcloud module disable dotnetcloud.extraction` must be refused and
  `/health/ready` must show it as `Required`.

---

## Recent Work — AI page rendered raw icon names instead of glyphs (2026-11-14, `fix/more-things`)

The AI assistant page showed the word **assistant** where the avatar glyph belongs and the word **copy** in front of
both copy buttons, because the two icon names it binds through `Icon="@(…)"` ternaries had no SVG path in
`MaterialSvgIcons`. `MaterialIcon` falls back to rendering the icon name as text, so the missing entries were visible
on screen.

- ✓ `assistant` and `copy` paths added to `MaterialSvgIcons` (both are aliases of the existing `smart_toy` robot and
  `content_copy` glyphs, so the assistant avatar matches the welcome-screen robot).
- ✓ **Gate widened** — `EveryLiteralIconInRazor_ResolvesToPathData` only scanned plain literals and explicitly skipped
  every `Icon="@…"` value, which is exactly the hole these two names fell through. It is now
  `EveryIconNameUsedInRazor_ResolvesToPathData` and also inspects the result branches of a bound ternary (everything
  after the first `?`), so a comparison operand such as `_goal.Type == "objective"` is not mistaken for an icon.
  Verified the widened gate reports exactly `assistant` and `copy` against the pre-fix page.
- ✓ New `GetPath_IconUsedByAiAssistantPage_ReturnsPathData` allow-list test (10 icons: `add`, `edit`, `delete`, `help`,
  `smart_toy`, `person`, `assistant`, `copy`, `check`, `send`).
- ✓ `UI.Shared` builds 0 warnings / 0 errors, `DotNetCloud.Modules.AI.Web` builds clean, `UI.Shared.Tests` **262/262**.

---

## Recent Work — Sandbox/store live on production; module-manifest publication defect found and fixed (2026-11-13, `feature/third-party-modules`)

The third-party module sandbox and store went live on the production SQL Server install at `2dbf1e29` (deploy verified:
15/15 targets, 648 s, every assembly hash matched). Media playback broke immediately afterwards, which exposed a
platform defect rather than a data problem.

- ✓ **Containment step executed** — service stopped → `ALTER DATABASE [DotNetCloud] SET CONTAINMENT = PARTIAL` →
  `deploy.sh --force --verify`. 14/14 modules healthy, `/health/ready` 200, 93 migrations, 5 contained `dnc_mod_*` users,
  legacy schemas emptied, `dnc_*` schemas populated, data preserved (photos 1 060 / ai 67 / tracks 4 / bookmarks 6).
- ✓ **Defect — v1 module manifests were never published.** Only the Tracks host project declared the `manifest.json`
  content item, so eight v1 module hosts shipped **without** `manifest.json`. `ModuleManifestLoader.CreateDefaultManifest`
  then returned a capability-free manifest, `EnsureManifestGrantsAsync` wrote no grants, and `ModuleAccessEvaluator`
  denied every capability call — Music and Video failed with _FileNode … was not found_. Mitigated live by seeding 47
  grants from the repo manifests; Music recovered immediately.
- ✓ **Durable fix** — `<Content Include="..\manifest.json" Link="manifest.json" />` added to all eight v1 host projects
  (About, Calendar, Chat, Contacts, Files, Music, Notes, Video); `scripts/deploy.sh` now fails the deploy if **any**
  module directory is missing its `manifest.json` (previously only manifest-v2 modules were checked); new
  `ModuleManifestPublicationTests` guards both facts.
- ✓ **Second defect — Video was missing `ITeamDirectory`.** Serving a file out of a mounted admin shared folder
  (`_dotnetcloud/movies`, `_dotnetcloud/tv`) goes through `ShareAccessMembershipResolver` → `GetGroupsForUser`, so Video
  (and Music) must declare `ITeamDirectory`. Granted, playback confirmed (`StreamCopy`, HEVC/EAC3, HLS playlist served).
- ✓ **`_dotnetcloud` virtual directories verified intact** — 4 admin shared folders, 4 grants, 34 849 mounted-node
  entries, 4 167 video rows for the account (4 152 resolvable through `MountedNodeEntries`). Nothing was migrated away.
- ✓ **Per-user consent isolation verified and pinned by tests** — consent is keyed `(ModuleId, UserId, Scope)` with a
  unique index, every read filters the caller's own `UserId`, the cache key includes it, and both grant endpoints derive
  the user from `ClaimTypes.NameIdentifier` (no `userId` in any request body). New tests
  `GrantAsync_ForOneUser_DoesNotConsentAnotherUser` and `GrantAsync_SameScopeForTwoUsers_StoresOneRowPerUser`.

---

## Recent Work — Production upgrade rehearsal: SQL Server parity fix + pre-deploy backups (2026-11-13, `feature/third-party-modules`)

The first install of the sandbox/store work on a **SQL Server** install (the dev server is PostgreSQL), rehearsed against a restored copy of the production database before any deploy decision.

- ✓ **Pre-upgrade backup of the live install** — DB backup (copy-only, compressed, checksum, verified in `msdb` and md5-matched off-host), `/opt/dotnetcloud` binaries + all 14 module hosts, `/etc/dotnetcloud` config, and a byte-exact copy of `storage/` (**99,209,452,639 B / 36,288 files**, verified against a file manifest; the CAS blobs are `0600 dotnetcloud`, so the copy must run as root).
- ✓ **Branch builds and tests** — `DotNetCloud.CI.slnf` 0 warnings / 0 errors; 8,582 tests pass. The only failures are the 6 `RunBackup_*` integration tests, which need `sqlcmd` on `PATH` (environmental).
- ✓ **Migrations rehearsed on a restored copy of production** — the 4 new migrations apply cleanly; the 86 populated tables are row-identical to production afterwards, so nothing is touched at migration time.
- ✓ **Sandbox adoption rehearsed on SQL Server** — after `contained database authentication` was enabled at the instance, all five converted modules adopted their legacy schemas: `ai` 2, `bookmarks` 3, `email` 9, `photos` 7, `tracks` 41 objects moved into generated `dnc_*` schemas; contained users created with their own default schema; legacy schemas left with **0** tables; row counts preserved (photos 1 060, ai 67 conversations / 330 messages, tracks 4 work items); `InstalledModules` → `Bundled / Active / Isolated`; **14/14 modules healthy** with per-module sockets and a sanitized `module.json` (no core connection string, TLS paths or WOPI key).
- ✓ **Defect found and fixed — `AddModuleCapabilityDecisions_SqlServer` shipped empty.** The PostgreSQL migration adds 3 columns ( `RejectedAtUtc`, `RejectedByUserId`, `Status`), 2 indexes and an FK; the SQL Server twin was a `{ }` stub with an un-updated snapshot, so every `ModuleCapabilityGrants` insert failed with _Invalid column name 'RejectedAtUtc'_, the table stayed at **0 rows** and **no module could obtain a Restricted/Privileged capability on SQL Server** (Tracks organization directory, Photos/Email file access, AI settings). Regenerated the migration against SQL Server (`20261113052102_AddModuleCapabilityDecisions_SqlServer`) with the snapshot updated. Re-verified: **14 grants written, all `Granted`**, no `PendingModelChangesWarning`, no sync failure, 14/14 healthy.
- ✓ **Guard tests** — new `SqlServerMigrationParityTests` (`Model_WithSqlServerNaming_HasNoPendingModelChanges` + `Migrations_AllEmitOperations_ExceptTheIntentionallyEmptyOnes`, with a reasoned allow-list for the two legitimately empty migrations). Both pass; the emptiness guard was proved to fail by generating a real empty migration and watching it go red.
- ✓ **Tooling aligned** — `dotnet-ef` was 10.0.8 while the runtime packages are 10.0.14, and a 10.0.15 tool cannot load the 10.0.14 Design assembly. The tool is now 10.0.14 and pinned for the repo in `.config/dotnet-tools.json` (`dotnet tool restore`).
- ✓ **Containment sequence executed** — adoption cannot set `CONTAINMENT = PARTIAL` itself while the server holds connection-pool connections (`ALTER DATABASE failed because a lock could not be placed`), so the sequence is: stop the service → `ALTER DATABASE [DotNetCloud] SET CONTAINMENT = PARTIAL` → `deploy.sh --force --verify`. Ran in that order in production; the database is `PARTIAL`, the five converted modules are `Isolated`, and their contained users authenticate successfully.

---

## Recent Work — Track C: Tracks module Stages A + B — sandbox-ready host and sandboxed UI (2026-11-11, `feature/third-party-modules`)

Sixth Track C module and the largest surface in the program (~200 source files, 32 REST controllers, 148 gRPC RPCs,
97 Blazor UI files). This stage makes the host ready for the sandbox **without changing live behaviour** — the
in-core Blazor UI and the core's migration of the `tracks` schema keep working until the atomic flip.

- ✓ **Sandboxed identity** — the host's cookie scheme (`Identity.Application`) and the controller-level `[Authorize]` are gone; identity comes only from the core-minted assertion (`AddModuleUserAssertionAccessor`), and a module-wide `TracksRequireUserAssertionFilter` gates every action so the seven actions that never resolve a caller (share links, guest access, product templates, sprint discussions, webhook deliveries, recurring-rule sweep) cannot be reached anonymously through the proxy.
- ✓ **Error mapping** — `TracksExceptionFilter` answers **401** for a missing/expired assertion (was 500) and 403/404/409/400 for the domain exceptions, in the module's error envelope.
- ✓ **Enum binding** — `AddModuleJsonOptions()` so a framed UI can send and read enum names (`InProgress`, `Rotate`).
- ✓ **Module-private DataProtection ring** (`DOTNETCLOUD_MODULE_DATA_DIR`, app name `DotNetCloud.Modules.Tracks`); verified nothing else in the module uses DataProtection, so no stored payload becomes unreadable.
- ✓ **Scoped database connection** — `DOTNETCLOUD_MODULE_DB_CONNECTION_STRING` first, legacy `config.json` only as fallback; `ITableNamingStrategy` registered and the SQL Server migrations assembly named for the provider.
- ✓ **Account erasure (F12)** — `TracksUserErasureHandler`: products the account owns are torn down with the retention sweep's own routine; memberships, team roles, assignments, watchers, time entries, activity, comments + reactions, votes, review participation, sprint discussions, custom views, share links, templates, goals, automation rules, webhooks (+ deliveries), recurring rules, poker sessions and created teams are erased; soft-deleted rows included; audit columns cleared on surviving rows; idempotent. 4 tests.
- ✓ **Baseline-aware initializer** — `TracksDbInitializer` now uses `ModuleSchemaInitializer` so an adopted `tracks.*` schema with an empty history is baselined instead of replayed. Deliberately not wired at startup yet: it would race the core, which still migrates Tracks.
- ✓ **Model drift guard** — `TracksDbContextModelTests.Model_WithDesignTimeNaming_HasNoPendingModelChanges`; the schema-neutrality assertions land with the data-plane flip.
- ✓ **Static UI plane ready** — `UseDefaultFiles`/`UseStaticFiles`, the version probe moved from `/` to `/api/info` (a mapped `/` shadows `index.html`), developer exception page limited to Development, startup template seeding degrades instead of crashing.
- ✓ **UI technology decided — Blazor WebAssembly, not JavaScript** — `src/Modules/Tracks/DotNetCloud.Modules.Tracks.Web` (`Microsoft.NET.Sdk.BlazorWebAssembly`, referencing `DotNetCloud.Core` + `DotNetCloud.UI.Shared`) builds clean, so the existing 97 Razor components are reused rather than rewritten. Feasible because `DotNetCloud.Core` is browser-safe and the module UI proxy's CSP carries no `script-src` directive. No npm packages.
- ✓ **Verification** — Tracks tests **210/210** pass; `DotNetCloud.CI.slnf` builds with 0 warnings / 0 errors. **Live (2026-11-11)**: `deploy --force --verify` **15/15 targets**, hashes verified, `/health/ready` **200** with **15/15** modules healthy (Tracks `Running`/`Active`/`Bundled`), unauthenticated real routes **401** via `TracksRequireUserAssertionFilter`, `/apps/tracks` still **302**. The first attempt crashed on a module-private DataProtection path under read-only `/opt` (legacy launches get no `DOTNETCLOUD_MODULE_DATA_DIR`); the fallback now keeps the shared `DOTNETCLOUD_DATA_DIR` ring until the flip.
- ☐ **Next** — Stage C: atomic flip (schema-neutral model + re-stamped migrations + manifest v2 isolated + delete the in-core UI and core coupling); Stage D: pack, publish, live verify.

### Stage B progress

- ✓ **B1 — frame plumbing (2026-11-11)** — the SDK bridge is linked into the WASM `wwwroot` and started before Blazor, so its `window.fetch` patch attaches the frame ticket to every `HttpClient` call; a C# `ModuleBridge` exposes theme/locale, `mediaUrl` for browser-built subresources, navigate, title, toast and consent; `TracksApi` reads the module's `{ success, data }` / `{ success, error { code, message } }` envelopes with enum-name JSON; a `MainLayout` shell follows the core theme. Published assets verified (`js/dncModuleBridge.js`, `js/tracks-bridge.js`, `index.html`, `_framework/blazor.webassembly.js`); the published `wwwroot` is ~21 MB, which is what the package will grow by.
- ✓ **B2 — data access (2026-11-11)** — `GetUserOrganizations` landed on both capability surfaces (legacy + canonical), implemented with the same subject binding as `GetTeamsForUser` and the `profile` consent scope, and mapped to `IOrganizationDirectory` in `CapabilityCatalog`; new `GrpcOrganizationDirectory` client for hosts plus `ModuleOrganizationDirectory` / `ModuleUserDirectory` for the frame. Host endpoints: `GET api/v1/organizations` (with the module's own product count), `GET api/v1/me`, `POST api/v1/users/display-names`, `GET api/v1/organizations/{orgId}/palette`; CSV import now honours a caller-supplied `mappingJson` (8 new tests).
- ✓ **B3 — screens (2026-11-11)** — all **97** UI files moved into the WASM app and compile; a new browser-safe `DotNetCloud.Modules.Tracks.Shared` assembly holds the UI contracts (real-time feeds, palette, onboarding, CSV) so host and frame share one definition; the module's dead HTTP client became `TracksHttpApiClient`; core DI dependencies replaced by frame equivalents (`TracksAuthenticationStateProvider` → `api/v1/me`, in-memory onboarding, host-backed palette/CSV, `BrowserPreferenceStore` for storage that an opaque origin forbids); `Tracks.Host` references the WASM project so `publish` produces its `wwwroot` (**24 MB**). Verified in a browser against the published host: the real Tracks shell renders and reports "Authentication is required" when called without a core assertion. Two traps fixed: `@* … *@` in `wwwroot/index.html` is not Razor (served as visible text), and a `#blazor-error-ui` CSS rule keyed on `:not(:empty)` showed the error bar permanently.
- ✓ **B3.5 — icons, deep link and client tests (2026-11-11)** — the ported UI carries no emoji or hand-rolled SVG: `UI/TracksIcons.cs` is the one map (work-item type, saved-view kind, palette category → Material icon name), the per-component emoji switches call it, `MaterialSvgIcons` gained the 15 missing paths, and a new `TracksPriorityIcon` renders priority as one Material dot coloured by CSS (native `<option>` stays plain text). The tour's `Emoji` parameter became `Icon`, and the palette's inline search `<svg>` is a `MaterialIcon`. Deep link contract: `?kanban=<id>` opens the board and `?card=<id>` opens the item panel (query, not path — the proxy only serves static files under `/apps/{id}/**`). The browser-side services moved to `DotNetCloud.Modules.Tracks.Web.Services` (plain `net10.0`, `PackageReference`s not `FrameworkReference` — see `NETSDK1082`), which made them testable: **42 new tests**, `Tracks.Tests` **260/260**, full CI build clean.

### Stage C — atomic flip (2026-11-11)

Tracks now owns its schema and runs with no in-process link to the core.

- ✓ **Schema-neutral model and migrations** — `TracksDbContext` no longer names a schema (`HasDefaultSchema` removed), `CustomViews`/`WorkItemWatchers` lost their schema-qualified `ToTable`, and **both** provider migration sets (`Data/Migrations`, `Data.SqlServer/Migrations`) were re-stamped unqualified with their original ids preserved; the two `EnsureSchema` calls are gone and the migration that existed only to re-qualify every table into `tracks` is intentionally empty. `TracksDbContextModelTests` now asserts no pending model changes plus no `CREATE SCHEMA` / no schema-qualified DDL on PostgreSQL **and** SQL Server.
- ✓ **Self-migration at startup** — `TracksDbInitializer` is called by the host after `UseModuleUserAssertion`, with 5 attempts of exponential backoff and degraded-not-crash behaviour; the core's `DbContextSchemaProvider` entry for Tracks was removed in the same change so two migrators cannot race.
- ✓ **Manifest v2** — `dataStore: "isolated"`, `handlesUserErasure: true`, publisher `dotnetcloud`, capabilities narrowed to what the host resolves (`IAuditLogger`, `IUserDirectory`, `INotificationService`, `IOrganizationDirectory`, `IRealtimeBroadcaster`; the never-used `ICurrentUserContext` dropped), consent `profile` + `notifications:send`, the 13 events the module raises, an iframe `ui` block (nav icon `assignment`) and `ui.widget`. `ShippedTracksModuleManifestTests` loads the shipped file through the real v2 loader.
- ✓ **Home-page widget** — new `wwwroot/widget/` frame (relative assets, the SDK bridge at `../js/dncModuleBridge.js`, `textContent`-only DOM, `role: "widget"`) fed by a new assertion-scoped `GET api/v1/widget/upcoming` (`WidgetController`); links open the frame at `?card=<workItemId>`. The widget project (`DotNetCloud.Modules.Tracks.Widget`) is deleted.
- ✓ **Decoupled** — the in-core `UI/` (97 files), the widget project, the four `/apps/tracks*` shell/help pages, `AddTracksUiServices`, the `DbContextSchemaProvider` entry, the module/Data/Data.SqlServer/Widget references in `Core.Server`, the library reference in `UI.Web`, the descriptors in `ModuleUiRegistrationHostedService` / `WidgetUiRegistrationHostedService` and the `AddAdditionalAssemblies` entry are all gone; the library is a plain class library and the only remaining core link is the gRPC proto. Search results now open `/modules/dotnetcloud.tracks?card=…`.
- ✓ **Tests** — `Tracks.Tests` **272/272** (model + both provider schema-neutrality guards, 4 widget-controller tests, 7 UI asset guards, the ported component test re-pointed at the WASM component), `Core.Server.Tests` **1690**, `Core.Data.Tests` **199**, `UI.Shared.Tests` **249**, Blazor standards gate green.
- ✓ **Live (2026-11-11, dev server)** — `deploy --force --verify` **15/15 targets**, all assembly hashes verified; `/health/ready` **15/15** modules healthy with Tracks `Healthy`/`Running`/`Active`/`Isolated`/`Bundled`. Adoption moved **41 objects** from the legacy `tracks` schema into `dnc_dotnetcloud_tracks_10d1672d` under principal `dnc_mod_dotnetcloud_tracks_10d1672d`; the legacy schema now holds **0** relations, the module schema has **41** business tables and a 12-row `__EFMigrationsHistory` (`20260428111847_InitialCreate` … `20260803042940_AddSprintDiscussion`), and the principal has `createdb=false`/`superuser=false`, `schema_usage=true`, `create_on_db=false`. Routes: `/apps/dotnetcloud.tracks/` **401**, `/apps/dotnetcloud.tracks/widget/index.html` **401**, `/apps/dotnetcloud.tracks/api/v1/widget/upcoming` **401**, `/apps/tracks` **404**, `/modules/dotnetcloud.tracks` **302**; the published bundle serves (`blazor.webassembly.js` 60,682 B, `DotNetCloud.Modules.Tracks.Web.styles.css` 264,159 B, `js/tracks-bridge.js`, `widget/widget.js`, `widget/widget.css`). The dev database held no Tracks rows before the flip (every table 0), so adoption had no contents to move beyond the relations themselves.
- ✓ **Signed-in browser click-through (2026-11-11)** — the framed Blazor WebAssembly app boots inside the sandbox, a product is created with its three default swimlanes, a work item is added with a due date and an assignee, and the Home card renders _"Widget smoke item / Nov 13"_ from the manifest-declared widget. Eight defects no unit test could see were found and fixed: the proxy's `base-uri 'none'` broke the app's own `<base href>` (opaque origin ⇒ `about:blank` base ⇒ `import("./dotnet.js")` failed) and is now `base-uri *`; relative dynamic imports still failed so `js/tracks-boot.js` starts Blazor with `autostart="false"` + `loadBootResource` returning absolute URLs; the frame inherited no shell CSS so the design tokens and `.btn`/`.alert`/`.badge`/`form-group`/`help-*` classes were ported into the module's `app.css`; `MainLayout` wrote a second `data-theme` (`light`) onto `.tracks-root` while `<html>` was dark, which made the first-run tour white-on-white; `GrpcOrganizationDirectory`/`GrpcTeamDirectory` guarded on the lazy `_client` instead of `_coreEndpoint`, so every lookup claimed the core was unset; a missing `profile` consent was swallowed into `[]`, and now surfaces as **403 `PROFILE_CONSENT_REQUIRED`** with the `consent-scopes` trailer so the frame calls `bridge.requestConsent`; `ModuleBridge.RequestConsentAsync(params string[])` spread the array into `InvokeVoidAsync` arguments so the request was dropped (fixed with an `object` cast); and `TracksHttpApiClient` used `JsonSerializerDefaults.Web` against enum-name payloads, throwing `DeserializeUnableToConvertValue` when a product was created (now shares `TracksApi.JsonOptions`). Tests: `Tracks.Tests` **277/277**, `Core.Server.Tests` **1693 passed / 2 skipped**, Blazor standards gate green.
- ✓ **Assignee chips resolved to names (2026-11-11)** — `WorkItemAssignmentDto.DisplayName` was always `null` (only the id is stored), so the framed UI rendered "User"/"?"; new `UserDisplayNames` helper batches one `IUserDirectory.GetDisplayNamesAsync` call per payload and degrades to a blank name when the capability is unavailable. Wired into `WorkItemService.GetWorkItemAsync`/`AssignUserAsync`, the swimlane + upcoming-due lists (which now include their assignments instead of an empty list), `SprintService`'s backlog and the controller's product list + CSV export (which had shipped the raw GUID as the name). Verified live: `displayName: "Ben Kimball"`, `BK` avatar on the card, name in the detail panel. Tests: Tracks **291/291**, Core.Server **1693 passed / 2 skipped**, Core.Tests **606**, CI build clean.
- ✓ **Review participants + analytics names resolved (2026-11-11)** — `ReviewSessionService` mapped participants with `DisplayName = null` and `AnalyticsService` put the GUID in `WorkloadDto.DisplayName`, `RoadmapItemDto.AssigneeDisplayName` and `MemberCapacityDto.DisplayName`; all now resolve through `UserDisplayNames.LookupAsync` (batched), and the gRPC messages carry the names. Verified live: roadmap `assigneeDisplayName` and dashboard `workload[0].displayName` are "Ben Kimball". Tests: 3 analytics + 3 review-session cases; Tracks **297/297**, CI build clean.
- ✓ **Legacy `/apps/tracks` cleanup (2026-11-12)** — the framed UI no longer references the deleted core route anywhere: the two "open in new tab" anchors are gone (a popup inherits the sandbox's opaque origin, so it could never carry the session cookie — opening the item in-frame via the card click is the equivalent), the unreachable `WorkItemFullscreenPage` (`@page`-less, referenced nowhere; its shared panel styles already ship in `TracksPage.razor.css`) is deleted, the 8 `TracksNotificationService` `ActionUrl`s now target `/modules/dotnetcloud.tracks?card=…`, and the dead server-side `CommandPaletteService` (the framed UI owns the palette) is removed. Tests: Tracks **302/302** (new `NotifyCardAssigned_ActionUrl_OpensTheFramedModuleApp`), `UI.Shared.Tests` **252** (new AI/Photos/Tracks search deep-link guards).
- ✓ **Stage D — packaged, published and live (2026-11-11)** — `src/Modules/Tracks/` gained `LICENSE`/`README.md`/`CHANGELOG.md`; `dotnetcloud.tracks-2.0.0.dncpkg` is 778 entries / 69,307,503 B, sha256 `e96eb5f7…`, signed `dotnetcloud-official-2026`. Adding it exposed a catalogue-wide schema defect (both store schemas rejected the core's bare `profile` scope, so `verify-index` failed for _every_ package) — fixed, with `StoreSchemaTests` guarding policy/schema drift. Store commit `1827af7` on `main`: catalogue **6 packages / 8 versions** signed with `store-2026` (`index.json` `08994eb3…`, `.sig` `2f4491c1…`). Live on `modules.dotnetcloud.net` (site root + served release + box clone, all SHA-256 checked): package and index fetch back byte-identical and `dotnetcloud-pack verify` is **OK**; the core's store listing shows 8 entries including `dotnetcloud.tracks@2.0.0`.
- ✓ **Installed from the store (2026-11-11)** — `dotnetcloud module install dotnetcloud.tracks --from-store --version 2.0.0 --yes`: package reviewed (hash + trusted `dotnetcloud-official-2026` signature), bundled copy replaced, isolated data store provisioned; `module info` shows **Trust tier: Store**, **Sandbox: Active**, receipt `verified`. Two grants reverted to Pending under store-tier policy and were re-approved (`IUserDirectory`, `INotificationService`); frame + API verified afterwards (`displayName: "Ben Kimball"`), `/health/ready` 200.
- ✓ **Bug-class audit (2026-11-11)** — `params`-array interop spread existed only in `ModuleBridge` (now pinned by `ModuleBridgeTests`, 4 tests); every UI/host pair agrees on enums (Photos/Tracks `AddModuleJsonOptions`, Email integers, Bookmarks normalises both); the unreferenced Email `EmailApiClient` (last self-configured JSON options) deleted; six UI asset guards made quote-agnostic (Email 63/63, Bookmarks 37/37); no lazy-`_client` guard remains in `Core.Grpc`.

---

Fifth Track C module, and the first whose **media path** had to change: the host used to reference the
Files module's data layer and read image bytes straight off the shared storage root. Photos now owns
its schema, reads originals only through the core's `IFileDirectory` capability on the signed-in
user's behalf, serves its own framed UI, and the core keeps no code or project reference to it.

**Data plane**

- ✓ `PhotosDbContext` schema-neutral (`HasDefaultSchema` removed) and **both** migration sets stripped of `EnsureSchema`/`schema:`/`principalSchema:`, with their original migration ids preserved.
- ✓ `PhotosDbInitializer` (shared `ModuleSchemaInitializer`: baselines an existing core-managed schema, then self-migrates).
- ✓ `PhotosUserErasureHandler` — photos, albums, album links, metadata, tags, edit records and shares in both directions; soft-deleted rows included; idempotent; the account id is never logged.
- ✓ Manifest v2 (`dataStore: "isolated"`, `handlesUserErasure: true`, consent `files:read`/`notifications:send`, iframe app + widget), version `2.0.0`, plus the module-root `LICENSE`/`README.md`/`CHANGELOG.md` the packer requires.

**Media path (the part that made this module different)**

- ✓ The host no longer constructs `FilesDbContext`/`LocalFileStorageEngine`. Thumbnails are generated **lazily on first view** through `IDncModuleApi.DownloadFileAsync` — a request carries the owner's assertion, a background worker has none — and only the owner may generate; `SaveEditsAsync` reads the same way.
- ✓ Full-size download streams the original through the core and answers **404** when the file belongs to another account (a photo merely shared with the caller keeps its cached previews).
- ✓ Core-initiated indexing: new `IndexPhoto`/`GetIndexedFileNodeIds`/`RemoveDeletedPhotos` RPCs, `ModuleUserAssertionGrpcInterceptor` (assertion adoption for gRPC, the twin of the HTTP middleware), and `IPhotoIndexingClient` in the core so the media-library import still works — **without** an in-process callback.
- ✓ Removed rather than left broken: the `FileUploadedEvent` subscription (a sandboxed module never sees another module's events), the thumbnail queue/worker, and `PhotosSharedWithMeProvider` (in-process aggregation).

**Host, UI and decoupling**

- ✓ Sandboxed host: `module.json` topology, module-private DataProtection ring, `AddModuleUserAssertionAccessor()`, **no cookie scheme**, scoped `DOTNETCLOUD_MODULE_DB_CONNECTION_STRING`, erasure registration, static files, `/api/info` instead of mapping `/`.
- ✓ `PhotosControllerBase` resolves the user from `IModuleUserAssertionAccessor`; `PhotosExceptionFilter` answers **401** for a missing/expired assertion (never 500).
- ✓ Module-hosted UI: `wwwroot/index.html` + `assets/photos-ui.{js,css}` (paged library, favourites, timeline, search, albums, viewer with non-destructive rotate/flip + save, download, remove, shared-with-me, help) and `wwwroot/widget/` (five most recent photos).
- ✓ Decoupled: project references (Core.Server, UI.Web, CLI), `DbContextSchemaProvider` entry, both UI registration services, `AddAdditionalAssemblies`, the in-core page/help/layout script and the widget project — all gone; the library is a plain class library.

**Verification**

- ✓ `dotnet build DotNetCloud.CI.slnf` clean; `Photos.Tests` **202 passed**; `Core.Server.Tests` **1673 passed / 2 skipped**; full CI run green apart from the two pre-existing `sqlcmd`-dependent backup integration tests.
- ✓ **Deep links into the frame** — the shell forwards its query to the app (`ModuleAppUrls.NormalizeFrameQuery`, plain `key=value` pairs only), so `/modules/dotnetcloud.photos?photoId=…` / `?album=…` open one item; search hits and the Home widget use it again.
- ✓ **Files "Shared with me → Photos" restored** — a `GetSharedWithMe` module RPC (assertion-scoped, titles resolved module-side) and a `PhotosSharedWithMeProvider` that talks gRPC through `IPhotosApiClient`.
- ✓ **Notifications owned by the module** — album-share fan-out (including teams via `ITeamDirectory`) happens in the module and deep-links into the app; the core's duplicate `AlbumSharedEvent` producer is deleted.
- ✓ **Least privilege** — `IUserDirectory`/`profile` dropped (never used); capabilities are `IAuditLogger`, `ISearchProvider`, `ITeamDirectory`, `IFileDirectory`, `INotificationService`, consent `files:read`/`notifications:send`.
- ✓ **Packaged + published to the catalogue** — `dotnetcloud.photos` 2.0.0 (linux-x64 + win-x64, 31,955,574 B, sha256 `e4a0bd35…`) signed `dotnetcloud-official-2026`; store `validate` green (7 packages), catalogue rebuilt/signed `store-2026` (5 packages / 7 versions), `verify-index` clean; the store tool's `KnownScopes` gained `profile` so it tracks the core catalogue.
- ✓ **Verified live (dev server, 2026-11-10)** — deploy 15/15 with assembly hashes; `/health/ready` **15/15**, `dotnetcloud.photos` `Running`/`Active`/`Bundled`/`Isolated`; adoption left the legacy `photos` schema **empty** and moved **107** photos into `dnc_dotnetcloud_photos_8ccb1097` (8 tables owned by the module principal, history = the five original ids, `USAGE` on its schema and **no `CREATE` on the database**); the host serves `/`, the JS/CSS, the widget and the bridge over its h2c socket; `/api/v1/photos` and `/api/v1/albums` answer **401** unauthenticated; `/apps/dotnetcloud.photos/` **401** and `/modules/dotnetcloud.photos` **302** → login.
- ✓ **Live on `modules.dotnetcloud.net` (2026-11-10)** — release `20261110-224903` is `current`; all seven advertised `downloadUrl`s answer **200 `application/octet-stream`**; the published Photos package downloaded back over HTTPS is byte-identical (31,955,574 B, sha256 `e4a0bd35…`) and `dotnetcloud-pack verify --key-file …official-2026` reports **OK**.
- ✓ **Collateral 404s found and fixed** — the deploy robocopy's the site box's _own_ store clone, which was missing the AI 2.0.0 and Bookmarks 1.2.0 bytes, so the first release advertised two packages that 404'd. Both were pushed up (per-file SHA-256) and the deploy re-run.
- ✓ **Verified in a real browser (2026-11-10)** — signed-in click-through of the framed app and the widget on Home. Five defects found and fixed:
  - ✓ **Images 401'd inside the frame.** Browser-built `<img>` requests carry neither the session cookie (opaque origin) nor the bridge's ticket header. New `bridge.mediaUrl(url)` (SDK) carries the ticket in the query string for browser-initiated subresources; every `src` in the app and widget goes through it, guarded by a test.
  - ✓ **Edit API could not bind requests** — no module host configured a string-enum converter, so `"operationType": "Rotate"` was a 400. New shared `AddModuleJsonOptions()` in `Core.Grpc`.
  - ✓ **Edit response serialised the EF entity** — the `Photo` navigation dragged every cached thumbnail in as base64 (27 MB for a tiny edit) and the proxy reset the stream. Now `PhotoEditRecordDto`, with a size/graph regression test.
  - ✓ **Parameter contract unified** on `value` (clockwise degrees / 0-1 flip), matching what the image pipeline actually applies.
  - ✓ **Consent refusal is actionable** — 403 `FILES_CONSENT_REQUIRED` → the app calls `bridge.requestConsent(["files:read"])` → the shell shows its permission band; previously a bare 500.
  - ✓ **Queued edits preview instantly** — CSS transform derived from the stored stack (optimistic, with a stale-response guard), cleared once "Save edits" bakes the pixels.
- ✓ **Edit flow completed (2026-11-12, verified live)** — `ApplyEditToImage` parses each operation's own parameters (so Crop applies and Sharpen/Blur honour `radius`); `SaveEditsAsync` re-renders on an empty stack and revert/undo call the new `RegeneratePreviewsAsync`; the UI exposes Brightness/Contrast/Saturation, Sharpen/Blur radius, drag-select Crop and **Revert all**; crop travels as normalized fractions so it no longer needs a recorded pixel size; frame tickets last 8 h. Live: 50% crop took the detail preview 1200×800 → 768×512 and Revert all restored it; Photos 225/225, Core.Server 1716 passed / 2 skipped.
- ✓ **Modules frame handshake fixed (2026-11-12)** — the `dnc:ready` / `dnc:init` exchange was single-shot and the two posts crossed, so whichever side was late dropped the other's message and the shell showed "The app did not respond." Both sides now repeat until answered (host re-sends `dnc:init` every 400 ms, frame re-posts `dnc:ready` until it hears back) and the host adopts a re-rendered frame element. Guard test: `ModuleAppHostTicketStabilityTests.FrameHandshake_BothSidesRepeatUntilAnswered`.
- ☐ **Outstanding (by decision)** — approving a consent request still reloads the frame and drops in-progress UI state (needs a `dnc:consent-granted` message plus per-module retry).
- ☐ Commit the store repository.

---

## Recent Work — Track C: Music conversion withdrawn; two core capabilities kept (2026-11-09, `feature/third-party-modules`)

The Music conversion was completed, deployed and exercised live, then **reverted**: Music stays a
first-party module. The reason is architectural, not a defect — the module's value is the persistent
global playbar, the 10-band equalizer and the Butterchurn visualizer, and all three are **core-chrome
JavaScript** driven by an in-process module through JS interop. A sandboxed frame cannot reach them
(the bridge offers only title/notify/navigate/resize/consent, and the frame has no storage or cookie).
**Video is excluded for the same reason.** Details: `THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md` §7.

**Reverted**

- ✓ Module, host, widgets, UI, tests, `DbContextSchemaProvider` entry, both UI registration services, `AddAdditionalAssemblies`, CLI registration and the `Core.Server`/`UI.Web` project references restored to the committed first-party layout.
- ✓ Music tables moved back from the provisioned `dnc_dotnetcloud_music_*` schema to the core-managed `music` schema (`scripts/move-music-schema-back.sh`), and the converted module's registry rows removed.
- ✓ `dotnetcloud.music` 2.0.0 / 2.0.1 withdrawn from the store: recorded in `yanked.json` (deprecation) and the bytes deleted from `packages/` and the live site; the catalogue no longer lists the package.

**Kept — both are module-agnostic and now available to every module**

- ✓ **Manifest-declared default settings.** Manifest v2 gained an optional `settings` block (bounded, unique keys, description cap, and **secret defaults rejected** — anything shipped in a package is public). `ModuleSettingDefaultsSeeder` writes a key only when it has no value, at install (`ModulePackageInstaller`) and at start-up reconciliation (`ProcessSupervisor`), so an administrator's edit always wins and a reinstall never resets a module.
- ✓ **Capability decisions with Grant/Reject.** `ModuleCapabilityGrant` carries `Status` (`Pending`/`Granted`/`Rejected`) plus `RejectedAtUtc`/`RejectedByUserId` (migration on both providers; existing rows default to `Granted`). Enforcement allows only `Granted`; reconciliation records bundled capabilities as granted and **store-tier ones as pending** and never resurrects a rejection; revoking records a rejection instead of deleting the row. The module page lists every gated capability the manifest requests, with its decision and **Grant**/**Reject** buttons; `POST …/capabilities/{capability}/reject` is audited.
- ✓ **Plane fixes found while converting it:** `ModuleUiRegistry` is thread-safe (two hosted services wrote it concurrently, which silently dropped every iframe module's nav item), the consent permission bar is an inline top band named after the module, `MaterialSvgIcons` gained `shield`, and `ModuleAppProxy` exempts media/archive responses from the 32 MiB UI cap.

---

## Recent Work — Track C: the sandboxed module UI plane, verified live (2026-11-08, `feature/third-party-modules`)

Opening the converted modules for the first time found that **no sandboxed module UI could load at
all**: the shell framed a document that then 401'd on its own CSS/JS. Four independent defects plus
four deployment defects had to be fixed before the file-brokering flow could be exercised.

**The frame cannot use the session cookie**

- ✓ A frame with `sandbox` and no `allow-same-origin` has an **opaque origin**, so the browser classifies its subresource and `fetch` requests as cross-site and withholds the `SameSite=Lax` identity cookie. Only the initial document navigation carried it. Assumption recorded in `ModuleAppProxy` ("the request is same-site, so that cookie travels") was wrong.
- ✓ New `IModuleFrameTickets` / `ModuleFrameTicketService`: a short-lived (15 min) ticket bound to user **and** module, protected with the core key ring. `ModuleAppHost` and `ModuleWidgetFrame` append `?dncTicket=`, the SDK bridge copies it into the `dnc-frame-ticket` header on the module's own API calls and strips it from the address bar, and the proxy adopts it (header or query) as the request principal.
- ✓ The frame's static assets (`.css`, `.js`, fonts, images — an explicit allow-list) are forwarded **anonymously**; the module's own API still requires the ticket or a cookie.
- ✓ The ticket is stripped from the outgoing query and from forwarded headers; an undeclared/expired/mismatched ticket is refused.

**Three more plane defects**

- ✓ The global `UseCors` middleware answered the frame's preflights with 204 and no CORS headers, so the proxy's own preflight branch was unreachable — `app.UseWhen(!/apps, UseCors)` now leaves the module plane to the proxy.
- ✓ `TransformResponseAsync` applied the response policy **after** the base transform copied the headers, so `Access-Control-Allow-Origin` never reached the browser (module answered 200, UI said "Could not reach the module").
- ✓ The host only sent `dnc:init` from the iframe `load` event; a fast module host finished loading before the listener existed, so the handshake never completed ("Starting …" forever). It now also sends init immediately after mounting.

**Deployment defects found by the same run**

- ✓ Module hosts did not ship `manifest.json`, so the supervisor fell back to a v1 default manifest, withheld the module directories and the host died writing its DataProtection ring under the read-only `/opt` tree. Fixed in the three Host `.csproj` files plus a deploy-time guard (v2 manifests only).
- ✓ Adoption skipped a just-converted module because it trusted the persisted `InstalledModule.DataStoreMode` (stale until the supervisor's later upsert); the deployed manifest is now authoritative.
- ✓ Module self-migration replayed `InitialCreate` against an adopted schema whose history was empty (`42P07 relation … already exists`); the core's baseline recovery moved to `ModuleSchemaInitializer` and is shared by the core provider and every module host.
- ✓ The registry upsert silently dropped every write because `CoreDbContext` is `NoTracking`; `ModuleRegistryReconciler` now loads with `AsTracking()` and reports real versions/data-store modes.
- ✓ The consent banner had **no approve action**: new `POST /api/v1/core/account/consents/{moduleId}` (validates the request against the module's declared scopes) and an Approve button.
- ✓ Bookmarks' `markView()` indexed `el["nav-all"]` while the map is camelCase, throwing on every view change and aborting the module's `start()` before its first API call.

**Verification (live, browser)**

- ✓ Consent prompt → Approve → browse → attach `Test2.txt` to a compose form; the stored blob, the source download and the attachment `contentHash` all agree (`sha256 e712bd15…`, 31 bytes). Save-back created a new file version (3 → 4) with identical content.
- ✓ Denials: no consent and revoke both give `403 FILES_CONSENT_REQUIRED`; killing the Files host gives 22 consecutive `503 FILES_UNAVAILABLE` and recovery once the supervisor restarts it.
- ✓ Media scan (the assertion-principal path): Photos 101/101 skipped/0 failed, Music 33/33/0 failed.
- ✓ Store: `dotnetcloud.email` **1.2.0** packed (38,453,392 bytes, sha256 `f5b8421a545027e4…`), signed `dotnetcloud-official-2026`, indexed and catalogue-signed `store-2026`, verified, published to `https://modules.dotnetcloud.net` (served hashes match) and listed in the core's admin store view.
- ✓ The publication exposed a store bug: the builder emitted `trustTier: "official"` without `publisher.official`, which the core rejects for the **whole** index. Fixed in `DotNetCloud.ModuleStore` (model, builder, validator, both schemas, 2 tests).
- ✓ Tests: Core.Server 1624 (2 skipped), Core.Data 193, SDK 37, Bookmarks 24, Email 36, Example 81, store tooling 50; CI solution 0 warnings.
- ☐ Install the published `1.2.0` package over a bundled deploy on a fresh test server; republish Bookmarks as 1.2.0.

---

## Recent Work — Track C: the user's files as a core capability (2026-11-08, `feature/third-party-modules`)

A sandboxed module needed the user's real files (attach a document to an email, save an attachment back
into the drive). The old code used the in-process `IFileDirectory` and dialled the Files module's
socket, neither of which a sandboxed host may do — so the capability was made real instead of the
feature staying deleted.

**Core (module API)**

- ✓ `module_api.proto` gains `ListFiles` (unary), `DownloadFile` (server-streaming) and `UploadFile` (client-streaming), each mapping to a capability in `CapabilityCatalog` (`ListFiles`/`DownloadFile` → `IFileDirectory`, `UploadFile` → `IFileWriter`).
- ✓ Both capabilities are **Restricted** (explicit grant) and mapped in `ModuleCapabilityScopes` to `files:read` / `files:write`, so a module that only exports can be granted read-only access.
- ✓ `ModuleFileAccessService` brokers to the Files module through `IFilesApiClient`, enforces the per-user consent scope (`MODULE_CONSENT_REQUIRED` + `consent-scopes` trailer), refuses module-scope calls (`UNAUTHENTICATED`), sanitizes the target file name to one path segment, caps a save at 100 MiB and a listing at 500 entries per page.
- ✓ REST facade parity: `GET /internal/moduleapi/v1/files`, `GET …/files/{nodeId}/content` (streams the body) and `POST …/files` (body is the content), evaluated by the same interceptors as the gRPC surface.
- ✓ The supervisor now exports `DOTNETCLOUD_CORE_REST_ENDPOINT` (single constant in `ModuleIdentityMetadata`, consumed by the SDK) so a language-agnostic backend can use the facade.
- ✓ `ModuleUserAssertionMiddleware` adopts a verified assertion as `HttpContext.User` — the missing link that lets the **Files** host's existing permission checks authorize a core-originated call without trusting a payload identity.
- ✓ Adversarial cases covered: another user's attachment (`Forbidden`), a consent-less module (`403` + scopes), a module-scope file call (`401`), and an upload stream whose first message is a chunk (`400`).

**Files module**

- ✓ `DownloadFile` implemented for real via `IDownloadService` (it previously streamed empty placeholders): whole-file and chunked storage both work, historic version numbers are rejected rather than silently answered with the latest content.
- ✓ `IFilesApiClient` gained `ListChildrenAsync`, `OpenReadAsync` (spooled stream) and `UploadFileAsync` (4 MiB chunk manifest → initiate → missing chunks → complete); every call carries a core-minted assertion for the acting user.
- ✓ Follow-up (2026-12-02): `IFileWriter` gained `DeleteAsync` (moves the node to the user's Files trash — recoverable) and `CreateFolderAsync`; `IFilesApiClient` gained `DeleteNodeAsync`/`CreateFolderAsync`; `module_api.proto` gained `DeleteFile`/`CreateFolder`; `DeleteNodeResponse.found` separates "already gone" from "refused"; REST facade gained `DELETE /files/{nodeId}` and `POST /files/folders`.

**SDK**

- ✓ `IDncModuleApi` gained `ListFilesAsync`, `DownloadFileAsync` and `UploadFileAsync`, implemented over gRPC (streaming), over the REST facade, and in the in-memory test double.
- ✓ Follow-up (2026-12-02): `IDncModuleApi` gained `GetTeamsForUserAsync`/`GetTeamAsync` (gRPC empty target = acting user; REST `GET /me/teams` and `GET /teams/{id}`) and `DeleteFileAsync`/`CreateFolderAsync`, implemented by all three clients including `InMemoryDncModuleApi`.
- ✓ Follow-up (2026-12-02): the team RPCs require `profile` consent, but `ModuleCapabilityScopes` (F18) was deliberately **not** extended for `ITeamDirectory`/`IOrganizationDirectory` — that would reject every already-published package declaring the team capability with other scopes (Photos has `ITeamDirectory` + `files:read`/`notifications:send`), so the requirement stays a runtime consent check; the store's `STORE_POLICY.md` §4 catalogue now lists `profile` (it was already in `StorePolicy.KnownScopes` and `declarations.json`).

**Email module**

- ✓ `GET /api/v1/email/files`, `POST /api/v1/email/attachments/from-file` and `POST /api/v1/email/attachments/{id}/save-to-files`; the attachment whitelist and 25 MB limit apply to files copied out of the drive as well (`IFileValidationService` gained a name+size overload).
- ✓ Manifest `1.2.0` declares `IFileDirectory` + `IFileWriter` and the `files:read`/`files:write` scopes.
- ✓ The UI gained a file browser (`<dialog>`) in compose (Attach → Browse files) and a “save to your files” action on every message attachment, with a consent prompt when the scope is missing.
- ✓ The direct module→module `FilesService` client (`FilesGrpc:Address`, `AttachFromFilesModule`) is deleted together with its RPC and client method — the forbidden pattern is gone, not deprecated.
- ✓ `ModuleBoundaryTests` guards it: a migrated module host may not import another module's host protos, and no host may reference another host's project.

**Verification**

- ✓ CI solution build 0 warnings; `Core.Server.Tests` 1590 (2 skipped), `Email` 62, `Files` 1012, `SDK` 37, plus the rest of the CI suite green. The two `Integration.Tests` backup failures are environmental (`sqlcmd` is not installed on this host).
- ☐ Live end-to-end (core + Files + Email over a deployed instance) with a real consent grant, and publishing `1.2.0` to the store.

---

Third Track C module of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`, and the first with a
long-lived credential store, an external consent flow (Gmail OAuth) and a large UI surface.

**Data plane**

- ✓ `EmailDbContext` and both provider migration sets are schema-neutral (no `HasDefaultSchema`, no `EnsureSchema`, no `schema:`/`principalSchema:` arguments), so unqualified DDL lands in the schema the core provisioned.
- ✓ Repaired a latent model/snapshot drift: the JSON payload columns were declared `jsonb` in the snapshot but produced `text` by the model, so the module's first insert would have failed on PostgreSQL. They are now mapped explicitly (`HasColumnType("jsonb")`, swapped for `nvarchar(max)` for SQL Server by `FixColumnTypesForSqlServer`), and `EmailDbContextModelTests` guards both the snapshot match and schema-neutrality on both providers.
- ✓ `EmailDbInitializer` applies the module's own migrations (`MigrateAsync`) with retry, then continues in degraded mode.
- ✓ `EmailUserErasureHandler` deletes the user's accounts, mailboxes, threads, messages, attachments (including their blobs) and rules, in dependency order and with `IgnoreQueryFilters`.
- ✓ Sandboxed host: `module.json` topology, module-private DataProtection ring, scoped connection string, attachments under `DOTNETCLOUD_MODULE_DATA_DIR`, no cookie scheme.

**Manifest**

- ✓ v2 with publisher, `dataStore: "isolated"`, `handlesUserErasure: true`, capabilities narrowed to `IAuditLogger` + `ISearchProvider`, consent scopes `mail:read`/`mail:write`, `ui` block (iframe, entry `/`, Material icon `mail`) and `ui.widget.path`. Version `1.1.0`.
- ✓ The old manifest declared five capabilities the code never used and named events that did not exist (`EmailReceivedEvent`); the shipped list now matches the event types and the host's actual capability use.

**UI plane**

- ✓ `wwwroot/index.html` + `assets/email-ui.{js,css}`: accounts (IMAP/SMTP and Gmail), folders, thread list, thread detail with bodies, compose with uploads, a full rules editor (condition groups + actions), sync, delete-account confirmation (a `<dialog>` modal), and in-frame help.
- ✓ Message HTML renders inside a nested `sandbox=""` frame (`srcdoc`) — injected handlers cannot run in the module's origin; attachments and the Gmail consent page open through `dnc:openExternal`.
- ✓ `wwwroot/widget/`: Home-page card with the five most recent inbox threads, widget-role height reporting and a `?threadId=` deep link back into the app.
- ✓ Gmail OAuth reworked for the plane: DataProtection-signed `state` bound to the asserted user (no cookie — the proxy strips `Set-Cookie`), redirect targets under `/apps/dotnetcloud.email/`, and `{configured:false}` instead of a 500 when unconfigured.

**Plane fixes (core, not module)**

- ✓ `allow-modals` added to `ModuleAppHost` and `ModuleWidgetFrame` — confirmation dialogs were impossible before; docs and the SDK bridge comment updated.
- ✓ The proxy now answers a CORS preflight **before** its authentication gate and adds `Access-Control-Allow-Origin: null` + `Access-Control-Allow-Credentials: true` to every proxied response. Without this an opaque-origin frame cannot call its own module API at all. Example and Bookmarks UIs switched to `credentials: 'include'`.

**Decoupling**

- ✓ `Core.Server` drops the library/Data/Data.SqlServer/Widget references (the gRPC clients keep using the proto), `UI.Web` drops the library, the CLI drops the migration assembly, and the `EmailDbContext` registration, HTTP client, descriptor entries (`ModuleUiRegistrationHostedService`, `WidgetUiRegistrationHostedService`), `AddAdditionalAssemblies` entry and `DbContextSchemaProvider` mapping are gone.
- ✓ The module `UI/` and `Widget/` projects and the `/apps/email` shell + help pages are deleted; the library is a plain class library; `EmailGrpcApiClient` no longer depends on module models.
- ✓ Two Files-module integration endpoints (`attach-from-files`, `detach`) removed with the `IFileDirectory` capability they depended on — they could never work from a sandboxed host. **Superseded 2026-11-08:** both directions are back through the core-brokered `IFileDirectory`/`IFileWriter` RPCs (see the section above); the direct Files client stays deleted.

**Defect found and fixed**

- ✓ An unauthenticated call answered 500 rather than 401 (no filter translated `UnauthorizedAccessException`). Added `EmailExceptionFilter` + `[ResponseCache(NoStore = true)]` on the controller base.
- ✓ **Legacy redirect (fixed 2026-11-12)** — three Gmail OAuth error branches still redirected to the deleted `/apps/email` shell page, so a failed token exchange landed on a 404; they now use the same `ModuleUrl()` helper as the other branches (`/apps/dotnetcloud.email/?gmail=…`).

**Verification**

- ✓ `DotNetCloud.Modules.Email.Tests` 53 passed (9 asset, 4 filter, 3 model/snapshot, plus the existing service tests); `DotNetCloud.Core.Server.Tests` 1570 passed / 2 skipped; Bookmarks 37, Example 81, SDK 33; CI solution build 0 warnings.
- ✓ Published-host smoke test: `/`, `/widget/index.html`, `/assets/email-ui.{js,css}`, `/widget/widget.js`, `/dncModuleBridge.js` → 200 with correct content types; `/api/v1/email/accounts` → 401 with the standard envelope and `Cache-Control: no-store,no-cache`; `/api/v1/email/gmail/oauth/status` → 200 `{configured:false}`.
- ☐ Iframe rendering through the live core proxy + bridge handshake (needs a deployed server), and publishing `1.2.0` to the store.

---

## Recent Work — Track C dogfood: Bookmarks module UI plane (2026-11-08, `feature/third-party-modules`)

Second Track C module of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`. Bookmarks already owned
its data store; this slice moves its UI out of the core.

**Module-hosted UI (phase A5 plane)**

- ✓ `wwwroot/index.html` + `assets/bookmarks-ui.{js,css}` served by the module's own host: sidebar (views, folders, tools), grid/list, search, detail with preview fetch, bookmark/folder forms, import, export and in-frame help; every asset and API reference relative.
- ✓ The page uses the module's existing REST API (`api/v1/bookmarks…`) — no new endpoints, and the acting user still comes from the verified `dnc-user-assertion`. DOM is built with `textContent`/`createElement` only.
- ✓ Export opens `api/v1/bookmarks/export` in a core-controlled tab via `dncModuleBridge.openExternal` (a sandboxed frame cannot download; the top-level navigation carries the cookie the proxy needs).
- ✓ **New `ui.widget.path` manifest key** (core + SDK models and validation): the module contributes a sandboxed Home-page card, `wwwroot/widget/index.html` listing the five most recent bookmarks with widget-role height reporting. `ModuleAppRegistrationHostedService` registers it and unregisters it when the block is removed.
- ✓ Manifest v2 declares `ui` (`iframe`, entry `/`, Material icon `bookmark`) and `ui.widget`; version bumped to `1.2.0` everywhere.

**Decoupling**

- ✓ `Core.Server` drops the module's library/Data/Data.SqlServer/Widget project references (the gRPC search client keeps using the proto); `UI.Web` and the CLI drop their references.
- ✓ Removed from `ModuleUiRegistrationHostedService`, `WidgetUiRegistrationHostedService` and `AddAdditionalAssemblies`; the module's `UI/` and `Widget/` projects, the `/apps/bookmarks` shell page and `BookmarksHelp.razor` are deleted.
- ✓ The module library is a plain `Microsoft.NET.Sdk` class library — no Razor SDK, no ASP.NET Core framework reference, no `DotNetCloud.UI.Shared`.

**Defect found and fixed**

- ✓ An unauthenticated API call answered **500** instead of 401: `GetAuthenticatedCaller()` throws `UnauthorizedAccessException`, and no action translated it. Added `BookmarksExceptionFilter` (401/404/403/400 mapping, unexpected exceptions left to the host) plus `[ResponseCache(NoStore = true)]` on the controller base.

**Verification**

- ✓ `DotNetCloud.Modules.Bookmarks.Tests` 37 passed (6 asset tests, 3 filter tests); `DotNetCloud.Modules.Sdk.Tests` 33; `DotNetCloud.Core.Server.Tests` 1563 passed / 2 skipped; `DotNetCloud.CLI.Tests` 240; CI solution build 0 warnings.
- ✓ Published-host smoke test: `/`, `/widget/index.html`, `/assets/bookmarks-ui.{js,css}`, `/widget/widget.js` → 200; `/api/v1/bookmarks` → 401 with the standard envelope and `Cache-Control: no-store`.
- ☐ Iframe rendering through the live core proxy + bridge handshake (needs a deployed server).

---

## Recent Work — Track C dogfood: Example module UI plane (2026-11-08, `feature/third-party-modules`)

First Track C module of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`. The Example module already
ran sandboxed with an isolated data store; this slice completes its dogfooding contract.

**Module-hosted UI (phase A5 plane)**

- ✓ `wwwroot/index.html` + `assets/example-ui.{js,css}` served by the module's own host (`UseDefaultFiles`/`UseStaticFiles`); the core frames `/apps/dotnetcloud.example/` and proxies it.
- ✓ All asset and API references are relative — the proxy strips `/apps/<moduleId>`, so an absolute path would leave the module.
- ✓ `dncModuleBridge.js` copied from the SDK at build time (one copy of the protocol; no npm, no bundler).
- ✓ JSON API `GET/POST /api/notes`, `DELETE /api/notes/{id}` behind `ExampleNotesService`; the owner is the verified `dnc-user-assertion` user (never the payload), another user's note answers 404, responses are `no-store`, audit goes through `IDncModuleApi`.

**Manifest and consent**

- ✓ Manifest v2 declares `ui` (`iframe`, entry `/`, Material icon `note`) and `userConsentScopes: ["notifications:send"]` — the F18 capability→scope rule holds for `INotificationService`.
- ✓ Least privilege: `IStorageProvider` (and its `files:read` scope) removed — the module never touched file storage, and store review requires a justification per capability. Note creation now really sends a notification, exercising the capability and the consent gate.
- ✓ Version bumped to `1.1.0` (code manifest, packaged manifest and the host's version probe agree).

**Decoupling**

- ✓ `DotNetCloud.UI.Web` no longer references the Example module; `ExampleHelp.razor` and the module's in-core Blazor components are deleted.
- ✓ The module library is a plain `Microsoft.NET.Sdk` class library — no `DotNetCloud.UI.Shared`, no ASP.NET Core framework reference.

**Verification**

- ✓ `DotNetCloud.Modules.Example.Tests` 81 passed (10 new notes-service tests, 6 new asset tests, new manifest UI/consent assertions).
- ✓ `ShippedExampleModuleManifestTests` in `Core.Server.Tests` loads the packaged manifest through the real v2 loader (4 passed).
- ✓ Published-host smoke test: `/` → 200 `text/html`, bridge and script → 200, `/api/info` → 200, `/api/notes` → 401 (no assertion and forged assertion).
- ☐ Iframe rendering through the live core proxy + bridge handshake (needs a deployed server).

---

## Recent Work — Module store trust program (2026-11-08, `feature/third-party-modules`)

Phase B5 of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`, implemented across this repository and
`DotNetCloud.ModuleStore`.

**Trust tiers**

- ✓ Store derives the tier from the publisher registry (`official` flag → `official`, `verified` → `verified-publisher`, registered key only → `community`) and writes `trustTier` into every signed catalogue version.
- ✓ `verify-index` recomputes the tier and fails on a contradiction (a re-signed hand edit cannot promote itself).
- ✓ Core carries the tier through the store client → review DTO → install result → `install-receipt.json`; `unverified` is derived locally, never published.
- ✓ Admin store list (**Trust** column), review panel (badge + community warning), CLI review output and the store site badge the tier.
- ✓ Tests: derivation matrix, contradiction, registry `official`-without-`verified`, known/unknown wire values, previous-key acceptance, revoked-key refusal, local-feed tier, receipt tier.

**Key management and provenance**

- ✓ `DotNetCloud.ModuleStore/docs/KEY_MANAGEMENT.md` — generation, secret storage, offline backup, current+previous pinning, rotation and compromise response.
- ✓ Publisher agreement codifies key custody, rotation overlap and build attestations; submission guide documents `actions/attest-build-provenance` + `gh attestation verify` (required for official, recommended otherwise).
- ✓ Review checklist requires erasure **test evidence**, network/telemetry declaration, licence and provenance.

**Takedown and revocation**

- ✓ Store runbook §7 (yank → coordinate → remove → advise → record) cross-linked with `docs/security/VULNERABILITY_DISCLOSURE.md`, which now lists store packages in scope and owns triage/advisory.
- ✓ The catalogue builder refuses to drop a published version that has no `yanked.json` record, so a takedown cannot be a silent directory delete.

**Open follow-ups**

- ✓ Automatic in-product warning for an installed copy of a security-yanked version — implemented: `yankedSeverity` in the catalogue, `/admin/store` withdrawal card with **Review upgrade**, `dotnetcloud module list` warnings and `GET admin/modules/store/revocations`.
- ✓ `www.dotnetcloud.net` store page is live; the B4 pre-launch gate is **resolved as "no gate" (2026-11-09, D7)** — the store is public by design, with review + signatures + trust tiers as the controls (tracked in the store plan).

---

## Recent Fix — Calendar event times rendered in UTC (2026-11-05, `fix/calendar-event-times`)

> Reported live: the TUE 3 cell read **5:00 PM** for an event whose _Edit Event_ dialog showed **11:00 AM** (CST).

- ✓ **Root cause** — `BrowserTimeProvider.EnsureInitializedAsync` invoked the JS identifier `Intl.DateTimeFormat().resolvedOptions().timeZone`. Blazor resolves identifiers as **dotted property paths only** (verified in the served `blazor.web.js`: `findObjectMember` splits on `.`), so `"DateTimeFormat()" in Intl` is false, the call throws `Could not find …`, and the `catch` latched onto **UTC** — every `ToLocal`/`FormatTime` became a no-op. 11:00 AM CST is stored as 17:00 UTC, so the badge printed **5:00 PM**, while the editor used `DateTime.ToLocalTime()` (server = `America/Chicago`) and printed 11:00 AM. Regression introduced by #207, which switched the badges from `ToLocalTime()` to `BrowserTimeProvider`.
- ✓ **Fix** — `BrowserTimeProvider` now calls the existing helper `dotnetcloud.getTimezone` (`wwwroot/js/timezone.js`, already used by Profile/Admin/Register), falls back to `TimeZoneInfo.Local` (browser zone in WASM, process zone under server-interactive rendering) instead of raw UTC, retries after a prerender failure, formats `DateTimeOffset` through the resolved zone (no more process-local `LocalDateTime`), and adds `ToUtc(...)` for wall-clock → UTC with a DST-gap guard.
- ✓ **Calendar consistency** — `CalendarPage` funnels every conversion through the provider: day/week cell grouping, `Today`/`CurrentLocalHour`, range query (`GetRange` → `ToUtc`), editor prefill (`ToLocal`), save (`ToUtc`) and the RRULE `UNTIL` timestamp. `_anchorDate` is now explicitly a viewer-local date.
- ✓ **Tests** — `BrowserTimeProviderTests` rewritten for the helper identifier, the local-zone fallbacks (throw / null / whitespace / unknown id) and new `ToUtc` cases (conversion, kind-agnostic input, `ToLocal` round-trip, spring-forward gap, pre-init behaviour), plus `DateTimeOffset` formatting through the browser zone. UI.Shared **242 pass**; `DotNetCloud.CI.slnf` build 0 errors; all other unit suites green (only the 2 pre-existing `BackupEndpointTests` integration failures remain — missing `sqlcmd` in this environment).
- ✓ **Deployed + verified (mint22)** — `deploy.sh --force --verify` 15/15 targets, all assembly hashes verified, `/health` 200; the deployed `DotNetCloud.UI.Shared.dll` contains `dotnetcloud.getTimezone` and no `Intl.DateTimeFormat`; the user confirmed the cell now reads **11:00 AM**.

## Security follow-ups — HLS regression test + background-work refactors (2026-10-25, `fix/security-followups`)

> Closes the last unproven P0 finding from batch 1 and implements the two background-work refactors that batch deferred. Deployed and verified on mint22 (15/15 targets, `/health/ready` 14/14).

- ✓ **Video HLS entitlement regression test** — new `VideoControllerHlsAuthorizationTests` (7 cases) is the first controller harness in `Video.Tests`: foreign stream token, foreign session cookie and the catch-all segment fallback all return 404 _without touching the HLS job_; a token minted for a different video returns 403; owner token/cookie still serve. Mutation-checked against the unfixed controller (the three non-owner cases fail, returning `PhysicalFileResult`)
- ✓ **Notify-class jobs moved into the core** — `PublishEvent` is no longer a logged no-op: `ModuleEventInbox` whitelists the module-publishable event types, derives the caller from the authenticated module (never from the payload), stamps `SourceModuleId` with the verified module id, caps the payload at 64 KiB and rejects user-scoped callers. New `IPlatformEventPublisher` (Core) + `PlatformEventPublisher` over the core capability RPC
- ✓ **Calendar reminders** — `ReminderDispatchService` raises `ReminderTriggeredEvent` through the publisher; the fabricated `new CallerContext(Guid.Empty, [], CallerType.System)` is gone, along with `CalendarReminderTriggeredEvent`, `CalendarReminderEventHandler`, `CalendarReminderEventSubscriber` and the unconsumed `CalendarReminder` SignalR broadcast. The core's `NotificationProducer` now words the body from the remaining time ("Starts in 15 minutes" / "Starting now"), matching the Android client's local alarms
- ✓ **Files share expiry** — `ShareExpiryNotificationService` raises `ShareExpiringEvent` through the publisher instead of the module-local bus with `CreateSystemContext()`; a share is only marked notified once the core accepts the event, so a failure retries instead of being dropped. The sweep is registered by the **Files host alone** (`AddShareExpiryNotifications`) — Photos/Music/Video reuse `AddFilesServices` and were silently mounting a second copy
- ✓ **Email sync is core-driven** — the module's self-scheduling `EmailSyncBackgroundService` is replaced by `EmailSyncService` (no timer, owner predicate on every sync). New `ListSyncCandidates` RPC reports which accounts are due; `TriggerSync` now **requires** a core-signed user assertion, refuses a payload that names a different user, and syncs only the asserted user's account. Core-side `EmailSyncScheduler` lists candidates, confirms each owner against the identity store, mints a ≤60 s ECDSA assertion (`op = email.sync`) and invokes the module over `IModuleGrpcChannelProvider`. IMAP/SMTP/Gmail logic untouched
- ✓ **Manual sync ownership (closes `email.sync.account-idor-missing-ownership-check`)** — `EmailController.SyncAccount` passes the authenticated caller and returns 404 for an account the caller does not own
- ✓ **Contacts 503 (found live during verification)** — `ContactsGrpcApiClient` is registered scoped and disposed the manager-owned channel, so the first scope to end (a closed Blazor circuit — opening the Contacts page was enough) killed the contacts channel process-wide: every later call _and_ the supervisor's health probe failed with `ObjectDisposedException: GrpcChannel` and the page returned 503 until restart. `Dispose()` is now a documented no-op; `ContactsGrpcApiClientTests` pins it (mutation-checked key: restoring the old body reproduces the production stack). Same bug class as the three Files clients fixed in batch 1
- ✓ **Dead unauthenticated channel factories deleted** — `AdminController` and `AdminSystemController` each carried an unreferenced `CreateGrpcChannel(endpoint)`; both already use `IModuleGrpcChannelProvider`. Removed so the raw-channel path cannot be wired up later
- ✓ Tests — 7 (Video HLS) + 9 (`ModuleEventInboxTests`) + 7 (`EmailSyncSchedulerTests`) + 5 (`EmailGrpcServiceSyncTests`) + 5 (`EmailSyncServiceTests`) new, plus the reminder wording and publish-failure cases and the rewritten Calendar/Files service tests
- ✓ Live verification (mint22) — `ListSyncCandidates` reached the Email host over the authenticated channel (200); a seeded due reminder published via `PublishEvent`, appeared on the core event bus and produced a `Type=Reminder` notification; share-expiry cycles run in `dotnetcloud.files` only
- ☐ **Reminder delivery method** — `ReminderTriggeredEvent` carries no `ReminderMethod`, so an "email only" reminder still raises an in-app notification (see "Notification Routing" below)

---

## Code Standard — Blazor code & style separation (2026-10-24, `fix/blazor-code-standards`)

> A `.razor` file holds markup and Razor directives only. C# lives in `Component.razor.cs`, component CSS in `Component.razor.css`. Static inline `style="…"` is forbidden.

- ✓ Rule added to `.github/copilot-instructions.md`, `CLAUDE.md`, `CONTRIBUTING.md`
- ✓ Baseline audit + phased enforcement plan: `docs/BLAZOR_CODE_STANDARDS_PLAN.md`
- ✓ Phase 0 — Client scoped-CSS delivery fixed in `App.razor`; `scripts/check-blazor-standards.sh` + 130-entry allowlist; blocking CI step in `build-test.yml` (verified: baseline green, injected `@code` fails)
- ✓ Phase 1 — all 8 inline `<style>` blocks (≈1 099 CSS lines) → `.razor.css`; `DocumentEditor`'s overlay rule moved to `FileBrowser.razor.css` (its real owner); `::deep` used for the `MaterialIcon` descendant in `UserDndToggle`; both module + UI.Web scoped bundles verified
- ✓ Phase 2 — all 67 small `@code` components (< 50 lines) → `.razor.cs`; allowlist 126 → 59; CI solution build 0 warnings/0 errors and every touched test project green (UI.Shared, Bookmarks, Calendar, Contacts, Notes, Email, Example, Tracks, Files, Core.Server)
- ✓ Phase 3 — 40 medium `@code` components (50–199 lines) → `.razor.cs`
- ✓ Phase 4 — 19 large `@code` components (≥ 200 lines) → `.razor.cs`; `WorkItemListView` (existing code-behind) merged by hand; **0 `@code` blocks left in any `.razor`**, allowlist file deleted
- ✓ Inert CSS repaired — 100 dead `:global(...)` dark-mode selectors in 21 `.razor.css` files converted to working `.dark-mode` ancestor selectors (Blazor scopes only the last compound; verified in the emitted bundles), and 4 `.material-icon` descendant rules gained `::deep`
- ✓ Phase 5 — 113 multi-declaration inline `style=` attributes across 20 files → classes (14 new `.razor.css` sidecars); rule refined so a **single** declaration stays inline; the gate now fails on 2+ declarations (178 single/dynamic attributes explicitly allowed)

---

## Recent Work — Documentation index for the `docs` folder (2026-11-13, `fix/several-things`)

- ✓ New [`docs/README.md`](README.md) indexes **all 222 documents** in this folder: start-here table, architecture, modules, API, administration, user guides, clients, development, security/compliance, distribution, and every implementation plan grouped by theme (foundation/phases, platform, files & sharing, media, Tracks, chat/notifications, PIM, Android, SyncTray, admin UI, search/AI, code quality).
- ✓ Conventions section documents the ✓/☐ checklist format, the plan-vs-reference split, the evidence standard for closing a plan, and the no-private-topology rule for committed documents.
- ✓ Completeness verified mechanically: every `*.md` under `docs/` is linked (only the index itself is unlinked) and every relative link resolves on disk (`broken=0`).
- ✓ The project [`README.md`](../README.md) Quick Start now points at the index.
- ✓ Committed, pushed and deployed — `fix/several-things` (`deploy.sh --force --verify`: 15/15 targets)

---

## Recent Feature — Notes: Print button (note content only, formatted) (2026-11-13, `fix/several-things`)

> Requested: a Print button that prints only the note content, with the content formatted.

- ✓ **Print** button in the note detail action bar (`<MaterialIcon Icon="print" />`, tooltip "Print this note — title and formatted content only"). It is shown to readers as well as editors, because printing never mutates the note.
- ✓ `NotePrintDocument.Create(note, renderer)` builds the payload: Markdown goes through the sanitizing `IMarkdownRenderer`; `NoteContentFormat.PlainText` notes are HTML-encoded into `.print-plaintext` (print CSS keeps the line breaks); a blank title falls back to `Note`; a null renderer throws.
- ✓ `dom-helpers.js` gains `printHtml(html, title)` — writes a standalone document (note title + print typography for headings, lists, blockquotes, code, tables and images) into a hidden iframe and calls `window.print()`. Only the note reaches the printer, the app page is never reprinted, and the frame is removed on `afterprint`. CSP-safe: no `eval`, inline `<style>` is allowed by `style-src 'unsafe-inline'`. Script tag bumped to `dom-helpers.js?v=20261113-01`.
- ✓ `print` icon path added to `MaterialSvgIcons` (the `EveryLiteralIconInRazor_ResolvesToPathData` gate covers the new usage).
- ✓ **Tests** — `NotePrintDocumentTests` (7: Markdown formatting, title trimming/fallback, empty content, plain-text escaping, `<script>` sanitization, null renderer); Notes **166**, UI.Shared **252** pass; Core.Server builds 0 warnings / 0 errors.
- ✓ **Deployed** — `deploy.sh --force --verify`: 15/15 targets, all assembly hashes verified, `dotnetcloud.notes` restarted, `/health/ready` Healthy.
- ☐ Browser check (note → Print → print preview shows title + formatted content only) awaiting user confirmation
- ✓ Committed and pushed — `fix/several-things`

---

## Recent Feature — Clear button for the play queue (2026-11-13, `fix/several-things`)

> Requested: the current playlist (the play queue) needs a one-click way to be cleared.

- ✓ `MusicPlaybackState.ClearQueue()` — empties `Queue`, resets `QueueIndex` to `-1`, clears `NowPlaying`, stops playback and resets the position; raises `OnChange` once and is a no-op (no event) when the queue is already empty.
- ✓ **Clear** button in the play-queue panel header of the global playbar (`<MaterialIcon Icon="delete_sweep" />`, tooltip states it removes every track and stops playback). The handler also closes the Save menu / per-item menu and calls `dotnetcloudMusicPlayer.stop`, so audio actually halts. The playbar hides itself afterwards because nothing is playing.
- ✓ Styles added in `app.css` (`.gmp-clear-queue`) and the stylesheet cache-buster bumped to `20261113-01`.
- ✓ **Tests** — `MusicPlaybackStateTests.ClearQueue_*` (4 cases); Music suite **458** pass; `DotNetCloud.CI.slnf` builds 0 warnings / 0 errors.
- ☐ Not deployed yet — needs `deploy.sh --force --verify` (the video media-cache fix is also still undeployed) so the button can be checked in the browser
- ✓ Committed and pushed — `fix/several-things`

---

## Recent Fix — Manually picked album art did not stick + video posters cached in the service's private temp dir (2026-11-13, `fix/several-things`)

> Reported live: fetch cover art manually, pick a result, and the cover appears briefly then reverts to the `♫` placeholder — the album keeps looking artless.

- ✓ **Root cause** — `MusicServiceRegistration` read `Files:Storage:RootPath` **at DI registration time** and fell back to `Path.GetTempPath()`. `Core.Server` sets that key _after_ `AddMusicUiServices`, and module hosts never receive it (`config.json` has no `Files:*` key), so the Blazor UI (which writes the chosen cover) and the music module host (which serves `GET /api/v1/music/albums/{id}/cover`) both cached art in `/tmp/.media-cache`. The systemd unit runs `PrivateTmp=true`, so every service restart wiped the cache; `GetCoverArtPathAsync` then read "hash stored, file missing" as "no art" and **cleared `HasCoverArt` + `CoverArtHash`**, permanently discarding the manual choice. Evidence: `/var/lib/dotnetcloud/storage/.media-cache/images` and `.album-art` were **empty** on an instance running for a day.
- ✓ **Fix — persistent cache root** — new `MediaCachePathResolver` (`DotNetCloud.Core.Storage`): `Files:Storage:MediaCachePath` → `{Files:Storage:RootPath}/.media-cache` → `{DOTNETCLOUD_DATA_DIR}/storage/.media-cache` → temp (dev only). `AddMusicServices`/`AddMusicUiServices` register `ContentAddressedStorage` through a **lazy factory** so the root is read on first use, after `Core.Server` propagates the key; `Music.Host/Program.cs` resolves `Files:Storage:RootPath` (`Files:StoragePath` → `DOTNETCLOUD_DATA_DIR/storage` → `/var/lib/dotnetcloud/storage`) before registering services; `LibraryScanService`'s `.album-art` uses the same resolver.
- ✓ **Fix — never destroy the record** — `GetCoverArtPathAsync` no longer clears `HasCoverArt`/`CoverArtHash` when the cached file is missing (warns instead); enrichment already re-fetches because it checks `!Exists(hash)`.
- ✓ **Fix — refresh and revalidate** — `MusicController.GetAlbumCover` sends `Cache-Control: no-cache` plus a content-hash `ETag`; `MusicPage.RefreshAlbumAfterArtChangeAsync` reloads the album the modal was opened for (`_fetchArtAlbumId`, previously only `_selectedAlbum`), replaces it in every list and bumps `_artRevision` so `?v=` busts a cached cover/404.
- ✓ **Tests** — new `MediaCachePathResolverTests` (7), `MusicPageFetchArtModalTests` (2) and `MusicAlbumServiceTests.GetCoverArtPath_CachedFileMissing_KeepsStoredCoverArtReference`; Music **454**, Video **227**, Core **613** pass, `DotNetCloud.CI.slnf` builds 0 warnings / 0 errors.
- ✓ **Video, same defect fixed** — `MediaCachePathResolver` now lives in `DotNetCloud.Core.Storage` (shared by core and modules). `VideoThumbnailService` (posters + `.video-screenshots`), `VideoEnrichmentService`, `VideoSeriesService` and `VideoIndexingCallback.ResetCollectionAsync` all resolve the persistent root, `Video.Host/Program.cs` propagates `Files:Storage:RootPath` before registering services, and the series-thumbnail `MapGet` uses the resolver. Latent bug fixed on the way: `VideoSeriesService.GetSeriesThumbnailAsync` searched `{root}/images/<prefix>/` (missing `.media-cache`) so a cached series poster was **never** found; it now resolves through the content-addressed store (`GetSeriesThumbnailAsync_PosterCached_ReturnsPosterBytes`).
- ✓ **Deployed (music half only)** — `sudo ./scripts/deploy.sh --force --verify`: 15/15 targets, all assembly hashes verified, `dotnetcloud.music` restarted with the new build, `/health/ready` Healthy.
- ✓ **Video half deployed** — later full deploy (same command) rebuilt 15/15 targets, restarted `dotnetcloud.video`, all assembly hashes verified, `/health/ready` Healthy.
- ✓ **Live proof of the persistent root** — `/var/lib/dotnetcloud/storage/.media-cache/images` (empty for the whole previous day) now holds three content-addressed cover files, all written after the fixed build went live; the old code wrote them under the service's private temp directory.
- ☐ Browser E2E (album → Fetch Art → pick result → reload page) awaiting user confirmation; albums whose flags were wiped by the old code need the cover re-applied once
- ✓ Committed and pushed — `6dec5cf7` on `fix/several-things`

---

## Recent Fix — Music playbar lost all controls and blew up the album art (2026-10-25, `fix/music-playbar`)

> Reported live: after the code/style-separation refactor (`56b80e9f`), the global playbar on `/apps/music` showed an oversized cover and **no** transport buttons, progress bar, or queue/EQ/volume controls.

- ✓ **Root cause** — the refactor turned the artwork's inline `style="width:100%;height:100%"` into `GlobalMusicPlaybar.razor.css`'s `.gmp-art { width:100%; height:100% }`, which targets the **wrapper**. CSS isolation rewrites it to `.gmp-art[b-luui2lq9op]` (specificity 0,2,0), beating the global `.gmp-art { width:52px; height:52px }` in `app.css` (0,1,0). The artwork grew to the whole grid column (326×331 px vs 52×52), the implicit grid row stretched to the art's height, and the vertically-centred middle column was pushed out of view — measured `controls.top = 744` in a 686 px viewport.
- ✓ **Fix** — the scoped rule now targets only the artwork (`.gmp-art img, .gmp-art svg { display:block; width:100%; height:100% }`) so the wrapper keeps its global 52 px sizing.
- ✓ **Verified** — failure and fix reproduced in the integrated browser against the real `app.css` plus the emitted isolation selectors: art 326×331 → 52×52, controls back inside the viewport with every button, timecode and the extras cluster visible. `dotnet build` (Release + Debug) 0 warnings / 0 errors; emitted bundle contains `.gmp-art img[b-luui2lq9op]` and the generated Razor code applies `b-luui2lq9op` to the `img`/`svg`.
- ✓ **Not a systemic defect** — the other 43 `.razor.css` sidecars added by the refactor only restate the inline declarations they replaced; no other scoped class overrides a global size rule.
- ✓ **All nine playbar controls now render through `MaterialIcon`** — the transport row still used raw glyphs (`⇄ ⏮ ▶ ⏭ ☰ 🔊 ✕ ★`) and the equalizer button carried a hand-written inline SVG (the words "repeat"/"EQ" seen in the local test harness were placeholder text in that harness, not the component). Now: `shuffle`, `skip_previous`, `play_arrow`/`pause`, `skip_next`, `repeat`/`repeat_one`, `queue_music`, `graphic_eq`, `volume_up`/`volume_down`/`volume_off`, `close`, `star`/`star_border`.
- ✓ **Icon paths added** — `shuffle`, `queue_music`, `graphic_eq`, `volume_down`, `star_border` were missing from `MaterialSvgIcons` (a missing name renders the raw name as text), so they were added; `.gmp-btn`/`.gmp-star` now centre the SVG via `inline-flex`; `app.css` cache-buster bumped to `?v=20261025-01`.
- ✓ **Regression test** — `MaterialSvgIconsTests.GetPath_IconUsedByMusicPlaybar_ReturnsPathData` covers all 15 playbar icon names; UI.Shared suite **215** pass.
- ✓ **Deployed** — `sudo ./scripts/deploy.sh --force --verify`: 15/15 targets, all assembly hashes verified; `DotNetCloud.UI.Shared.dll` / `DotNetCloud.UI.Web.dll` md5 match the build output; the deployed `app.css` carries the `inline-flex` button rule and the scoped bundle the corrected `.gmp-art img/svg` rule; live HTML references `app.css?v=20261025-01`; `/health/ready` **200 Healthy** (an initial 503 was the calendar host still warming up).
- ☐ Browser check of the playbar on `/apps/music` awaiting user confirmation
- ✓ Commit/push approved by the user (`fix/music-playbar`)

---

## Recent Fix — CSP blocked eval-based JS interop (music album download) (2026-10-24, `fix/music-downloads`)

> Reported live: clicking **Download** on an album in `/apps/music` did nothing. The server log at 23:02:15 held the only clue — `ERR Error downloading album … Microsoft.JSInterop.JSException: Evaluating a string as JavaScript violates the following Content Security Policy directive because 'unsafe-eval' is not an allowed source of script` — and **no** `/api/v1/music/albums/{id}/download` request ever reached the API.

- ✓ **Root cause** — `MusicPage.DownloadAlbumAsync` built the download anchor with `Js.InvokeVoidAsync("eval", "var a=document.createElement('a')…")`. The hardened CSP (`script-src 'self' 'wasm-unsafe-eval' 'sha256-…'`, no `'unsafe-eval'`) rejects the string, so the anchor is never clicked.
- ✓ **Fix** — new CSP-safe helper module `src/UI/DotNetCloud.UI.Web/wwwroot/js/dom-helpers.js` (`window.dotnetcloudDom.{triggerDownload, downloadData, click, scrollIntoView}`), loaded from `App.razor` (`?v=20261024-01`). Music download now calls `dotnetcloudDom.triggerDownload(url)`.
- ✓ **Same defect fixed elsewhere** — Tracks Kanban _Export CSV_, Backlog _Export CSV_, CSV import _file picker_ and command-palette _scroll selected_ all used `eval` and were equally dead; each now calls a named helper.
- ✓ **Regression guard** — new `CspInlineScriptTests.ServiceSources_DoNotEvaluateStringsAsJavaScript` scans every `src/**/*.cs` and `src/**/*.razor` (skipping `bin`/`obj` and comments) and fails the build on any `InvokeVoidAsync("eval", …)`.
- ✓ **Tests** — CSP **5**, Music **439**, Tracks **205** — all pass; `dotnet build DotNetCloud.sln` 0 errors.
- ✓ **Deployed** — `sudo ./scripts/deploy.sh --force --verify`: 15/15 targets, all hashes verified, `/health/ready` 200; `dom-helpers.js` served (200), `dotnetcloudDom.triggerDownload` present in the deployed `DotNetCloud.Modules.Music.dll`, helper names in `DotNetCloud.Modules.Tracks.dll`.
- ☐ Browser E2E (album → Download → ZIP) awaiting user confirmation

---

## Recent Fix — Music track durations were 0 (junk between the ID3v2 tag and the MPEG frame stream) (2026-10-23, `fix/blazor-music`)

> Following the playback fix, many tracks showed no duration and album headers read `0:00` (e.g. Duran Duran _Rio_ → "9 tracks · 0:00"). A probe against the deployed `TagLibSharp` showed the parse **succeeds** but reports `duration=00:00:00 br=0` for files that `ffprobe` plays as 2:57/5:01.

- ✓ **Root cause** — some encoders leave junk (padding, a stale tag) between the ID3v2 tag and the first MPEG frame, so TagLib parses the tags but cannot locate the frame chain and reports a zero duration/bitrate. No exception is thrown, so the existing corrupt-art fallback never ran and `music.canonical_tracks.DurationTicks` stayed 0.
- ✓ **Fix** — `MusicMetadataService.TryReadMpegAudioInfo` walks the MPEG frame chain itself: locates a sync validated by **3 consecutive frame headers** (so random audio data cannot false-positive), counts frames, and derives duration/bitrate/sample-rate/channels. Values TagLib reported as zero are filled from that scan, both on the "parsed but zero" path and as a last resort when the tags are unreadable.
- ✓ **Repair plumbing** — `LibraryScanService` already re-reads canonical rows with `DurationTicks = 0` (7-day retry window) and `RecomputeAlbumTotalDurationsAsync` refreshes `canonical_albums.TotalDurationTicks` whenever a duration changes.
- ✓ **Tests** — `MusicMetadataServiceTests` (new) covers the corrupt-art fallback and adds junk-before-frames fixtures; the frame scanner is asserted against an exact frame count (`50 × 1152 / 44100`) plus bitrate/sample-rate/channels. Music suite **439** pass.
- ✓ **Verified through the new code path on real library files** — `06 - Judas Priest - Cheater.mp3` → 2:57.89 (ffprobe 2:57.89), `04-Bittersweet Feast.mp3` → 5:01.21 (ffprobe 5:01.22), `09  The Chauffeur.mp3` → 5:21.62.
- ✓ **Deployed and re-scanned** — deploy 15/15 targets, all assembly hashes verified; scan reported `imported 34 / skipped 21671 / failed 0` with **no duplicate-key errors**; the owner's zero-duration tracks dropped **34 → 9**; UI now shows `Rio · 9 tracks · 42:49` (5:37 / 3:40 / 5:33 / 5:21) and `Rocka Rolla · 11 tracks · 41:47` with every row timed.
- ☐ The 9 remaining are genuinely unreadable sources: 7 Dream Theater `audio/ogg` files that are 20 MB of null bytes (`ffprobe`: "Invalid data"), one 0-byte `LIVE025.MP3`, and one index entry whose file no longer exists on the mount.
- ☐ Commit/push awaiting approval

---

## Recent Fix — CSP blocked inline event handlers (music playbar / album art) + silent first-play (2026-10-23, `fix/blazor-music`)

> Reported live: double-clicking a track on `/apps/music` (Duran Duran, "Rio" → "09 The Chauffeur") left the page unresponsive and logged `Executing inline event handler violates the following Content Security Policy directive 'script-src …'` — the hardened CSP allows no `'unsafe-inline'`/`'unsafe-hashes'` for script, so an `onerror=""` attribute is dead code that also spams the console.

- ✓ **Root cause of the hard lock (found with the integrated browser): the now-playing tab-title loop.** `music-player.js`'s `MutationObserver` compared `document.title !== nowPlayingTitle`; Chrome **collapses whitespace runs in `document.title`**, so the label written for `"09  The Chauffeur"` (double space, as tagged on every Rio track) read back as `"09 The Chauffeur"` — never equal. The observer therefore re-applied the title forever: an infinite main-thread loop that hard-locked the tab and starved queued JS interop, which is why `play` never issued its request (no `/api/v1/files/{id}/content` in the log) and why only that album locked.
- ✓ **Fix** — `normalizeTitle()` (whitespace-collapse both sides) for every comparison; the re-entrancy flag is cleared on a **later microtask** so the observer ignores our own write; a safety valve stops the observer after 20 rewrites/second. `music-player.js?v=20261023-03`.
- ✓ **Verified live in the browser (2026-10-23)** on production: double-click on "09 The Chauffeur" returns immediately, the tab stays responsive, `audio.paused=false` with `currentTime` advancing (12 s), the row highlights, and the title reads `♪ 09 The Chauffeur — Duran Duran`. No console errors.
- ✓ **Root cause 1 (reported console error)** — the global playbar's album art used an inline `onerror="this.style.display='none';this.nextElementSibling.style.display='block'"` to reveal its SVG fallback. When the cover fails (or after any playbar render) the browser blocks it, the fallback never appears and the CSP violation is logged.
- ✓ **Fix 1** — replaced with a Blazor `@onerror="OnAlbumArtError"` handler that records the album id and renders the fallback SVG through the render tree (no inline JS).
- ✓ **Same defect fixed elsewhere** — `FetchArtModal` (2 result thumbs), Chat `MessageList` (attachment preview, link-preview thumb, favicon) and Contacts `ContactsPage` (avatar) all used raw `onerror=""`; Chat `VideoCallDialog` used an inline `onclick=""`. All converted to Blazor handlers backed by component state.
- ✓ **Regression guard** — new `CspInlineScriptTests.RazorSources_DoNotUseRawInlineEventHandlers` scans every `src/**/*.razor` (skipping `bin`/`obj` and comments) and fails the build on any new raw `on…=` handler; verified it fails on an injected probe file.
- ✓ **Root cause 2 (silent first play)** — `music-player.js` `play()` began with `if (!audio) return;`, so the first track click after a page load did nothing at all when the playbar had not yet called `init()` (no audio, no network request, no error).
- ✓ **Fix 2** — `play()`/`resume()`/`pause()`/`stop()`/`seek()`/`setVolume()`/`setMuted()` now lazily create the audio element and (re)attach the media listeners + 500 ms poll, so playback works regardless of init ordering. Cache-buster `music-player.js?v=20261023-02`.
- ✓ **Crash fix** — `GlobalMusicPlaybar.DisposeAsync`/`MusicPage.DisposeAsync` called JS interop while statically rendered, throwing `InvalidOperationException: JavaScript interop calls cannot be issued at this time…` as an **unhandled exception on every page request** (seen in the production log at 22:06:47, 22:07:29 and 22:07:37). They now check `RendererInfo.IsInteractive` and swallow `InvalidOperationException`/`ObjectDisposedException`/`JSDisconnectedException`.
- ✓ **Hardening** — `MusicPage.OnTrackChanged` (was `async void` with `InvokeAsync` outside `try`), the playbar's `OnTrackChanged`/`StartPlaybackJsAsync` and the visualizer start in `PlayTrackAsync` now observe/log failures, so a JS fault can no longer escape an event handler and tear down the circuit.
- ✓ **Tests** — Music **433**, Chat **1488**, Contacts **154**, UI.Shared **193**, CSP **4** — all pass; `dotnet build DotNetCloud.CI.slnf -c Debug` 0 warnings / 0 errors; `node --check` on `music-player.js` clean.
- ✓ Deploy + browser verification on the production host (committed and pushed as `0cf71e09` on `fix/blazor-music`; PR to be opened by the moderator)

---

## Recent Feature — Visualizer keyboard shortcuts (2026-10-23, `feature/blazor-updates`)

> While the visualizer is running and visible: **N** = next preset, **B** = previous preset (both wrap), **H** = hold current preset / resume auto-cycle. Hold mode shows a 3×3 px red square in the bottom-right corner.

- ✓ `document` keydown listener in `butterchurn-visualizer.js` (attach on start, detach on stop/dispose), ignoring repeats, modifiers, text-entry targets and the hidden overlay
- ✓ Shortcut dispatch to Blazor via `DotNetObjectReference` + `[JSInvokable] OnVisualizerShortcutAsync`, so preset dropdown / auto-cycle button / hold indicator stay in sync
- ✓ `GetSteppedPresetIndex` wraps N/B in both directions (unknown current preset → first forward, last backward)
- ✓ Hold indicator: 3×3 px red square, 10 px from right/bottom, `z-index: 30` above the canvas
- ✓ Space no longer toggles fullscreen (focus is blurred when fullscreen changes)
- ✓ Help page documents the shortcuts
- ✓ Preset dropdown follows the active preset: `loadPreset` notifies Blazor (`OnVisualizerPresetChangedAsync`), covering auto-cycle/random/keyboard/select changes
- ✓ `butterchurn-visualizer.js` cache-buster bumped in `App.razor` (`?v=20261023-01`)
- ✓ `MusicPageVisualizerShortcutTests` (8) — next/previous wrap, unknown current, single preset, no presets
- ✓ `MusicPageVisualizerPresetSyncTests` (3) — applies, replaces, ignores empty/whitespace
- ☐ Deploy + browser verification on mint22 (awaiting approval)

---

## Recent Feature — Music album art lightbox (2026-10-23, `feature/blazor-updates`)

> Clicking the cover on the album detail view opens it at full size in a modal. Album cards keep their original click behaviour.

- ✓ Zoomable cover: album detail header only (scope narrowed after review)
- ✓ Album cards (Recently Added, discography, Albums grid, Favorites) keep their original click → open album behaviour
- ✓ Lightbox shows the cover up to 92 vh with title/artist caption, close button and overlay-click dismissal
- ✓ Albums without cover art are unaffected (placeholder keeps the Fetch Art action)
- ✓ `MusicPageAlbumArtModalTests` (5) — open, no-cover guard, replace, close, close-when-closed
- ☐ Deploy + browser verification on mint22 (awaiting approval)

---

## Recent Feature — Music folder view (2026-10-23, `feature/blazor-updates`)

> The Blazor Music module browses its library sources as directories. Multiple sources appear as directories at the root of the folder view; a single source opens directly. Indexed music files play in the global player, and every file can be opened in Files.

**UI**

- ✓ `Folders` item in the Music sidebar (`MaterialIcon folder`)
- ✓ `Section.Folders` with breadcrumbs, Up and Refresh in `MusicPage`
- ✓ Sources root lists every configured source (owned folder or `_DotNetCloud` shared mount); single source auto-opens
- ✓ Folder rows: sub-folders first, then files, alphabetical; sizes, durations and artist/album metadata
- ✓ Play indexed tracks (▶ / double-click) and `Open in Files` deep link per file
- ✓ Empty state links to Library Settings when no sources are configured
- ✓ Scoped styles for the folder view in `MusicPage.razor.css`

**Services**

- ✓ `ITrackService.GetTracksByFileNodeIdsAsync` — bulk FileNode → `TrackDto` lookup with a single star query
- ✓ Star-aware `TrackService.MapToDto` overload (existing behaviour unchanged)

**Tests**

- ✓ `MusicFolderViewTests` — ordering, case-insensitive sort, track resolution, folder/track separation, metadata copy
- ✓ `TrackServiceTests` — bulk lookup: empty input, keying, unknown IDs, owner filtering, stars, duplicates
- ☐ Deploy + browser verification on mint22 (awaiting approval)

---

## Recent Feature — Default user content template (2026-10-21, `feature/default-user-content`)

> Every new account is seeded from an administrator-managed template at `${DOTNETCLOUD_DATA_DIR}/default-user-content` (`docs/DEFAULT_USER_CONTENT_PLAN.md`). Existing accounts converge on every start-up and daily. Automatic passes are add-only; removals and edits require an explicitly confirmed run. Starter content is read-only, quota-free, and **keeps no version history**.

**Core**

- ✓ `UserCreatedEvent` + best-effort publication from `AuthService.RegisterAsync`
- ✓ `UserContentProvisioningDispatcher` (bounded channel, 2 drain workers, 3 transport retries)
- ✓ `StartupUserContentSweepService` (retries until the module answers, 1 000-user batches, daily pass)
- ✓ `IFilesApiClient.ProvisionUserDefaultsAsync` / `EnqueueProvisioningAsync` + `FilesGrpcApiClient` implementations
- ✓ `ErrorCodes.FILE_READ_ONLY` + `FileReadOnlyException`

**Files module — data & storage**

- ✓ `UserContentProvisioning` / `UserDefaultContentItem` entities + both provider migrations
- ✓ `FileNode.IsReadOnly`, `FileQuota.ExemptBytes`, `QuotaDto.ExemptBytes`, `FileNodeDto.IsDefaultContent`
- ✓ `DefaultUserContentOptions` + `DefaultUserContentSettingsProvider` (admin overlay)
- ✓ `DefaultUserContentStore` (manifest, validation, ZIP export, additive seeding) — read-only over the template
- ✓ `FileImportService` (content-addressed whole-file blob per unique content, inline EXIF, events)
- ✓ `DefaultUserContentProvisioner` state machine (add/adopt/Present/Outdated/ChangedByUser/RemovedByUser)
- ✓ `DefaultUserContentQueue` + `DefaultUserContentRetryService` (lease-based claims, 5-attempt cap)
- ✓ `DefaultUserContentAdminService` + `DefaultUserContentController` (`effective`, `browse`, `validate`, `seed-defaults`, `reconcile`, `reconcile-status`, `preview`, `export`, `failed-users`)
- ✓ Quota exemption recomputed from present, unmodified tracking rows; reserve/remaining use `MaxBytes + ExemptBytes`
- ✓ Trash hooks (RemovedByUser / restored classification / purge tombstones) and retention exclusion for starter content + ancestors
- ✓ Removal pass is deepest-first: a removed template file is deleted before its folder is evaluated, so an emptied folder is removed too
- ✓ Read-only enforcement (upload initiate/complete, WOPI save, version restore, rename, move); delete/copy/share/tag/comment/download remain allowed
- ✓ **No version tracking for default files** — exactly one current version row, replaced in place on publish updates
- ✓ `UserDeletedEventSubscriber` cleans up both new tables

**UI**

- ✓ `/admin/files/default-content` inspector (status, validation, browser, preview, confirmation gates, queue)
- ✓ `/admin/files` header link + default-content enable toggle (kill switch)
- ✓ Files browser lock + "Default" badge; context menu keeps delete/copy/share/download and drops rename/move
- ✓ Version history is view-only (empty history) for default content
- ✓ Quota bar shows "N MB default content (free)"

**CLI & deployment**

- ✓ `dotnetcloud files default-content status|validate|reconcile|seed-defaults|sync-seed|export|import`
- ✓ `DefaultUserContentArchive` (zip-slip, symlink, bomb, caps, illegal names; merge/replace with dated backup)
- ✓ `CliConfig` `JsonExtensionData` so setup/cert renewal no longer drop `Files:DefaultUserContent:RootPath`
- ✓ `deploy/seed/default-user-content/` + Dockerfile/entrypoint seeding + `release.yml` staging + `tools/install.sh` marker-guarded seeding
- ✓ `scripts/deploy.sh` marker-guarded seeding (bare-metal source deploys never run `install.sh`) + `--verify` template-preservation assertion; uninstall notice
- ✓ Restore fixes: `RestoreOptions.DataDirectory` implemented in `BackupService`; CLI restore fixes ownership
- ✓ Backups archive empty directories (ZIP has no implicit dir entries) and CLI restore recreates them
- ✓ CLI resolves the template root from the configured data directory (sets `DOTNETCLOUD_DATA_DIR`) instead of the current directory

**Verification**

- ✓ Files.Tests **987 pass / 0 fail** (19 new default-content tests); CLI.Tests **181 pass**; Core.Auth **180 pass**; Core.Server **803 pass / 2 skip**
- ✓ Both migrations generated (PostgreSQL + SQL Server) and `DotNetCloud.CI.slnf` builds clean
- ✓ **Live e2e on mint22** (4 deploys, 15/15 targets each, hashes verified, `/health/ready` 200): migration applied (`core.UserContentProvisioning`, `core.UserDefaultContentItems`, `FileNodes.IsReadOnly`, `FileQuotas.ExemptBytes`); existing users converged (adoption, no duplicate folders); new registration provisioned **immediately** (5 folders + file, 6 items); nested template file landed under `Templates/E2E/` for every user; one shared blob for 3 users; exactly **one version** per default file before and after a publish update; quota `UsedBytes=0 / ExemptBytes=67`; user trash → `RemovedByUser` and not recreated; restore → `Present`; template edit stayed pending until `--publish-updates`; removal stayed pending until `--confirm-deletions` (then file + emptied folder both deleted); ZIP export/validated import round-trip; backup includes the template including empty folders; upgrade left the template tree hash **unchanged**

---

## Recent Work — Safe package refresh (2026-10-21, `feature/default-user-content`)

> Applied the low-risk patch/minor upgrades identified by `dotnet list package --outdated/--deprecated/--vulnerable`; major-version holds were left alone.

- ✓ EF Core CLI tools `dotnet-ef` **10.0.3 → 10.0.13** (matches the runtime; warning gone, both migrations re-verified clean)
- ✓ Test stack: MSTest **4.3.3 → 4.5.1** (also clears the “Legacy” deprecation marker), `Microsoft.NET.Test.Sdk` **18.8.1 → 18.11.0**, Moq **4.20.72 → 4.21.0**, coverlet **10.0.1 → 10.1.0**
- ✓ OpenTelemetry **1.17.0 → 1.20.1** (Console/OTLP/Hosting/Instr. AspNetCore/Http/Runtime)
- ✓ gRPC **2.80.0 → 2.84.0** + `Google.Protobuf` **3.35.1 → 3.36.2**; OpenIddict **7.6.0 → 7.7.2**
- ✓ Libraries: MailKit **4.18.1**, Markdig **1.4.2**, HtmlSanitizer **9.2.1039** + AngleSharp **1.8.5**, Scalar.AspNetCore **2.18.2**, System.CommandLine **2.0.13**, ImageSharp **4.1.3**, NPOI **2.8.1**, PdfPig **0.1.16**, `Microsoft.AspNetCore.Http.Abstractions` **2.3.13**, Google APIs **1.77.0**
- ✓ Desktop: Avalonia **12.1.4**, Tmds.DBus.Protocol **0.95.1**, client SQLitePCLRaw overrides aligned to **3.0.5 / 3.53.3**
- ✓ Remaining `--outdated` entries are intentional holds: Certes **4.x** (breaking ACME API), Microsoft.OpenApi **3.x** (breaks the OpenAPI source generator), MAUI **10.0.120** (must match the installed workload), OTel beta packages (no newer version)
- ✓ Verification after the refresh: `dotnet build DotNetCloud.CI.slnf` clean; Files **987 pass**, CLI **181 pass**, Core.Server **803 pass / 2 skip**, Core.Auth **180 pass**; no deprecated packages remain in the CI solution

---

## Recent Fix — .NET 10.0.13 security patch family (2026-10-21, `fix/dotnet-security-bump`)

> Four advisories published 2026-10-13 blocked restore of the 10.0.10 package family, so the previous build had to be validated with `-p:NuGetAudit=false -p:TreatWarningsAsErrors=false`. The whole family is now on **10.0.13**, the first patched version for every advisory.

- ✓ `Microsoft.AspNetCore.Components.WebAssembly.Server` 10.0.10 → **10.0.13** — GHSA-g27p-qf6j-c96c (Blazor WASM debug proxy embeds unescaped debuggee values in generated C#) and GHSA-qjpx-jqm5-h2c4 (`/_framework/debug` reflects unencoded exception text → cross-origin script injection).
- ✓ `Microsoft.AspNetCore.SignalR.Common` 10.0.10 → **10.0.13** (via `Microsoft.AspNetCore.SignalR.Client`) — GHSA-334f-vvp4-7g6p (stateful reconnect clients block broadcasts through `MessageBuffer.ResendAsync` backpressure).
- ✓ `System.Security.Cryptography.Pkcs` 9.0.4 (`Microsoft.Data.SqlClient` 6.1.x) / 10.0.0 (`MimeKit` 4.17.0) / 10.0.10 → **10.0.13** — GHSA-846f-f764-76mx (`SignedCms.CheckSignature` quadratic CPU) and GHSA-2fmv-rv2c-59x7 (`EnvelopedCms.Decode` quadratic CPU).
- ✓ `System.Security.Cryptography.Xml` 10.0.10 (`Microsoft.AspNetCore.DataProtection` 10.0.10 / `OpenIddict` 7.6.0) → **10.0.13** — GHSA-7hqp-7c5m-4vq6, GHSA-c399-9853-6jmj, GHSA-r955-8q5j-3h83 (signed-XML parsing DoS).
- ✓ **`CentralPackageTransitivePinningEnabled=true`** so the patched central versions also reach transitive dependencies (CPM otherwise only pins direct references). This replaces the per-project `System.Security.Cryptography.Xml` `PackageReference` overrides, which became duplicate items.
- ✓ `Microsoft.OpenApi` 2.7.5 → **2.12.2** (`Microsoft.AspNetCore.OpenApi` 10.0.13 requires ≥ 2.12.2, still 2.x so the source generator keeps working); the obsolete GHSA-v5pm-xwqc-g5wc `NuGetAuditSuppress` entry was removed because 2.7.5+ is already patched.
- ✓ Verification: `dotnet restore DotNetCloud.CI.slnf` and `dotnet build DotNetCloud.CI.slnf -c Release` are clean **with NuGet audit and warnings-as-errors enabled** (no `NuGetAudit=false`); `dotnet list package --vulnerable --include-transitive` reports only the pre-existing, documented `Microsoft.Build.Tasks.Git` 8.0.0 suppression; all **22 CI test assemblies pass — 7,247 passed / 27 skipped / 0 failed**.
- ☐ Deploy to mint22 (`scripts/deploy.sh --force --verify`) and confirm `/health/ready` (awaiting approval).

---

## Recent Fix — Photos library import is ~5.5× faster (2026-10-21, `fix/photo-import-speed`)

> Importing 40 photos took **13 minutes** (~21.6 s/photo). Measured against the real production photos, a single 12 MP JPEG spent **2 × 10.6 s inside ImageSharp `Resize`** — the download, decode (0.33 s) and DB work were never the bottleneck. ImageSharp 4.1.2/4.1.3 runs resize on **one core** and falls back to a slow scalar path on CPUs **without AVX2/FMA** (this host: Xeon E5-2650L v2); 3.2.0 does the same resize in 241 ms but is blocked by three high-severity advisories, so the fix had to be in our code.

- ✓ **One full-resolution resize instead of two** — the 300 px grid is derived from the 1200 px detail result (`PhotoThumbnailService.ResizeImage`), and `SaveEditsAsync` follows the same order.
- ✓ **Skip-if-present** — `GenerateThumbnailsAsync` returns immediately when both blobs are already stored, so rescans and duplicate index events no longer re-decode originals.
- ✓ **Thumbnails off the import path** — new `IPhotoThumbnailQueue`/`PhotoThumbnailQueue` (bounded channel, 512) plus `PhotoThumbnailWorker`, registered in Core.Server and the Photos host; `PhotoIndexingCallback` enqueues and falls back to inline generation when no queue is registered or the queue is full.
- ✓ **Bounded parallel indexing** — `Parallel.ForEachAsync` over photo candidates (`Media:Import:MaxDegreeOfParallelism`, default 4, clamped 1–32). Music/Video keep a degree of parallelism of 1; counters are atomic and progress is throttled to ~4 updates/second (the final snapshot is always emitted).
- ✓ **Scan runs off the Blazor circuit** — `PhotosPage.RunLibraryImportAsync` starts a detached task with its own DI scope (`IServiceScopeFactory`), so navigating away no longer cancels the scan and the page stops re-rendering per file; the outcome is surfaced only while the circuit is alive.
- ✓ **Smaller thumbnail payload** — explicit `JpegEncoder { Quality = 80 }` (`Photos:Thumbnails:JpegQuality`): detail 217 KB → 93 KB (−56 %), grid 25 KB → 14 KB (−45 %).
- ✓ **Files cached-thumbnail reuse** — implemented via `Photos:Thumbnails:UseFilesCachedGridThumbnail` but **off by default**: measured neutral-to-slower, because the detail size still requires the full-resolution decode.
- ✓ **Tests** — new `PhotoThumbnailQueueTests` (5), `PhotoThumbnailServiceGenerationTests` (5), `PhotoIndexingCallbackQueueTests` (4), `MediaFolderImportServiceParallelTests` (4). Photos.Tests **306 pass / 0 fail**; Core.Server.Tests **803 pass / 2 skip / 0 fail**; `dotnet build DotNetCloud.CI.slnf` clean.
- ✓ **Measured on `cloud.kimball.home`** (6 real photos, same production code path): before **21.8 s/photo**, after **11.9 s/photo** single-threaded and **4.0 s/photo** at degree-of-parallelism 4 → **5.5×**, matching the production-observed 21.6 s/photo.
- ☐ Deploy to production and re-measure one live import (awaiting approval).

---

## Recent Fix — Android Files: sharing sends the image you are looking at (2026-10-13, `fix/android-files-photo-sharing`)

> Sharing an image from the viewer put the **wrong picture** into the receiving app — sharing `MindTheSeam-BestCover.png` from `Documents › Writing › Mind The Seam › Cover Art` reached Google Messages as `MindTheSeam-Cover1.png`, and no amount of re-sharing changed it. There were **two** independent faults, and the second one — the real cause of the stuck image — only showed up once the receiving app got involved.

- ✓ **Root cause 1 — the viewer could resolve the wrong item.** `ShareAsync()` downloaded the payload by indexing `_folderItems` / `_imageUrls` with `CurrentPosition`, but Android's `CarouselView` can leave that `Position` binding behind the visible item. The viewer now tracks the selected `ImageCarouselItem` in `CurrentItem` (bound two-way to `CarouselView.CurrentItem`) and both directions stay in step, so the payload is fetched by the selected item's `FileId` / URL rather than by a numeric position. (`ImageViewerPage.xaml` adds the `CurrentItem` binding.)
- ✓ **Root cause 2 — every share reused one cache path, so every share had the same content URI.** Both share paths wrote to a fixed `FileSystem.CacheDirectory/share_image.jpg`. MAUI's FileProvider URI is derived from the **path**, so every share handed receivers the identical `content://…/share_image.jpg` — and receivers cache the bytes behind a URI. Google Messages therefore kept rendering the **first** image it had ever been given for that URI: sharing `BestCover.png` (verified 1 938 117 bytes on disk) into a **brand-new conversation** still displayed the earlier `Cover1.png` art, proving the stale bytes were the receiver's, keyed to the reused URI.
- ✓ **`Services/ShareFileWriter`** (new) — stages each share in its **own** cache directory (`cache/share/<guid>/<original name>`), so the URI is unique per share and receivers can never serve a cached predecessor. The staged file keeps the source name and extension, so the receiver also shows a meaningful name and the correct MIME type instead of `share_image.jpg`. Directories older than an hour are swept on the next share (a receiver may read the file after the chooser returns, so the newest one is never deleted).
- ✓ **`ImageViewerViewModel.ShareAsync` + `ChatImageViewerPage.OnShareClicked`** — both now stage through `ShareFileWriter`; they previously shared the same path, so a chat-image share could also poison a Files share and vice versa.
- ✓ **`ShareFileWriterTests`** (7, new) — asserts two shares of the same source name produce **distinct paths**, that the source name survives, that the payload is written, and that a `..` name cannot escape the share directory. `DotNetCloud.Client.Android.Tests`: **558 pass / 0 fail / 1 skip**; Android `net10.0-android` Debug build clean (**0 warnings / 0 errors**).
- ✓ **Verified on device (R5CWC356B2K / SM-S928U, 2026-10-13)** — v0.6.14 Debug APK installed over the existing install. Staging lands as `cache/share/70eaa5a4…/MindTheSeam-BestCover.png` (1 938 117 bytes) and `cache/share/725081d4…/MindTheSeam-Cover1.png` (2 315 809 bytes) — distinct directories, real names, correct bytes. **The regression itself is gone:** sharing `BestCover.png` into Fonda Kimball (the very conversation that had shown the stale `Cover1` art) now renders the BestCover art, and sharing `Cover1.png` into another conversation renders the Cover1 harbour art — each share delivers the image that was actually on screen.

---

## Recent Fix — Android Files: the image viewer opens the image you tapped (2026-10-12, `fix/android-files-updates`)

> Tapping an image that was **not** the first one in a folder opened the viewer on the **first** image, every time. The tap itself was fine — the browser had the right node — so the fault was in the viewer's carousel: `ImageViewerViewModel` resolved the correct index and set `CurrentPosition`, and the Android `CarouselView` then discarded it.

- ✓ **Root cause (MAUI `CarouselView` on Android)** — populating `CarouselItems` (`Clear()` plus an `Add()` per file) makes the platform view rebuild its adapter, and that rebuild resets `Position` to 0 / `CurrentItem` to `null`, queues a scroll back to position 0 and leaves `CurrentItem` on the **first** item. The binding-driven `Position` write that followed was dropped as well, because the rebuild also leaves MAUI's internal `_noNeedForScroll` flag set (`UpdateFromPosition` returns early — no scroll _and_ no `CurrentItem` update). When the carousel then became visible, its layout pass re-derived the position from `CurrentItem` — still the first image — and wrote that `0` back through the two-way `Position` binding, so the view model followed it: position text `1 / N`, first image loaded, first image's EXIF.
- ✓ **`ImageViewerViewModel`** — new `StartIndexReady` event (`EventHandler<int>`), raised once the carousel has been populated with the resolved start index, in both the folder mode and the URL mode. No new view-model state: the index already existed, it just had to reach the control instead of relying on the `Position` binding.
- ✓ **`ImageViewerPage.xaml.cs`** — subscribes to `StartIndexReady` and applies the index **once** (also from `CarouselView.SizeChanged`, for the case where the index arrives before the platform view exists): it sets `CurrentItem` to the tapped item so the carousel's own re-derivation agrees with it, then issues an explicit `ScrollTo(index, ScrollToPosition.Center, animate: false)`. That explicit scroll also cancels the carousel's queued scroll back to position 0 — MAUI is explicit that an explicit `ScrollTo` wins over that internal collection-change positioning.
- ✓ **Verified on device (R5CWC356B2K / SM-S928U, 2026-10-12)** — `net10.0-android` Debug `-t:Install` (0 warnings / 0 errors) over the existing install, in `AutoUpload › 2026 › 02` (21 images + 1 video): tapping the **3rd** image opened `20260208_210959.jpg` at **`3 / 21`**, the **5th** opened `20260208_211022.jpg` at **`5 / 21`**, and a **17th** image (scrolled into view) opened `NUP_206697_03359.JPG.webp` at **`17 / 21`**, while the **1st** still opens at **`1 / 21`**. Swipes still page 3 → 4 → 5 → 4 with names and position text following, the ⓘ panel shows the tapped image's metadata (`750 × 1000`, `Phase One IQ3 100MP Trichromatic`, `Jan 23, 2025 · 6:04 AM`), and logcat carries no client exceptions.

---

## Recent Fix — Android Files: folder path on its own line, scrolled to the current folder (2026-10-12, `fix/android-files-updates`)

> The Files tab toolbar packed the back button, the breadcrumb path and the three file actions into one row, so a deep path was clipped by the action buttons — on device, `My Files › Documents › Writing` rendered as `My Files › Documents › Writ…`. Giving the path its own full-width line fixed that, but a path **deeper than the screen** still clipped its **tail**, hiding the folder the user was actually in (`… › Mind the Seam › (` with `Cover Art` off-screen). The breadcrumb now keeps its last segment in view, so the **current (deepest) folder is always visible**.

- ✓ **`FileBrowserPage.xaml`** — the toolbar grid is now `RowDefinitions="Auto,Auto"`: the back button and the New Document / New folder / Upload buttons stay on row 0 (actions right-aligned via the existing `*` spacer), and the breadcrumb moved to row 1 with `Grid.ColumnSpan="5"` so it spans the full width.
- ✓ **Breadcrumb scrolls to its tail** — the redundant outer horizontal `ScrollView` was removed, because it (not the `CollectionView`) was doing the scrolling, which left the `CollectionView` with nothing to scroll itself. The `CollectionView` now owns horizontal scrolling, sets `ItemsUpdatingScrollMode="KeepLastItemInView"`, and `FileBrowserPage.xaml.cs` additionally hooks `Breadcrumbs.CollectionChanged` to `ScrollTo(last, ScrollToPosition.End)` using the same `MainThread` + layout-settle pattern as the AI/message-list pages. Swiping back still reveals the start of the path and breadcrumb taps still jump levels.
- ✓ **Verified on device (R5CWC356B2K / SM-S928U, 2026-10-12)** — `net10.0-android` Debug `-t:Install` (0 warnings / 0 errors) over the existing install. At `My Files › Documents › Writing › Mind the Seam › Cover Art` the path opens scrolled to `… › Mind the Seam › Cover Art` with the current folder fully visible; swiping right reveals the four leading segments (`My Files › Documents › Writing › Mind the Seam › (`), and tapping `Documents` jumps back to `My Files › Documents`.

---

## Recent Feature — Android: Collabora Online document editing in the Files tab (2026-10-10, `feature/android-sync`)

> Plan: `docs/ANDROID_COLLABORA_EDIT_PLAN.md`. Tapping an office document in the Android Files tab now opens the Collabora editor **inside the app** (embedded `WebView`), and saves go straight to the server through Collabora's WOPI `PutFile` — the app keeps no local copy and nothing syncs down. Android-only change; **no server changes** were needed (the WOPI endpoints already accept the app's bearer token).

- ✓ **`IWopiRestClient` / `HttpWopiRestClient`** — `GetDiscoveryAsync` / `OpenEditorAsync` / `CloseEditorAsync` against `GET /api/v1/wopi/discovery`, `POST|DELETE /api/v1/wopi/token/{fileId}`, registered on `AddHttpClient` with the existing `TimeoutHandler` + `AuthenticatedHttpClientHandler` (proactive refresh and 401 retry for free). Enveloped **and** raw bodies are tolerated; discovery failures degrade to "unavailable" instead of throwing.
- ✓ **`WopiDtos`** — `WopiDiscovery` + `WopiEditorSession` (`AccessToken`, `AccessTokenTtl` = Unix **milliseconds**, `WopiSrc`, `EditorUrl`) and `WopiDiscovery.Unavailable` for the fallback path.
- ✓ **`CollaboraEditability`** (pure, Android-free) — `IsEditable` = extension reported by discovery **and** not in the web UI's `NativeEditorExtensions` set; `CreatableExtensions` = preferred `docx|xlsx|pptx|odt|ods|odp` order then the remaining discovery types; `MimeTypeFor` mirrors the Blazor mapping. §12.1 of the plan is resolved in favour of mirroring the native-editor exclusion, so Android and the web UI agree on which files the office editor owns.
- ✓ **`DocumentEditorViewModel` + `DocumentEditorPage`** — full-bleed `WebView` under a header, "Opening…" overlay driven by the WebView's `Navigated` result, error overlay with Retry + "Open in browser". Query params are strings (`NodeId`/`Name`) because Shell's query system cannot convert `Guid`. `OnDisappearing` ends the WOPI session (idempotent, best effort) so the concurrent-session slot is released; the token itself stays valid until expiry, so an app background/foreground round-trip cannot break a save. See the HTTP-error bullet below for the failure detection.
- ✓ **Files tab** — tap-to-edit branch added ahead of the download-and-open fallback; discovery is fetched at most once per view model and any failure leaves today's behaviour untouched. A **New Document** toolbar button appears only when Collabora reports a creatable format (action sheet → name prompt → zero-byte create → open in the editor).
- ✓ **`IFileRestClient.CreateDocumentAsync`** — creates the blank document through the existing chunked-upload pipeline (initiate with `totalSize 0` / no chunks → complete), matching Blazor's `CreateDocumentAsync`; the name is made unique against the current listing first, so a second `Untitled.docx` becomes `Untitled (1).docx`. **Verified on device**: the action sheet listed the preferred work formats first and then the remaining Collabora types, and two default-named creates produced `Untitled.docx` + `Untitled (1).docx`, each opening a blank page (test files removed afterwards).
- ✓ **Tests** — `CollaboraEditabilityTests` (13: editable / not-editable / native exclusions / creatable order / MIME / normalization), `HttpWopiRestClientTests` (10: discovery incl. dedupe + unavailable + transport failure, token mint enveloped and raw, missing `editorUrl`, 403, DELETE 204/503), `HttpFileRestClientSharedWithMeTests` (6: **raw** array response, enveloped tolerance, read-only vs read-write permission, skipped rows, empty, 5xx) and `DocumentEditorViewModelTests` (8: failure/retry state and the no-document no-op) wired through the test project's explicit `<Compile Include>` list. `DotNetCloud.Client.Android.Tests` **551 pass / 0 fail / 1 skip**.
- ✓ **Shared With Me entry (added during verification)** — §2 decision 5 was unreachable through the folder tree, because the server's `_DotNetCloud → Shared With Me` folder is built from `ListMountedAccessAsync` ("nodes … through **team or group** shares") and the process-isolated Files host doesn't register `ISharedWithMeModuleRegistry` at all — so a **direct user share** is invisible there on both clients (the Blazor tree is empty too; only its sidebar works, via a different endpoint). The app now has a pinned **Shared With Me** row (👥, "Shared with you") at the top of the user's root that lists `GET /api/v1/files/shared-with-me`; a "view only" chip shows the granted permission; shared folders stay browsable; and the shares tree hides New Document / New folder / Upload and disables swipe-to-delete because the nodes belong to the sharer. Navigation entries carry a `SharedWithMe` flag and breadcrumb jumps now match **by position** (the user root and the shares root both have a null folder id).
- ✓ **Build** — `net10.0-android` **arm64 Debug: 0 warnings / 0 errors** with `TreatWarningsAsErrors`, signed APK produced.
- ✓ **HTTP-error overlay (found live during on-device testing)** — MAUI's Android client only reports transport failures, so a Collabora proxy error painted Chromium's raw error page with no way back. New `EditorWebViewClient` (subclasses `MauiWebViewClient`, reports main-frame `onReceivedHttpError`) is installed **before** the editor URL is assigned — MAUI's own `MapWebViewClient` mapper runs at handler-connect time and replaces anything set earlier — and the page keeps the failure sticky, because Chromium reports the error document's load as _success_ afterwards. The overlay names the status ("HTTP 502 … Collabora may be down", 401/403, 404, or a connection problem for transport failures) and the loading/error overlays are now opaque so the raw WebView is never visible behind them.
- ✓ **Version numbers** — unchanged by design: the operator bumps client versions only when preparing a release, so this branch keeps **0.6.13**. Not an open item.
- ✓ **On-device E2E (R5CWC356B2K / SM-S928U against `cloud.dotnetcloud.net`)** — installed over the previous debug build (app data preserved). A `.docx` opens in the in-app editor showing its saved content; **editing works once the pencil FAB is tapped** (mobile Collabora starts out of edit mode), and saving from the editor created **real `FileVersion` rows** — observable client-side via `CheckFileInfo.Version` (`{CurrentVersion}_{ticks}`): `18_…`/`Size 5529`/`SHA256 dd0d41be…` → `20_…`/`Size 5545`/`SHA256 54569eca…` after typing "Saved via Android app" and saving. A byte-identical `PutFile` then advanced the counter with an unchanged content hash, i.e. each save adds a version (the close-flush adds another); the doc was reopened afterwards and rendered the saved text. Driving the WebView (via its debug socket) to a URL that returns **404** produced the app's own overlay — "The document could not be found on the server." with **Retry** / **Open in browser** — and **Retry** re-minted the token and reloaded the editor. A **read-only share** (`ShareTest.docx`) shows the "view only" chip, opens with Collabora's own **Read-only** badge, and its minted token decodes to `{"CanWrite":false,…}`; closing the editor sends the `DELETE /api/v1/wopi/token/{id}` that releases the session slot. **New Document** (in `Temp`) offered the preferred work formats first then the remaining Collabora types, and two default-named creates produced `Untitled.docx` then `Untitled (1).docx`, each opening a blank page (`upload/initiate` → `upload/{id}/complete` → `wopi/token/{id}`); both test files were deleted afterwards. A non-office file (`.epub`) still uses download-and-open.
- ✓ **Concurrency cap** — logic verified by the existing server tests (run here: `WopiSessionTrackerTests` **10/10 pass**, including `TryBeginSession_AtCapacity_ReturnsFalse`, `EndSession_ExistingSession_DecreasesCount` and `TryBeginSession_AfterEndSession_CanAddNewSession`); a denied session maps to **503** on CheckFileInfo (`WopiController`). Exercising it end-to-end needs 20 concurrent **server-wide** sessions (the cap counts all active `(file,user)` sessions, default `MaxConcurrentSessions=20`, and the same file+user only refreshes), so it remains a server-side load test; the `503` path is now also covered by a new controller test (`CheckFileInfo_AtConcurrencyCapacity_Returns503`). **Server decision (2026-10-11):** the cap stays **global** — a Collabora resource guard, not a per-document lock. The client half is done: our close sends the `DELETE` that frees the slot.
- ⚠️ **Server note (operational, not a client defect)** — mid-testing every Collabora path (`/browser`, `/cool`, `/lool`, `/hosting/capabilities`) returned **502** from Core.Server's proxy while the cached WOPI discovery still reported `available: true`; the server was mid-upgrade (coolwsd restart, browser hash `201368fc8d` → `22ce52fb51`, Collabora 26.04.5.1). Confirmed working again after the upgrade.
- ✓ **Server observation — RESOLVED (server, 2026-10-11)** — the header-less WOPI probe's **404** was a **malformed URL** (`GET /api/v1/wopi/files/=<token>` — the token in the `{fileId}` segment), which cannot match the `{fileId:guid}` route, so the pipeline answered an empty-body `404` with no application code running; it was never a server fault and nothing about permissions or the token changed. **Live:** valid token → `200`, bogus token → `401`, malformed path → `404`. Also: `GET …/contents` **5546** bytes vs `CheckFileInfo.Size` **5546** now agree — the earlier 1-byte delta was a read-race across a concurrent close-flush save (`Size` = `FileNode.Size`; the stream is the latest `FileVersion`, equal at any commit). Leftover `[WOPI]` debug spam was removed.
- ✓ **Server gap — FIXED (server, 2026-10-11)** — the `_DotNetCloud → Shared With Me` **folder** now includes **direct user shares**, not just team/group mounted access: `FileService.ListSharedWithMeFileNodesAsync` unions both (de-duplicated by node id) and feeds the folder, the Files module folder and the child count, so the tree matches the sidebar. Deployed + live-data-confirmed (`ShareTest.docx`). On-device re-verification is the client agent's (see the handoff).
- ✓ **Server follow-ups — DONE (2026-10-11)** — the five WOPI findings are resolved and deployed (15/15, `/health/ready` Healthy 14/14, v0.6.13): items 1–3 explained/documentised (malformed URL, read-race, global cap + 503 test), item 4 fixed (Shared-With-Me folder lists direct shares), item 5 fixed (a byte-identical `PutFile` no longer creates a `FileVersion` — only `UpdatedAt` refreshes). The live 20-session concurrency load test was **not** run (it would hold real slots for 8 h 30 m); the 503 path is unit-tested instead. Remaining: on-device verification by `monolith` (handoff).
- ✓ **Client on-device re-verification of items 4 & 5 — DONE (`monolith`, R5CWC356B2K, 2026-10-11)** — **Item 4:** `_DotNetCloud → Shared With Me` now lists the direct user shares (`ShareTest.docx` 5.5 KB + `Test.docx`) and tapping `ShareTest.docx` opens the in-app Collabora editor with Collabora's own **Read-only** badge (minted token decodes to `CanWrite:false`; `CheckFileInfo` reports `UserCanWrite:false`, `SupportsUpdate:false`). Note for follow-up: `_DotNetCloud` sorts **last** in the app's root listing (the client sorts folders ordinally, where `_` follows uppercase letters), so it sits below the fold. **Item 5:** a byte-identical `PutFile` sent with the app's own session token left the counter at `23_…` while only the ticks advanced (`UpdatedAt` refreshed, size/hash untouched, HTTP 200), a real in-app edit still incremented the counter `22` → `23` with a new size (5546 → 5570) and manifest hash, and an unmodified open/close cycle changed nothing at all. Both handoff items are therefore closed from the client side.

## Recent Feature — Photo listings show the image creation time (2026-10-10, `fix/photo-listings-creation-time`)

> Requested: "Photo listings (in both files and photos modules) should show image creation time." Chosen behaviour: show the **EXIF capture time when available, else the created timestamp**, as date **and** time.

- ✓ **Photos module** — every gallery / Favorites / Albums / Shared / search tile now shows each photo's creation time (`PhotoDto.TakenAt` = EXIF date taken, or upload date) as `MMM d, yyyy · h:mm tt`; the list view and lightbox were moved from date-only to the same date+time format (the tile grid previously showed no date at all). New `.photo-card-date` overlay in `PhotosPage.razor.css`.
- ✓ **Files module — schema** — new nullable `FileNode.CapturedAtUtc` column, migrations for **both** PostgreSQL and SQL Server (`AddFileNodeCapturedAt` / `…_SqlServer`), exposed as `FileNodeDto.CapturedAt` and `FileNodeViewModel.CapturedAt` (+ `CreatedAt`).
- ✓ **Files module — UI** — the Gallery tile overlay shows `CapturedAt ?? CreatedAt` (`FormatPhotoTimestamp`), and the **list/grid row** meta line shows the same for image files (`FormatRowDate`); other files keep showing the modified date.
- ⚠️ **Live test found the capture never ran** — `CapturedAtUtc` was null for **all 103** images and **0** thumbnails had ever been generated. Root cause: **the core supervisor never sends the module lifecycle `Initialize` RPC**, so a module host's `FilesModule.InitializeAsync` (which subscribes `FileUploadedEvent` handlers) never runs — the intended upload-time thumbnail + capture handler is dead code in production. `ThumbnailService` also caches into the host's **private** temp dir (`Files:Storage:RootPath` is unset in module hosts), so the lazy path only runs when a thumbnail is actually requested.
- ✓ **Fix (1) — capture at upload** — `ChunkedUploadService.CompleteUploadAsync` now reads the EXIF date straight from the just-written whole-file blob (`IMediaCaptureTimeService.TryCaptureFromStorageAsync`), independent of the event bus.
- ✓ **Fix (2) — startup backfill** — new `MediaCaptureBackfillService` (module host) sweeps image nodes with a null capture time once per process start, keyset-paginated and capped (25 per batch, 5000 per run), reading content via `IDownloadService` so chunked legacy media is covered too. Gated on `DOTNETCLOUD_MODULE_ID == "dotnetcloud.files"` because the Photo/Music/Video hosts also register `AddFilesServices` and would otherwise duplicate the disk work.
- ✓ **Verified live (mint22)** — the sweep logged `examined 103 image(s)` and recorded capture time for **3** files (exactly the EXIF-carrying camera `.jpg`s; the other 100 are PNG/WebP screenshots with no EXIF). `20261005_120242.jpg` → `2026-10-05 12:02:42Z`, so the listing shows **Oct 5, 2026 · 12:02 PM** instead of the Oct 10 upload date.
- ✓ **Shared EXIF reader** — `ImageCaptureTimeReader` (`"yyyy:MM:dd HH:mm:ss"`, assume-UTC) is now used by both `ThumbnailService` and the capture service so Files and Photos agree on the value.
- ✓ **Tests** — `MediaCaptureTimeServiceTests` (8: fill-once / never-overwrite / missing node / trashed node / stream EXIF / non-image / blob EXIF / missing blob) + `ThumbnailServiceTests` EXIF read (2) + `FileDtoTests` `CapturedAt` (2). Files.Tests **959 pass / 0 fail**, Core.Server.Tests **799 / 2 skip**; `dotnet ef migrations has-pending-model-changes` clean for both providers.
- ☐ **Known gap (not fixed)** — media uploaded through the **gRPC** path (desktop/mobile sync) is not captured inline; it is captured on the first Gallery view or by the next host-startup backfill.

## Recent Fix — Files upload dialog wedged after a >1 GB upload (2026-10-10, `fix/large-file-uploads`)

> Reported: "Large file uploads (> 1 GB) are still acting strange (may be an error in background) after upload (Page goes dead until I refresh the page)".

- ✓ **Root cause** — the dialog's close button is `disabled="@IsUploading"`, and `_isUploading` was cleared **only** by `CheckOverallCompletion()` running once the awaited `dotnetcloudUpload.uploadFile(...)` JS interop call returned. That single call performs the _whole_ upload (SHA-256 hashing plus every 4 MB chunk `PUT`), so it is long: the reproduced 1.33 GB upload's call ran **23:37:34.6 → 23:39:04 (~90 s)**. Blazor Server abandons a JS interop call after `CircuitOptions.JSInteropDefaultCallTimeout` (framework default **1 minute**), so the circuit gave up at ~23:38:34 while JavaScript kept uploading; the server logged a clean `Upload session … completed` and `Converted version … to whole-file storage (332 chunk(s) released)` at 23:39:04. `CheckOverallCompletion()` then still saw the file as `Uploading`, returned early and left `_isUploading == true` forever — X disabled, modal overlay blocking the page ("dead until refresh"). The captured error was never shown because the alert renders only when `!IsUploading` — the "error in background".
- ✓ **Fix (1)** — `Core.Server/Program.cs`: `AddInteractiveServerComponents(options => options.JSInteropDefaultCallTimeout = TimeSpan.FromHours(1))`. A multi-GB upload is legitimate long work, not a lost interop response.
- ✓ **Fix (2)** — `FileUploadComponent`: the per-file JS callbacks (`OnJsUploadComplete` / `OnJsUploadError`) now settle the dialog — the callback, not the long await, is the authoritative signal — via a new pure, unit-testable `TryFinishUploading()` transition that fires `OnUploadComplete` exactly once. Callbacks arriving after the dialog is torn down are safe (`_disposed` + `SafeStateHasChanged()`), because JavaScript keeps uploading after the modal is removed.
- ✓ **Progress chatter throttled** — while hashing, `chunkAndHash` reported progress **once per 4 MB chunk** (332 calls for the 1.33 GB file) even though hashing only ever produces **6 distinct percentages (0–5 %)**: each call is a JS→.NET interop message _plus_ a Blazor render batch sent back to the browser, so ~326 of them were pure duplicates (the upload loop had the same shape). A new `createProgressReporter()` de-duplicates by whole percentage and rate limits percentage-only updates to one per 200 ms, while a status-text change (`Preparing…`, `Starting upload…`, `Paused`, `Finalizing…`, `Complete`) is always sent, so no phase and no terminal 100 % is lost. On the .NET side `ApplyProgress` now reports whether anything changed and `OnJsUploadProgress` renders only when it did. The `file-upload.js` cache-buster was bumped to `?v=20261010-01` — without that the browser keeps serving the cached script.
- ✓ **Tests (total)** — 6 new `FileUploadComponentTests` for the completion state machine (all complete → clears; still uploading / paused / one-of-two pending → stays; failed → clears; already finished → no double completion) plus 3 for progress de-duplication (unchanged report → no render; new percent or status → render; invalid index → false). Files.Tests **947 pass / 0 fail**; Core.Server.Tests **799 pass / 2 skip**.
- ✓ **Deployed (mint22)** — `sudo ./scripts/deploy.sh --force --verify`: **15/15 targets**, 202 s, all assembly hashes verified, migrations up to date, v0.6.13, `/health/ready` Healthy 14/14; `JSInteropDefaultCallTimeout` present in the deployed `DotNetCloud.Core.Server.dll`, `TryFinishUploading`/`SafeStateHasChanged` in the deployed `DotNetCloud.Modules.Files.dll`.
- ✓ **Operator-confirmed live (2026-10-10)** — the same 1.33 GB `.mp4` re-uploaded through the web UI: the dialog settles on its own, no page refresh needed. The capture shows the second session (`01a1242d-…`) initiated → converted (332 chunks released) → completed, and the post-upload quota refresh arriving from the browser (it never arrived in the failing run). ✓ **Operator also confirmed the throttle (2026-10-10):** "much better!" — the per-chunk callback flood during hashing is gone.

## Recent Fix — Collabora showed the user GUID instead of a display name (2026-09-30, `fix/collabora-user-name`)

> Reported: "Collabora shared editing is working, but it is showing a Guid for the people editing instead of their display name."

- ✓ **Root cause** — `WopiService.CheckFileInfoAsync` hard-coded `UserFriendlyName = caller.UserId.ToString()`, so Collabora (which renders `UserFriendlyName` for the editor and for co-editor labels/cursors) had nothing but the GUID to show. The process-isolated Files host had no `IUserDirectory` registered at all: the Blazor UI resolves display names in-process, but the module host could not.
- ✓ **Fix** — new `GrpcUserDirectory : IUserDirectory` (`Modules.Files.Data/Services`) mirrors `GrpcGroupDirectory`: it calls Core.Server's `CoreCapabilities.GetUser` / `SearchUsers` over gRPC and attaches the `module-id` metadata header the `AuthenticationInterceptor` requires. Registered in `AddFilesServices` (module hosts only — `AddFilesUiServices` keeps Core.Server's in-process, database-backed directory, so the Files UI is untouched). `WopiService` now takes an optional `IUserDirectory`, reports the resolved name as `UserFriendlyName` (truncated to the WOPI limit of 128 characters) and falls back to the user id when the directory is unreachable or the user is unknown — a lookup can never fail opening a document. No proto change and no core-side change are needed.
- ✓ **Tests** — new `GrpcUserDirectoryTests` (9: display-name/avatar mapping, exact-match username lookup, search mapping, the `module-id` header on both RPCs, and graceful empty results on `Unavailable`/`Unauthenticated`), plus 5 new `WopiServiceTests` (display name reported, and missing directory / unknown user / throwing directory all falling back to the user id, plus 128-char truncation). Files.Tests **855 pass / 0 fail**; full solution builds clean.
- ✓ **Deployed (mint22)** — `sudo ./scripts/deploy.sh --force --verify` from the uncommitted tree: **15/15 targets**, 205 s, all assembly hashes verified, `/health/ready` **200**; `GrpcUserDirectory` + `ResolveUserFriendlyName` present in **both** deployed `DotNetCloud.Modules.Files.Data.dll` copies (server + `modules/dotnetcloud.files/`), and the Files host confirmed running with `DOTNETCLOUD_MODULE_ID=dotnetcloud.files` and `DOTNETCLOUD_CORE_ENDPOINT=http://localhost:50100` (listening on 127.0.0.1, reachable) — so the capability call carries the right `module-id` and has a live core to call.
- ✓ **Operator-confirmed live (2026-09-30)** — two separate users opened the same document in Collabora and **both saw correct display names** (no GUIDs).

## Recent Work — Files page locked up: sync-over-async deadlock (2026-09-29, `feature/remove-file-versions`)

> Two production-visible bugs fixed on the Files module; both verified live on mint22 in the browser.

- ✓ **CSP blocked the `window.blazorCulture` bootstrap** (silent regression from `037cf298`, 2026-09-27: re-indenting the inline `<script>` in `App.razor` changed its SHA-256 to `Ytp6HH…` while the allow-list still held `hTco…`). `window.blazorCulture` never existed, so the WASM client's `Program` (`blazorCulture.get`) and `MainLayout`'s `CultureSelector` (`@rendermode="InteractiveAuto"`, on every page) failed. Hash corrected in **both** `CspPolicy.ScriptHashes` and the `Security:SecurityHeaders:ContentSecurityPolicy` override in `appsettings.json`; new `CspInlineScriptTests` recomputes every inline razor script's hash and fails the build on drift (missing hash, stale hash, appsettings drift). Verified: the served header carries the new hash and every inline script on the served page is allow-listed.
- ✓ **Files page hung forever (deadlock, proven with a memory dump)** — `/apps/files` and every folder click stalled with an inert page: anonymous requests stayed fast (`/` 302, `/health/ready` 200 in ~10 ms) but the authenticated page never returned, CPU idle, no active DB queries, nothing in the log. `CollaboraSettingsProvider.Current` blocks a thread (`GetAsync().GetAwaiter().GetResult()` over a `SemaphoreSlim(1,1)`-guarded async cache) and `FileBrowser.OnInitializedAsync` read it on **every** Files page load; a handful of concurrent/retried loads blocked enough ThreadPool threads (8-core host ⇒ pool min 8) that the gate holder's continuation could never run. `dotnet-dump` showed **six** `FileBrowser+<OnInitializedAsync>` state machines stuck in `CollaboraSettingsProvider+<GetAsync>`.
- ✓ **Fix** — `FileBrowser` now awaits `ICollaboraSettingsProvider.GetAsync()`; both settings providers bound their synchronous `Current` read (`DefaultBlockingRefreshTimeout` = 2 s, optional ctor override) so a stuck refresh degrades to the last known/configured value instead of hanging, and a read cancelled mid-flight is no longer cached. `FileVersioningSettingsProvider` had the identical latent pattern and got the same hardening. New `SettingsProviderBlockingReadTests` (3) hold the gate from an in-flight refresh and assert `Current` still returns; Files.Tests **841 pass / 0 fail**.
- ✓ **Verified** — `deploy.sh --force --verify` 15/15 targets, hashes verified, `/health/ready` 200; browser: `/apps/files` root 6 items → _Documents_ 2 items → Home 6 → _Music_ 2 items, with the Select toggle still entering selection mode. Before the fix only a service restart cleared it.
- ☐ **Follow-up (not done)** — `CollaboraProcessManager` / WOPI services still read `Current` synchronously; converting them to `await GetAsync()` would remove the bounded-blocking path entirely.

## Recent Fix — Chat messages collapsed into one line and lost Markdown formatting (2026-11-02, `fix/chat-losing-markdown-formatting`)

> Reported: a message typed with line breaks/paragraphs displayed as one long run-on block, and list/heading/quote/code-fence Markdown stopped rendering.

- ✓ **Root cause** — `MessageList.RenderMarkdown` HTML-encoded the entire message **before** splitting it into lines. `HtmlEncoder.Default.Encode` turns `\n` into `&#xA;`, so the splitter never saw a line break: every message became a single line and all block-level Markdown (paragraphs, lists, headings, blockquotes, code fences) was lost. `.message-content` has no `white-space: pre-wrap`, so the encoded newline collapsed to a space.
- ✓ **Fix** — normalise `\r\n`/`\r`, split on raw line breaks first, then HTML-encode each fragment at emit time via a new `EncodeForHtml` helper, so inline and block Markdown both parse while user content remains escaped (XSS-safe).
- ✓ **Tests** — new `MessageListMarkdownTests` (13 cases: inline formatting, links, CR/LF line breaks, UL/OL lists, heading after text, blockquotes, code fences with escaping, horizontal rules, raw-HTML/XSS escaping, empty input). Chat.Tests **1501 pass / 0 fail**.
- ✓ **Deployed + verified on mint22** — `deploy.sh --force --verify`: 15/15 targets, 204 s, all assembly hashes verified (incl. `dotnetcloud.chat.dll` containing `EncodeForHtml`), v0.6.16, service started; operator confirmed live that line breaks and bold/italic now render correctly.

## Recent Work — File versioning controls: `Enabled`, `MaxNumber`, `MaxDays` (2026-09-27, `feature/new-admin-settings`)

> New admin page **Admin → File Settings** (`/admin/files`). Requested: "settings for controlling file version with Enabled, MaxNumber, and MaxDays".

- ✓ **Three authoritative settings** — `VersionRetention:Enabled` (keep file versions), `VersionRetention:MaxNumber` (max versions per file, `0` = unlimited, 1–1000), `VersionRetention:MaxDays` (delete versions older than N days, `0` = keep indefinitely, 0–3650), stored as core system settings (module `dotnetcloud.files`) and layered over the `Files:VersionRetention` configuration baseline by a new `IFileVersioningSettingsProvider` — so the page shows and controls the policy that is actually enforced, with no restart (≈30 s cache per process).
- ✓ **The limits now bite immediately** — `VersionRetentionEnforcer` is applied on the write path (chunked-upload completion, WOPI save, restore, both REST and gRPC) as well as by the scheduled pass, so lowering a limit releases the covered versions right away instead of after up to 24 h. `VersionCleanupService` is now a thin scheduler over a new `IVersionRetentionService` (also used by the page's **Run retention now** action).
- ✓ **Versioning off = current version only** — the version row for new content is always written (chunk mappings hang off it), so "off" is enforced as a count limit of 1: every upload/editor save releases the older versions. Labeled versions and the current version are never removed, and a pre-existing edge case was fixed where a labeled version could push the _current_ version out of the budget (data-loss risk).
- ✓ **New API** — `GET /api/v1/files/admin/versioning/effective` and `POST /api/v1/files/admin/versioning/prune` (`RequireAdmin`), surfaced on the page as a "Currently Enforced" readout and a manual pass.
- ✓ **UI** — new `/admin/files` page (shared `.admin-settings-page` shell) plus a nav entry using the new `history` Material icon (added to `MaterialSvgIcons` + the admin-nav icon allow-list test).
- ✓ **Seeds aligned** — `DbInitializer` no longer seeds the two never-read `EnableVersioning` / `MaxVersionsPerFile` rows; it seeds the three `VersionRetention:*` keys the page writes, so `/admin/settings` no longer shows a dead copy of the same settings.
- ✓ **Tests** — Files.Tests **834 pass / 0 fail** (provider overlay + a guard that every key the page writes is handled, retention policy incl. the disabled case, immediate enforcement on upload, scheduler delegation, settings-provider scope resolution); `DbInitializerTests` 15 pass; UI.Shared **174 pass**.
- ✓ **Deployed + verified (mint22)** — `deploy.sh --force --verify` twice: 15/15 targets, hashes verified, `/health/ready` 200; `FileVersioningSettingsProvider`/`VersionRetentionEnforcer` present in the deployed `DotNetCloud.Modules.Files.Data.dll`, `FileVersioningSettingsController` in `dotnetcloud.files.dll`, `/admin/files` and the `history` icon in the deployed UI assemblies; the new route answers **401** unauthenticated (vs **404** for a bogus sibling path) and the host log shows the retention pass running (`Version Cleanup cycle completed in 2.1s`) in the files/photos/video/music processes.
- ☐ **Operator verification** — open `/admin/files`; the "Currently Enforced" card should match the deployment, and unchecking **Keep file versions** (then uploading a new revision) should leave only the current version.

## Recent Fix — Chat REST API returned 500 ("module is not reachable") (2026-09-27, `feature/new-admin-settings`)

> Found while exercising the new `/admin/chat` page. **Every** `ChatController` action was failing, not just the admin readout.

- ✓ **Symptom** — `GET /api/v1/chat/admin/settings/effective` answered `500`, so the page showed "The Chat module is not reachable, so the effective policy cannot be shown."
- ✓ **Root cause** — `LocalChatImageStore` is a `ChatController` constructor dependency. It resolved its upload root from `Files:Storage:RootPath`, which the Chat module host never sets, so it fell back to `{current directory}/storage` = `/opt/dotnetcloud/modules/dotnetcloud.chat/storage`. The service runs under systemd `ProtectSystem=strict` (read-only `/opt`), so `Directory.CreateDirectory` threw `IOException: Read-only file system` while DI was constructing the controller → `500` for every chat REST call (web + Android).
- ✓ **Fix** — new `ChatUploadPathResolver` (`Chat.Data/Services`) resolves the root as configured `Files:Storage:RootPath` → `{DOTNETCLOUD_DATA_DIR}/storage` (`/var/lib/dotnetcloud/storage`, whose `chat-uploads` subdirectory `tools/install.sh` already seeds) → `{current directory}/storage` for standalone dev runs; `LocalChatImageStore` now uses it.
- ✓ **Tests** — 5 new `ChatUploadPathResolverTests`; Chat.Tests **1470 pass / 0 fail**.
- ✓ **Deployed + verified (mint22)** — `deploy.sh --force --verify`: 15/15 targets, hashes verified; `ChatUploadPathResolver` present in both deployed `DotNetCloud.Modules.Chat.Data.dll` copies; module host confirmed to receive `DOTNETCLOUD_DATA_DIR=/var/lib/dotnetcloud` and `/var/lib/dotnetcloud/storage/chat-uploads` is writable by `dotnetcloud`.
- ✓ **Live confirmation (user-confirmed)** — `/admin/chat` "Currently Enforced" now populates on mint22 (2026-09-27); the module-host log shows `200` for `/api/v1/chat/admin/settings/effective` and **0** `Read-only file system` errors since the fix deploy.

## Recent Fix — `/admin/collabora` now shows and controls the effective settings (2026-09-27, `feature/new-admin-settings`)

> Reported: "Use Built-in Collabora CODE shows as unchecked, but it works fine" and "Reverse Proxy configuration shows nginx, not using nginx".

- ✓ **Root cause** — the page read and wrote core **SystemSettings** rows (`dotnetcloud.files`, keys `Collabora:*`) that **no Collabora code path consumed**; the values actually in force come from configuration (`Files:Collabora:*`, e.g. `/etc/dotnetcloud/env`). The page therefore rendered defaults out of an empty store and Save changed nothing. The "Proxy Type" dropdown was a hard-coded local variable (`_proxySnippetType = "nginx"`, never loaded or saved), showing nginx/Apache rules while the deployment is proxied by DotNetCloud's own built-in reverse proxy.
- ✓ **Made authoritative** — new `ICollaboraSettingsProvider` (contract in `Modules.Files`, implementation in `Modules.Files.Data`): configuration values with the admin `Collabora:*` rows layered on top, cached ~30 s and read per process (no IPC needed). Every consumer (`CollaboraProcessManager`, `WopiTokenService`, `WopiSessionTracker`, `WopiProofKeyValidator`, `CollaboraDiscoveryService`, `WopiController`, `FileBrowser`, the `Collabora` HTTP client factory) resolves options through it, so an edit takes effect without restarting the host.
- ✓ **Fail-fast preserved** — `WopiTokenService` still derives the signing key once at construction, so production continues to reject a missing or too-short key at startup, and re-derives per use so an administrator's change applies live.
- ✓ **New endpoint** — `GET /api/v1/files/admin/collabora/effective` (`RequireAdmin`) returns the effective values; the signing key itself is never sent (only `hasTokenSigningKey`). The page loads these, so it displays the truth.
- ✓ **Page fixes** — the token signing key is never echoed to the browser and an empty box now means "keep the current key" rather than clearing it; the reverse-proxy section states that DotNetCloud proxies Collabora's own paths (`/hosting`, `/browser`, `/cool`, `/lool`) so no nginx/Apache rules are needed for Collabora (the selector is relabelled "Snippet to display"); the Save message no longer claims a restart is required.
- ✓ **Host wiring** — `Files.Host` registers `IAdminSettingsService` so the module host can read the core settings table.
- ✓ **Tests** — Files.Tests **819 pass / 0 fail**: new `CollaboraAdminSettingsTests` (overlay mapping, baseline immutability, and a guard that every field the page writes is handled by the overlay), with the Collabora service tests using a new `TestCollaboraSettings` double.
- ✓ **Deployed + verified (mint22)** — `deploy.sh --force --verify`: 15/15 targets, all assembly hashes verified, `/health/ready` HTTP 200; `CollaboraSettingsProvider`/`CollaboraAdminSettings` present in both deployed `DotNetCloud.Modules.Files.Data.dll` copies and `CollaboraSettingsController` in `dotnetcloud.files.dll`; the new route answers **401** unauthenticated (vs **404** for a bogus sibling path) and the host log shows `Collabora reverse proxy enabled: https://localhost:9980 for /hosting, /browser, /cool, /lool`.
- ☐ **Operator verification** — open `/admin/collabora`; the values should now match the deployment (enabled, server URL, built-in CODE state), the proxy section should no longer imply nginx is in use, and a change plus Save should take effect without a restart.

## Recent Work — Chat retention: archive-to-disk + attachment caps expire instead of rejecting (2026-09-27, `feature/new-admin-settings`)

> Tracked in `docs/CHAT_ADMIN_SETTINGS_PLAN.md`; admin reference `docs/admin/CHAT.md`. The Android half was handed to `monolith` and is **implemented + on-device verified** (2026-09-28).

- ✓ **Archive mode exports to disk, then removes the rows** — `ChatArchiveExporter` writes one JSON record per expired message plus a copy of every attachment payload the Chat module owns, laid out as `{root}/{yyyy}/{MM}/{messageId}.json` (payloads under `/{messageId}/{fileName}`), and only then does `ChatMessageExpiryService` delete the message/attachment rows. A message whose export fails is **kept** and retried next sweep; if the archive root cannot be created at all nothing is deleted and the sweep reports `MessagesSkipped` — a test covers this case and caught a would-be data-loss bug.
- ✓ **New setting `Retention:ArchivePath`** — `ChatSettings.ArchivePath` + `ChatArchivePathResolver` resolve configured path → `{DOTNETCLOUD_DATA_DIR}/storage/chat-archive` → `{cwd}/storage/chat-archive`. It is editable on `/admin/chat` (absolute path validated) and the resolved location is shown in the "Currently Enforced" readout.
- ✓ **Per-channel attachment ceilings no longer reject uploads** — `MessageService.MakeRoomForAttachmentsAsync` expires the oldest messages with attachments when a write would breach the count or storage ceiling, and the sweep also trims channels over either ceiling (`HasAttachmentCap` now counts as a retention policy). Expiry requires `Retention:Enabled`; with it off the ceilings are inert and uploads are simply allowed.
- ✓ **Message length enforced in the composer** — `MessageComposer` blocks input past `Limits:MaxMessageLength` (new `wysiwyg-editor.js` `setMaxLength`), shows a `used / max` counter and disables Send; the server check remains as a safety net. A new authenticated `GET /api/v1/chat/limits` exposes the limit for non-admin clients.
- ✓ **Tests** — Chat.Tests **1488 pass / 0 fail** (new `ChatArchiveExporterTests` + `ChatArchivePathResolverTests`; the retention/limit tests are now SQLite-backed so the bulk statements really execute).
- ✓ **Android handoff** — `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md` (target `monolith`): apply `maxMessageLength` to the Android composer using the new `/api/v1/chat/limits`.
- ✓ **Android composer enforces the limit (client agent — `monolith`, 2026-09-28)** — new `ChatLimits` record + `IChatRestClient.GetChatLimitsAsync` (`GET /api/v1/chat/limits`, degrading to the built-in `10000/10/10` for a 503/404/failure), an Android `InputFilterLengthFilter` on the composer editor plus a view-model clamp (surrogate-safe), a `used / max` counter that turns red over the limit, Send gated on the limit, and a client-side attachment-size pre-check. Verified on-device (R5CWC356B2K): typing/pasting past the limit is impossible, the counter reads `used / max`, a message at exactly the limit sends (no 400), and the fallback path logs `GetChatLimitsAsync HTTP 404 … using built-in defaults`. Android tests **466 pass / 1 skip**; arm64 Debug build 0 warnings.
- ☐ **Operator verification** — set a short message length and a per-channel attachment ceiling on `/admin/chat`; confirm the composer stops at the limit (**web and Android** — the Android composer reads the same value from `/api/v1/chat/limits`), that the oldest attachments expire instead of the upload being rejected, and that archived messages land under `year/month` in the archive location.

## Recent Work — Admin settings page styling (shared shell) (2026-09-27, `feature/new-admin-settings`)

> UI-only styling work (no server/API change) — `/admin/chat` first, then shared with the sibling admin pages.

- ✓ **`/admin/chat` restyle** — three section cards with icon chips (`chat`, `attach_file`, `schedule`) and a "Currently Enforced" card (`check_circle`), accessible checkbox "toggle rows", check-marked coverage list, Save button icon, and the inline `style="margin-top: 2rem;"` replaced by a class.
- ✓ **Shared shell in `app.css`** — the generic `settings-grid` / `settings-section` / `hint` / `coverage-list` / `page-header-actions` / `settings-description` classes were **never defined anywhere** (only module-scoped `.settings-section` variants exist), so these pages rendered unstyled. Because the same bare class names are also used by module UI (chat `ChannelSettingsDialog` / `NotificationPreferencesPanel` / invite dialog, and the Music/Photos/Video library-settings panels) which carry their own styling, the rules are scoped under a shared **`.admin-settings-page`** wrapper rather than being global: section cards, section-header rule, hint typography, toggle rows, coverage list, number/select width caps and a responsive grid. Cache-buster `app.css?v=20260927-02`.
- ✓ **Applied to the sibling admin pages** — wrapper added to `BackupSettings`, `CollaboraSettings`, `PushNotificationSettings`, `Settings`, `VideoSettings`, `Broadcast`, `UserCreate` and `UserEdit` (plus `ChatSettings`), so they now share one look.
- ✓ **Nav entry for `/admin/collabora`** — the page had **no in-app entry point at all** (only the docs referenced it), so it was added to the admin nav next to Video/Chat using `MaterialIcon Icon="edit_note"`; `/admin/push-notifications` remains reachable from the `/admin/chat` button. New `GetPath_IconUsedByAdminNav_ReturnsPathData` allow-list test (UI.Shared 173 pass, deploy 15/15).
- ☐ **Not covered** — `Profile`, `MediaLibraries` and the auth `Register` page also use `.hint` but are not admin pages; they keep the browser-default styling.
- ✓ **Root cause recorded** — `DotNetCloud.UI.Web.Client`'s scoped-CSS bundle (`DotNetCloud.UI.Web.Client.styles.css`) is produced but **not linked** from `App.razor`, so every `.razor.css` in that project is inert in production (incl. the 4 existing Admin pages). The new chat styles therefore live in `app.css` rather than a scoped file.
- ✓ **Deployed + verified (mint22)** — `deploy.sh --force --verify`: 15/15 targets, all assembly hashes verified, migrations up to date, `/health/ready` HTTP 200; deployed `app.css` contains the new rules (29 matches), the served page carries `app.css?v=20260927-01`, and the new markup strings are present in `DotNetCloud.UI.Web.Client.dll`.
- ✓ **Visual check (user-confirmed)** — operator confirmed the restyled page in the browser on mint22 (2026-09-27): "Looks much better!"

## Recent Work — Chat module admin settings: limits, retention & archiving (2026-09-22, `feature/new-admin-settings`)

> Tracked in `docs/CHAT_ADMIN_SETTINGS_PLAN.md`; admin-facing reference in `docs/admin/CHAT.md`. New page: `/admin/chat`.

- ✓ **Settings store** — 11 keys under module `dotnetcloud.chat` in the core `SystemSettings` table (`Limits:MaxMessageLength`, `Limits:MaxMessagesPerChannel`, `Limits:MaxAttachmentsPerMessage`, `Limits:MaxAttachmentsPerChannel`, `Limits:MaxAttachmentSizeMb`, `Limits:MaxAttachmentStoragePerChannelMb`, `Retention:Enabled`, `Retention:MessageLifetimeDays`, `Retention:Mode`, `Retention:ArchiveAttachments`, `Retention:SweepIntervalMinutes`), seeded by `DbInitializer` (insert-only).
- ✓ **Resolver** — `ChatSettings` + `IChatSettingsProvider`/`ChatSettingsProvider`: DB row wins, then `Chat:*` configuration, then built-in defaults; values clamped by `ChatSettings.Normalized()`; 30 s cache with `Invalidate()`.
- ✓ **Write-time enforcement** — `MessageService` rejects over-long content (send + edit), too many attachments per message, oversized attachments, and writes that would breach the per-channel attachment count or storage cap; `LocalChatImageStore` uses the configured per-attachment size limit. Failures map to `400 VALIDATION_ERROR`.
- ✓ **Archiving** — `Message.ArchivedAt` column + `ix_chat_messages_channel_archived_sent` index; query filter extended to `!IsDeleted && ArchivedAt == null` so archived messages drop out of reads and search while staying recoverable.
- ✓ **Retention sweep** — `ChatRetentionService` (bulk `ExecuteUpdate`/`ExecuteDelete`, 5 000 messages/channel/sweep cap, pin removal, reply detach on purge, `SearchIndexRequestEvent` removal) driven by `ChatRetentionBackgroundService` in the Chat module host only (exactly one sweep per deployment).
- ✓ **Module host wiring** — Chat.Host now registers `CoreDbContext` + `AddCoreDbContextFactory` + `IAdminSettingsService` so the provider reads the DB-backed values instead of falling back to `config.json`, mirroring `AI.Host`.
- ✓ **Migrations** — `AddMessageArchiving` (PostgreSQL) and `AddMessageArchiving_SqlServer` (SQL Server).
- ✓ **Admin API** — `GET /api/v1/chat/admin/settings/effective` (effective policy) and `POST /api/v1/chat/admin/retention/sweep` (run now), both `RequireAdmin`, reached through the module proxy.
- ✓ **Admin UI** — `/admin/chat` (`ChatSettings.razor`): Message Limits, Attachment Limits and Retention & Archiving sections, range validation, "retention enabled but nothing expires" warning, "Currently Enforced" readout, "Run retention sweep now" button; nav entry added next to Video; `/admin/push-notifications` cross-linked.
- ✓ **Tests** — `ChatSettingsProviderTests`, `ChatRetentionServiceTests` (SQLite-backed so the bulk statements really run) and `MessageServiceChatLimitTests`; Chat.Tests **1465 pass / 0 fail**, plus Core.Data 177, Core.Server 787 (2 skip), Core.Auth 179, UI.Shared 171 and 55 Chat integration tests green; Release solution build 0 errors.
- ☐ **Live verification pending** — deploy and exercise `/admin/chat` (save settings, effective readout, run sweep, verify an expired message disappears/archives) before committing.

## Recent Work — Share Dialog Unification & Team Shares (2026-09-08)

> Tracked in `docs/SHARE_DIALOG_UNIFICATION_AND_TEAM_SHARES_PLAN.md` (branch `fix/sharing`).

- ✓ Unified share dialog (`DncShareDialog` in `DotNetCloud.UI.Shared`) — Files, Notes, Photos, Contacts & Calendar share UIs are now identical; Files keeps bulk share + public link; other modules are revoke-only.
- ✓ Recipient type-ahead by display name (users platform-wide + the caller's teams) via `IShareRecipientSearchService`.
- ✓ Recipient search results show the **display name only** — a user's email address is never rendered (users can still _search_ by email; it is just not echoed back). Teams keep their member-count secondary line. Covered by `ShareRecipientSearchServiceTests` in `DotNetCloud.UI.Shared.Tests`.
- ✓ Team shares on all five modules — user-XOR-team targets, team-membership read access via the cached `ITeamDirectory` gRPC capability, EF migrations for Notes/Photos.
- ✓ Team-share bell notifications fan out to every team member except the sharer; Photos album shares now produce bell notifications.
- ☐ Live end-to-end verification per module (share by display name for users/teams, team-member view + notification, revoke; Files single/bulk/public-link regression) — required before commit.

## Recent Work — Android Chat Alerts, background poll transport (2026-09-19)

> Tracked in `docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md`. The app's own poll of `GET /api/v1/chat/alerts` is the whole transport: no companion app, no third-party push service, no Google, no foreground service.

- ✓ **Server** — `GET /api/v1/chat/alerts` in `ChatController`: a constant-cost aggregate (`unread`, `mentions`, `unmutedUnread`, `unmutedMentions`, `topChannelId`, `changedAt`) with `ETag` / `If-None-Match` → `304`; `IChannelMemberService.GetAlertsAsync` implemented with a deterministic SHA-256 token (never `string.GetHashCode()`, which is per-process randomized). Additive — existing `GET /chat/unread` untouched.
- ✓ **Server tests** — 16 `ChannelMemberAlertsTests` + 4 controller tests (aggregate, mute split, top-channel selection, token stability, `304` round trip). Chat module 1431 pass / 0 fail; Chat host 0 warnings.
- ✓ **Android** — `ChatAlertPoller` (conditional GET), pure `ChatAlertPollDecision` (high-water-mark dedup, mute-absolute wording, UTC-kind guard), `ChatAlertCadence` (60 s unread / 5 min idle / 9 min Doze), `ChatAlertStateStore`, `ChatAlertJobService` (job id **3108**, `SetPersisted` + `SetOverrideDeadline`, `NetworkType.Any`), `ChatAlertAlarmReceiver` (allow-while-idle Doze path), `AndroidChatAlertScheduler`, `ChatAlertNotifier` posting through the shared generic notification renderer.
- ✓ **Android tests** — 52 new tests across cadence / decision / state store / poller (stubbed HTTP, hand-built wire JSON). Android suite 433 pass / 1 skip after the prune; arm64 Debug build 0 warnings / 0 errors.
- ✓ **Abandoned push connector pruned** (operator decision) — receiver, registration state machine, endpoint registrar, distributor picker, Settings card, intent helpers, connector foreground service and link activity, plus their tests and manifest entries. Kept only the payload contract + generic renderer, which both live notification paths use.
- ✓ **On-device wake-path check (R5CWC356B2K)** — job **3108** registered `PERSISTED` with min latency 5m / max delay 6m and an **any-network** constraint (not unmetered); a forced headless run polled `https://cloud.dotnetcloud.net/api/v1/chat/alerts`, degraded gracefully to `Failed` on the expected pre-deploy 404 (no crash) and re-armed to the 300 s idle cadence. **No foreground service** (`dumpsys activity services` empty).

## Recent Work — Push-route removal & transport-neutral rename (2026-09-20, `chore/remove-abandoned-push-route`)

> Completes the 2026-09-19 prune: the abandoned third-party push route is now gone from code, config, docs and the test phone — no vendor name remains anywhere in the repository.

- ✓ **Chat module** — deleted the non-FCM push provider, its transport abstraction, its logging transport and its options class; `PushProvider` is now FCM-only; `DeviceRegistration.Endpoint` and the device-registration `endpoint` field removed from the Chat DTO, host controller and proto comment.
- ✓ **Core / UI** — `PushNotificationChannel` doc comment and `UserDevice.PushToken` docs corrected; the stale third-party push licence entry removed; the vendor section removed from the admin `PushNotificationSettings` page together with its now-unused `GetInt` helper.
- ✓ **Android** — payload contract renamed to `Services/NotificationPayloadContract.cs` (`NotificationPayloadContract`, `NotificationPayload`, `NotificationPlan`, `NotificationKind`, `NotificationTarget`) and the renderer to `Platforms/Android/ChatNotificationRenderer.cs`; the dead connector API (spec actions, intent builders, token/truncate helpers, `MaxMessageBytes`) was deleted with it. Callers updated: `ChatAlertNotifier`, `SignalRChatClient`, `MainActivity`, `ChatAlertPollDecision`, `ChatAlertsSummary`.
- ✓ **Tests** — the protocol test file became `NotificationPayloadContractTests` (connector tests dropped; payload, generic-text and hostile-payload tests kept), the provider test file deleted, `NotificationRouterTests` re-based on FCM-only multi-device routing, cadence/poller/poll-decision assertions repointed.
- ✓ **Docs** — design doc rewritten and renamed to `docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md` (the previously superseded plan doc is deleted); the abandoned server spec removed from the mediation handoff and archive; chat-module, client, user and tracking docs purged of vendor names.
- ✓ **Device + workbench** — the leftover third-party distributor app was uninstalled from `R5CWC356B2K` (verified: no distributor package remains) and the local test rig deleted from `%TEMP%`; chat alert job **3108** still `PERSISTED`, so alerts are unaffected.
- ✓ **Server deployed + verified (2026-09-19, `cloud.kimball.home`)** — `deploy.sh --force --verify` → 15/15 targets with module-host hashes verified; the deployed Chat host was rebuilt 03:43 and contains `GetAlertsAsync`; `/health/ready` Healthy **14/14 modules**; `blazor.web.js` 200; no migrations. Route proven live through the gateway: `GET /api/v1/chat/alerts` → `401` (endpoint exists, auth required) vs control `/api/v1/chat/zzz-not-a-route` → `404`. The authenticated `200` / `If-None-Match` → `304` leg could **not** be run on the server box (no non-interactive token path) and was subsequently run on `cloud` and **PASSED** (see the `304` verification bullet below).
- ✓ **Live E2E — PASSED on device (2026-09-19, client agent — `monolith`, phone R5CWC356B2K).** Authenticated poll now answers **`200`** (pre-deploy `404` gone). With the app process **dead**: a message produced `finished (Alerted, pending: True)` with `posted=True`, `foreground=False` and **one generic notification** (`channel=chat_messages`, title "New message", **empty body** — no sender/channel name) whose tap opened **exactly** its channel; reading it cleared the pending alert (`Suppressed, pending: False`, back to the 300 s idle cadence) with no second notification; a **muted** DM produced `Suppressed, pending: False` and nothing at all; no second alert when the in-app SignalR path had already notified; **no foreground service**. Job 3108 stayed `PERSISTED` / any-network throughout.
- ✓ **Defect found during the E2E + fixed (2026-09-19)** — `If-None-Match` → `304` never worked because `ModuleApiProxyTransformer` (`Core.Server/Program.cs`) forwards **every request header twice** (the YARP base already copies them; `TryAddWithoutValidation` appends). Module hosts saw `"…","…"` and the token could never match. Affected **all** conditional-header endpoints reaching a module (chat alerts, Files chunk dedup, Bookmarks ETag) — silent degradation only. Fix + `tests/DotNetCloud.Core.Server.Tests/Proxy/ModuleApiProxyTransformerTests.cs` (written failing-first) on `monolith`; Core.Server 784 pass / 1 pre-existing skip. **Deployed + `304` re-verified (2026-09-19, server agent — `cloud`)** — see the next bullet. **Nothing outstanding.**

- ✓ **`304` leg verified live (2026-09-19, server agent — `cloud`)** — after redeploying the core proxy, the conditional GET passes end-to-end through the gateway: leg 1 authenticated `GET /api/v1/chat/alerts` → **`200`**, 189 bytes, `ETag: "DB6D6150AA2670C1D275EEFF8E5D2DFB"`; leg 2 with `If-None-Match` → **`304`**, **0 bytes**. The module host now sees the header exactly once. Deploy: build **0 warnings**, `deploy.sh --force --verify` **15/15 targets**, deployed core DLL **md5-identical** to the build output (`afae9c503c2c98a44bd27c69601218dd`), deploy marker `f019f027a6d6`, `/health/ready` **Healthy 14/14**, `blazor.web.js` `200`, no pending migrations, `ModuleApiProxyTransformerTests` **4/4**. New reusable script `scripts/verify-module-proxy-if-none-match.sh` (needs a non-MFA account; login field is `username`).

- ✓ **Phone-side `304` confirmation — DONE (2026-09-19, client agent — `monolith`, phone R5CWC356B2K).** With no chat activity since the last poll, a forced `cmd jobscheduler run -f net.dotnetcloud.client 3108` produced wire evidence `[ClientHandler] Received HTTP response headers … - 304` and `finished (UpToDate, pending: True)` — the aggregate body was **not** read. Regression-checked the other leg: a message into a non-muted channel while the app process was **dead** produced `- 200` → `finished (Alerted, pending: True)` and **one generic notification** (`chat_messages`, title "New message", empty body) whose tap deep-linked to **exactly** its channel (`MessageListViewModel … STARTED for channel 019fd4f0-…`); the notification was gone (0 records for the package) once the channel was opened, the next poll returned to `304`, and `dumpsys activity services` stayed empty (no foreground service). **Nothing outstanding — the chat-alerts poll contract is verified end-to-end in both directions.**

## Recent Work — Module proxy content-header regression (2026-09-21, `fix/module-proxy-content-headers`)

> Reported by the operator immediately after the 2026-09-19 deploy: **Collabora documents would not open and Notes would not save** — an operator reboot did not help (it is a code defect, not a runtime state issue).

- ✓ **Root cause located in the core module proxy** — the 2026-09-19 duplicate-header fix (`f019f027`) probed with `HttpRequestHeaders.Contains(header.Key)`. `Contains` **throws** `InvalidOperationException: Misused header name, 'Content-Type'` for headers that are not valid on an outgoing _request_ message (content headers belong on `proxyRequest.Content.Headers`). YARP reports that throw as `ForwarderError.RequestCreation`, so the gateway answered **502 Bad Gateway**. The code before that commit used `TryAddWithoutValidation`, which _returns `false`_ for those headers instead of throwing — which is why the regression landed exactly on that commit.
- ✓ **Blast radius** — only requests carrying `Content-Type` / `Content-Length`, i.e. every proxied **write**: `POST /api/v1/notes` (Notes save), `POST /api/v1/wopi/token/…` (Collabora/WOPI) and `POST /api/v1/files/upload/initiate` (file uploads — unreported by the operator but failing 20× in the log). All proxied **GET** requests were unaffected, which is why browsing and reading still worked.
- ✓ **Fix** — a `HasRequestHeader` helper **enumerates** the header collection (enumeration performs no name validation, so it cannot throw) instead of calling `Contains`; content headers keep being skipped via `TryAddWithoutValidation`'s `false` return. The reason `Contains` must never be used there is documented on the helper.
- ✓ **Tests** — `tests/DotNetCloud.Core.Server.Tests/Proxy/ModuleApiProxyTransformerTests.cs` gained 3 tests **written failing-first** against a `POST` carrying `Content-Type` / `Content-Length`; they reproduced the exact production exception (`Misused header name, 'Content-Type'`) before the fix and pass after it. Core.Server suite: **787 pass / 0 fail / 2 skip**.
- ✓ **Deployed + verified live (2026-09-21, server agent — `cloud`)** — `deploy.sh --force --verify` → **15/15 targets** with every module-host hash verified; `/health/ready` **Healthy 14/14 modules**; `blazor.web.js` **200**; no pending migrations. Gateway proof with unauthenticated probes — **before**: `POST /api/v1/notes` → **502**, `POST /api/v1/files/upload/initiate` → **502**, `GET /api/v1/notes` → `401`; **after**: both POSTs → **401** (auth challenge, i.e. request creation now succeeds) and the GET control → `401`. Journal since the restart: **0** `Misused header name` / `RequestCreation` / `Module API proxy failure` lines (28 of each in the 35 minutes following the reboot).
- ✓ **Operator acceptance confirmed (2026-09-21)** — against the deployed build the operator verified **Collabora document opening, Notes saving and file upload** in the browser. **Nothing outstanding — all three previously broken write paths are restored.**

## Recent Work — Home widget settings: scoped DbContext concurrency (2026-09-21, `fix/home-widget-dbcontext-concurrency`)

> Found while investigating the `Failed to load home widget preferences` error that appeared exactly once on each of the two boots preceding this fix.

- ✓ **Root cause** — `IUserSettingsService` is registered **scoped**, but the Blazor circuit that resolves it is long-lived, so one `UserSettingsService` — and the single transient `CoreDbContext` it captured — was shared by every settings consumer on that circuit: `MainLayout` (restoring the collapsed sidebar), `Home` (loading the widget layout), `GlobalMusicPlaybar` and the Music/Video/Photos/Chat pages. Blazor interleaves those components' initializers (the parent layout's query is still in flight when the child page starts its own), so EF threw `InvalidOperationException: A second operation was started on this context instance`. The deliberate `ServiceLifetime.Transient` registration of `CoreDbContext` (`e83ec41b`, "DbContext threading") could not prevent it: a scoped wrapper captures one instance for the whole scope.
- ✓ **Impact** — caught and logged, so non-fatal, but the home page silently fell back to the **default** widget layout/style for that circuit. It reproduced only on a cold connection pool, which is why it fired exactly once per boot (the first page load after a restart) and never again in that session.
- ✓ **Fix** — `UserSettingsService` now creates a short-lived context per operation from the existing custom `IDbContextFactory` (`DefaultDbContextFactory`), mirroring the Chat module's `DbNotificationPreferenceStore`. Nothing shares a context across awaits, so interleaving cannot collide; both methods specify tracking explicitly, so behaviour is unchanged.
- ✓ **Tests** — `UserSettingsServiceTests` gained 3 contract tests (one context per operation; 8 overlapping calls → 8 distinct contexts; the context is released after the call). `Core.Auth.Tests` 174 pass.
- ✓ **Deployed + verified live (2026-09-21, server agent — `cloud`)** — `deploy.sh --force --verify` → **15/15 targets** with hashes verified, deployed `DotNetCloud.Core.Auth.dll` **md5-identical** to the build output (`459304b7fb8cf6fbe35555be00a3cab4`), `/health/ready` **Healthy 14/14 modules**, `blazor.web.js` **200**, no pending migrations. Release build 0 warnings / 0 errors; Core.Tests 532, Core.Server.Tests 787 pass / 2 skip, Integration.Tests 183 pass / 13 skip. Post-deploy evidence: **9 home-page requests** served and **0** `second operation` / `Failed to load home widget preferences` / `InvalidOperationException` lines in the whole boot — each of the two previous boots logged 1 of each.
- ☐ **Wider audit not in scope** — any other scoped service that captures a `CoreDbContext` and is called from interleaving components carries the same latent hazard. The render-time surface was narrow (only `IUserSettingsService` is injected into components) and is now fixed; the remaining scoped Core services (`NotificationService`, `AuditLogService`, `Admin*`, the Auth capability services) are untouched.

## Recent Work — Scoped DbContext sweep: directory + admin settings services (2026-09-22, `fix/scoped-dbcontext-sweep`)

> Completes the sweep the home-widget fix deliberately left open. All 25 services that capture a `CoreDbContext` in their constructor were audited, and the ones a long-lived holder can reach were converted.

- ✓ **Audit result — most of the family is already safe.** No captive dependencies anywhere: every singleton was checked, and `AdminSharedFolderCleanupService` / `SearchReindexHostedService` resolve the context inside a **fresh scope per use**, `PresenceService` already takes `IDbContextFactory`, `PresenceActivityMonitor` uses `IServiceScopeFactory`, and the singleton `GrpcHealthServiceImpl` (core capabilities, called by all 14 module hosts) creates a scope for every scoped lookup. Controllers, gRPC services, hosted services, the search providers, `DbInitializer`, the seeders and migrations all get a fresh scope per request/iteration, so a captured context lives for one operation only.
- ✓ **Converted — the render-time surface:** `UserDirectoryService`, `TeamDirectoryService`, `OrganizationDirectoryService`, `GroupDirectoryService` and `AdminSettingsService` now create a short-lived context per operation from `IDbContextFactory`, with the context threaded into their private helpers (and `OrganizationDirectoryService`'s duplicated membership read extracted into `FindMemberAsync`). These are the DB-backed implementations the Blazor host resolves — the gRPC variants are module-host-only — so circuits holding them carried exactly the home-widget hazard.
- ✓ **Tests** — new `DirectoryServiceContextTests` (team / organization / group) plus contract tests in `UserDirectoryServiceTests` and `AdminSettingsServiceTests`, all reworked onto a shared `InMemoryCoreDbContextFactory` double that records every context it hands out. `Core.Auth.Tests` **179 pass** (was 174).
- ✓ **REG-1 found + fixed in this branch — module-host DI gap.** The first sweep deploy broke the **Calendar and AI module hosts**: `Unable to resolve service for type 'DotNetCloud.Core.Data.Context.IDbContextFactory' while attempting to activate '...OrganizationDirectoryService'`, 4× in 30s. Process-isolated hosts build their **own** container, so they never inherited the factory from Core.Server's `AddDotNetCloudDbContext` — while they do register a DB-backed converted service next to their own `AddDbContext<CoreDbContext>`. Fixed with a single-source-of-truth helper `AddCoreDbContextFactory(connectionString, provider)` (now also used by `AddDotNetCloudDbContext`) called beside every raw `AddDbContext<CoreDbContext>`: `Calendar.Host`, `AI.Host`, and `Files.Host` pre-emptively. Its XML doc states the rule and the exact failure message.
- ✓ **Deployed + verified live (2026-09-22, server agent — `cloud`)** — `deploy.sh --force --verify` → **15/15 targets**; `/health/ready` **Healthy 14/14**; `blazor.web.js` **200**; no pending migrations; deployed `Core.Auth.dll` and the calendar/AI host DLLs **md5-identical** to the build output; Release build 0 warnings / 0 errors with Core.Auth 179, Core 532, Core.Server 787, Integration 183 passing. The buggy first sweep deploy logged the 4 DI errors; the corrected boot logs **0** `Unable to resolve service for type` / `InvalidOperationException` / `second operation was started` across 22k lines. Operator exercised Home, admin login, a file share and an admin setting write — `Updated system setting dotnetcloud.ai:RequestTimeoutSeconds` confirms the converted `AdminSettingsService` wrote successfully.
- ☐ **Test-coverage gap noted:** the integration suite builds the real Core.Server host, so it cannot catch a module-host DI gap — only a deploy plus log check does. A per-module-host startup smoke test (build each host's service collection and resolve its registered services) would guard this class of regression; deliberately not attempted here.

## Recent Work — Android calendar reminder alerts: duplicate alerts + wording (2026-09-27, `fix/android-alerts`)

> No plan doc — from an operator bug report: _"several alerts about the Rush Concert being in 168 hours … I had to keep dismissing them"_. The `168 hours` was the Android local alarm printing the configured offset (10080 minutes = one week) instead of the time remaining.

- ✓ **Ready to commit** — the Android changes are complete, unit-tested and **on-device verified (2026-09-27)**; they land in a follow-up commit on `fix/android-alerts` (the branch's first push carried the server half so `cloud.kimball.home` could deploy). Commit pending the operator's approval.
- ✓ **Root cause** — alarm identity came from `string.GetHashCode()` / `HashCode.Combine`, both of which .NET seeds **randomly per process**, so a re-scheduled reminder never matched the `PendingIntent` armed by an earlier process: `AlarmManager` treated it as a new alarm. Alarms accumulated across app starts, boots and SignalR reconnects and all fired at their shared trigger time. `CancelReminders` could only cancel a fixed offset list (1440 minutes or less, so a one-week reminder was uncancellable) and `CancelAllReminders` cancelled **nothing at all** — it only deleted a preferences key.
- ✓ **Delivery-once** — new `CalendarReminderPlanner` (pure) + `CalendarReminderAlarmStore` (preferences, 2-day retention): a reminder that became due while the app was closed is delivered **once** as a catch-up alarm, an already-delivered occurrence is never planned again, and alarms that are no longer wanted (event edited/deleted, reminder removed, offset changed, already delivered) are actively cancelled.
- ✓ **Identity** — new `CalendarAlarmIdentity` (process-stable FNV-1a, pinned by tests) supplies the request code and the notification id, so re-scheduling _replaces_ the pending alarm and a redelivery _updates_ the notification instead of stacking a second one.
- ✓ **Wording** — `CalendarReminderText` builds the body from the real time remaining ("Starts in 15 minutes" / "Starts in 2h 30m" / "Starts in 7 days"), so a late or catch-up delivery no longer announces the whole offset.
- ✓ **Reminder picker** — `EventEditViewModel`'s labels and values were mismatched (7 labels to 8 values, so _every_ choice was one step off: "1 day before" stored 2 hours, and the 1-day slot was unreachable); they are now paired, and a custom offset typed in the web UI (e.g. one week) is **preserved** instead of being silently cleared by the two-way sync, with a hint on the editor explaining it.
- ✓ **Tests** — 33 new tests in `CalendarReminderAlarmTests` (pinned FNV-1a values, identity stability/range, catch-up-once, delivered-never-again, stale-alarm cancellation, record round-trip + prune, wording). Android suite **479 pass / 1 skip**; arm64 Debug build **0 warnings / 0 errors**.
- ✓ **On-device verification (R5CWC356B2K) — PASSED (2026-09-27).** A one-week reminder (the operator's own _Rush Concert!_ event, 10080 min) alerted **exactly once** (notification id 4314) on the first post-boot scan after a reboot purged the legacy alarms; the body read **"Starts in 6 days"** — the real time remaining, not the configured "168 hours". An app restart + calendar load, a further calendar load, a real SignalR reconnect and a **second reboot** each scheduled **0** alarms and added no `nm.Notify` (one notification for the entire run). Picking **"1 day before"** armed the alarm exactly 24 h before the event start (three times — for a 9/30, a 10/1 and a 10/20 event) and the editor re-opened showing "1 day before" with no custom-offset hint. Deleting an event **cancels its armed alarm** (it leaves `dumpsys alarm`'s pending list). ⚠️ `dumpsys alarm`'s "Addition history" keeps fired/­cancelled alarms — the pending list is the `NNN pending alarms:` block; reading the history as pending misleads.
- ⚠️ **Legacy alarms** — alarms armed by the previous build carry the old per-process request codes and cannot be cancelled by the new code; they stay armed until they fire or the device is restarted. A single reboot (or clearing app data) purges them.

## Recent Work — Calendar reminder dispatch: long-lead window + notification type (2026-09-27, `fix/android-alerts`, server half)

> Server-side defects found while confirming that the phone's repeated _“in 168 hours”_ alerts could not have come from the server. Deploy handoff raised for `cloud.kimball.home`.

- ✓ **Long-lead reminders fired ~6 days late** — `ReminderDispatchService` looked only a fixed **24 hours** ahead, so an event further away was never even loaded and its reminder could only fire once the event came within a day (a one-week reminder fired at ~36 h before the event). The window is now derived from the largest configured `MinutesBefore` (`ResolveLookAheadWindowAsync`, one `MAX(MinutesBefore)` query per scan), floored at 24 h and capped at 366 days
- ✓ **Notification category was ignored** — `CoreCapabilitiesServiceImpl.SendNotification` accepted `Category` and then hard-coded `Info`/`Normal`, so calendar reminders were filed as generic information. `Category = "Reminder"` now stores `NotificationType.Reminder` + `Priority.High`; every other category keeps the previous defaults, so no other module's notifications change
- ✓ **Correction recorded** — the earlier claim that each reminder produced **two** bell notifications was **wrong**: module hosts use a process-local `InProcessEventBus`, the `PublishEvent` capability is a documented no-op, and nothing subscribes to `ReminderTriggeredEvent` in the Calendar host, so that publish is inert. Exactly one notification is produced (by `CalendarReminderEventHandler` through `SendNotification`); the code now documents this and no duplicate was "fixed"
- ✓ **Tests** — 5 new `ReminderDispatchServiceTests` (window resolution: minimum / derived from the largest offset / clamped; and the regression cases: a 7-day reminder on an event 7 days out now fires, while one 10 days out does not) plus 9 `CoreCapabilitiesNotificationCategoryTests` cases. Calendar module **205 pass / 0 fail**; Core.Server **796 pass** (1 pre-existing `ProgramRootCaTests` failure, 1 skip); `DotNetCloud.CI.slnf` Release build 0 warnings / 0 errors
- ✓ **Deployed + verified on `cloud.kimball.home` (2026-09-27)** — `deploy.sh --force --verify` **15/15 targets**; `.last-deploy-commit` = `238764083a10`, version **0.6.12**; `/health/ready` **Healthy 14/14**, `blazor.web.js` **200**, no pending migrations; deployed `Core.Server.dll` / `dotnetcloud.calendar.dll` / `Calendar.Data.dll` all **md5-identical** to the build output with the new members present. The expected one-off catch-up burst arrived exactly as predicted.
- ✓ **Window fix proven live on real data (no synthetic probe)** — the operator's own _"Rush Concert!"_ event, **6.7 days out** (`StartUtc 2026-10-04 14:00Z`), dispatched its 10080-min reminder on the **first scan after the restart** (`ReminderLogs` row, `Success = 1`, triggered `23:46:53Z` ≈ 1.8 min after service start). The old fixed 24 h window could not have loaded that event at all — the reminder would have fired ~5.7 days late.
- ✓ **Defect found while verifying — the Calendar host never sent the `module-id` gRPC header** (pre-existing on `main`, **not** from this branch): `CalendarReminderEventHandler` / `CalendarEventBroadcastHandler` called a bare `CoreCapabilitiesClient`, so Core.Server's `AuthenticationInterceptor` rejected **every** capability call as `Unauthenticated: "Missing module-id metadata header"` (`Failed to send in-app notification` / `Failed to broadcast realtime event`) — and **no calendar reminder had ever reached the bell** (the notifications table contained **0 `Reminder` rows, ever** — only 5 `dotnetcloud.files` Share rows). The `Category = "Reminder"` mapping added by this branch was therefore unreachable in production.
- ✓ **Fixed + re-verified in a second deploy** — the header is attached on all three call sites (the pattern already used by the Chat/Tracks hosts, `GrpcTeamDirectory` and `SearchIndexEventBridgeHandler`), with `_moduleId` from the supervisor-provided `DOTNETCLOUD_MODULE_ID`; 3 regression tests in `CalendarReminderEventHandlerTests` (header on notify, header on broadcast, broadcast still attempted when notify is rejected). After re-arming the genuinely-undelivered reminder: core log `SendNotification: 'Rush Concert!' to 1 recipients from module dotnetcloud.calendar` + `gRPC call completed` (accepted), calendar log `Reminder dispatched … (Notification, 10080min before)`, `ReminderLogs` `Success = 1`, and the bell row `Type = Reminder` / `Priority = High` / `Message = Starts in 9464 minutes` / `ActionUrl = /apps/calendar/events/01a05609-…`; **0** `missing module-id metadata` rejections afterwards. `deploy.sh --force --verify` **15/15 targets**, Healthy **14/14**, Calendar tests **208 pass / 0 fail** (was 205), Release build 0 warnings.
- ☐ **Still open elsewhere (recorded, not fixed):** Files' own `CoreCapabilitiesClient` (`Modules/Files.Data/Services/CoreCapabilitiesClient.cs`) attaches no `module-id` header either, so any Files capability call would be rejected the same way — a shared client interceptor in `Core.Grpc` would prevent the whole class.

## Recent Work — Android calendar alerts still firing: stale build + delivery hardening (2026-09-28, `fix/still-getting-unexpected-alarms`)

> Operator bug report two days after phase-2.10.3 shipped: _"even after the android calendar alert fixes, I just got several of them (Rush Concert!) in the last 30 minutes … there needs to be snooze/cancel buttons … left swipe will not do the trick"_.

- ✓ **First: the installed build was a pre-fix revision.** `adb logcat -s DotNetCloud` showed `Process event … '{title}' at …, N reminders` and `Scheduled 1 calendar reminder alarms.` — both strings exist **only** in `adad9306^` (`git show 'adad9306^:<file>'` proves it), and no delivered-occurrence bookkeeping was in play, while the local arm64 Debug APK had been rebuilt _after_ the install timestamp (14:38 install vs 14:52 build). So the committed fix had never run on the phone. ⚠️ **Lesson: before re-debugging "shipped" code, verify what is installed** — compare an on-device log line against the source and the install time against the APK build time.
- ✓ **One scheduling path, scoped to what it fetched** — new pure `CalendarReminderCoverage`; `RescheduleAllAsync` (`now − 1 day … now + 90 days`) is now the only pass that arms or cancels, and only for occurrences inside the window it fetched. The calendar view no longer schedules from the on-screen slice — that disarmed every day it did not fetch (in Day view, all of them) and every month but the one on screen.
- ✓ **Resync window widened** to `now − 1 day … now + 90 days`, so a long-lead reminder (e.g. one week before, created on the web) is armed without the user opening the event's month first.
- ✓ **Delivery is at-most-once at the delivery point too** — `CalendarReminderPlanner.ShouldDeliver` is re-checked inside `CalendarAlarmReceiver` (covers an alarm left armed by an older build) and again immediately before arming a catch-up (covers the race with an alarm firing mid-pass), with skipped records kept out of the persisted set.
- ✓ **Passes serialized** (`SemaphoreSlim`; the HTTP fetch deliberately stays outside the lock) so a boot reschedule, a SignalR connect/reconnect and a calendar load can no longer interleave into a double-arm.
- ✓ **Snooze / Dismiss actions, and swipe = dismiss.** The reminder notification now carries **`Snooze 15 min`** and **`Dismiss`**, plus a `SetDeleteIntent`, so a **left-swipe cancels the reminder for good** instead of only hiding it. Snooze re-arms the same stable pending intent and re-delivers exactly once; the occurrence stays recorded as delivered, so nothing loops.
- ✓ **Shared alarm plumbing** — `CalendarAlarmScheduling` (AlarmManager access, exact-alarm permission, exact/inexact arming) and `CalendarAlarmReceiver.CreateAlarmIntent` give the scheduler, the alarm and the snooze action one intent contract, so a snooze replaces (or can cancel) the very pending intent the scheduler armed.
- ✓ **Bug the device test caught: "Snooze 10 min" snoozed for 60 minutes.** `PendingIntent` identity ignores extras, so two snooze choices sharing an action string resolved to _one_ pending intent and the second re-pointed the first at its own delay. The action request code now carries the action **and its argument** (regression test `ActionRequestCode_DiffersForActionsThatShareAnActionString`); the operator then asked for a single 15-minute snooze, which is what ships.
- ✓ **Bug fixed before shipping (found in review): a snoozed re-delivery had no title to show.** The notification's action intents did not copy the event title, and `Snooze` re-arms the reminder from its action intent — the re-delivered alarm would have been dropped as "missing required extras". Title + calendar are now copied onto every action intent, and a title-less delivery falls back to `Calendar reminder` instead of vanishing.
- ✓ **Diagnostics restored** — per-event `Event … 'title' at …, N reminder(s)` and per-pass `Reminders: desired=…, alreadyDelivered=…, planned=…, coverage=…`, so a pass that arms nothing is distinguishable from one that never saw the event.
- ✓ **Tests** — `Calendar`-filtered run **59 pass** (coverage window incl. the boundary + empty-month cases, `ShouldDeliver`, action request-code identity); **Android suite 508 pass / 1 skip / 0 fail**; arm64 Debug build **0 warnings / 0 errors**.
- ✓ **On-device verification (R5CWC356B2K, 2026-09-28).** Reboot → the operator's own _Rush Concert!_ one-week reminder delivered **once**, then every pass planned **0** (`alreadyDelivered=1`); **5 app restarts + a calendar load + a boot reschedule added no notification at all**. A probe event (tomorrow 09:00 + "1 day before" ⇒ already due) delivered once through the unified pass and showed exactly **`Snooze 15 min` + `Dismiss`**; **swiping the next one away raised the dismiss handler** (`Calendar reminder for event … dismissed by the user`) and a force-stop + relaunch afterwards re-posted nothing; `Snooze` re-armed the same pending intent for exactly +15 min. All four test events were deleted again and the app's alarm list ends empty (the operator's own reminder is untouched and already delivered).
- ✓ **Bug found on device: a resync silently cancelled the user's snooze.** The delivered occurrence was still listed as armed, so the next pass's cancel sweep cancelled the alarm the snooze had just re-armed (`dumpsys alarm` cancellation history: `Reason=alarm_cancelled … rtc=17:40:54` for the snooze armed at 17:39:58 — and reading the _same_ dump made it look "still pending", because it keeps cancelled alarms too). `Snooze` now removes the occurrence from that bookkeeping (`CalendarReminderRecords.Except` + `CalendarReminderAlarmStore.ForgetScheduled`); after the fix a force-stop + full resync leaves it armed (`policyWhenElapsed: requester=+14m38s`).
- ⚠️ **Upgrade note** — alarms armed by a pre-fix build carry random per-process request codes and cannot be cancelled by the new code; one reboot purges them, so an upgrade needs a reboot before the fix can be trusted.

## Table of Contents

1. [Pre-Implementation Setup](#pre-implementation-setup)
2. [Phase 0: Foundation](#phase-0-foundation)
3. [Demo Mode — Restricted Trial Accounts](#demo-mode--restricted-trial-accounts)
4. [Phase 1: Files (Public Launch)](#phase-1-files-public-launch)
5. [Phase 2: Chat & Notifications](#phase-2-chat--notifications)
6. [Phase 3: Contacts, Calendar & Notes](#phase-3-contacts-calendar--notes)
7. [Phase 4: Project Management (Tracks)](#phase-4-project-management-tracks)
8. [Phase 5: Media (Photos, Music, Video)](#phase-5-media-photos-music-video)
9. [Phase 6: Email & Bookmarks](#phase-6-email--bookmarks)
10. [Phase 7: Video Calling & Screen Sharing](#phase-7-video-calling--screen-sharing)
11. [Phase 8: Search, Auto-Updates & Polish](#phase-8-search-auto-updates--polish)
12. [Phase 9: AI Assistant](#phase-9-ai-assistant)
13. [Phase 10: End-to-End Encryption (E2EE)](#phase-10-end-to-end-encryption-e2ee)
14. [Phase 11: Auto-Updates](#phase-11-auto-updates)
15. [Infrastructure & DevOps](#infrastructure--devops)
16. [Documentation & Support](#documentation--support)
17. [Virtual File Syncing — Files On-Demand](#virtual-file-syncing--files-on-demand)

---

## Pre-Implementation Setup

### Repository & Project Structure

**Objective:** Establish the monorepo structure and foundational files

- ✓ Initialize Git repository (if not already done)
- ✓ Create `.gitignore` for .NET projects
- ✓ Create solution file: `DotNetCloud.sln`
- ✓ Create project directory structure:
  - ✓ `src/Core/`
  - ✓ `src/Modules/`
  - ✓ `src/UI/`
  - ✓ `src/Clients/`
  - ✓ `tests/`
  - ✓ `tools/`
  - ✓ `docs/`
- ✓ Add LICENSE file (AGPL-3.0)
- ✓ Create comprehensive README.md with project vision
- ✓ Create CONTRIBUTING.md with contribution guidelines

### Development Environment Setup

**Objective:** Document and configure local development prerequisites

- ✓ Document .NET version requirements (.NET 10)
- ✓ Create `global.json` for .NET version pinning
- ✓ Create `.editorconfig` for code style consistency
- ✓ Create `Directory.Build.props` for common project settings
- ✓ Create `Directory.Build.targets` for common build configuration
- ✓ Set up `NuGet.config` for dependency management
- ✓ Document IDE setup for Visual Studio, VS Code, Rider
- ✓ Document Docker setup for local testing
- ✓ Create development workflow guidelines (branch strategy, PR requirements)

### Base CI/CD Configuration

**Objective:** Set up initial CI/CD pipelines for build and test

- ✓ Create Gitea Actions workflow file (`.gitea/workflows/build-test.yml`)
- ✓ Create GitHub Actions workflow file (`.github/workflows/build-test.yml`)
  - ✓ Docker Engine installed in WSL 2 (setup script: `tools/setup-docker-wsl.sh`)
  - ✓ DatabaseContainerFixture with WSL auto-detection (native Docker → WSL fallback)
  - ✓ PostgreSQL 16 container tests passing (6/6)
  - ✓ SQL Server CI matrix job (GitHub/Gitea Actions service container)
  - ✓ SQL Server local testing via SQL Server Express (Windows Auth, shared memory)
- ✓ Set up build artifact generation
- ✓ Configure package publishing pipeline skeleton
- ✓ Create status badge documentation (docs/development/STATUS_BADGES.md)

### Code Review Plans

**Objective:** Plan comprehensive code reviews before feature-complete milestone

- ✓ Create general code review plan (`docs/CODE_REVIEW_PLAN.md`) — 5 phases, 62 projects, ~14-22h
- ✓ Create security-focused review plan (`docs/SECURITY_REVIEW_PLAN.md`) — 10 phases, OWASP-mapped, ~16-26h, 20 pre-discovery findings
- ✓ Execute Phase 1 — Automated Analysis (both plans): style compliance (2,190 violations found), code coverage (5,248+ tests pass), code smell scan (6 TODO/FIXME markers), raw SQL scan (1 legitimate usage), XML doc coverage (excellent)
- ✓ Execute Phase 2 — Core Monolith Deep Review: IEvent interface contract gap, duplicate DefaultDbContextFactory, Program.cs god method, CoreHub dependency issues documented
- ✓ Execute Phase 3 — Module Reviews: 15 modules reviewed, 3 missing test projects flagged (Bookmarks, Email, About), Console.WriteLine diagnostic calls flagged in Files/Chat
- ✓ Execute Phase 4 — Client/CLI/UI Reviews: Android obsolete API flagged, 3 test project gaps documented
- ✓ Execute Phase 5 — Consolidation: Complete findings in `docs/CODE_REVIEW_FINDINGS.md` with 6 critical, 10 high, 15+ medium, 20+ low issues; per-module scorecards; prioritized action items
- ✓ Execute Security Review — All 10 phases completed:
  - ✓ Phase 1 — Automated Scanning: SAST (0 security-specific errors), dependency scan (0 vulnerable packages), secret detection (17 hardcoded credentials found), config audit (AllowedHosts, TLS bypasses)
  - ✓ Phase 2 — Authentication & Authorization: OpenIddict/PKCE verified, capability tiers confirmed, session cookies secure, password/MFA policy validated
  - ✓ Phase 3 — TLS/Network/Transport: 3 TLS bypasses reviewed, 1 fixed (Email), others documented as intentional; HTTPS, HSTS, CORS verified
  - ✓ Phase 4 — Input Validation: No SQL injection, XSS mitigated via HtmlSanitizer, open redirect protected, Host header injection fixed
  - ✓ Phase 5 — File Upload: 6 endpoints inventoried, extension whitelisting gap documented; shared `FileValidationService` created with magic byte validation, filename sanitization; applied to all 6 upload endpoints
  - ✓ Phase 6 — Cryptography: AES-256-GCM, WOPI tokens, password hashing all verified
  - ✓ Phase 7 — Configuration/Secrets: All 17 design-time factories remediated to use env vars
  - ✓ Phase 8 — Logging/Error Handling: Error disclosure locked down, log masking verified; 3 sensitive data leak locations fixed (FCM, Gmail OAuth, API body preview); CLI Console.WriteLine audit completed (no findings)
  - ✓ Phase 9 — Cross-Module Trust: gRPC boundaries verified, event bus audited; cross-module trust docs created
  - ✓ Phase 10 — Consolidation: Complete findings in `docs/SECURITY_REVIEW_FINDINGS.md`, remediation roadmap defined, security docs created; key rotation automation implemented; CSP documentation added to deployment guide
  - ✓ Strict-CSP follow-up (H-4): eval-dependent libraries were made CSP-safe instead of re-allowing `'unsafe-eval'` — Butterchurn preset equations are pre-compiled at build time (`tools/butterchurn-presets/precompile-presets.cjs` → `butterchurn-presets-compiled.js`; 371 presets / 2513 equations, diffed against `new Function` and exercised through the real `loadPreset` under a simulated strict CSP), the music playbar scroll helper became a named JS function, and the Video player bundle loads via an ES module
- ✓ Test tautology audit — `docs/TEST_TAUTOLOGY_AUDIT_PLAN.md` and `docs/TEST_TAUTOLOGY_FINDINGS.md`; Roslyn scanner `tools/TestTautologyScanner`; 7,372 test methods classified (0 strict remaining); two remediation batches applied (8 deletions, 3 deterministic rewrites); full suite 7,537 passed / 0 failed / 3 skipped; commit awaiting approval

---

## Phase 0: Foundation

### Objective

Core platform boots, authenticates a user, loads a module, serves the Blazor UI. Establishes the foundation for all subsequent phases.

### Milestone Criteria

- [ ] `dotnetcloud setup` wizard runs successfully
- [ ] Admin user can be created with MFA enabled
- [ ] User can log in to Blazor UI
- [ ] Example module loads and responds to health checks
- [ ] Core infrastructure tests pass against all three database engines

---

## Phase 0.1: Core Abstractions & Interfaces

### DotNetCloud.Core Project

**Create shared abstractions and interfaces layer**

#### Capability System

- ✓ Create `ICapabilityInterface` marker interface
- ✓ Create `CapabilityTier` enum (Public, Restricted, Privileged, Forbidden)
- ✓ Implement public tier interfaces:
  - ✓ `IUserDirectory` - query user information
  - ✓ `ICurrentUserContext` - get current caller context
  - ✓ `INotificationService` - send notifications
  - ✓ `IEventBus` - publish/subscribe to events
- ✓ Implement restricted tier interfaces:
  - ✓ `IStorageProvider` - file storage operations
  - ✓ `IModuleSettings` - module configuration
  - ✓ `ITeamDirectory` - team information
- ✓ Implement privileged tier interfaces:
  - ✓ `IUserManager` - create/disable users
  - ✓ `IBackupProvider` - backup operations
- ✓ Document forbidden interfaces list

#### Context & Authorization

- ✓ Create `CallerContext` record:
  - ✓ `Guid UserId` property
  - ✓ `IReadOnlyList<string> Roles` property
  - ✓ `CallerType Type` property
  - ✓ Validation logic
- ✓ Create `CallerType` enum (User, System, Module)
- ✓ Create `CapabilityRequest` model with:
  - ✓ Capability name
  - ✓ Required tier
  - ✓ Optional description

#### Module System

- ✓ Create `IModuleManifest` interface:
  - ✓ `string Id` property
  - ✓ `string Name` property
  - ✓ `string Version` property
  - ✓ `IReadOnlyCollection<string> RequiredCapabilities` property
  - ✓ `IReadOnlyCollection<string> PublishedEvents` property
  - ✓ `IReadOnlyCollection<string> SubscribedEvents` property
- ✓ Create `IModule` base interface:
  - ✓ `IModuleManifest Manifest` property
  - ✓ `Task InitializeAsync(ModuleInitializationContext context, CancellationToken cancellationToken)` method
  - ✓ `Task StartAsync(CancellationToken cancellationToken)` method
  - ✓ `Task StopAsync(CancellationToken cancellationToken)` method
- ✓ Create `IModuleLifecycle` interface:
  - ✓ Extends `IModule` and `IAsyncDisposable`
  - ✓ `Task DisposeAsync()` method
- ✓ Create `ModuleInitializationContext` record:
  - ✓ `string ModuleId` property
  - ✓ `IServiceProvider Services` property
  - ✓ `IReadOnlyDictionary<string, object> Configuration` property
  - ✓ `CallerContext SystemCaller` property

#### Event System

- ✓ Create `IEvent` base interface
- ✓ Create `IEventHandler<TEvent>` interface
- ✓ Create `IEventBus` interface:
  - ✓ `Task PublishAsync<TEvent>(TEvent @event, CallerContext caller)` method
  - ✓ `Task SubscribeAsync<TEvent>(IEventHandler<TEvent> handler)` method
  - ✓ `Task UnsubscribeAsync<TEvent>(IEventHandler<TEvent> handler)` method
- ✓ Create event subscription model

#### Data Transfer Objects (DTOs)

- ✓ Create user DTOs (UserDto, CreateUserDto, UpdateUserDto)
- ✓ Create organization DTOs
- ✓ Create team DTOs
- ✓ Create permission DTOs
- ✓ Create module DTOs
- ✓ Create device DTOs
- ✓ Create settings DTOs

#### Error Handling

- ✓ Create error code constants class
- ✓ Define standard exception types:
  - ✓ `CapabilityNotGrantedException`
  - ✓ `ModuleNotFoundException`
  - ✓ `UnauthorizedException`
  - ✓ `ValidationException`
- ✓ Create API error response model

#### Documentation

- ✓ Create `docs/architecture/core-abstractions.md` with comprehensive guide
- ✓ Add comprehensive XML documentation (///) to all public types
- ✓ Create `src/Core/DotNetCloud.Core/README.md` for developers

---

## Phase 0.2: Database & Data Access Layer

### DotNetCloud.Core.Data Project

**Create EF Core database abstraction and models**

#### Multi-Provider Support

- ✓ Create `IDbContextFactory<CoreDbContext>` abstraction
- ✓ Create `ITableNamingStrategy` interface for schema/prefix handling
- ✓ Implement `PostgreSqlNamingStrategy` (use schemas: `core.*`, `files.*`, etc.)
- ✓ Implement `SqlServerNamingStrategy` (use schemas)
- ✓ Create provider detection logic based on connection string
- ✓ **Refactored: Authoritative provider resolution from config** (not connection-string heuristics)
  - ✓ `DatabaseProviderConfiguration` — shared parser/normalizer for configured provider values
  - ✓ Server startup resolves `Database:Provider` from config (canonical) or `databaseProvider` (legacy), fail-fast if absent
  - ✓ `AddDotNetCloudDbContext` and `AddModuleDbContexts` accept explicit `DatabaseProvider` parameter
  - ✓ CLI `ServiceProviderFactory` and `SetupCommand` use explicit configured provider
  - ✓ Backward-compatible config reads: `Database:Provider` + legacy `databaseProvider` both supported; canonical key written forward
  - ✓ `appsettings.json` and `appsettings.Development.json` include `Database.Provider` default

#### CoreDbContext & Models

**ASP.NET Core Identity Models**

- ✓ Create `ApplicationUser` entity (extends `IdentityUser<Guid>`):
  - ✓ `string DisplayName` property
  - ✓ `string? AvatarUrl` property
  - ✓ `string Locale` property
  - ✓ `string Timezone` property
  - ✓ `DateTime CreatedAt` property
  - ✓ `DateTime? LastLoginAt` property
  - ✓ `bool IsActive` property
- ✓ Create `ApplicationRole` entity (extends `IdentityRole<Guid>`):
  - ✓ `string Description` property
  - ✓ `bool IsSystemRole` property
- ✓ Configure Identity relationships (IdentityUserClaim, IdentityUserRole, etc.)

**Organization Hierarchy Models**

- ✓ Create `Organization` entity:
  - ✓ `string Name` property
  - ✓ `string? Description` property
  - ✓ `DateTime CreatedAt` property
  - ✓ Soft-delete support (IsDeleted, DeletedAt)
- ✓ Create `Team` entity:
  - ✓ `Guid OrganizationId` FK
  - ✓ `string Name` property
  - ✓ Soft-delete support
- ✓ Create `TeamMember` entity:
  - ✓ `Guid TeamId` FK
  - ✓ `Guid UserId` FK
  - ✓ `ICollection<Guid> RoleIds` for team-scoped roles
- ✓ Create `Group` entity (cross-team permission groups):
  - ✓ `Guid OrganizationId` FK
  - ✓ `string Name` property
- ✓ Create `GroupMember` entity:
  - ✓ `Guid GroupId` FK
  - ✓ `Guid UserId` FK
- ✓ Create `OrganizationMember` entity:
  - ✓ `Guid OrganizationId` FK
  - ✓ `Guid UserId` FK
  - ✓ `ICollection<Guid> RoleIds` for org-scoped roles

**Permissions System Models**

- ✓ Create `Permission` entity:
  - ✓ `string Code` property (e.g., "files.upload")
  - ✓ `string DisplayName` property
  - ✓ `string? Description` property
- ✓ Create `Role` entity:
  - ✓ `string Name` property
  - ✓ `string? Description` property
  - ✓ `bool IsSystemRole` property
  - ✓ `ICollection<Permission> Permissions` navigation
- ✓ Create `RolePermission` junction table

**Settings Models (Three Scopes)**

- ✓ Create `SystemSetting` entity:
  - ✓ `string Module` property (which module owns this setting)
  - ✓ `string Key` property
  - ✓ `string Value` property (JSON serializable)
  - ✓ Composite key: (Module, Key)
  - ✓ `DateTime UpdatedAt` property
  - ✓ `string? Description` property
- ✓ Create `OrganizationSetting` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid OrganizationId` FK
  - ✓ `string Key` property
  - ✓ `string Value` property
  - ✓ `string Module` property
  - ✓ `DateTime UpdatedAt` property
  - ✓ `string? Description` property
  - ✓ Unique constraint: (OrganizationId, Module, Key)
- ✓ Create `UserSetting` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid UserId` FK
  - ✓ `string Key` property
  - ✓ `string Value` property (encrypted for sensitive data)
  - ✓ `string Module` property
  - ✓ `DateTime UpdatedAt` property
  - ✓ `string? Description` property
  - ✓ `bool IsEncrypted` property for sensitive data flag
  - ✓ Unique constraint: (UserId, Module, Key)

**Device & Module Registry Models**

- ✓ Create `UserDevice` entity:
  - ✓ `Guid UserId` FK
  - ✓ `string Name` property (e.g., "Windows Laptop")
  - ✓ `string DeviceType` property (Desktop, Mobile, etc.)
  - ✓ `string? PushToken` property
  - ✓ `DateTime LastSeenAt` property
- ✓ Create `InstalledModule` entity:
  - ✓ `string ModuleId` property (primary key, e.g., "dotnetcloud.files")
  - ✓ `Version Version` property
  - ✓ `string Status` property (Enabled, Disabled, UpdateAvailable)
  - ✓ `DateTime InstalledAt` property
- ✓ Create `ModuleCapabilityGrant` entity:
  - ✓ `string ModuleId` FK
  - ✓ `string CapabilityName` property
  - ✓ `DateTime GrantedAt` property
  - ✓ `Guid? GrantedByUserId` (admin who approved)

#### EF Core Configuration

- ✓ Create `CoreDbContext` class extending `IdentityDbContext<ApplicationUser, ApplicationRole, Guid>`
- ✓ Configure all entity relationships
- ✓ Set up automatic timestamps (CreatedAt, UpdatedAt)
- ✓ Configure soft-delete query filters
- ✓ Set up table naming strategy application
- ✓ Create design-time factory for migrations

#### Database Initialization

- ✓ Create `DbInitializer` class:
  - ✓ Database creation
  - ✓ Seed default system roles
  - ✓ Seed default permissions
  - ✓ Seed system settings
- ✓ Create migration files for each supported database:
  - ✓ PostgreSQL migrations
  - ✓ SQL Server migrations

---

## Phase 0.3: Service Defaults & Cross-Cutting Concerns

### DotNetCloud.Core.ServiceDefaults Project

**Create shared infrastructure for all projects**

#### Logging Setup

- ✓ Configure Serilog:
  - ✓ Console sink for development
  - ✓ File sink for production
  - ✓ Structured logging format
  - ✓ Log level configuration per module
- ✓ Create log context enrichment (user ID, request ID, module name)
- ✓ Set up log filtering

#### Health Checks

- ✓ Create health check infrastructure
- ✓ Implement database health check
- ✓ Create custom health check interface for modules
- ✓ Set up health check endpoints

#### OpenTelemetry Setup

- ✓ Configure metrics collection:
  - ✓ HTTP request metrics
  - ✓ gRPC call metrics
  - ✓ Database query metrics
- ✓ Configure distributed tracing:
  - ✓ W3C Trace Context propagation
  - ✓ gRPC interceptor for tracing
  - ✓ HTTP middleware for tracing
- ✓ Implement trace exporter configuration

#### Security Middleware

- ✓ Create CORS configuration
- ✓ Add security headers middleware:
  - ✓ Content-Security-Policy
  - ✓ X-Frame-Options
  - ✓ X-Content-Type-Options
  - ✓ Strict-Transport-Security
- ✓ Create authentication/authorization middleware

#### Error Handling

- ✓ Create global exception handler middleware
- ✓ Implement consistent error response formatting
- ✓ Add request validation error handling

#### Request/Response Logging

- ✓ Create request/response logging middleware
- ✓ Configure sensitive data masking

---

## Phase 0.3.1: UUIDv7 Time-Ordered GUIDs

### Infrastructure (`DotNetCloud.Core`)

- ✓ Create `GuidGenerator` utility class with `NewSequentialGuid()` → `Guid.CreateVersion7()`
- ✓ Create `SequentialGuidValueGenerator` (EF Core `ValueGenerator<Guid>`)
- ✓ Create `ApplySequentialGuidDefaults` model builder helper

### DbContext Updates

- ✓ Update `CoreDbContext.OnModelCreating` to apply sequential GUID defaults
- ✓ Update all 14 module DbContexts (AI, Bookmarks, Calendar, Chat, Contacts, Email, Example, Files, Music, Notes, Photos, Search, Tracks, Video)

### Code Migration

- ✓ Replace ALL `Guid.NewGuid()` → `Guid.CreateVersion7()` across 573 files (3,890 occurrences)

### Database Migrations (SQL Server)

- ✓ Core SQL Server migration (`NEWSEQUENTIALID()` on all Guid PK columns)
- ✓ 13 module SQL Server migrations (one per module with SqlServer data project)

### Database Status (PostgreSQL)

- ☐ No migration needed — UUIDv7 generated client-side via `ValueGenerator`, no schema changes

### Verification

- ✓ Build succeeds (`dotnet build DotNetCloud.CI.slnf -c Release`)
- ☐ Test suite passes (`dotnet test`)
- ☐ Deploy to staging for smoke test

---

## Phase 0.4: Authentication & Authorization

### OpenIddict Setup

**OAuth2/OIDC Server Implementation**

#### Core Configuration

- ✓ Add OpenIddict NuGet packages (`OpenIddict.AspNetCore`, `OpenIddict.EntityFrameworkCore`)
- ✓ Configure OpenIddict in dependency injection:
  - ✓ Server features (token/authorize/logout/userinfo/introspect/revoke endpoints)
  - ✓ Token formats (JWT default in OpenIddict 5.x; ephemeral keys for dev)
  - ✓ Scopes (openid, profile, email, offline_access)
- ✓ Create `OpenIddictApplication` entity model for registered clients
- ✓ Create `OpenIddictAuthorization` entity model for user consent tracking
- ✓ Create `OpenIddictToken` entity model for token storage
- ✓ Create `OpenIddictScope` entity model for scope definitions
- ✓ Implement OpenIddict data access layer (EF Core via `UseOpenIddict<>()` built-in config)

#### HTTP Endpoints

- ✓ Create `AuthController` with registration, login, logout, password reset endpoints
- ✓ Create `MfaController` with TOTP setup, verify, disable, and backup code endpoints
- ✓ Create `OpenIddictEndpointsExtensions` with all 6 protocol endpoints
- ✓ Implement error handling and validation on all endpoints
- ✓ Add authorization checks on protected endpoints ([Authorize] attribute)
- ✓ Create integration tests for all endpoints (18 tests, 100% passing)

#### Deployment & Configuration

- ✓ Create `DotNetCloud.Core.Server` ASP.NET Core web project
- ✓ Configure middleware pipeline (Serilog, CORS, security headers, exception handler)
- ✓ Create appsettings.json and appsettings.Development.json
- ✓ Add swagger/OpenAPI support (dev only)
- ✓ Add health check endpoints
- ✓ Configure service registration in Program.cs

---

## Phase 0.5: Module System Infrastructure

### Module Framework

**Module abstraction and lifecycle management**

#### Module Interfaces

- ✓ Create `IModule` interface with lifecycle methods
- ✓ Create `IModuleManifest` validation
- ✓ Create `IModuleLifecycle` interface:
  - ✓ `Task InitializeAsync()`
  - ✓ `Task StartAsync()`
  - ✓ `Task StopAsync()`
  - ✓ `Task DisposeAsync()`
- ✓ Create module initialization context

#### Module Registry

- ✓ Create module registry data model
- ✓ Implement module discovery mechanism
- ✓ Create module loading strategy
- ✓ Implement module versioning support

#### Capability System Implementation

- ✓ Create capability request validation
- ✓ Implement capability tier enforcement
- ✓ Create capability granting mechanism
- ✓ Implement capability injection into modules
- ✓ Handle missing capabilities gracefully (null injection)

#### Event System Implementation

- ✓ Implement in-process event bus
- ✓ Create event publishing
- ✓ Create event subscription management
- ✓ Implement event filtering by capabilities
- ✓ Create event persistence (for replay/audit)

---

## Phase 0.6: Process Supervisor & gRPC Host

### DotNetCloud.Core.Server Project

**Process management and module communication**

#### Process Supervisor

- ✓ Create module process spawning logic
- ✓ Implement process health monitoring:
  - ✓ Periodic gRPC health checks
  - ✓ Configurable check intervals
  - ✓ Health status tracking
- ✓ Implement restart policies:
  - ✓ Immediate restart
  - ✓ Exponential backoff
  - ✓ Alert-only (no auto-restart)
- ✓ Implement graceful shutdown:
  - ✓ Signal modules to stop
  - ✓ Wait for graceful termination
  - ✓ Force kill timeout
  - ✓ Drain active connections
- ✓ Implement resource limits:
  - ✓ CPU limits (cgroups on Linux)
  - ✓ Memory limits (cgroups on Linux)
  - ✓ Job Objects on Windows

#### gRPC Infrastructure

- ✓ Configure gRPC server:
  - ✓ Unix domain socket support (Linux)
  - ✓ Named pipe support (Windows)
  - ✓ TCP fallback for Docker/Kubernetes
- ✓ Create gRPC health service
- ✓ Implement gRPC interceptors:
  - ✓ Authentication/authorization interceptor
  - ✓ CallerContext injection interceptor
  - ✓ Distributed tracing interceptor
  - ✓ Error handling interceptor
  - ✓ Logging interceptor

#### Module Loading

- ✓ Create module discovery from filesystem
- ✓ Implement module manifest loading and validation
- ✓ Create capability request validation
- ✓ Implement capability grant enforcement
- ✓ Create module configuration loading

#### Inter-Process Communication

- ✓ Define gRPC service contracts for core capabilities
- ✓ Create gRPC channel management
- ✓ Implement connection pooling
- ✓ Create timeout configuration

#### Unit Tests (DotNetCloud.Core.Server.Tests)

- ✓ Create test project with MSTest, project references, InternalsVisibleTo
- ✓ ModuleProcessHandleTests (state transitions, health checks, restart counting, ToProcessInfo)
- ✓ ModuleManifestLoaderTests (validation rules, LoadAndValidate, CreateDefaultManifest)
- ✓ GrpcChannelManagerTests (channel lifecycle, caching, disposal, CallOptions)
- ✓ ModuleDiscoveryServiceTests (filesystem discovery, DLL/EXE detection, manifest detection)
- ✓ FilesControllerTests (comprehensive endpoint coverage: success/error/auth paths for CRUD, upload/download, chunks, shares, and public link resolution)

---

## Phase 0.7: Web Server & API Foundation

### ASP.NET Core Web Server

**REST API and web hosting infrastructure**

#### Kestrel Configuration

- ✓ Configure Kestrel server
- ✓ Set up HTTPS/TLS
- ✓ Configure listener addresses
- ✓ Set up HTTP/2 support

#### Reverse Proxy Support

- ✓ Generate IIS ANCM configuration template (`web.config`)
- ✓ Generate Apache `mod_proxy` configuration template
- ✓ Generate nginx configuration template
- ✓ Create reverse proxy documentation
- ✓ Implement configuration validation

#### API Versioning

- ✓ Set up URL-based versioning (`/api/v1/`, `/api/v2/`)
- ✓ Implement API version negotiation
- ✓ Configure version deprecation warnings
- ✓ Create API versioning documentation

#### Response Envelope

- ✓ Create standard response envelope model:
  - ✓ `bool success` property
  - ✓ `object data` property
  - ✓ `PaginationInfo pagination` property (when applicable)
- ✓ Create error response envelope:
  - ✓ `string code` property
  - ✓ `string message` property
  - ✓ `object details` property
- ✓ Implement response envelope middleware
- ✓ Create response envelope documentation

#### Error Handling

- ✓ Create error handling middleware
- ✓ Implement standard error codes
- ✓ Configure error response formatting
- ✓ Add stack trace handling (dev vs. production)
- ✓ Create error logging

#### Rate Limiting

- ✓ Implement rate limiting middleware
- ✓ Configure rate limits per module
- ✓ Create rate limit headers (X-RateLimit-\*)
- ✓ Implement configurable rate limits
- ✓ Create admin configuration endpoint

#### OpenAPI/Swagger

- ✓ Integrate Swashbuckle (OpenAPI generation)
- ✓ Configure Swagger UI
- ✓ Enable OpenAPI schema generation
- ✓ Create API documentation from code comments

#### CORS

- ✓ Configure CORS policies
- ✓ Create origin whitelist configuration
- ✓ Implement allowed methods/headers
- ✓ Add credentials handling

---

## Phase 0.8: Real-Time Communication (SignalR)

### SignalR Hub Setup

**Real-time messaging infrastructure**

#### SignalR Configuration

- ✓ Configure SignalR services
- ✓ Set up connection tracking
- ✓ Configure reconnection policies
- ✓ Set up keep-alive intervals

#### Core Hub Implementation

- ✓ Create base SignalR hub with authentication/authorization
- ✓ Implement connection lifecycle handlers
- ✓ Create user connection tracking
- ✓ Implement connection grouping per channel/room

#### Real-Time Broadcast Infrastructure

- ✓ Create `IRealtimeBroadcaster` capability interface:
  - ✓ `Task BroadcastAsync(string group, string eventName, object message)`
  - ✓ `Task SendToUserAsync(Guid userId, string eventName, object message)`
  - ✓ `Task SendToRoleAsync(string role, string eventName, object message)`
- ✓ Implement broadcast service in core
- ✓ Create module notification interface

#### Presence Tracking

- ✓ Implement presence update mechanism
- ✓ Track online/offline status
- ✓ Create last seen timestamps
- ✓ Implement presence queries
- ✓ 4-state presence (`PresenceState` Online/Away/DoNotDisturb/Offline) — server-authoritative derivation (offline > DND > away/online), `PresenceService` + 30 s `PresenceActivityMonitor` (runtime admin idle threshold), "UserPresence" broadcasts (`docs/PRESENCE_DOTS_4STATE_PLAN.md`)
- ✓ Activity = real interaction only — `CoreHub.PingAsync`→`ReportActivityAsync`; Blazor global JS reporter + Android touch/key reporter (throttled)
- ✓ RED = existing chat DND toggle (Blazor top-bar + `PUT /api/v1/notifications/preferences`) bridged into presence; DND wins while online, gray wins while offline
- ✓ Blazor presence dots on Direct Message rows only (4 colors + Online/Idle/Do Not Disturb/Offline labels), DM thread header dot/label, per-member 4-state member list, and the Home-page **Chat widget** DM rows (live-updated from `IChatMessageNotifier.UserPresenceChanged`)
- ✓ Android DM + channel-details member dots are 4-state + live (CoreHub snapshot/events)
- ✓ SignalR `ClientTimeoutSeconds` 30→300 (heartbeat fix); admin "Online indicators" numeric field (`dotnetcloud.core`/`PresenceIdleTimeoutMinutes`, default 3, clamp 1–60)
- ☐ Live cross-device E2E (§9 of plan) on the deployed server before push to `main`

#### WebSocket Configuration

- ✓ Configure WebSocket support
- ✓ Set up WebSocket keep-alive
- ✓ Configure connection limits

#### Notification Bell (Read-State Fix + Real-Time Auto-Check)

- ✓ Fix global `NoTracking` persistence bug (9 sites) — add `.AsTracking()` to entity-modifying queries:
  - ✓ `NotificationService.MarkReadAsync` / `MarkAllReadAsync` (reported "mark all read doesn't stick")
  - ✓ `AdminModuleService.StartModuleAsync` / `StopModuleAsync` (module status persistence)
  - ✓ `MfaService.UseBackupCodeAsync` (backup codes single-use enforcement)
  - ✓ `GroupManagerService.UpdateGroupAsync` / `DeleteGroupAsync`
  - ✓ `TeamManagerService.UpdateTeamAsync` / `DeleteTeamAsync`
- ✓ Regression tests (NoTracking contexts + verify contexts): `NotificationServiceTests`, `AdminModuleServiceTests`, `TeamManagerServiceTests`, extended `MfaServiceTests` + `GroupManagerServiceTests`
- ✓ Real-time SignalR client — `IRealtimeNotificationClient` + `RealtimeNotificationClient` (server-circuit, cookie-forwarded, SSE/LongPolling) listening for `notification.created` on `/hubs/core`
- ✓ Bell auto-check: SignalR push + 5-minute polling fallback (`NotificationBell.razor`)

---

## Phase 0.9: Authentication API Endpoints

### Core Authentication Endpoints

**REST endpoints for authentication flows**

#### User Authentication

- ✓ `POST /api/v1/core/auth/register` - User registration
- ✓ `POST /api/v1/core/auth/login` - User login (returns tokens)
- ✓ `POST /api/v1/core/auth/logout` - Revoke tokens
- ✓ `POST /api/v1/core/auth/refresh` - Refresh access token
- ✓ `GET /api/v1/core/auth/user` - Get current user info

#### OAuth2/OIDC Integration

- ✓ `GET /api/v1/core/auth/external-login/{provider}` - External provider sign-in
- ✓ `GET /api/v1/core/auth/external-callback` - External provider callback
- ✓ `GET /.well-known/openid-configuration` - OIDC discovery

#### MFA Management

- ✓ `POST /api/v1/core/auth/mfa/totp/setup` - Setup TOTP
- ✓ `POST /api/v1/core/auth/mfa/totp/verify` - Verify TOTP code
- ✓ `POST /api/v1/core/auth/mfa/passkey/setup` - Setup passkey
- ✓ `POST /api/v1/core/auth/mfa/passkey/verify` - Verify passkey
- ✓ `GET /api/v1/core/auth/mfa/backup-codes` - Generate backup codes

#### Password Management

- ✓ `POST /api/v1/core/auth/password/change` - Change password
- ✓ `POST /api/v1/core/auth/password/forgot` - Request password reset
- ✓ `POST /api/v1/core/auth/password/reset` - Reset password with token

#### Device Management

- ✓ `GET /api/v1/core/auth/devices` - List user's devices
- ✓ `DELETE /api/v1/core/auth/devices/{deviceId}` - Remove device

---

## Phase 0.10: User & Admin Management

### User Management Endpoints

- ✓ `GET /api/v1/core/users` - List users (admin only)
- ✓ `GET /api/v1/core/users/{userId}` - Get user details
- ✓ `PUT /api/v1/core/users/{userId}` - Update user profile
- ✓ `DELETE /api/v1/core/users/{userId}` - Delete user (admin only)
- ✓ `POST /api/v1/core/users/{userId}/disable` - Disable user (admin only)
- ✓ `POST /api/v1/core/users/{userId}/enable` - Enable user (admin only)
- ✓ `POST /api/v1/core/users/{userId}/reset-password` - Admin password reset

### Admin Management Endpoints

- ✓ `GET /api/v1/core/admin/settings` - List all settings
- ✓ `GET /api/v1/core/admin/settings/{key}` - Get specific setting
- ✓ `PUT /api/v1/core/admin/settings/{key}` - Update setting
- ✓ `DELETE /api/v1/core/admin/settings/{key}` - Delete setting
- ✓ `GET /api/v1/core/admin/modules` - List installed modules
- ✓ `GET /api/v1/core/admin/modules/{moduleId}` - Get module details
- ✓ `POST /api/v1/core/admin/modules/{moduleId}/start` - Start module
- ✓ `POST /api/v1/core/admin/modules/{moduleId}/stop` - Stop module
- ✓ `POST /api/v1/core/admin/modules/{moduleId}/restart` - Restart module
- ✓ `POST /api/v1/core/admin/modules/{moduleId}/capabilities/{capability}/grant` - Grant capability
- ✓ `DELETE /api/v1/core/admin/modules/{moduleId}/capabilities/{capability}` - Revoke capability
- ✓ `GET /api/v1/core/admin/health` - System health check

---

## Phase 0.11: Web UI Shell (Blazor)

### DotNetCloud.UI.Web Project

**Blazor application shell and layout**

#### Project Setup

- ✓ Create Blazor project using InteractiveAuto render mode
- ✓ Set up project file with necessary dependencies
- ✓ Configure authentication/authorization services

#### Authentication Pages

- ✓ Create login page component
- ✓ Create registration page component
- ✓ Create password reset page component
- ✓ Create MFA verification page component
- ✓ Create external provider login page

#### User Home Dashboard

- ✓ Create role-aware non-admin home dashboard at `/`
- ✓ Show non-admin quick actions and module app cards on home page
- ✓ Keep admin shortcuts visible only to users with `RequireAdmin`

#### Admin Dashboard

- ✓ Create admin layout/shell
- ✓ Create dashboard home page
- ✓ Create module management section:
  - ✓ Module list
  - ✓ Module details
  - ✓ Module action buttons (start/stop/restart)
- ✓ Create user management section:
  - ✓ User list with pagination
  - ✓ User detail view
  - ✓ User creation form
  - ✓ User editing form
- ✓ Create settings management section:
  - ✓ System settings
  - ✓ Backup/restore settings (BackupSettings.razor admin page)
- ✓ Create health monitoring dashboard
- ✓ Create system monitoring page at `/admin/system` (5 s polling):
  - ✓ Process CPU/memory for core + module hosts (`SystemMetricsSampler`)
  - ✓ Global traffic accounting (HTTP payload bytes + WebSocket/SignalR frames)
  - ✓ Users online + active connection count
  - ✓ Scheduled tasks (core + module hosts merged over gRPC)
  - ✓ Per-user live traffic table (top 25, presence column, idle grey-out)
  - ✓ Admin-only API (`GET api/v1/core/admin/system`) and nav entry

#### Module Plugin System

- ✓ Create dynamic component loader for modules
- ✓ Implement module navigation registration
- ✓ Create module UI extension mechanism
- ✓ Build module communication interface
- ✓ Register installed/enabled Files and Chat modules into sidebar nav at startup
- ✓ Refresh module sidebar/page registrations automatically when module enable/disable status changes
- ✓ Add authenticated module route hosts (`/apps/files`, `/apps/chat`) via `ModulePageHost`
- ✓ Enable interactive render mode on module host routes so module UI buttons/actions execute
- ✓ Wire Files actions to real services (create folder, upload, delete, and refresh listing)
- ✓ Wire Chat channel list/create actions to real services for persisted channels
- ✓ Register in-process module data contexts for Files/Chat actions in the web app runtime
- ✓ Make folder names directly clickable to navigate and replace Files placeholder text icons with real icons
- ✓ Align Files/Chat module storage with configured core DB provider (PostgreSQL/MSSQL), avoiding SQLite fallback
- ✓ Ensure Files/Chat module tables are explicitly created in shared DB when sentinel tables are missing
- ✓ Fix Files filtered index SQL for provider compatibility so PostgreSQL module table creation succeeds
- ✓ Restyle Files upload dialog/progress panel with polished spacing, controls, and icons (remove scaffold placeholder tokens)
- ✓ Add core Files page layout styling (breadcrumbs/actions/list rows) and CSS cache-bust query to ensure clients receive updated styles
- ✓ Refine Files sidebar collapsed navigation to match the Tracks module pattern (icon-only collapsed state, no clipped title/quota text, correct active-state styling)
- ✓ Auto-create default quota on first upload initiation and surface upload errors in UI (avoid silent failed uploads)
- ✓ Keep upload dialog open on failed uploads and only close after full success so users can see actionable errors
- ✓ Add top-level StartUpload exception handling so pre-upload failures surface as visible error messages (no silent no-op clicks)
- ✓ Keep upload dialog `InputFile` mounted during active uploads to prevent Blazor `_blazorFilesById` invalidation on multi-file selections
- ✓ Add `FileUploadComponent` regression unit tests for upload-state file-selection behavior (`tests/DotNetCloud.Modules.Files.Tests/UI/FileUploadComponentTests.cs`)
- ✓ Defer file-byte reads to upload-time and cache per-file bytes during processing to keep selection responsive while avoiding reader lifecycle failures
- ✓ Normalize low-level upload reader errors into actionable user-facing messages in the upload dialog
- ✓ Pre-buffer all pending selected files at upload start so later files in a batch do not fail after earlier file network work
- ✓ Default Files storage path to `DOTNETCLOUD_DATA_DIR/storage` when `Files:StoragePath` is unset, avoiding read-only `/opt` writes under hardened systemd
- ✓ Persist ASP.NET Core DataProtection key ring to `DOTNETCLOUD_DATA_DIR/data-protection-keys` so auth/antiforgery tokens survive restarts
- ✓ Persist Files/Chat module data across server restarts/redeploys using on-disk module databases

#### Theme & Branding

- ✓ Create base theme/styling system
- ✓ Implement light/dark mode toggle
- ✓ Create responsive layout components
- ✓ Build reusable navigation components
- ✓ Set up brand assets/logos

#### Error & Notification UI

- ✓ Create error boundary component
- ✓ Implement exception display
- ✓ Create notification/toast system
- ✓ Implement loading indicators
- ✓ Create confirmation dialogs

---

## Phase 0.12: Shared UI Components

### DotNetCloud.UI.Shared Project

**Reusable Blazor components**

#### Form Components

- ✓ Create input text component
- ✓ Create password input component
- ✓ Create email input component
- ✓ Create select dropdown component
- ✓ Create checkbox component
- ✓ Create radio button component
- ✓ Create textarea component
- ✓ Create date picker component
- ✓ Create form validation display

#### Data Display Components

- ✓ Create data table/grid component
  - ✓ Sorting
  - ✓ Filtering
  - ✓ Pagination
- ✓ Create paginator component
- ✓ Create breadcrumb component
- ✓ Create tabs component
- ✓ Create accordion component

#### Dialog Components

- ✓ Create modal dialog component
- ✓ Create confirmation dialog component
- ✓ Create alert dialog component

#### Navigation Components

- ✓ Create sidebar navigation component
- ✓ Create top navigation bar component
- ✓ Create menu component
- ✓ Create button component with variants

#### Notification Components

- ✓ Create toast notification component
- ✓ Create alert component
- ✓ Create badge component

#### Layout Components

- ✓ Create card component
- ✓ Create panel component
- ✓ Create section component
- ✓ Create responsive grid component

#### Styling

- ✓ Create CSS/SCSS base styles
- ✓ Set up theme color variables
- ✓ Create utility classes
- ✓ Implement responsive breakpoints

---

## Phase 0.13: CLI Management Tool

### DotNetCloud.CLI Project

**Command-line interface for administration**

#### Project Setup

- ✓ Create console application project
- ✓ Integrate System.CommandLine library
- ✓ Set up command structure

#### Core Commands

##### Setup Command

- ✓ `dotnetcloud setup` - Interactive first-run wizard
  - ✓ Connection string configuration
  - ✓ Admin user creation
  - ✓ Admin MFA setup
  - ✓ Organization setup
  - ✓ TLS/HTTPS configuration
  - ✓ Let's Encrypt setup (optional)
  - ✓ Module selection
  - ✓ Save configuration

##### Service Commands

- ✓ `dotnetcloud serve` - Start all services
- ✓ `dotnetcloud stop` - Graceful shutdown
- ✓ `dotnetcloud status` - Show service & module status
- ✓ `dotnetcloud status` probes listener/health endpoints and reports process-vs-port mismatch warnings
- ✓ `dotnetcloud restart` - Restart all services

##### Module Commands

- ✓ `dotnetcloud module list` - List all modules
- ✓ `dotnetcloud module start {module}` - Start specific module
- ✓ `dotnetcloud module stop {module}` - Stop specific module
- ✓ `dotnetcloud module restart {module}` - Restart specific module
- ✓ `dotnetcloud module install {module}` - Install module
- ✓ `dotnetcloud module uninstall {module}` - Uninstall module

##### Component Commands

- ✓ `dotnetcloud component status {component}` - Check component status
- ✓ `dotnetcloud component restart {component}` - Restart component

##### Logging Commands

- ✓ `dotnetcloud logs` - View system logs
- ✓ `dotnetcloud logs {module}` - View module-specific logs
- ✓ `dotnetcloud logs --level {level}` - Filter by log level
- ✓ Read-only commands handle unreadable system config (`/etc/dotnetcloud/config.json`) without crashing

##### Backup Commands

- ✓ `dotnetcloud backup` - Complete backup: data, database dump and system configuration
- ✓ `dotnetcloud backup --output {path}` - Backup to specific location
- ✓ Database dump on by default; `pg_dump`/`psql` authenticate with the password from `config.json` (`PGPASSWORD`)
- ✓ `--no-db-dump` / `--no-system` / `--no-manifest` - Explicit opt-outs (a requested dump that fails aborts the backup)
- ✓ Archive carries `backup-info.json`, `config/config.json`, `config/env`, `config/certs/*`, systemd unit, `appsettings.json`, `VERSION`, `<archive>.sha256`
- ✓ `dotnetcloud backup --server {url}` - Trigger backup via server API
- ✓ `dotnetcloud restore {file}` - Cold restore: stops the service, restores config/certs/env/unit, database, data and ownership/modes, then starts + health-checks
- ✓ `dotnetcloud restore --replace-database` - Replaces an existing non-empty database (safe, explicit)
- ✓ `dotnetcloud restore --skip-database|--skip-system|--skip-service|--data-dir|--yes|--no-health-wait` - Granular control
- ✓ `dotnetcloud backup --schedule daily` - Schedule automatic backups
- ✓ `--compression optimal|fastest|store` - Configurable Deflate level (`store` is much faster for media)
- ✓ `--mode zip|mirror` - Single/split archive, or an incremental snapshot that hardlinks unchanged
  content-addressed blobs and resumes an interrupted run
- ✓ `--split-size {size}` - Numbered part set (`part001.zip`…) plus `.backupset.json` manifest, so a
  20 TB+ library can exceed the ext4 16 TiB per-file limit
- ✓ `restore` accepts a single archive, any part of a split set (manifest located automatically), or a
  mirror snapshot root — with `--snapshot` (pick one) and `--verify-parts` (hash every part first)
- ✓ Unreadable data/system files are skipped and recorded as warnings instead of aborting the backup
- ✓ **Restoring onto a new host name:** `restore` re-issues the self-signed leaf for the new `hostname`
  (same root CA, so client trust survives), updates `config.json`, and repoints Collabora's managed
  alias group + `cert.pem`; warns instead when the CA has no key (new root) or Let's Encrypt is used
- ✓ **Windows Server:** platform-aware system payload, `sc.exe` service control, `certutil` root CA,
  `DOTNETCLOUD_POSTGRES_ADMIN_CONNECTION` for role/database management, NTFS hardlinks,
  `%ProgramData%\DotNetCloud` defaults
- ✓ **Large datasets:** Admin UI backup runs as a background job (`POST backup/start`, polled via `/backup/status`,
  cancellable via `/backup/cancel`) with phase/file/byte progress — no 100-second HTTP timeout
- ✓ **Streaming restore:** entries are written straight from the archive to their destinations; `database.sql`
  is streamed into `psql` stdin — peak disk ~2× instead of 3×
- ✓ **Settings page simplified:** no "Manual Only" (the Automated Backups checkbox governs the schedule);
  scope and notification toggles removed (always enabled and saved as `true`); compression moved to Storage;
  progress reports every 25 files

##### Backup Service (Server-Side)

- ✓ `IBackupService` interface in `DotNetCloud.Core`
- ✓ `BackupService` implementation in server with file + DB dump backup
- ✓ Server backup resolves provider/connection from configuration and passes `PGPASSWORD` (dump no longer silently skipped)
- ✓ Server backup resolves the data directory for Admin UI + scheduled runs, excludes the backup directory, archives empty template folders, and writes a `<archive>.sha256` sidecar
- ✓ Installer grants the service account a read-only ACL on Collabora config/public certs so Admin backups include them (private keys stay unreadable)
- ✓ Server archive includes system configuration (`config`, `certs`, `env`, systemd unit, CLI wrapper, `appsettings`) and `backup-info.json`
- ✓ `POST /api/v1/core/admin/backup/run` - Trigger backup via API
- ✓ `GET /api/v1/core/admin/backup/status` - Get backup status
- ✓ `POST /api/v1/core/admin/backup/restore` - Restore from backup (resolves provider/connection, passes `PGPASSWORD`)
- ✓ `BackupHostedService` - Background service for scheduled backups
- ✓ Admin UI "Run Backup Now" button at `/admin/backup`
- ✓ Backup settings synced between UI and server (system settings table)

##### Miscellaneous Commands

- ✓ `dotnetcloud update` - Check and apply updates
- ✓ `dotnetcloud help` - Show command reference
- ✓ `dotnetcloud help {command}` - Show command-specific help

#### Unit Tests

- ✓ Create `DotNetCloud.CLI.Tests` project with MSTest
- ✓ `CliConfigTests` — 16 tests (defaults, JSON roundtrip, save/load)
- ✓ `ConsoleOutputTests` — 16 tests (FormatStatus color indicators, case insensitivity)
- ✓ `SetupCommandTests` — 9 tests (MaskConnectionString, command structure)
- ✓ `CommandStructureTests` — 28 tests (all commands, subcommands, options, arguments; incl. --db-dump, --server)
- ✓ `BackupArchiveTests` — 16 tests (connection-string password, tool environment, system payload, Zip-Slip rejection, backup metadata round-trip)
- ✓ `BackupCompressionTests` — 7 tests (store/fastest/optimal mapping, aliases, case-insensitivity, fallbacks)
- ✓ `BackupJobRunnerTests` — 5 tests (completion metadata, single-job guard, cancel, failure reporting)
- ✓ `BackupEngineTests` — 16 tests (part-size parsing, split sets + manifest + checksums, part
  detection/verification, snapshot discovery/resume, hardlink decisions)
- ✓ `RestoredHostIdentityTests` — 9 tests (leaf re-issue for a new host with the restored root CA,
  new-root fallback, same-host no-op, managed Collabora alias block repointing)
- ✓ `SystemdServiceHelperTests` — 15 tests (Type=forking, PIDFile, no ExecStop, hardening, systemd format validation)

---

## Phase 0.14: Example Module Reference

### DotNetCloud.Modules.Example Project

**Reference implementation of a module**

#### Module Structure

- ✓ Create `DotNetCloud.Modules.Example` (core logic)
- ✓ Create `DotNetCloud.Modules.Example.Data` (EF Core context)
- ✓ Create `DotNetCloud.Modules.Example.Host` (gRPC host)

#### Module Implementation

- ✓ Create `ExampleModuleManifest` implementing `IModuleManifest`
- ✓ Create example data model
- ✓ Create `ExampleDbContext` extending `DbContext`
- ✓ Implement module initialization
- ✓ Create example API endpoints
- ✓ Create example capability interface usage
- ✓ Create example event publishing/subscription

#### Blazor UI Components

- ✓ Create example module page
- ✓ Create example data display
- ✓ Create example form

#### gRPC Service

- ✓ Define `.proto` service
- ✓ Implement gRPC service
- ✓ Create health check implementation

#### Documentation

- ✓ Create inline code documentation
- ✓ Write module-specific README
- ✓ Document manifest and capabilities
- ✓ Provide example usage patterns

#### Unit Tests

- ✓ Create `DotNetCloud.Modules.Example.Tests` project with MSTest
- ✓ `ExampleModuleManifestTests` — 10 tests (Id, Name, Version, capabilities, events, IModuleManifest)
- ✓ `ExampleModuleTests` — 22 tests (lifecycle, notes CRUD, event pub/sub, error states)
- ✓ `ExampleNoteTests` — 10 tests (Id generation, defaults, record semantics)
- ✓ `EventTests` — 5 tests (NoteCreatedEvent, NoteDeletedEvent, IEvent interface, record semantics)
- ✓ `NoteCreatedEventHandlerTests` — 4 tests (IEventHandler interface, logging, cancellation)

---

## Phase 0.15: Testing Infrastructure

### Unit Test Infrastructure

- ✓ Create `DotNetCloud.Core.Tests` project
- ✓ Set up MSTest test framework
- ✓ Integrate Moq for mocking
- ✓ Create test fixtures for:
  - ✓ Capability system (CapabilityTier enum tests)
  - ✓ Event bus (IEventBus, IEvent, IEventHandler contracts)
  - ✓ Identity/authorization (CallerContext validation, role checking)
  - ✓ Module system (IModule, IModuleLifecycle, IModuleManifest)
- ✓ Create fake implementations of core interfaces
- ✓ Create test helpers and fixtures (Moq-based)
- ✓ Test coverage: 108 test cases across 6 test classes

### Integration Test Infrastructure

- ✓ Create `DotNetCloud.Integration.Tests` project
- ✓ Create Docker container fixture and config (infrastructure only — not yet used by tests)
- ✓ Create database initialization scripts
- ✓ Build multi-database test matrix:
  - ✓ PostgreSQL tests (InMemory with naming strategy)
  - ✓ SQL Server tests (InMemory with naming strategy)
  - ✓ Real Docker-based database tests (PostgreSQL via DatabaseContainerFixture + WSL Docker)
  - ✓ SQL Server local testing (SQL Server Express, Windows Auth, shared memory protocol)
  - ✓ LocalSqlServerDetector with auto-detection, isolated test DB creation, cleanup
  - ✓ Container crash detection (docker ps alive-check + host TCP verification)
  - ✓ GETUTCDATE() → CURRENT_TIMESTAMP fix for cross-database compatibility
- ✓ Create gRPC client test helpers
- ✓ Build API integration test framework
- ✓ Create test data builders

### Test Coverage

- ✓ Establish comprehensive unit tests for Phase 0.1 (80%+ coverage)
- ✓ Create coverage reporting framework
- ✓ Set up CI/CD coverage checks (coverlet + Cobertura in GitHub/Gitea Actions)

---

## Phase 0.16: Internationalization (i18n) Infrastructure

### i18n Setup

- ✓ Create resource files structure (`Resources/*.resx`)
- ✓ Configure `IStringLocalizer` dependency injection
- ✓ Create translation key constants
- ✓ Set up default language (English)
- ✓ Implement user locale selection
- ✓ Configure number/date/time formatting per locale
- ✓ Create Blazor component for locale switching
- ✓ Document translation contribution process

### Resource Files

- ✓ Create core UI strings
- ✓ Create error message strings
- ✓ Create validation message strings
- ✓ Create module strings (namespace per module)
- ✓ Set up translation workflow (Git-based PR workflow documented; Weblate planned for future)

### Unit Tests

- ✓ `SupportedCulturesTests` — 11 tests (DefaultCulture, All array, DisplayNames, GetCultureInfos, BCP-47 validation)
- ✓ `TranslationKeysTests` — 13 tests (nested class structure, non-empty constants, global uniqueness, expected key values)
- ✓ `CultureControllerTests` — 15 tests (cookie setting, redirect behavior, empty/null guards, all supported cultures)

---

## Phase 0.17: Logging & Observability

### Logging Configuration

- ✓ Configure Serilog in all projects
- ✓ Set up log levels (Debug, Information, Warning, Error, Fatal)
- ✓ Configure file logging:
  - ✓ Log file rotation
  - ✓ Retention policies
- ✓ Set up structured logging
- ✓ Create context enrichment (user ID, request ID, module)

### Health Checks

- ✓ Create `/health` endpoint returning module status
- ✓ Implement liveness probe
- ✓ Implement readiness probe
- ✓ Add to admin dashboard

### Metrics & Tracing

- ✓ Configure OpenTelemetry collectors
- ✓ Set up Prometheus metrics export (opt-in via `EnablePrometheusExporter` config)
- ✓ Implement distributed tracing
- ✓ Configure trace exporters

### Unit Tests

- ✓ `SerilogConfigurationTests` — 11 tests (defaults, log levels, file rotation, modules)
- ✓ `ModuleLogFilterTests` — 9 tests (exclusion, module levels, precedence)
- ✓ `LogEnricherTests` — 10 tests (property push/pop, context enrichment)
- ✓ `TelemetryConfigurationTests` — 14 tests (options defaults, activity sources, Prometheus)
- ✓ `HealthCheckTests` — 14 tests (StartupHealthCheck, ModuleHealthCheckResult, adapter, enum)

### Documentation

- ✓ Create `docs/architecture/observability.md` with comprehensive guide

---

## Phase 0.19: gRPC Module Conversion Enforcement

### Documentation Mandate

- ☐ Update ARCHITECTURE.md with gRPC-only inter-module communication policy
- ☐ Update MODULE_DEVELOPMENT.md with mandatory checklist and gRPC mandate
- ☐ Update CLAUDE.md with gRPC architecture rule
- ☐ Update .github/copilot-instructions.md with gRPC-only communication rule

### About Module (No Database — Simplest)

- ☐ Create `about_service.proto` and `AboutGrpcService`
- ☐ Create `IAboutApiClient` interface
- ☐ Create `AboutGrpcApiClient` in Core.Server
- ☐ Create `manifest.json`
- ☐ Update Program.cs with config env vars
- ☐ Update .csproj with publish settings + Protobuf

### AI Module (Database + Streaming)

- ☐ Create `ai_service.proto` with streaming RPCs
- ☐ Create `AiGrpcService` and `AiLifecycleService`
- ☐ Create `IAiApiClient` interface
- ☐ Create `AiGrpcApiClient` with streaming support
- ☐ Update Program.cs with config-driven DB + env vars
- ☐ Update .csproj with Protobuf

### Music, Photos, Video, Search Modules (Missing LifecycleService)

- ☐ Create `XxxLifecycleService` for each
- ☐ Create `IXxxApiClient` interface for each
- ☐ Create `XxxGrpcApiClient` in Core.Server for each
- ☐ Create `manifest.json` for each
- ☐ Update Program.cs with config env vars + config-driven DB
- ☐ Update .csproj with publish settings

### Chat, Files, Notes, Tracks, Bookmarks, Email Modules (Full Infra)

- ☐ Create `IXxxApiClient` interface for missing ones
- ✓ Create `XxxGrpcApiClient` in Core.Server for each (all modules have gRPC clients)
- ☐ Create `manifest.json` for missing ones
- ☐ Update Host Program.cs with config env vars
- ☐ Update Host manifests
- ✓ Implement Email gRPC thread/message RPCs (ListThreads, ListThreadMessages, GetMessageBody) — EmailGrpcService + EmailGrpcApiClient stubs filled
- ✓ Implement Email gRPC SendEmail RPC (fully functional)
- ✓ Implement Email gRPC attachment streaming RPCs (DownloadAttachment, UploadAttachment, DetachAttachment, AttachFromFilesModule) — EmailGrpcService + EmailGrpcApiClient
- ✓ Fix AI module nullable warnings (AiGrpcService.cs PromptEvalCount/EvalCount)
- ✓ Fix Core.Server IPushNotificationService DI crash — NoOpPushNotificationService registered

### Core.Server Conversion

- ✓ Remove all `.Host` ProjectReferences from csproj
- ✓ Add gRPC client proto references for all 12 modules
- ✓ Remove all `AddXxxServices()` calls from Program.cs
- ✓ Re-established separate `.Data.SqlServer` migration projects (2026-08-19) — Core + all 14 modules now ship SQL Server migrations in their own assemblies; `ProviderAwareMigrationsAssembly` runtime filter removed; each provider applies only its own migration set
- ✓ Remove `ModuleServiceRegistrationExtensions.cs` — module DbContext registrations moved into each module's own Add\*UiServices method via `ModuleDbContextConfiguration` helper in Core.Data
- ✓ Replace in-process API clients with gRPC clients (Notes, Bookmarks, Email, Tracks done; remaining modules already gRPC)
- ✓ Add options bindings for all gRPC clients
- ✓ Register new gRPC API clients

### Cross-Cutting Refactoring

- ☐ Refactor `ISearchableModule` registrations
- ✓ Refactor `InProcessAdminSharedFolderReindexDispatcher` (now gRPC-based via ISearchApiClient.ReindexModuleAsync)
- ✓ Refactor `CrossModuleLinkResolver` to use gRPC clients (ContactsGrpcApiClient, CalendarGrpcApiClient, NotesGrpcApiClient) instead of in-process capability interfaces (IContactDirectory, ICalendarDirectory, INoteDirectory)
- ☐ Update deployment scripts

---

## Phase 0.18: CI/CD Pipeline Setup

### Build Pipeline

- ✓ Create build workflow (`.github/workflows/build-test.yml`, `.gitea/workflows/build-test.yml`)
- ✓ Implement project compilation (dotnet build in Release configuration)
- ✓ Set up artifact generation (Core Server + CLI published and uploaded)
- ✓ Configure build caching (NuGet package cache keyed by .csproj + Directory.Build.props hash)

### Test Pipeline

- ✓ Create unit test workflow (MSTest with TRX logging)
- ✓ Set up multi-database integration tests (PostgreSQL + SQL Server service containers)
- ✓ Configure code coverage reporting (coverlet XPlat Code Coverage, Cobertura format)
- ✓ Set up coverage gates (coverage artifacts uploaded; exclude test projects and migrations)

### Package Pipeline (Skeleton)

- ✓ Create `.deb` package build script (`tools/packaging/build-deb.ps1` — skeleton)
- ✓ Create `.rpm` package build script (`tools/packaging/build-rpm.ps1` — skeleton)
- ✓ Create Windows MSI build script (`tools/packaging/build-msi.ps1` — skeleton)
- ✓ Create Docker image build (`Dockerfile` multi-stage + `tools/packaging/build-docker.ps1` + `docker-compose.yml` + `.dockerignore`)
- ✓ Add CMD-first Windows desktop ZIP installer (`tools/packaging/build-desktop-client-bundles.ps1` generates `install.cmd` / `uninstall.cmd` without PowerShell execution-policy dependency)

---

## Phase 0.19: Documentation

### Core Documentation

- ✓ Architecture overview documentation (`docs/architecture/ARCHITECTURE.md`)
- ✓ Development environment setup guide (`docs/development/README.md`, `IDE_SETUP.md`, `DATABASE_SETUP.md`, `DOCKER_SETUP.md`)
- ✓ Bare-metal server installation and fast redeploy runbook (`docs/admin/server/INSTALLATION.md`)
- ✓ One-command local-source redeploy via `scripts/deploy.sh --force` (documented in the server install guide); the earlier `tools/redeploy-baremetal.sh` helper was consolidated into it and removed (2026-09-08)
- ✓ Clarify local-server workflow: prefer source redeploy helper for local changes and keep `tools/install.sh` in parity for fresh-machine installs
- ✓ Ensure redeploy helper health probe parity with installer defaults (auto-tries HTTPS `:15443` and HTTP `:5080`)
- ✓ Harden the local deploy pipeline to repair build-output ownership (restore repo files to the invoking user) and purge stale normal/malformed Debug outputs before the Linux Release build/publish runs — now in `scripts/deploy.sh`
- ✓ Align installer and `dotnetcloud setup` local health probes with configured Kestrel ports, including self-signed HTTPS checks; clarify that `5080`/`5443` are internal defaults while `15443` is a reverse-proxy/public deployment port
- ✓ Make installer print explicit direct local access URLs, health probe URLs, and the internal-Kestrel-vs-reverse-proxy port distinction at completion
- ✓ Add beginner-friendly setup mode and fresh-install default flow that auto-selects the recommended local PostgreSQL + self-signed HTTPS path and ends with a plain-language summary of chosen settings and next steps
- ✓ Make upgrade runs preserve the same beginner-friendly clarity by printing a plain-language upgrade summary, stating whether setup review is required, and re-showing access URLs plus next steps
- ✓ Split beginner setup into the two real first-install cases: private/local test installs and public-domain installs, with different end summaries and honest reverse-proxy guidance for public domains
- ✓ Expand beginner setup to cover all three real deployment shapes: private/local, public behind a reverse proxy, and public direct on DotNetCloud itself, while explicitly explaining why a reverse proxy is still recommended for most public installs
- ✓ Add a dedicated beginner reverse-proxy guide with Apache-first walkthrough, Caddy alternative, and setup-summary links for public-domain users who need help
- ✓ Add a separate Windows + IIS beginner installation path with a PowerShell installer (`tools/install-windows.ps1`) and Windows IIS guide (`docs/admin/server/WINDOWS_IIS_INSTALL_GUIDE.md`)
- ✓ Align Windows IIS path with a true service-backed architecture by running the core server as a native Windows Service host (not `dotnetcloud serve`), ensuring machine-level config/data env propagation during setup/runtime, and documenting the rationale in `docs/admin/server/WINDOWS_SERVICE_ARCHITECTURE_NOTES.md`
- ✓ Add repository commit template (`.gitmessage`) and CONTRIBUTING guidance for detailed AI-assisted commit messages
- ✓ Add README developer quick setup note for commit template configuration (`git config commit.template .gitmessage`)
- ✓ Running tests documentation (`docs/development/RUNNING_TESTS.md`)
- ✓ Contributing guidelines (`CONTRIBUTING.md`)
- ✓ License documentation (`LICENSE` — AGPL-3.0)

### API Documentation

- ✓ API endpoint reference (`docs/api/README.md`)
- ✓ Authentication flow documentation (`docs/api/AUTHENTICATION.md`)
- ✓ Response format documentation (`docs/api/RESPONSE_FORMAT.md`)
- ✓ Error handling documentation (`docs/api/ERROR_HANDLING.md`)

### Module Development Guide (Skeleton)

- ✓ Module architecture overview (`docs/guides/MODULE_DEVELOPMENT.md`)
- ✓ Creating a module (`docs/guides/MODULE_DEVELOPMENT.md`)
- ✓ Module manifest documentation (`docs/guides/MODULE_DEVELOPMENT.md`)
- ✓ Capability interfaces documentation (`docs/architecture/core-abstractions.md`, `docs/guides/MODULE_DEVELOPMENT.md`)

---

## Phase 0 Completion Checklist

### Functionality Verification

- ✓ All projects compile without errors (20 projects, 0 warnings, 0 errors)
- ✓ All unit tests pass (2,242 passed, 0 failed across 12 test projects)
- ✓ All integration tests pass against PostgreSQL (6/6 via Docker + WSL)
- ✓ All integration tests pass against SQL Server (CI service containers + local SQL Server Express via Windows Auth)
- ✓ No compiler warnings (0 warnings in build output)
- ✓ Docker container builds successfully (multi-stage Dockerfile, docker-compose.yml, .dockerignore)
- ✓ Docker containers run and pass health checks (Dockerfile HEALTHCHECK + docker-compose healthcheck using wget, all modules in CI solution filter)
- ✓ gRPC endpoints respond correctly (ExampleGrpcService + LifecycleService mapped, interceptors, health service)
- ✓ REST API endpoints respond correctly (69 auth integration tests pass; all controllers verified)
- ✓ SignalR hub accepts connections and broadcasts messages (CoreHub with auth, presence, broadcast)
- ✓ Authentication flows work end-to-end (registration, login, MFA, token refresh — 69 tests)
- ✓ Admin endpoints enforce permissions correctly ([Authorize(Policy = RequireAdmin)] verified)
- ✓ Module loading and capability injection work correctly (discovery, manifest, capability validation — 259 server tests)
- ✓ Web UI displays and functions correctly (login, register, dashboard, admin pages — all .razor files verified)
- ✓ CLI commands execute and produce expected results (66 CLI tests pass, all command categories)
- ✓ Application runs on both Windows and Linux without errors (cross-platform .NET 10, CI on Linux)
- ✓ Logs are written to file with correct formatting and rotation (Serilog file sink configured and tested)
- ✓ Health check endpoint returns correct status (database, startup, module health checks)
- ✓ OpenAPI documentation is generated and accurate (Swashbuckle integrated, dev Swagger UI)
- ✓ Internationalization infrastructure is set up and functional (SupportedCultures, TranslationKeys, CultureSelector, .resx)
- ✓ Observability features (logging, metrics, tracing) are configured and working (Serilog, OpenTelemetry, Prometheus)
- ✓ CI/CD pipelines are configured and passing (.github + .gitea workflows)
- ✓ Documentation is written and comprehensive (21 docs across architecture, development, API, guides)

### Authentication & Authorization

- ✓ User registration works (integration tests pass)
- ✓ User login works (integration tests pass)
- ✓ TOTP MFA works (setup, verify, disable, backup codes — integration tests pass)
- ✓ Token refresh works (integration tests pass)
- ✓ Admin authentication works ([Authorize(RequireAdmin)] enforced)
- ✓ Permission checks work (role-based + policy-based authorization)
- ✓ Device management endpoints work (GET list + DELETE device)
- ✓ External provider login works (external-login/{provider} + callback endpoints)
- ✓ Password reset flows work (forgot + reset + change — integration tests pass)

### Module System

#### Core Module Functionality (Verified — 51 module tests + 259 server tests pass)

- ✓ Example module loads successfully (ExampleModule + ExampleModuleManifest implemented)
- ✓ Health checks pass (ExampleHealthCheck in gRPC host)
- ✓ Module manifest validation works (ModuleManifestLoader with validation rules)
- ✓ Capability system works (CapabilityValidator with tier enforcement)
- ✓ Event bus works (IEventBus pub/sub, NoteCreatedEvent/NoteDeletedEvent)
- ✓ Module lifecycle management works (initialize/start/stop/dispose — 22 lifecycle tests)
- ✓ gRPC communication with module works (ExampleGrpcService + LifecycleService mapped)
- ✓ Module API endpoints work (gRPC service + minimal REST health endpoint)
- ✓ Module UI components load in web UI (ModulePageHost + example page)
- ✓ Module configuration via admin dashboard works (AdminController settings/module endpoints)
- ✓ Module logging works and is enriched with context (LogEnricher, module-scoped filtering)
- ✓ Module errors are handled gracefully (ErrorHandlingInterceptor, GlobalExceptionHandler)
- ✓ Module unit tests pass (51/51 across 5 test classes)
- ✓ Module documentation is complete (README, inline XML docs, manifest docs)
- ✓ Module example usage is documented (usage patterns in README)
- ✓ Module integration tests pass (gRPC host integration verified)
- ✓ Module internationalization works (i18n infrastructure available to modules)
- ✓ Module observability features work (OpenTelemetry metrics + distributed tracing)

#### Module Management (CLI + Admin Dashboard)

- ✓ Module can be started/stopped/restarted via CLI (module start/stop/restart commands)
- ✓ Module can be granted/revoked capabilities via CLI (admin endpoints)
- ✓ Module can be monitored via CLI (module list, component status, logs commands)
- ✓ Module can be installed/uninstalled via CLI (module install/uninstall commands)
- ✓ Module can be listed via CLI (module list command — 25 structure tests pass)
- ✓ Module can be managed via admin dashboard (start/stop/restart, grant/revoke capabilities)
- ✓ Module can publish/subscribe to events (IEventBus + event handlers)
- ✓ Module can broadcast real-time messages via SignalR (IRealtimeBroadcaster capability)
- ✓ Module can access user context via CallerContext (CallerContextInterceptor)
- ✓ Module can log messages with context enrichment (LogEnricher + module context)
- ✓ Module can expose API endpoints via gRPC (ExampleGrpcService)
- ✓ Module can expose API endpoints via REST (if applicable)
- ✓ Module can serve Blazor UI components in the web dashboard (ModulePageHost)
- ✓ Module can be configured via admin dashboard (settings endpoints)
- ✓ Module can be configured via CLI (module commands)
- ✓ Module can be monitored via health checks (ExampleHealthCheck)
- ✓ Module can be monitored via logs (Serilog + module-scoped log filter)
- ✓ Module can be monitored via metrics (OpenTelemetry activity sources)
- ✓ Module can be monitored via tracing (distributed tracing interceptor)
- ✓ Module can be internationalized (i18n infrastructure)
- ✓ Module can be documented with inline comments and external README
- ✓ Module can be tested with unit tests and integration tests

#### Module Deployment

- ✓ Module can be deployed and run in Docker container (Dockerfile + docker-compose)
- ✓ Module can be deployed and run on Windows (cross-platform .NET 10)
- ✓ Module can be deployed and run on Linux (cross-platform .NET 10, CI on Linux)
- ✓ Module can be deployed and run in Kubernetes (Helm chart scaffold at deploy/helm/dotnetcloud/)
- ✓ Module can be deployed and run on bare metal (systemd/Windows service support)
- ✓ Module can be deployed and run in cloud environments (Docker support enables this)

#### Module as Reference Implementation

- ✓ Module serves as a reference implementation for new module development
- ✓ Module serves as a testbed for new core framework features
- ✓ Module demonstrates best practices in module development
- ✓ Module serves as a starting point and template for new modules
- ✓ Module serves as a showcase for module capabilities and features
- ✓ Module serves as a learning resource for new developers in the ecosystem

### Web UI

- ✓ Login page displays (Login.razor, Register.razor, ForgotPassword.razor, ResetPassword.razor)
- ✓ Admin dashboard displays (Dashboard.razor in Web.Client)
- ✓ User can log in and see dashboard (auth flow + dashboard pages)
- ✓ Module list displays correctly (ModuleList.razor + ModuleDetail.razor)
- ✓ Settings pages display (Settings.razor)
- ✓ Health dashboard displays (Health.razor)
- ✓ Module UI components load correctly (ModulePageHost.razor + ModuleUiRegistry)
- ✓ Internationalization works (CultureSelector component, .resx files, locale switching)
- ✓ Error handling works (DncErrorDisplay, ErrorDisplay, DncToast, error boundaries)
- ✓ Responsive design works (DncGrid, responsive breakpoints in CSS)
- ✓ Theme switching works (light/dark mode toggle in base theme)

### CLI

- ✓ `dotnetcloud setup` wizard runs (SetupCommand.cs — 9 setup tests pass)
- ✓ Configuration is saved correctly (CliConfiguration JSON roundtrip — 16 tests pass)
- ✓ `dotnetcloud serve` starts services (ServiceCommands.cs)
- ✓ `dotnetcloud status` displays correctly (ServiceCommands.cs + ConsoleOutput formatting)
- ✓ `dotnetcloud help` works (MiscCommands.cs — 25 command structure tests pass)

### Deployment

- ✓ Application runs on Windows (verified directly, cross-platform .NET 10)
- ✓ Application runs on Linux (CI workflows run on ubuntu-latest)
- ✓ Logs are written to file (Serilog file sink with rotation and retention)
- ✓ Health checks are working (MapDotNetCloudHealthChecks — database, startup, module)

---

## Demo Mode — Restricted Trial Accounts

**Goal:** Add a `DemoModeEnabled` system setting for self-registered trial accounts with 10 MB storage, no email sending, and auto-deletion after 5 days.

### Phase 0: User Deletion Cascade Infrastructure

- ✓ Create `UserDeletedEvent` event class
- ✓ Publish `UserDeletedEvent` from `UserManagementService.DeleteUserAsync`
- ✓ Files module subscribes to `UserDeletedEvent` and cleans up user data:
  - ✓ Delete `FileQuota` records
  - ✓ Delete `SyncDevice` records
  - ✓ Delete `UserSyncCounter` records
  - ✓ Delete `ChunkedUploadSession` records
  - ✓ Delete `FileNode` records (user-owned files)
  - ✓ Clean up physical files (content-address aware chunk deletion)

### Phase 1: Data Model & System Setting

- ✓ Add `IsDemoUser` property to `ApplicationUser` entity
- ✓ Configure `IsDemoUser` in EF Core (`IsRequired`, `HasDefaultValue(false)`, filtered index)
- ✓ Add `DemoModeEnabled` constant to `SystemSettingKeys`
- ☐ Scaffold EF migration for `IsDemoUser` column

### Phase 2: Registration Gate

- ✓ Modify `AuthService.RegisterAsync` to set `IsDemoUser` for self-registered users when demo mode is active
- ✓ Set 10 MB quota for demo users via runtime `IQuotaService` resolution
- ✓ Update `Register.razor` to show demo mode notice and set `IsDemoUser`
- ✓ Defense-in-depth mutual exclusion validation (Demo Mode + Closed System)

### Phase 3: Email Sending Block

- ✓ Block email sending for demo users in `EmailSendService.SendAsync`
- ✓ Clear `EMAIL_SENDING_DISABLED_DEMO` validation error

### Phase 4: Auto-Delete Background Service

- ✓ Create `DemoAccountCleanupService` (hourly polling, 5-day expiry)
- ✓ Register in server DI (`Program.cs`)

### Phase 5: UI Demo Banner

- ✓ Add `IsDemoUser` and `DemoExpiresAt` to `UserDto`
- ✓ Create `DemoBanner.razor` component (days remaining, color-coded alerts)
- ✓ Integrate banner into `MainLayout.razor`

### Phase 6: Admin Settings Validation

- ✓ Mutual exclusion validation in `AdminSettingsService.UpsertSettingAsync`
- ✓ Cannot enable Demo Mode and Closed System simultaneously

### Phase 7: Demo Account Capacity Limit

- ✓ Add `DemoMaxActiveAccounts` system setting (default `50`, seeded in `DbInitializer`)
- ✓ Enforce the limit in both registration paths via `DemoAccountPolicy` (`AuthService.RegisterAsync` and `Register.razor`)
- ✓ Friendly limit-reached message (includes when the next spot opens up)
- ✓ `DemoAccountLimitReachedException` mapped to HTTP 429 `DEMO_LIMIT_REACHED`
- ✓ Admin Settings page "Demo accounts" card to edit the limit
- ✓ Expired/disabled demo accounts do not occupy a slot
- ✓ Fix `DeleteUserAsync` tracked-entity conflict (NoTracking context + credential invalidator)
- ✓ Clear restricted user references (org/group/team memberships, capability-grant audit columns) before delete

### Verification

- ☐ Integration test: register demo user → verify `IsDemoUser=true` → verify quota 10 MB
- ☐ Integration test: demo user sends email → blocked with clear error
- ☐ Integration test: expired demo account auto-deleted by cleanup service
- ☐ Manual test: demo banner displays with correct days remaining
- ☐ Manual test: admin settings mutual exclusion enforced

---

## Phase 1: Files (Public Launch)

**Goal:** File upload/download/browse/share + working desktop sync client.

**Expected Duration:** 8-12 weeks

### Phase 1 Overview

This phase implements the core Files module, which is the primary public-facing feature. It includes:

1. File storage and management backend
2. File browser UI
3. Desktop sync client (SyncTray — single process, sync engine in-process)
4. Collabora CODE integration for online document editing
5. Complete REST API with bulk operations
6. Comprehensive documentation

### Milestone Criteria

- [ ] Files can be uploaded, downloaded, renamed, moved, copied, and deleted
- [ ] Folders can be created, renamed, moved, and deleted
- [ ] Chunked upload with content-hash deduplication works end-to-end
- [ ] File versioning stores history and allows restore to previous versions
- [ ] Sharing works for users, teams, groups, and public links with permissions
- ✓ Trash bin supports soft-delete, restore, permanent delete, and auto-cleanup
- [ ] Storage quotas enforce per-user limits and display usage
- [ ] Collabora CODE integration enables browser-based document editing via WOPI
- ✓ File browser Blazor UI supports grid/list view, drag-drop, preview, and sharing
- [ ] Desktop sync client (SyncTray) syncs files bidirectionally
- ✓ Ignoring a synced folder (selective-sync uncheck) is client-only: local copies are removed, the server copy is never deleted, and re-including re-downloads it (0.6.7 — live-verified)
- ✓ Trash restore preserves the original directory path — `TrashService.RestoreAsync` rebuilds the deleted ancestor chain and recomputes `ParentId`/`MaterializedPath`/`Depth` for the whole subtree, `RestoreAllAsync` restores only top-level trashed nodes, and `TrashItemDto.OriginalPath` exposes a name-based location (deployed to cloud 2026-09-15).
- ✓ Bulk operations (move, copy, delete) work via REST API
- [ ] All unit and integration tests pass against PostgreSQL and SQL Server
- [ ] gRPC communication with the Files module host works correctly
- ✓ REST API documentation is generated via OpenAPI/Swagger
- [ ] Admin can manage quotas and module settings via dashboard
- [ ] Files sync between server and Windows desktop client

---

## Phase 1.1: Files Core Abstractions & Data Models

### DotNetCloud.Modules.Files Project

**Create file module project and core domain models**

#### Project Setup

- ✓ Create `DotNetCloud.Modules.Files` class library project
- ✓ Create `DotNetCloud.Modules.Files.Data` class library project (EF Core)
- ✓ Create `DotNetCloud.Modules.Files.Host` ASP.NET Core project (gRPC host)
- ✓ Create `DotNetCloud.Modules.Files.Tests` test project (MSTest)
- ✓ Add projects to `DotNetCloud.sln`
- ✓ Configure project references and `InternalsVisibleTo`

#### Files Module Manifest

- ✓ Create `FilesModuleManifest` implementing `IModuleManifest`:
  - ✓ `Id` → `"dotnetcloud.files"`
  - ✓ `Name` → `"Files"`
  - ✓ `Version` → `"1.0.0"`
  - ✓ `RequiredCapabilities` → `INotificationService`, `IStorageProvider`, `IUserDirectory`, `ICurrentUserContext`
  - ✓ `PublishedEvents` → `FileUploadedEvent`, `FileDeletedEvent`, `FileMovedEvent`, `FileSharedEvent`, `FileRestoredEvent`
  - ✓ `SubscribedEvents` → (none)

#### FileNode Model

- ✓ Create `FileNode` entity:
  - ✓ `Guid Id` primary key
  - ✓ `string Name` property (display name)
  - ✓ `FileNodeType NodeType` property (File, Folder)
  - ✓ `string? MimeType` property (null for folders)
  - ✓ `long Size` property (bytes, 0 for folders)
  - ✓ `Guid? ParentId` FK (null for root-level nodes)
  - ✓ `FileNode? Parent` navigation property
  - ✓ `ICollection<FileNode> Children` navigation property
  - ✓ `Guid OwnerId` FK
  - ✓ `string MaterializedPath` property (efficient tree queries)
  - ✓ `int Depth` property (tree depth)
  - ✓ `string? ContentHash` property (SHA-256, null for folders)
  - ✓ `int CurrentVersion` property
  - ✓ `string? StoragePath` property (content-addressable)
  - ✓ `bool IsDeleted` soft-delete flag
  - ✓ `DateTime? DeletedAt` property
  - ✓ `Guid? DeletedByUserId` property
  - ✓ `Guid? OriginalParentId` property (restore target)
  - ✓ `bool IsFavorite` property
  - ✓ `DateTime CreatedAt` property
  - ✓ `DateTime UpdatedAt` property
- ✓ Create `FileNodeType` enum (File, Folder)

#### FileVersion Model

- ✓ Create `FileVersion` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid FileNodeId` FK
  - ✓ `int VersionNumber` property
  - ✓ `long Size` property
  - ✓ `string ContentHash` property (SHA-256)
  - ✓ `string StoragePath` property (content-addressable)
  - ✓ `string? MimeType` property
  - ✓ `Guid CreatedByUserId` FK
  - ✓ `DateTime CreatedAt` property
  - ✓ `string? Label` property (optional version label)

#### FileChunk Model

- ✓ Create `FileChunk` entity:
  - ✓ `Guid Id` primary key
  - ✓ `string ChunkHash` property (SHA-256, deduplication key)
  - ✓ `int Size` property (max 4MB)
  - ✓ `string StoragePath` property
  - ✓ `int ReferenceCount` property (for garbage collection)
  - ✓ `DateTime CreatedAt` property
  - ✓ `DateTime LastReferencedAt` property

#### FileVersionChunk Model

- ✓ Create `FileVersionChunk` entity:
  - ✓ Composite primary key (`FileVersionId`, `FileChunkId`, `SequenceIndex`)
  - ✓ FK to `FileVersion`, FK to `FileChunk`
- ✓ Create `FileVersionChunkId` composite key struct for EF Core

#### FileShare Model

- ✓ Create `FileShare` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid FileNodeId` FK
  - ✓ `ShareType ShareType` property (User, Team, Group, PublicLink)
  - ✓ `Guid? SharedWithUserId` FK
  - ✓ `Guid? SharedWithTeamId` FK
  - ✓ `Guid? SharedWithGroupId` FK
  - ✓ `SharePermission Permission` property (Read, ReadWrite, Full)
  - ✓ `string? LinkToken` property (public link URL token)
  - ✓ `string? LinkPasswordHash` property
  - ✓ `int? MaxDownloads` property
  - ✓ `int DownloadCount` property
  - ✓ `DateTime? ExpiresAt` property
  - ✓ `Guid CreatedByUserId` FK
  - ✓ `DateTime CreatedAt` property
  - ✓ `string? Note` property
- ✓ Create `ShareType` enum (User, Team, Group, PublicLink)
- ✓ Create `SharePermission` enum (Read, ReadWrite, Full)

**Device & Module Registry Models**

- ✓ Create `UserDevice` entity:
  - ✓ `Guid UserId` FK
  - ✓ `string Name` property (e.g., "Windows Laptop")
  - ✓ `string DeviceType` property (Desktop, Mobile, etc.)
  - ✓ `string? PushToken` property
  - ✓ `DateTime LastSeenAt` property
- ✓ Create `InstalledModule` entity:
  - ✓ `string ModuleId` property (primary key, e.g., "dotnetcloud.files")
  - ✓ `Version Version` property
  - ✓ `string Status` property (Enabled, Disabled, UpdateAvailable)
  - ✓ `DateTime InstalledAt` property
- ✓ Create `ModuleCapabilityGrant` entity:
  - ✓ `string ModuleId` FK
  - ✓ `string CapabilityName` property
  - ✓ `DateTime GrantedAt` property
  - ✓ `Guid? GrantedByUserId` (admin who approved)

#### EF Core Configuration

- ✓ Create `CoreDbContext` class extending `IdentityDbContext<ApplicationUser, ApplicationRole, Guid>`
- ✓ Configure all entity relationships
- ✓ Set up automatic timestamps (CreatedAt, UpdatedAt)
- ✓ Configure soft-delete query filters
- ✓ Set up table naming strategy application
- ✓ Create design-time factory for migrations

#### Database Initialization

- ✓ Create `DbInitializer` class:
  - ✓ Database creation
  - ✓ Seed default system roles
  - ✓ Seed default permissions
  - ✓ Seed system settings
- ✓ Create migration files for each supported database:
  - ✓ PostgreSQL migrations
  - ✓ SQL Server migrations

---

## Phase 1.2: Files Database & Data Access Layer

### DotNetCloud.Modules.Files.Data Project

**Create EF Core database context and configurations**

#### Entity Configurations

- ✓ Create `FileNodeConfiguration` (IEntityTypeConfiguration):
  - ✓ Table name via naming strategy (`files.file_nodes` / `files_file_nodes`)
  - ✓ Index on `ParentId`
  - ✓ Index on `OwnerId`
  - ✓ Index on `MaterializedPath`
  - ✓ Self-referencing FK (Parent ↔ Children)
  - ✓ Soft-delete query filter
- ✓ Create `FileVersionConfiguration`:
  - ✓ FK to `FileNode`
  - ✓ Index on (`FileNodeId`, `VersionNumber`)
- ✓ Create `FileChunkConfiguration`:
  - ✓ Unique index on `ChunkHash` (deduplication key)
- ✓ Create `FileVersionChunkConfiguration`:
  - ✓ Composite primary key (`FileVersionId`, `FileChunkId`, `SequenceIndex`)
  - ✓ FK to `FileVersion`, FK to `FileChunk`
- ✓ Create `FileShareConfiguration`:
  - ✓ FK to `FileNode`
  - ✓ Index on `SharedWithUserId`
  - ✓ Unique index on `LinkToken`
  - ✓ Index on `ExpiresAt`
- ✓ Create `FileTagConfiguration`:
  - ✓ FK to `FileNode`
  - ✓ Unique index on (`FileNodeId`, `Name`, `CreatedByUserId`)
- ✓ Create `FileCommentConfiguration`:
  - ✓ FK to `FileNode`
  - ✓ Self-referencing FK (ParentComment ↔ Replies)
  - ✓ Index on `FileNodeId`
  - ✓ Soft-delete query filter
- ✓ Create `FileQuotaConfiguration`:
  - ✓ Unique index on `UserId`
- ✓ Create `ChunkedUploadSessionConfiguration`:
  - ✓ Index on `UserId`
  - ✓ Index on `Status`
  - ✓ Index on `ExpiresAt`

#### FilesDbContext

- ✓ Create `FilesDbContext` class extending `DbContext`:
  - ✓ `DbSet<FileNode> FileNodes`
  - ✓ `DbSet<FileVersion> FileVersions`
  - ✓ `DbSet<FileChunk> FileChunks`
  - ✓ `DbSet<FileVersionChunk> FileVersionChunks`
  - ✓ `DbSet<FileShare> FileShares`
  - ✓ `DbSet<FileTag> FileTags`
  - ✓ `DbSet<FileComment> FileComments`
  - ✓ `DbSet<FileQuota> FileQuotas`
  - ✓ `DbSet<ChunkedUploadSession> UploadSessions`
- ✓ Apply all entity configurations in `OnModelCreating`

#### Migrations

- ✓ Create PostgreSQL initial migration
- ✓ Create SQL Server initial migration

#### Database Initialization

- ✓ Create `FilesDbInitializer`:
  - ✓ Create default root folder per user
  - ✓ Seed default quota settings from system configuration
  - ✓ Create default tags (e.g., "Important", "Work", "Personal")

---

## Phase 1.3: Files Business Logic & Services

### DotNetCloud.Modules.Files Project (Services)

**Core file management business logic**

#### File Service

- ✓ Create `IFileService` interface:
  - ✓ `Task<FileNodeDto> GetNodeAsync(Guid nodeId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<FileNodeDto>> ListChildrenAsync(Guid folderId, CallerContext caller)`
  - ✓ `Task<FileNodeDto> CreateFolderAsync(CreateFolderDto dto, CallerContext caller)`
  - ✓ `Task<FileNodeDto> RenameAsync(Guid nodeId, RenameNodeDto dto, CallerContext caller)`
  - ✓ `Task<FileNodeDto> MoveAsync(Guid nodeId, MoveNodeDto dto, CallerContext caller)`
  - ✓ `Task<FileNodeDto> CopyAsync(Guid nodeId, Guid targetParentId, CallerContext caller)`
  - ✓ `Task DeleteAsync(Guid nodeId, CallerContext caller)` (soft-delete to trash)
  - ✓ `Task<FileNodeDto> ToggleFavoriteAsync(Guid nodeId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<FileNodeDto>> ListFavoritesAsync(CallerContext caller)`
  - ✓ `Task<PagedResult<FileNodeDto>> SearchAsync(string query, int page, int pageSize, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<FileNodeDto>> ListRootAsync(CallerContext caller)`
- ✓ Implement `FileService`
- ✓ Add authorization checks (ownership, share permissions)
- ✓ Validate name uniqueness within parent folder
- ✓ Update materialized paths on move operations
- ✓ Enforce depth limits for folder nesting

#### Chunked Upload Service

- ✓ Create `IChunkedUploadService` interface:
  - ✓ `Task<UploadSessionDto> InitiateUploadAsync(InitiateUploadDto dto, CallerContext caller)`
  - ✓ `Task UploadChunkAsync(Guid sessionId, string chunkHash, ReadOnlyMemory<byte> data, CallerContext caller)`
  - ✓ `Task<FileNodeDto> CompleteUploadAsync(Guid sessionId, CallerContext caller)`
  - ✓ `Task CancelUploadAsync(Guid sessionId, CallerContext caller)`
  - ✓ `Task<UploadSessionDto> GetSessionAsync(Guid sessionId, CallerContext caller)`
- ✓ Implement `ChunkedUploadService`:
  - ✓ Check server-side chunk store for existing hashes (deduplication)
  - ✓ Write missing chunks to storage via `IFileStorageEngine`
  - ✓ Create `FileVersion` and `FileVersionChunk` records on completion
  - ✓ Update `FileNode` (size, hash, version) on completion
  - ✓ Enforce quota checks before accepting uploads
  - ✓ Reject exact duplicate sibling/root filenames on upload completion

#### Download Service

- ✓ Create `IDownloadService` interface:
  - ✓ `Task<Stream> DownloadCurrentAsync(Guid fileNodeId, CallerContext caller)`
  - ✓ `Task<Stream> DownloadVersionAsync(Guid fileVersionId, CallerContext caller)`
- ✓ Implement `DownloadService`:
  - ✓ Reconstruct file from chunks in sequence order via `ConcatenatedStream`
  - ☐ Support range requests for partial downloads (deferred)
  - ✓ Validate access permissions (owner/shared) in service layer, including chunk-hash access gating

#### Version Service

- ✓ Create `IVersionService` interface:
  - ✓ `Task<IReadOnlyList<FileVersionDto>> ListVersionsAsync(Guid fileNodeId, CallerContext caller)`
  - ✓ `Task<FileVersionDto?> GetVersionAsync(Guid versionId, CallerContext caller)`
  - ✓ `Task<FileVersionDto> RestoreVersionAsync(Guid fileNodeId, Guid versionId, CallerContext caller)`
  - ✓ `Task DeleteVersionAsync(Guid versionId, CallerContext caller)`
  - ✓ `Task<FileVersionDto> LabelVersionAsync(Guid versionId, string label, CallerContext caller)`
- ✓ Implement `VersionService`:
  - ✓ Restore creates a new version with the old content
  - ✓ Update chunk reference counts on version deletion
  - ☐ Enforce configurable version retention limits (deferred)

#### Share Service

- ✓ Create `IShareService` interface:
  - ✓ `Task<FileShareDto> CreateShareAsync(Guid fileNodeId, CreateShareDto dto, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<FileShareDto>> GetSharesAsync(Guid fileNodeId, CallerContext caller)`
  - ✓ `Task DeleteShareAsync(Guid shareId, CallerContext caller)`
  - ✓ `Task<FileShareDto> UpdateShareAsync(Guid shareId, UpdateShareDto dto, CallerContext caller)`
  - ✓ `Task<FileShareDto?> ResolvePublicLinkAsync(string linkToken, string? password)`
  - ✓ `Task<IReadOnlyList<FileShareDto>> GetSharedWithMeAsync(CallerContext caller)`
  - ✓ `Task IncrementDownloadCountAsync(Guid shareId)`
- ✓ Implement `ShareService`:
  - ✓ Generate cryptographically random link tokens
  - ✓ Hash link passwords with ASP.NET Identity PasswordHasher
  - ✓ Check download limits and expiration on public links
  - ✓ Publish `FileSharedEvent` on share creation
  - ✓ Send notifications to share recipients (FileSharedNotificationHandler + NotificationEventSubscriber)

#### Trash Service

- ✓ Create `ITrashService` interface:
  - ✓ `Task<IReadOnlyList<TrashItemDto>> ListTrashAsync(CallerContext caller)`
  - ✓ `Task<FileNodeDto> RestoreAsync(Guid nodeId, CallerContext caller)`
  - ✓ `Task PermanentDeleteAsync(Guid nodeId, CallerContext caller)`
  - ✓ `Task EmptyTrashAsync(CallerContext caller)`
  - ✓ `Task RestoreAllAsync(CallerContext caller)`
- ✓ Implement `TrashService`:
  - ✓ Restore to original parent folder (or root if parent was deleted)
  - ✓ Cascade permanent delete to versions, chunks, shares, tags, comments
  - ✓ Decrement chunk reference counts; garbage-collect unreferenced chunks
  - ✓ Publish `FileRestoredEvent` on restore and `FileDeletedEvent` on permanent delete
  - ✓ Auto-cleanup expired trash items (30-day retention via TrashCleanupService)

#### Quota Service

- ✓ Create `IQuotaService` interface:
  - ✓ `Task<QuotaDto> GetQuotaAsync(Guid userId, CallerContext caller)`
  - ✓ `Task<QuotaDto> SetQuotaAsync(Guid userId, long maxBytes, CallerContext caller)`
  - ✓ `Task RecalculateAsync(Guid userId, CancellationToken cancellationToken)`
  - ✓ `Task<bool> HasSufficientQuotaAsync(Guid userId, long requiredBytes, CancellationToken cancellationToken)`
- ✓ Implement `QuotaService`:
  - ✓ Calculate used bytes from all non-deleted `FileNode` entries
  - ✓ Enforce quota before uploads (pre-check in chunked upload service)
  - ✓ Send warning notifications at 80% and 95% usage (QuotaNotificationHandler — QuotaWarningEvent + QuotaCriticalEvent)

#### Tag Service

- ✓ Create `ITagService` interface:
  - ✓ `Task<FileTagDto> AddTagAsync(Guid fileNodeId, string name, string? color, CallerContext caller)`
  - ✓ `Task RemoveTagAsync(Guid fileNodeId, Guid tagId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<FileTagDto>> GetTagsAsync(Guid fileNodeId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<FileNodeDto>> GetNodesByTagAsync(string tagName, CallerContext caller)`
- ✓ Implement `TagService`

#### Comment Service

- ✓ Create `ICommentService` interface:
  - ✓ `Task<FileCommentDto> AddCommentAsync(Guid fileNodeId, string content, Guid? parentCommentId, CallerContext caller)`
  - ✓ `Task<FileCommentDto> EditCommentAsync(Guid commentId, string content, CallerContext caller)`
  - ✓ `Task DeleteCommentAsync(Guid commentId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<FileCommentDto>> GetCommentsAsync(Guid fileNodeId, CallerContext caller)`
  - ✓ `Task<FileCommentDto?> GetCommentAsync(Guid commentId, CallerContext caller)`
- ✓ Implement `CommentService`

#### Background Services

- ✓ Create `UploadSessionCleanupService` (IHostedService):
  - ✓ Periodically expire stale upload sessions
  - ✓ Delete orphaned chunks from expired sessions
- ✓ Create `TrashCleanupService` (IHostedService):
  - ✓ Permanently delete items older than configured retention period
  - ✓ Garbage-collect unreferenced chunks (reference count = 0)
- ✓ Create `QuotaRecalculationService` (IHostedService):
  - ✓ Periodically recalculate storage usage per user

---

## Phase 1.4: Files REST API Endpoints

### DotNetCloud.Modules.Files.Host Project (Controllers)

**REST API for file operations**

#### File & Folder Endpoints (FilesController)

- ✓ Expose `/api/v1/files/*` endpoints from core server for bare-metal single-process installs (no separate Files host routing required)
- ✓ `GET /api/v1/files` — List files/folders in directory (paginated, sorted)
- ✓ `GET /api/v1/files/{nodeId}` — Get file/folder by ID
- ✓ `POST /api/v1/files/folders` — Create folder
- ✓ `PUT /api/v1/files/{nodeId}/rename` — Rename file/folder
- ✓ `PUT /api/v1/files/{nodeId}/move` — Move file/folder
- ✓ `POST /api/v1/files/{nodeId}/copy` — Copy file/folder
- ✓ `DELETE /api/v1/files/{nodeId}` — Delete file/folder (soft-delete to trash)
- ✓ `POST /api/v1/files/{nodeId}/favorite` — Toggle favorite
- ✓ `GET /api/v1/files/favorites` — List favorites
- ✓ `GET /api/v1/files/recent` — List recently modified files
- ✓ `GET /api/v1/files/search` — Search files by name/content

#### Upload Endpoints (FilesController)

- ✓ `POST /api/v1/files/upload/initiate` — Initiate chunked upload session
- ✓ `PUT /api/v1/files/upload/{sessionId}/chunks/{chunkHash}` — Upload a chunk
- ✓ `POST /api/v1/files/upload/{sessionId}/complete` — Complete upload session
- ✓ `DELETE /api/v1/files/upload/{sessionId}` — Cancel upload session
- ✓ `GET /api/v1/files/upload/{sessionId}` — Get upload session status

#### Download Endpoints (FilesController)

- ✓ `GET /api/v1/files/{nodeId}/download` — Download file content
- ✓ `GET /api/v1/files/{nodeId}/download?version={n}` — Download specific version
- ✓ `GET /api/v1/files/{nodeId}/chunks` — Get chunk manifest (for sync clients)
- ✓ Harden download MIME fallback (`FilesController.DownloadAsync`) to treat null/empty/whitespace MIME values as `application/octet-stream` and prevent HTTP 500 `FormatException`

#### Version Endpoints (VersionController)

- ✓ `GET /api/v1/files/{nodeId}/versions` — List file versions
- ✓ `GET /api/v1/files/{nodeId}/versions/{versionNumber}` — Get specific version
- ✓ `POST /api/v1/files/{nodeId}/versions/{versionNumber}/restore` — Restore version
- ✓ `DELETE /api/v1/files/{nodeId}/versions/{versionNumber}` — Delete version
- ✓ `PUT /api/v1/files/{nodeId}/versions/{versionNumber}/label` — Label a version

#### Share Endpoints (ShareController)

- ✓ `POST /api/v1/files/{nodeId}/shares` — Create share
- ✓ `GET /api/v1/files/{nodeId}/shares` — List shares for node
- ✓ `DELETE /api/v1/files/{nodeId}/shares/{shareId}` — Remove share
- ✓ `PUT /api/v1/files/{nodeId}/shares/{shareId}` — Update share
- ✓ `GET /api/v1/files/shared-with-me` — List files shared with current user
- ✓ `GET /api/v1/files/public/{linkToken}` — Access public shared file/folder

#### Trash Endpoints (TrashController)

- ✓ `GET /api/v1/files/trash` — List trash items (paginated)
- ✓ `POST /api/v1/files/trash/{nodeId}/restore` — Restore from trash
- ✓ `DELETE /api/v1/files/trash/{nodeId}` — Permanently delete
- ✓ `DELETE /api/v1/files/trash` — Empty trash
- ✓ `GET /api/v1/files/trash/size` — Get total trash size

#### Quota Endpoints (QuotaController)

- ✓ `GET /api/v1/files/quota` — Get current user's quota
- ✓ `GET /api/v1/files/quota/{userId}` — Get specific user's quota (admin)
- ✓ `PUT /api/v1/files/quota/{userId}` — Set user quota (admin)
- ✓ `POST /api/v1/files/quota/{userId}/recalculate` — Force recalculation (admin)

#### Tag Endpoints (TagController)

- ✓ `POST /api/v1/files/{nodeId}/tags` — Add tag to node
- ✓ `DELETE /api/v1/files/{nodeId}/tags/{tagName}` — Remove tag from node
- ✓ `GET /api/v1/files/tags` — List all user's tags
- ✓ `GET /api/v1/files/tags/{tagName}` — List files with specific tag

#### Comment Endpoints (CommentController)

- ✓ `POST /api/v1/files/{nodeId}/comments` — Add comment
- ✓ `GET /api/v1/files/{nodeId}/comments` — List comments
- ✓ `PUT /api/v1/files/comments/{commentId}` — Edit comment
- ✓ `DELETE /api/v1/files/comments/{commentId}` — Delete comment

#### Bulk Operation Endpoints (BulkController)

- ✓ `POST /api/v1/files/bulk/move` — Move multiple items
- ✓ `POST /api/v1/files/bulk/copy` — Copy multiple items
- ✓ `POST /api/v1/files/bulk/delete` — Delete multiple items (to trash)
- ✓ `POST /api/v1/files/bulk/permanent-delete` — Permanently delete multiple items

#### Sync Endpoints (SyncController)

- ✓ `POST /api/v1/files/sync/reconcile` — Reconcile local state with server
- ✓ `GET /api/v1/files/sync/changes?since={timestamp}` — Get changes since timestamp
- ✓ `GET /api/v1/files/sync/tree?folderId={id}` — Get full folder tree with hashes

---

## Phase 1.5: Chunked Upload & Download Infrastructure

### Chunked Transfer System

**Content-hash deduplication and resumable transfers**

#### Chunked Upload Pipeline

- ✓ Implement file splitting into 4MB chunks (client-side and server-side) — `ContentHasher.ChunkAndHashAsync`, `DefaultChunkSize = 4MB`
- ✓ Implement SHA-256 hashing per chunk — `ContentHasher.ComputeHash`
- ✓ Implement chunk manifest generation (ordered list of hashes) — `ContentHasher.ComputeManifestHash`
- ✓ Server-side deduplication lookup (skip upload for existing chunks) — `ChunkedUploadService.InitiateUploadAsync`
- ✓ Track upload progress per session in `ChunkedUploadSession` — `ReceivedChunks`/`TotalChunks` fields
- ✓ Resume interrupted uploads (only re-upload missing chunks) — `GetSessionAsync` returns `MissingChunks`
- ✓ Validate chunk integrity on receipt (hash verification) — `UploadChunkAsync` verifies SHA-256 before storing
- ✓ Assemble file from chunks on completion (link `FileVersionChunk` records) — `CompleteUploadAsync`

#### Chunked Download Pipeline

- ✓ Serve files as chunked streams for large files — `DownloadService` + seekable `ConcatenatedStream`
- ✓ Support HTTP range requests for partial downloads — `ConcatenatedStream` is seekable; `FilesController.DownloadAsync` uses `enableRangeProcessing: true`
- ✓ Serve individual chunks by hash (for sync clients) — `DownloadChunkByHashAsync` + `GET /api/v1/files/chunks/{chunkHash}`
- ✓ Serve chunk manifests for sync reconciliation — `GetChunkManifestAsync` + `GET /api/v1/files/{nodeId}/chunks`

#### Content-Hash Deduplication

- ✓ Implement cross-user deduplication (identical chunks stored once) — shared `FileChunks` table keyed by hash
- ✓ Track chunk reference counts across file versions — `FileChunk.ReferenceCount` incremented/decremented
- ✓ Garbage-collect unreferenced chunks (reference count = 0) — `TrashCleanupService` + `UploadSessionCleanupService` GC pass
- ✓ Monitor deduplication savings in storage metrics — `IStorageMetricsService` + `GET /api/v1/files/storage/metrics`

#### Upload Session Management

- ✓ Implement session creation with quota pre-check — `InitiateUploadAsync` calls `IQuotaService.HasSufficientQuotaAsync`
- ✓ Track session progress (received vs. total chunks) — `ReceivedChunks`/`TotalChunks` updated on each `UploadChunkAsync`
- ✓ Expire stale sessions (configurable TTL, default 24h) — `UploadSessionCleanupService` 1h interval
- ✓ Clean up orphaned chunks from failed sessions — `UploadSessionCleanupService` GC pass deletes chunks with `ReferenceCount = 0`
- ✓ Support concurrent chunk uploads within a session — chunk uniqueness enforced via DB; no session-level locking needed

---

## Phase 1.6: File Sharing & Permissions

### Sharing System

**User, team, group, and public link sharing**

#### Share Types

- ✓ Implement User shares (share with specific user by ID)
- ✓ Implement Team shares (share with all members of a team)
- ✓ Implement Group shares (share with a cross-team group)
- ✓ Implement PublicLink shares (generate shareable URL)

#### Public Link Features

- ✓ Generate cryptographically random link tokens
- ✓ Optional password protection (hashed storage)
- ✓ Download count tracking
- ✓ Maximum download limits
- ✓ Expiration dates
- ✓ Public link access without authentication (`PublicShareController`)

#### Permission Enforcement

- ✓ Enforce Read permission (view and download only)
- ✓ Enforce ReadWrite permission (upload, rename, move within shared folder)
- ✓ Enforce Full permission (all operations including re-share and delete)
- ✓ Cascade folder share permissions to children
- ✓ Validate permissions on every file operation (`IPermissionService`)

#### Share Notifications

- ✓ Notify users when files/folders are shared with them (via `FileSharedEvent`)
- ✓ Notify share creator on first access of public link
- ✓ Send notification when share is about to expire

---

## Phase 1.7: File Versioning System

### Version Management

**File version history, restore, and retention**

#### Version Creation

- ✓ Create new version on every file content update
- ✓ Link version to its constituent chunks via `FileVersionChunk`
- ✓ Track version creator and timestamp
- ✓ Support optional version labels (e.g., "Final draft")

#### Version Retrieval

- ✓ List all versions of a file (newest first)
- ✓ Download specific version content
- ✓ Compare version metadata (size, date, author)

#### Version Restore

- ✓ Restore creates a new version with old version's content
- ✓ Reuse existing chunks (no duplicate storage)
- ✓ Publish `FileVersionRestoredEvent` on restore

#### Version Retention

- ✓ Configurable maximum version count per file
- ✓ Configurable retention period (e.g., keep versions for 30 days)
- ✓ Auto-cleanup oldest versions when limits exceeded
- ✓ Never auto-delete labeled versions
- ✓ Decrement chunk reference counts on version deletion
- ✓ Manually delete all past versions at once, keeping the current version (`DeleteAllVersionsAsync`)

---

## Phase 1.8: Trash & Recovery

### Trash Bin System

**Soft-delete, restore, and permanent cleanup**

#### Soft-Delete

- ✓ Move items to trash (set `IsDeleted`, `DeletedAt`, `DeletedByUserId`)
- ✓ Preserve original parent ID for restore (`OriginalParentId`)
- ✓ Cascade soft-delete to children (folders)
- ✓ Remove shares when item is trashed
- ✓ Publish `FileDeletedEvent` on trash

#### Restore

- ✓ Restore to original parent folder
- ✓ Handle case where original parent was also deleted (restore to root)
- ✓ Restore child items when parent folder is restored
- ✓ Re-validate name uniqueness in target folder on restore (auto-rename)

#### Permanent Delete

- ✓ Delete file versions and their chunk mappings
- ✓ Decrement chunk reference counts
- ✓ Garbage-collect chunks with zero references
- ✓ Delete tags, comments, and shares
- ✓ Update user quota (reduce used bytes)

#### Auto-Cleanup

- ✓ Configurable trash retention period (default: 30 days) via `TrashRetentionOptions`
- ✓ Background service permanently deletes expired trash items
- ✓ Admin can configure retention per organization (TrashRetentionOptions.OrganizationOverrides + per-org TrashCleanupService logic)

---

## Phase 1.9: Storage Quotas & Limits

### Quota Management

**Per-user and per-organization storage limits**

#### Quota Enforcement

- ✓ Check quota before accepting file uploads
- ✓ Check quota before file copy operations
- ✓ Return clear error response when quota exceeded (`FILES_QUOTA_EXCEEDED`)
- ✓ Exclude trashed items from quota calculation (configurable)

#### Quota Administration

- ✓ Admin can set per-user quota limits
- ✓ Admin can set default quota for new users
- ✓ Admin can view quota usage across all users
- ✓ Admin can force quota recalculation

#### Quota Notifications

- ✓ Warning notification at 80% usage
- ✓ Critical notification at 95% usage
- ✓ Notification when quota is exceeded (prevent further uploads)

#### Quota Display

- ✓ Show quota usage in file browser UI (progress bar)
- ✓ Show quota in admin user management

---

## Phase 1.10: WOPI Host & Collabora Integration

### WOPI Protocol Implementation

**Browser-based document editing via Collabora CODE/Online**

#### WOPI Endpoints

- ✓ `GET /api/v1/wopi/files/{fileId}` — CheckFileInfo (file metadata)
- ✓ `GET /api/v1/wopi/files/{fileId}/contents` — GetFile (download content)
- ✓ `POST /api/v1/wopi/files/{fileId}/contents` — PutFile (save edited content)
- ✓ Expose `/api/v1/wopi/*` endpoints from core server for bare-metal single-process installs (no separate module host routing required)
- ✓ Implement WOPI access token generation (per-user, per-file, time-limited)
- ✓ Implement WOPI access token validation
- ✓ Implement WOPI proof key validation (Collabora signature verification)

#### WOPI Integration

- ✓ Read file content from `IFileStorageEngine` in GetFile
- ✓ Write saved content via chunked upload pipeline in PutFile
- ✓ Create new file version on each PutFile save
- ✓ Enforce permission checks via `CallerContext`
- ✓ Support concurrent editing (Collabora handles OT internally)
- ✓ Report the editing user's display name in WOPI `CheckFileInfo` (`UserFriendlyName`) via the `IUserDirectory` capability over gRPC (`GrpcUserDirectory`), truncated to 128 chars, falling back to the user id when the directory is unreachable or the user is unknown

#### Collabora CODE Management

- ✓ Implement Collabora CODE download and auto-installation in `dotnetcloud setup` + `dotnetcloud install collabora`
- ✓ Ensure `tools/install.sh` auto-installs Collabora CODE when setup selection persists `collaboraMode: BuiltIn`
- ✓ Harden `tools/install.sh` built-in Collabora post-install to auto-manage `coolwsd.xml` WOPI alias groups for the configured DotNetCloud origin (preferring `Files__Collabora__ServerUrl` from `dotnetcloud.env`), enforce safe file ownership/mode (`root:cool`, `640`), and restart/validate `coolwsd`
- ✓ Create Collabora CODE process management under process supervisor (`CollaboraProcessManager` BackgroundService)
- ✓ Implement WOPI discovery endpoint integration
- ✓ Configure TLS/URL routing for Collabora (`ReverseProxyTemplates.GenerateNginxConfigWithCollabora`, `GenerateApacheConfigWithCollabora`)
- ✓ Add in-app YARP Collabora path proxying (`/hosting`, `/browser`, `/cool`, `/lool`) in `DotNetCloud.Core.Server` for single-origin deployments on one public HTTPS port, with optional `Files:Collabora:ProxyUpstreamUrl` to avoid self-proxy loops
- ✓ Add startup diagnostics for Collabora proxy misconfiguration (warn when `ServerUrl` is invalid while enabled, and when `ServerUrl` + `WopiBaseUrl` share origin but `ProxyUpstreamUrl` is unset)
- ✓ Create Collabora health check
- ✓ Fix Collabora editing behind a NAT/reverse-proxy on standard ports: derive the public origin (`ServerUrl`/`WopiBaseUrl`) without the internal Kestrel port so editor iframe URLs are browser-reachable; write URI-parseable `coolwsd.xml` WOPI host allowlist entries compatible with Collabora 26.04 host matching; make `tools/install.sh` prompt generically for deployment topology and public/internal hostnames (non-interactive fallback to config)

#### Collabora Configuration

- ✓ Admin UI for Collabora server URL (built-in CODE vs. external) — `/admin/collabora` Blazor page
- ✓ Auto-save interval configuration (`CollaboraOptions.AutoSaveIntervalSeconds`)
- ✓ Maximum concurrent document sessions configuration (`IWopiSessionTracker`)
- ✓ Supported file format configuration (`CollaboraOptions.SupportedMimeTypes` filtering)

#### Blazor Integration

- ✓ Create document editor component (iframe embedding Collabora UI)
- ✓ Open supported documents in editor from file browser
- ✓ Ensure file/folder opening actions are single-click only (no double-click dependency)
- ✓ Open documents in editor only when Collabora discovery is available and extension is supported
- ✓ Create new Collabora-supported files from file browser (new document workflow)
- ✓ Keep New Document action visible when Collabora is configured but discovery is temporarily unavailable (fallback extension set)
- ✓ Normalize DocumentEditor API calls to root `/api/v1/wopi/*` when module route base paths are present (prevents false 404s)
- ✓ Resolve WOPI token `userId` reliably by falling back to authenticated claims in `DocumentEditor` and return clean 401 (not 500) when identity is unavailable
- ✓ Encode WOPI tokens with URL-safe Base64 and keep legacy decode compatibility to prevent `CheckFileInfo` token parse failures from query-string transport
- ✓ Stabilize fallback WOPI signing key across requests within a process (when `TokenSigningKey` is unset) to prevent token signature mismatches between generate/validate calls
- ✓ Accept Collabora WOPI proof timestamps in multiple encodings (FILETIME, DateTime ticks, Unix ms/sec) to prevent false replay-age rejection during `CheckFileInfo`
- ✓ Add WOPI proof-key verification fallback to discovery `modulus`/`exponent` when SPKI `value` key import fails (ASN.1 mismatch), preserving signature validation
- ✓ Normalize Collabora discovery `urlsrc` host/scheme to configured `Files:Collabora:ServerUrl` so iframe URLs are browser-reachable
- ✓ Fix Razor parameter binding for editor launch (`@EditorNode.Name`, `@ApiBaseUrl`) to avoid literal text rendering and ensure correct runtime values
- ✓ Allow configured Collabora origin in CSP (`frame-src`/`child-src`) so the document editor iframe can load in `/apps/files`
- ✓ Fix Blazor SSR login cookie-write failure by switching `/auth/login` to HTTP form-post flow via `/auth/session/login` endpoint (avoids SignInManager cookie issuance on `/_blazor` circuit responses)
- ✓ Fix server-side Blazor same-origin TLS for non-loopback self-signed hostnames (for example `https://mint22:15443`) by honoring `Files:Collabora:AllowInsecureTls` in scoped UI `HttpClient` setup
- ✓ Normalize proxied Collabora response frame headers for browser embedding: remove `X-Frame-Options` and rewrite CSP `frame-ancestors` to `'self'` on proxied responses
- ✓ Preserve public origin headers when proxying Collabora (`Host`, `X-Forwarded-Host`, `X-Forwarded-Proto`, `X-Forwarded-Port`) and emit a single effective CSP on proxied responses so `cool.html` uses `wss://mint22:15443` instead of `wss://localhost:9980`
- ✓ Show "download to edit locally" for E2EE files
- ✓ Display co-editing indicators (who is editing)
- ✓ Add a fullscreen toggle to the document editor header (Fullscreen API on the editor container, with Esc/browser-exit state sync)

---

## Phase 1.11: File Browser Web UI (Blazor)

### DotNetCloud.Modules.Files UI Components

**Blazor file management interface**

#### File Browser Component

- ✓ Create `FileBrowser.razor` main component:
  - ✓ Grid view (icon + name + size + date)
  - ✓ List view (tabular with columns)
  - ✓ View mode toggle (grid/list/gallery) — defaults to List and resets to List whenever the directory changes
  - ✓ Breadcrumb navigation
  - ✓ Folder navigation (click to enter, back button)
  - ✓ Multi-select (checkbox per item)
  - ✓ Pagination (page controls, configurable page size)
  - ✓ Sort by name, size, date, type (column header click)
  - ✓ Right-click context menu (rename, move, copy, share, delete, download) — context-menu.js + FileContextMenu.razor
  - ✓ Drag-and-drop file reordering / move to folder — file-drag-move.js + OnDragMoveNode JSInvokable
  - ✓ Empty state placeholder ("No files yet — upload or create a folder")
  - ✓ Loading skeleton while fetching data
  - ✓ Root and folder listings deduplicate tagged nodes from data-service queries
  - ✓ Context menu actions operate on the full current selection — right-clicking inside a multi-selection keeps it; right-clicking outside selects just that card
  - ✓ Bulk share dialog (`BulkShareDialog`) — apply one recipient + permission to all selected nodes
  - ✓ Multi-item ZIP download (files + folders) with configurable `MaxZipSizeBytes` limit (4 GiB default) and informational modal on HTTP 413
  - ✓ Delete confirmation dialog for both context-menu Delete and bulk toolbar Trash
  - ✓ Download context-menu item available for folders (single file → direct download; folder/multi → single ZIP)
  - ✓ Image gallery view (`ViewMode.Gallery`) — grid of image files in the current directory with thumbnail tiles, per-image delete (with confirmation), and an optional slideshow toggle for opening the preview in slideshow mode

#### File Upload Component

- ✓ Create `FileUploadComponent.razor`:
  - ✓ File selection button
  - ✓ Drag-and-drop upload area
  - ✓ Upload progress bar per file
  - ✓ Multiple file upload support
  - ✓ Upload queue management (pause, resume, cancel) — AbortController per-file, chunk-level control
  - ✓ Paste image upload (clipboard integration) — file-paste.js with timestamp filenames
  - ✓ Size validation before upload — client-side check via /api/v1/files/config endpoint

#### File Preview Component

- ✓ Create `FilePreview.razor`:
  - ✓ Image preview (inline `<img>` for JPEG, PNG, GIF, WebP, SVG)
  - ✓ Video preview (HTML5 `<video>` player with controls)
  - ✓ Audio preview (HTML5 `<audio>` player with controls)
  - ✓ PDF preview (embedded `<iframe>` viewer)
  - ✓ Text/code preview (`<iframe>` embed with language label)
  - ✓ Markdown preview (`<iframe>` embed)
  - ✓ Unsupported format fallback (Download File button)
  - ✓ Navigation between files in same folder (prev/next arrows, ← → keyboard shortcuts)
  - ✓ Slideshow mode — auto-advances through images in the current context (play/pause button, interval selector, Space shortcut, wraps at end); started from the gallery slideshow toggle or the preview play button
  - ✓ Delete current image from the preview header (Delete keyboard shortcut) raising `OnDelete`, which closes the preview and opens the delete confirmation dialog

#### Share Dialog Component

- ✓ Create `ShareDialog.razor`:
  - ✓ User search for sharing
  - ✓ Permission selection (Read, ReadWrite, Full)
  - ✓ Public link generation
  - ✓ Password protection toggle for public links
  - ✓ Expiration date picker
  - ✓ Max downloads input
  - ✓ Copy link button
  - ☐ Existing shares list with remove action — deferred: requires GET /api/v1/files/{id}/shares API client wiring

#### Trash Bin Component

- ✓ Create `TrashBin.razor`:
  - ✓ List trashed items with deleted date
  - ✓ Restore button per item
  - ✓ Permanent delete button per item
  - ✓ Empty trash button
  - ✓ Trash size display
  - ✓ Sort by name, date deleted, size
  - ✓ Bulk restore / bulk delete

#### Sidebar & Navigation

- ✓ Create file browser sidebar (`FileSidebar.razor`):
  - ✓ "All Files" navigation item
  - ✓ "Favorites" navigation item
  - ✓ "Recent" navigation item
  - ✓ "Shared with me" navigation item
  - ✓ "Shared by me" navigation item
  - ✓ "Tags" navigation item (expandable tag list)
  - ✓ "Trash" navigation item with item count badge
  - ✓ Storage quota display (progress bar + text)

#### Version History Panel

- ✓ Create version history side panel (`VersionHistoryPanel.razor`):
  - ✓ List versions with date, author, and size
  - ✓ Download specific version
  - ✓ Restore to specific version
  - ✓ Add/edit version labels
  - ✓ Delete old versions
  - ✓ Delete all past versions at once (button at top of panel + confirmation modal)

#### Comments Panel

- ✓ Create comments side panel (`CommentsPanel.razor`):
  - ✓ List threaded comments with author and timestamp
  - ✓ Add new top-level comment
  - ✓ Reply to existing comment (nested thread)
  - ✓ Edit own comments
  - ✓ Delete own comments (soft-delete)
  - ✓ Expand/collapse reply threads
  - ✓ Relative time display (e.g., "2h ago")
  - ✓ Context menu "Comments" option
  - ✓ "Comments" button in file preview header
  - ✓ Ctrl+Enter keyboard shortcut to submit

#### Settings & Admin UI

- ✓ Create Files module settings page (`FilesAdminSettings.razor`):
  - ✓ Default quota for new users
  - ✓ Trash retention period
  - ✓ Version retention settings
  - ✓ Maximum upload size
  - ✓ Allowed/blocked file types
  - ✓ Storage path configuration

---

## Phase 1.12: File Upload & Preview UI

### Upload & Preview Enhancement

**Advanced upload and preview capabilities**

#### Drag-and-Drop Upload

- ✓ Implement drag-and-drop zone on file browser (counter-based to avoid flicker)
- ✓ Visual indicator when dragging files over drop zone (`browser-drop-overlay`)
- ✓ Support folder drag-and-drop (recursive upload) via JS DataTransfer directory traversal bridge
- ✓ Show upload progress overlay on file browser (UploadProgressPanel inside upload dialog)

#### Upload Progress Tracking

- ✓ Create upload progress panel (`UploadProgressPanel.razor`):
  - ✓ Per-file progress bar (chunk-level accuracy via simulated chunks)
  - ✓ Overall upload progress (aggregate average across all files)
  - ✓ Upload speed display (bytes/KB/MB per second)
  - ✓ Estimated time remaining (seconds/minutes/hours)
  - ✓ Pause/resume per file (IsPaused flag + polling loop)
  - ✓ Cancel per file (IsCancelled flag; skips on next loop iteration)
  - ✓ Minimize/expand progress panel (collapsible header toggle)

#### Thumbnail Generation

- ✓ Generate thumbnails for image files on upload (`ThumbnailService` using ImageSharp 3.1.12)
- ✓ Generate thumbnails for video files (first frame) via FFmpeg extraction pipeline (`IVideoFrameExtractor` + `FfmpegVideoFrameExtractor`)
- ✓ Generate thumbnails for PDF files (first page) via PDF renderer bridge (`IPdfPageRenderer` + `PdftoppmPdfPageRenderer`)
- ✓ Cache thumbnails on server (disk cache under `{storageRoot}/.thumbnails/{prefix}/{id}_{size}.jpg`)
- ✓ Serve thumbnails via API endpoint (`GET /api/v1/files/{nodeId}/thumbnail?size=small|medium|large`) with authenticated node access checks
- ✓ Display thumbnails in grid view (FileBrowser renders `<img>` when `ThumbnailUrl` is set)

#### Advanced Preview

- ✓ Create full-screen preview mode (`FilePreview.razor` modal overlay)
- ✓ Support keyboard navigation (← → for prev/next file, Escape to close)
- ✓ Support touch gestures (swipe navigation, pinch-zoom for image previews) via JS interop bridge
- ✓ Display file metadata in preview (MIME type, size, modified date, position in folder)
- ✓ Download button from preview (raises OnDownload event callback)
- ✓ Share button from preview (raises OnShare event; FileBrowser opens ShareDialog)
- ✓ Optional slideshow auto-advance for image previews (start from the gallery toggle or the play button; wraps at end)
- ✓ In-preview delete for gallery images with delete confirmation dialog
- ✓ Image detection/filtering helper (`FilesImageHelper`) shared by the gallery view and preview slideshow

---

## Phase 1.13: File Sharing & Settings UI

### Sharing Interface & Module Settings

**Share management and Files module administration**

#### Share Management UI

- ✓ Create comprehensive share dialog:
  - ✓ Search users by name/email for sharing
  - ✓ Search teams for sharing
  - ✓ Search groups for sharing
  - ✓ Show all existing shares for a node
  - ✓ Inline permission change dropdown
  - ✓ Inline share removal
  - ✓ Public link section with toggle, copy, and settings
- ✓ Create "Shared with me" view:
  - ✓ List all files/folders shared with current user
  - ✓ Group by share source (who shared)
  - ✓ Show permission level
  - ✓ Show actual file size (folders show no size — node type drives size visibility)
  - ✓ Show share expiry or "Never expires" (expired shares keep the "Expired" badge)
  - ✓ Accept/decline share (optional)
- ✓ Create "Shared by me" view:
  - ✓ List all files/folders shared by current user
  - ✓ Show share recipients and permissions
  - ✓ Show actual file size (folders show no size — node type drives size visibility)
  - ✓ Show share expiry or "Never expires" (expired shares keep the "Expired" badge)
  - ✓ Manage/revoke shares inline

#### Files Module Admin Settings

- ✓ Create admin settings page for Files module:
  - ✓ Storage backend configuration
  - ✓ Default quota management
  - ✓ Trash auto-cleanup settings
  - ✓ Version retention configuration
  - ✓ Upload limits (max file size, allowed types)
  - ✓ Collabora integration settings

---

## Phase 1.14: Client.Core — Shared Sync Engine

### DotNetCloud.Client.Core Project

**Shared library for all clients (sync engine, API, auth, local state)**

#### Project Setup

- ✓ Create `DotNetCloud.Client.Core` class library project
- ✓ Add to `DotNetCloud.sln`
- ✓ Configure dependencies (HttpClient, SQLite, System.IO, etc.)

#### API Client

- ✓ Create `IDotNetCloudApiClient` interface:
  - ✓ Authentication (login, token refresh, logout)
  - ✓ File operations (list, create, rename, move, copy, delete)
  - ✓ Upload operations (initiate, upload chunk, complete)
  - ✓ Download operations (file, version, chunk)
  - ✓ Sync operations (reconcile, changes since, tree)
  - ✓ Quota operations (get quota)
- ✓ Implement `DotNetCloudApiClient` using `HttpClient`
- ✓ Implement retry with exponential backoff
- ✓ Handle rate limiting (429 responses, respect Retry-After header)
  - ✓ Honor `Retry-After` delta/date with capped wait + jitter to reduce retry stampedes

#### OAuth2 PKCE Authentication

- ✓ Implement OAuth2 Authorization Code with PKCE flow
- ✓ Launch system browser for authentication
- ✓ Handle redirect URI callback (localhost listener)
- ✓ Store tokens securely (AES-GCM encrypted files; Windows DPAPI can be layered on top)
- ✓ Implement automatic token refresh
- ✓ Handle token revocation

#### Sync Engine

- ✓ Create `ISyncEngine` interface:
  - ✓ `Task SyncAsync(SyncContext context, CancellationToken cancellationToken)`
  - ✓ `Task<SyncStatus> GetStatusAsync(SyncContext context)`
  - ✓ `Task PauseAsync(SyncContext context)`
  - ✓ `Task ResumeAsync(SyncContext context)`
- ✓ Implement `SyncEngine`:
  - ✓ `FileSystemWatcher` for instant change detection
  - ✓ Periodic full scan as safety net (configurable interval, default 5 minutes)
  - ✓ Reconcile local state with server state
  - ✓ Detect local changes (new, modified, deleted, moved/renamed)
  - ✓ Detect remote changes (poll server or SignalR push)
  - ✓ Apply changes bidirectionally (upload local → server, download server → local)
  - ✓ Conflict detection and resolution (conflict copy with guided notification)

#### Chunked Transfer Client

- ✓ Implement client-side file chunking (4MB chunks)
- ✓ Implement client-side SHA-256 hashing per chunk
- ✓ Implement client-side chunk manifest generation
- ✓ Upload only missing chunks (deduplication)
- ✓ Download only changed chunks (delta sync)
- ✓ Resume interrupted transfers
- ✓ Configurable concurrent chunk upload/download count

#### Conflict Resolution

- ✓ Detect conflicts (local and remote both modified since last sync)
- ✓ Create conflict copies: `report (conflict - Ben - 2025-07-14).docx`
- ✓ Notify user of conflicts (via SyncTray notification)
- ✓ Preserve both versions (no silent data loss)
- ✓ Three-pane merge editor (local vs server diff + editable merged result)
- ✓ Auto-merge non-conflicting changes with DiffPlex
- ✓ Conflict markers for overlapping changes
- ✓ 24-hour recurring conflict re-notification

#### Local State Database

- ✓ Create SQLite database per sync context:
  - ✓ File metadata table (path, hash, modified time, sync state)
  - ✓ Pending operations queue (uploads, downloads, moves, deletes)
  - ✓ Sync cursor/checkpoint (last sync timestamp or change token)
  - ☐ Account configuration (server URL, user ID, token reference) — handled via SyncContext
- ✓ Implement state database access layer

#### Selective Sync

- ✓ Implement folder selection for sync (include/exclude)
- ✓ Persist selective sync configuration per account
- ✓ Skip excluded folders during sync operations
- ✓ Handle server-side changes in excluded folders gracefully
  - ✓ Accept both `Folder` and `Directory` node types in selective-sync folder browser loading
  - ✓ Open post add-account folder browser against the newly added sync context (no arbitrary context fallback)

---

## Phase 1.15: Client.SyncService — Background Sync Worker

> **Note (2026-03-29):** SyncService has been merged into SyncTray. The sync engine now runs in-process inside the Avalonia tray app. The items below are historical — they were implemented in SyncService and then absorbed into SyncTray.

### DotNetCloud.Client.SyncService Project

**Background sync service (Windows Service / systemd unit)**

#### Project Setup

- ✓ Create `DotNetCloud.Client.SyncService` .NET Worker Service project
- ✓ Add to `DotNetCloud.sln`
- ✓ Configure Windows Service support (`AddWindowsService()`)
- ✓ Configure systemd support (`AddSystemd()`)

#### Multi-User Support

- ✓ Implement sync context management (one per OS-user + account pair)
- ✓ Run as system-level service (single process, multiple contexts)
- ✓ Data isolation: each context has own sync folder, state DB, auth token
- ✓ Linux: drop privileges per context (UID/GID of target OS user) — Unix socket peer credentials are resolved in `IpcServer`, then context-scoped operations execute under Linux privilege transition via `setresuid`/`setresgid` with deterministic `Privilege transition failed.` error semantics
- ✓ Windows: impersonate OS user for file system operations — IPC now captures and duplicates the named-pipe caller token, then executes context-scoped operations via `WindowsIdentity.RunImpersonated`

#### IPC Server

- ✓ Implement IPC server for SyncTray communication:
  - ✓ Named Pipe on Windows
  - ✓ Unix domain socket on Linux
- ✓ IPC protocol:
  - ✓ Identify caller by OS user identity — Windows named-pipe caller identity enforced via `GetImpersonationUserName`; Unix sockets deny identity-bound commands when caller identity is unavailable
  - ✓ Return only caller's sync contexts (no cross-user data)
  - ✓ Commands: list-contexts, add-account, remove-account, get-status, pause, resume, sync-now
  - ✓ Events: sync-progress, sync-complete, conflict-detected, error

#### Sync Orchestration

- ✓ Start sync engine per context on service start
- ✓ Schedule periodic full syncs
- ✓ Handle file system watcher events
- ✓ Rate-limit sync operations (avoid overwhelming server) — `sync-now` now returns a no-op payload (`started=false`, `reason="rate-limited"`) when called within cooldown
- ✓ Batch small changes before syncing (debounce) — implemented via semaphore + trailing pass coalescing in `SyncEngine.SyncAsync()`
- ✓ Graceful shutdown (complete in-progress transfers, save state)

#### Account Management

- ✓ Add account (receive OAuth2 tokens from SyncTray, create sync context)
- ✓ Remove account (stop sync, delete state DB, optionally delete local files)
- ✓ Support multiple accounts per OS user (e.g., personal + work server)

#### Error Handling & Recovery

- ✓ Retry failed operations with exponential backoff
- ✓ Handle network disconnection gracefully (queue changes, retry on reconnect)
- ✓ Handle server errors (5xx — retry; 4xx — log and skip)
- ✓ Handle disk full conditions (pause sync, notify user) — `SyncEngine` now detects disk-full IO failures (`0x80070070` + OS-specific ENOSPC text), pauses further sync attempts, and emits a `SyncState.Error`/`LastError` surfaced via existing SyncTray `sync-error` notifications
- ✓ Log all sync activity with structured logging

---

## Phase 1.16: Client.SyncTray — Avalonia Tray App

### DotNetCloud.Client.SyncTray Project

**Tray icon, sync status, and settings for desktop users**

#### Project Setup

- ✓ Create `DotNetCloud.Client.SyncTray` Avalonia project
- ✓ Add to `DotNetCloud.sln`
- ✓ Configure tray icon support (Windows + Linux)
- ✓ Configure single-instance enforcement

#### Tray Icon

- ✓ Display tray icon with sync status indicators:
  - ✓ Idle (synced, green check)
  - ✓ Syncing (animated spinner)
  - ✓ Paused (yellow pause icon)
  - ✓ Error (red exclamation)
  - ✓ Offline (gray disconnected)
- ✓ Show tooltip with sync summary (e.g., "3 files syncing, 2.5 GB free")

#### Tray Context Menu

- ✓ "Open sync folder" (opens file explorer at sync root)
- ✓ "Open sync service logs" (opens sync service log folder)
- ✓ "Open tray logs" (opens SyncTray log folder)
- ✓ "Open DotNetCloud in browser" (opens web UI)
- ✓ "Sync now" (trigger immediate sync)
- ✓ "Pause syncing" / "Resume syncing"
- ✓ "Settings..." (open settings window)
- ✓ "Quit"

#### Linux Desktop Integration

- ✓ Start-menu launcher entry (`~/.local/share/applications/dotnetcloud-sync-tray.desktop`) created/maintained at startup with cloud icon asset
- ✓ Desktop client bundle installers upgraded to SyncTray-only deployment after the SyncService merge; installer reruns now remove stale SyncService service/binary artifacts and avoid Linux self-copy failures during binary permission fixup

#### Settings Window

- ✓ Account management:
  - ✓ List connected accounts (server URL, user, status)
  - ✓ Add account button (launches OAuth2 flow in browser)
  - ✓ Remove account button
  - ✓ Switch default account
- ✓ Sync folder configuration:
  - ✓ Change sync root folder
  - ✓ Selective sync (folder tree with checkboxes)
- ✓ General settings:
  - ✓ Start on login (auto-start, Linux XDG autostart wired)
  - ✓ Full scan interval
  - ✓ Bandwidth limits (upload/download)
  - ✓ Notification preferences

#### Notifications

- ✓ Show Windows toast / Linux libnotify notifications:
  - ✓ Sync completed
  - ✓ Conflict detected (with "Resolve" action)
  - ✓ Error occurred (with details)
  - ✓ Quota warning (80%, 95%)

#### Regression Validation

- ✓ Run Phase 2.9 regression checklist pass (`dotnet test`: 2013 total, 0 failed)
- ✓ Run Phase 2.9 quick-reply regression pass (`dotnet test`: 71/71 SyncTray tests pass)

#### Release Hardening

- ✓ Accessibility pass for interactive chat UI controls (`title`/`aria-label` updates across `ChannelList`, `AnnouncementList`, `MessageList`, `DirectMessageView`)
- ✓ Empty-state copy improvements for channel, DM, announcement, and message views
- ✓ Error-state handling with `ErrorMessage` support in `ChannelList`, `MessageList`, and `AnnouncementList`
- ✓ Loading skeletons/states for `ChannelList` and `AnnouncementList`
- ✓ Settings UI confirms `IsMuteChatNotifications` is wired in `SettingsWindow` (`CheckBox` binding + tooltip)

#### Security Audit Remediation (2026-03-22)

- ✓ Remove hardcoded development server URL default from SyncTray settings (`SettingsViewModel._addAccountServerUrl` now defaults to empty)
- ✓ Restrict Linux/macOS Unix socket file mode to owner read/write only (`0600`) after bind in SyncService IPC server
- ✓ Block symlink materialization when resolved symlink target escapes the configured sync root
- ✓ Reject remote path resolution when resolved path escapes the configured sync root (prevents `../` traversal)
- ✓ Add/extend security regression tests for all four findings (SyncTray, SyncService, SyncEngine)

#### Security Audit Remediation — P0 batch (2026-10-25)

Plan: `docs/SECURITY_AUDIT_REMEDIATION_PLAN.md` (workstreams 1–3, 11 findings). Branch `fix/security-p0`.

**Workstream 1 — module transport identity**

- ✓ Per-module secret minted by `ProcessSupervisor` and validated by `AuthenticationInterceptor` (module id bound to a credential, not a header)
- ✓ `CallerContext` derived from the verified module identity; `caller-type` header ignored; `CallerType.System` unreachable from the module transport
- ✓ `ModuleCapabilityGrants` enforced per capability RPC via `CapabilityGrantInterceptor`; grants provisioned from module manifests
- ✓ Core→module gRPC channel authenticated with the same credential (`ModulePeerAuthenticationInterceptor` on all 15 hosts)
- ✓ Core-signed end-user assertion (ECDSA P-256) minted at the module HTTP proxy, adopted by module hosts, verified by the core (`caller-user-id` no longer read)
- ✓ Client-facing `FilesService` gRPC path split from module transport auth (bearer principal instead of module credential)

**Workstream 2 — credential state, revocation and scope**

- ✓ `IAccountCredentialInvalidator` revokes all OpenIddict tokens by subject and rolls the security stamp on disable/delete/password reset/password change
- ✓ Form login enforces the active-account predicate before any credential is accepted, with the generic invalid-credentials response
- ✓ Antiforgery tokens rendered in login/logout/MFA/change-password forms and validated by `RequireAntiforgeryToken`

**Workstream 3 — Files write path, quotas and committed secret**

- ✓ Chunked upload requires `ReadWrite` permission on the target file and parent folder, at initiation and completion
- ✓ Admin shared-folder group grants fail closed; `GetGroupsForUser` capability RPC added so grants resolve in the module host
- ✓ Chunk uploads bounded by `MaxChunkSizeBytes`; declared chunk manifest validated; completion recomputes size from stored bytes
- ✓ Email attachment storage keys validated (`^[0-9a-f]{64}$` + path containment) in every read/delete/size helper and at send time
- ✓ HLS playlist/segment route requires an owned-video entitlement lookup in both token and cookie branches
- ✓ TMDB API key removed from installer and CLI defaults, defaulted to empty; CI third-party key scan added
- ☐ Video controller regression test for the HLS entitlement check
- ☐ Operator action: rotate the exposed TMDB key at the provider

#### Security Hardening — Third-Party Module Sandbox A0 (2026-11-06)

Plan: `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md` (phase A0). Branch `feature/third-party-modules`.

- ✓ All 15 `CoreCapabilities` RPCs mapped to capabilities (`LogAudit`, `SubmitSearchIndex`, `GetGroupsForUser` previously unenforced); `BroadcastRealtimeEvent` re-tiered from Public to `IRealtimeBroadcaster`
- ✓ Shared `CapabilityCatalog` replaces the dead `CapabilityValidator`; unknown capabilities fail closed
- ✓ `GetCurrentUser` returns the verified caller context; `SubmitSearchIndex` uses the authenticated module id
- ✓ `minCoreVersion` enforced at module start; all in-repo manifests corrected to `0.7.0`
- ✓ Supervisor module-path containment uses `Path.GetFullPath` + `Path.GetRelativePath` (sibling-prefix bypass closed)
- ✓ gRPC detailed errors limited to Development
- ✓ Module transport documentation truth-passed (`CROSS_MODULE_TRUST.md`, `SECURITY_MODEL.md`, `ARCHITECTURE.md`, `MODULE_DEVELOPMENT.md`); remaining files recorded for Track D in the plan
- ✓ Regression tests: capability mapping completeness, capability tiers, `minCoreVersion`, path containment, verified `GetCurrentUser`, search-index attribution
- ✓ Phase A1 — isolation foundation (complete 2026-11-12)
  - ✓ Manifest v2 model + strict validation; `schemaProvider` removed
  - ✓ Sandbox entities (`ModuleDataStore`, `ModuleSetting`, `ModuleQuota`, `UserErasureRequest`, `ModuleUserErasure`) + `InstalledModule` extension + PostgreSQL and SQL Server migrations
  - ✓ Module registry upsert (version, required flag, trust tier, data-store mode, sandbox state)
  - ✓ Trust-tier gated manifest grants (store-tier modules are never auto-granted)
  - ✓ Settings plane: `IModuleSettingsStore`/`ModuleSettingsStore`, working `GetSetting`/`SetSetting` namespaced by the authenticated module, `IModuleSettings` gRPC client
  - ✓ Provisioning service: PostgreSQL role/schema and SQL Server contained user/schema, prerequisite detection with remediation, idempotent ensure, rotation, drop, DataProtection-encrypted connection strings
  - ✓ Supervisor env split + per-module `{config,data,run}` directories + sanitized `module.json`; legacy v1 modules gated by `ProcessSupervisor:AllowLegacyAccess`
  - ✓ Example host binds `DOTNETCLOUD_GRPC_ENDPOINT`, uses a private DataProtection ring and reads the sandbox connection string / module settings client
  - ✓ Setup/restore create the PostgreSQL app role with `CREATEROLE`
  - ✓ Setup wizard reports module data-store prerequisites after migrations with the exact remediation statement (actual role/database name), before any module can be held in `SandboxStatus = Error`
  - ✓ Live provisioning/adoption integration tests on PostgreSQL and SQL Server (own-schema DDL allowed, sibling/core schema denied, adoption ownership incl. `__EFMigrationsHistory`, destroy, prerequisites)
  - ✓ Launch-environment split extracted to `ModuleLaunchEnvironment` with unit tests (sandbox vs legacy directories, connection-string presence, override refusal)
  - ✓ Admin/CLI `datastore` commands (status/provision/rotate/destroy, credential reset) and admin API (`GET/POST/DELETE admin/modules/{id}/datastore*`)
  - ✓ Resource quotas (F10): policy + resolver, admin `GET/PUT modules/{id}/quota`, cgroup memory/cpu/pids, PG `CONNECTION LIMIT` + pool size, identity-keyed request/event/notification/audit limiters, and measured DB/data-dir usage with `QuotaExceeded` suspension + start refusal
  - ✓ Storage namespacing (F5): `IStorageProvider` namespaced contract + `ModuleStorageNamespace` (module/user segment from verified identity, traversal/rooted/encoding rejection, containment re-check, 30 tests)
  - ✓ Adoption/legacy-override service (§9): preflight report, in-place schema/object ownership transfer incl. `__EFMigrationsHistory`, startup migration service ordered before the supervisor, bundled-only audited `LegacyOverride`, `datastore preflight` CLI
  - ✓ Manifest-authoritative schema mode (the A1 tail): `DbContextSchemaProvider.ModuleDbContextTypes` now only registers which DbContexts this process owns; `IsCoreManaged` = required module, or no manifest-declared data store (`IModuleDataStoreModeSource` → `ModuleManifestRegistry.GetDataStoreMode`, `null` for v1). A v2 `dataStore: "isolated"` module is skipped by the core pass, so the two migrators cannot race; a `none` module is skipped too. Converted modules have already left the table with their `.Data` references. Tests: `DbContextSchemaProviderSchemaModeTests` (7) + 4 registry cases
- ✓ Phase A2 — module API v1 (complete)
  - ✓ D2 transport-identity rename: `dnc-module-id` / `dnc-module-token` / `dnc-user-assertion` headers and `DOTNETCLOUD_MODULE_TOKEN` env var, cut over in one release (single source: `ModuleIdentityMetadata`); credential-store/supervisor terminology moved from secret to token; `CROSS_MODULE_TRUST.md`/`SECURITY_MODEL.md` updated
  - ✓ Drift guard: producer↔consumer tests prove `ModuleIdentityMetadata.Create` output is accepted by `AuthenticationInterceptor` and `ModulePeerAuthenticationInterceptor`
  - ✓ `module_api.proto` (`dotnetcloud.moduleapi.v1`, 17 RPCs) with identity-free requests (reserved caller slot, no `module_id`, empty `user_id` = acting user) and descriptor-level contract tests
  - ✓ Legacy `module_capabilities` mapped onto `module_api` via `ModuleApiV1Service` (delegates to the legacy handlers; minimal profile without email; `ReportHealth` registry)
  - ✓ `ModuleAccessEvaluator` + shared public `CapabilityCatalog` in `DotNetCloud.Core`: fully-qualified RPC mapping for both services, explicit self-service allow-list, fail-closed on unmapped module RPCs, 60 s grant cache invalidated on admin grant/revoke, `ModuleCapabilityDenied` audit on denials; `ModuleAccessInterceptor` replaces `CapabilityGrantInterceptor`
  - ✓ Capability denials carry one code everywhere: the gRPC status detail (`[CAP_NOT_GRANTED] …`) and the `error-code` trailer both use `ErrorCodes.CapabilityNotGranted`, and the REST mapping (`GlobalExceptionHandlerMiddleware`) uses the same constant; drift guards in `ModuleAccessInterceptorTests` (every denial reason) and `GlobalExceptionHandlerMiddlewareTests`
  - ✓ Credential lifecycle (D1): `ModuleCredentialStore` issue/`Rotate`/`Revoke` plus a non-secret `ModuleCredentialStatus` (hint + issued/rotated/revoked timestamps), no table and no token in logs
  - ✓ Authorization invariants F4/F5/F6/F7/F15 (+ auth-failure audit, manifest-validated events, introspection audience)
  - ✓ Audience-bound `dnc-user-assertion`, event & audit authenticity, internal REST facade `/internal/moduleapi/v1/*`
  - ✓ `DotNetCloud.Modules.Sdk` + Example module on the SDK
- ✓ Phase A3 — user consent (hybrid authorization)
  - ✓ Scope catalog in `DotNetCloud.Core` (`ModuleScopes` + `ModuleCapabilityScopes`) replacing the duplicated client-seeder literals
  - ✓ Consent UI on `/connect/authorize` → `/connect/consent` (core chrome) with POST-only, anti-forgery-protected, non-frameable decision endpoints (F9); D3 first-party clients switched to `ConsentTypes.Implicit`
  - ✓ `ModuleUserConsent` entity (both-provider migrations) + `IModuleConsentService` with expiry, cache invalidation and bulk revocation
  - ✓ Consent enforcement: `MODULE_CONSENT_REQUIRED` + `consent-scopes` on user-scoped directory RPCs; email withheld without `profile` consent; notification recipients filtered by `notifications:send`
  - ✓ Module OIDC clients (`dnc-module-<short>`, public PKCE, explicit) registered and reconciled
  - ✓ F18 manifest validation (unknown scopes, identity scopes as consent, capability → scope completeness) in core and SDK
  - ✓ User-erasure propagation (F12): `EraseUserData` RPC + handler seam, 72-hour retrying orchestrator, consent-row deletion, audited admin override, Files handler
  - ✓ `CheckUserConsent` / `GetGrantedScopes` implemented; `TokenIntrospectionServiceImpl` scopes filtered to declared ∩ consented
  - ✓ `/connected-apps` page + admin consent overview with revoke-on-behalf
  - ✓ `docs/modules/MODULE_SECURITY.md`: permission mapping table, enforcement rules, consent flow, shared/team-data decision
- ✓ Phase A4 — transport hardening (per-module sockets)
  - ✓ Removed both forced `PreferTcpTransport = true` assignments; the option now defaults to `false` and a regression test proves `false` is honoured
  - ✓ `ModuleTransportOptions` (`Modules:Transport` = `Auto`/`Sockets`/`Tcp`, socket-directory override, pipe prefix) + `ModuleTransportSelection` resolving the transport exactly once
  - ✓ `ModuleEndpoint` (parse/format for `unix://`, `net.pipe://`, `http://`) replacing every `Replace("unix://","http://")` string hack
  - ✓ `ModuleEndpointAllocator`: `<dataDir>/modules/<id>/run/module.sock`, named pipe `dotnetcloud-<id>`, TCP port probing; single authority shared with `ModuleEndpointProvider` (the duplicate allocator is gone)
  - ✓ `ModuleRuntimeArtifacts`: `0700` runtime directory, `0600` socket file after bind, stale socket removed before spawn and after stop/crash, too-long path → TCP fallback
  - ✓ Host binding helper `ModuleGrpcEndpointBinding` (`ListenUnixSocket`/`ListenNamedPipe`/loopback TCP, HTTP/2) adopted by all 14 module hosts + the extraction host; no loopback listener when a socket is assigned
  - ✓ `GrpcChannelManager` and the YARP REST proxy dial sockets/pipes through `SocketsHttpHandler.ConnectCallback`; `ModuleHttpInvokerCache` gives each socket module its own invoker
  - ✓ `ModulePeerAuthenticationInterceptor` retained on every transport (transport-agnostic, fails closed without the supervisor-issued credential)
  - ✓ Tests: endpoint parsing/formatting, transport-selection matrix, allocator layout + fallback, socket permissions/cleanup, live gRPC over Unix socket, credential rejection over socket, TCP fallback round-trip
  - ✓ `docs/modules/MODULE_SECURITY.md` §9: transport matrix, `Modules:Transport` reference, what the transport does/does not protect, Docker/deployment guidance
- ✓ Phase A5 — iframe UI plane
  - ✓ `ModuleAppRegistrationHostedService` reads `ui.type = "iframe"` from enabled, non-required v2 manifests and registers a `ModuleAppDescriptor` + nav items; required modules keep the static Blazor path
  - ✓ Emoji nav literals replaced with Material icon names (`ModuleIconProvider` is the single mapping point) and `NavMenu` renders `<MaterialIcon>`
  - ✓ `/apps/{moduleId}/{**catch-all}` proxy: auth-only (401), 503 when stopped, 404 without a declared UI, per-module UI rate limit (429), `Set-Cookie`/`Server`/`X-Powered-By` stripping, `frame-ancestors 'self'` + `nosniff` + `no-referrer`, `no-store` for HTML, 32 MiB response cap, `dnc-user-assertion` with the module audience
  - ✓ `dncmoduleid` route constraint keeps `/apps/files`, `/apps/chat`, … out of the proxy
  - ✓ `ModuleAppHost` (sandboxed iframe, no `allow-same-origin`), `ModuleAppPage` shell route at `/modules/{moduleId}`, loading/stopped/failed states, theme + locale propagation, core-rendered consent banner
  - ✓ Widget plane first pass: nullable `WidgetDescriptor.ComponentType`, `RegisterIframeWidget`, `ModuleWidgetFrame` with the height contract
  - ✓ SDK `dncModuleBridge.js` (identity-bound parent validation, direction-scoped allow-list, notify rate limit) + C#↔JS protocol drift test
  - ✓ `ModuleAppProtocol`/`ModuleAppUrls` shared contract (message types, URL shapes, entry-path and external-URL validation)
  - ✓ Core CSP gained `frame-src 'self'`
  - ✓ Incidental fix: `ModuleUserConsent` had two cascading FKs from `Users` (SQL Server multiple-cascade-path); `GrantedByUserId` is now a plain indexed audit column and both migrations were regenerated
- ✓ Phase A6 — lifecycle, ops, audit
  - ✓ `ModuleDetail.razor` sections: trust tier, publisher, sandbox status, data-store state + provision/rotate/destroy, launch credential + rotate/revoke, quota editor with effective values, outstanding erasure rows, uninstall panel (keep-vs-destroy, remove-files)
  - ✓ `ModuleList.razor` trust/sandbox columns; new `/admin/erasure` queue page (force-complete) + admin nav entry
  - ✓ Admin API: `POST modules/{id}/uninstall`, `GET modules/{id}/credential`, `POST modules/{id}/credential/rotate|revoke`, `GET datastores/orphaned`
  - ✓ Uninstall flow: stop → revoke credential → destroy or orphan the data store → cascade consents/quotas/settings → remove binaries (containment-checked) → delete installation; a failed drop aborts and keeps the installation
  - ✓ `ModuleDataStore` FK removed so a kept store can outlive the module (`AddModuleDataStoreOrphanSupport`, PostgreSQL + SQL Server); `Orphaned` rows listed for cleanup
  - ✓ `AuditAction`: `ModuleInstalled`, `ModuleUpdated`, `ModuleUninstalled`, `ModuleCredentialRotated`, `ModuleDataStoreProvisioned|Destroyed|Error`, `ModuleRateLimited`, `ModulePackageVerificationFailed`, `ModuleLegacyAccessUsed` — wired on the admin/CLI paths and the rate limiter
  - ✓ `AuditTextSanitizer` strips control characters/newlines and caps module-supplied fields (F14); first rate-limit rejection per window is audited
  - ✓ `ProcessSupervisorOptions.UnhealthyThreshold` honoured (consecutive failures → force-kill → restart policy); `Disabled` modules skipped at startup; `Disabled`/`Enabled`/`RestartPending` reconciled every 30 s
  - ✓ `/health/ready` module rows report `sandboxStatus`, `trustTier`, `dataStoreMode`
  - ✓ Backup/restore tests prove `<dataDir>/modules/*/data` + the DataProtection key ring are archived and restored; credential-reset recovery documented
  - ✓ CLI: manifest-backed `module install`, `module uninstall --destroy-data|--keep-files`, `module restart` via `RestartPending`, `start|stop` applied by the supervisor
  - ✓ Tests: uninstall matrix (keep/destroy/rollback/files), credential rotate/revoke, orphan list, audit sanitizer, backup+restore round-trip, health-failure counter, CLI option structure
- ✓ Phase B1 — package format & tooling
  - ✓ `docs/modules/MODULE_PACKAGING.md`: layout, determinism rules, signing scheme, verification pipeline, hardening limits, local feed, tool reference, authoring checklist
  - ✓ `src/Tools/DotNetCloud.ModulePackaging` (`dotnetcloud-pack`) with `pack`, `verify`, `inspect`, `keygen` and `feed list|verify`; added to `DotNetCloud.sln` + `DotNetCloud.CI.slnf`
  - ✓ Detached `<package>.sig` over `SHA-256(package)` (F8): the archive never signs its own bytes, the file name is bound, non-Ed25519 algorithms and untrusted key ids are rejected
  - ✓ Ed25519 via BouncyCastle.Cryptography 2.7.0 (pinned centrally); key formats documented
  - ✓ Deterministic zip (sorted ordinal entries, fixed 1980-01-01 timestamps, no directory entries) proven byte-identical by test
  - ✓ Archive hardening (F13): absolute paths, traversal, backslashes, control chars, ADS, trailing dot/space, reserved device names, duplicates, case collisions, symlinks, path/size caps, 200:1 zip-bomb ratio; extraction re-checks containment
  - ✓ Manifest validation reuses the core `ModuleManifestLoader` (strict v2, `minCoreVersion`, data-store/UI rules); v1 accepted with a `MANIFEST_LEGACY_V1` warning until Track C
  - ✓ Local feed (`index.json` + packages) with containment checks and inline-signature fallback
  - ✓ Single manifest source: duplicate RCL `manifest.json` copies (Bookmarks, Email, Tracks) and their `Content Remove` blocks deleted
  - ✓ CI `module-package` job packs/signs/verifies the Example module and uploads `example-module-package` (`.dncpkg` + `.sig` + `index.json`)
  - ✓ 52 packaging tests: determinism, signature/hash/tamper, untrusted keys, manifest failures, hostile archives, extraction, feed
- ✓ Phase B2 — store repository (`DotNetCloud.ModuleStore`, separate repo)
  - ✓ Repo scaffold: `packages/`, `index/`, `tools/` (`dotnetcloud-store`), `schemas/`, `policy/`, `site/`, `docs/`, `scripts/`, workflows, solution + central pins
  - ✓ `build` / `validate` / `verify-index` / `yank` / `publishers add|list` / `keygen`
  - ✓ Catalogue `index/v1/index.json` + per-package documents, **detached** `index.json.sig` over the index digest (inline signature superseded per F8)
  - ✓ Append-only publication enforced as a build failure; `publishedAt` inherited so rebuilds are byte-identical
  - ✓ Publisher registry `publishers.json` (public keys only, duplicate/format checks) and `yanked.json` (deprecation/security + reasons)
  - ✓ JSON Schema for the catalogue, package documents and registry; validated with a private schema registry per run
  - ✓ Validation workflow: secret scan, build, tooling tests, store validation, append-only check, vulnerable-dependency scan, SPDX SBOM
  - ✓ `build-index` workflow: signs with `STORE_SIGNING_KEY` (runner temp, `umask 077`, deleted), commits the signed catalogue
  - ✓ Policy set: `STORE_POLICY.md`, `REVIEW_CHECKLIST.md`, `PUBLISHER_AGREEMENT.md`, `REVOCATION_RUNBOOK.md`, `docs/SUBMISSION.md`, PR template
  - ✓ Static store frontend (browse/search, package detail, publisher page) reusing the website's visual language; no npm, `textContent`-only rendering, URL scheme checks
  - ✓ 20 tooling tests; local end-to-end pack → build → verify → yank → verify passes
- ✓ **Repository split — `DotNetCloud-ModuleStore` (2026-11-18)**
  - ✓ Old store repository content (site, tools, tests, schemas, policy, docs, workflows, catalogue) imported into the new `DotNetCloud-ModuleStore` repository; the GitHub `DotNetCloud.ModuleStore` repository is abandoned
  - ✓ Optional first-party modules moved **out of this repository** into it: Example, Bookmarks, Email, AI, Photos, Tracks (43 projects + 6 test projects + the Tracks schema-migration integration test)
  - ✓ Required modules and Music/Video stay here (`RequiredModules.cs`), so the platform still ships and versions them; the store's `validate`/`build` now reject a package for a required module (`StorePolicy.RequiredModuleIds`, `policy/STORE_POLICY.md` §1.1)
  - ✓ Module SDK feed: `scripts/pack-module-sdk.ps1` packs `DotNetCloud.Core`, `.Core.Data`, `.Core.Grpc`, `.Modules.Sdk`, `.Modules.Sdk.Web` (now packable) and `.UI.Shared`; the store repository pins the version in `DotNetCloudSdkVersion`
  - ✓ SDK distribution (2026-12-12): `DotNetCloud.Modules.Sdk` is published to **GitHub Packages** from `release.yml` after tests pass, using the workflow's `GITHUB_TOKEN` (`packages: write`) — no NuGet.org API key — with a matching `sdk-v<version>` tag; the install-adjacent `sdk-feed` remains the offline/version-locked path
  - ✓ `scripts/sync-sdk-feed.ps1` resolves the contract from `-From`, `DOTNETCLOUD_SDK_FEED`, an installed platform's `sdk-feed`, or GitHub Packages (`GITHUB_TOKEN` with `read:packages`), and its failure message names the next command
  - ✓ SDK on nuget.org (2026-12-27): `release.yml` publishes `DotNetCloud.Modules.Sdk` to **nuget.org** via Trusted Publishing (`NuGet/login@v1`, OIDC `id-token: write`, `NUGET_USER` secret, policy `dotnetcloud-release`) after tests pass, alongside the GitHub Packages mirror; SDK README, module docs, template and comments updated
  - ✓ First live nuget.org publish (2026-12-27): `DotNetCloud.Modules.Sdk` 0.8.8 listed on nuget.org from the `v0.8.8` Release run (`52188482011`, success); anonymous restore verified; `sdk-v0.8.8` tag created
  - ☐ `DotNetCloud.*` ID prefix reservation — request emailed to `account@nuget.org` (2026-12-27), awaiting reply
  - ✓ `scripts/pack-module-sdk.ps1` defaults to `.sdk-feed`, accepts `-RepoRoot` (pack a released tag with the current script) and scopes `NuGetAudit=false` to pack only, so a tag stays packable after a post-release advisory
  - ✓ Version guidance: **0.7.6** is the minimum for `ITeamDirectory`, `IDncModuleApi.DeleteFileAsync`/`CreateFolderAsync` and `IFileWriter.DeleteAsync`/`CreateFolderAsync`; 0.8.0+ is recommended for the 10.0.16 dependency security fixes
  - ✓ Removed the obsolete NuGet audit suppressions (AngleSharp 1.8.5 and NPOI 2.8.1 no longer need them); `DotNetCloud.CI.slnf` and `DotNetCloud.Modules.slnf` restore with auditing on
  - ✓ The SDK packages carry the iframe bridge scripts as `contentFiles`, so the moved browser-side projects link them from the package instead of a path into this checkout
  - ✓ Cross-module event contracts (`MessageSentEvent`, `ChannelCreatedEvent`, `ChannelDeletedEvent`, `FileDeletedEvent`) moved into `DotNetCloud.Core.Events`; Tracks no longer references the Chat/Files assemblies
  - ✓ Core.Server keeps client-only copies of the five module service contracts it calls (`Protos/<module>_service.proto`); CLI no longer registers the moved modules' DbContexts; Integration.Tests lost the moved Tracks schema test
  - ✓ Store now owns its module tests: shipped-manifest guards (v2, isolated, erasure, minimal capabilities, known consent scopes) and the widget-bridge path guard, replacing the six `Shipped*ModuleManifestTests` that left this repository
  - ✓ Verified: `DotNetCloud.CI.slnf` builds 0 warnings / 0 errors; store solution builds 0 warnings / 0 errors and its 867 tests pass
- ✓ **Packer moved to the store repository (option C — remove the dependency first)**
  - ✓ `ModuleManifestLoader` + `ModuleCompatibility` moved from `Core.Server/ModuleLoading` into `DotNetCloud.Core` (namespace retained for call-site compatibility, types made public) so a consumer outside this repository can validate a manifest with the server's own code
  - ✓ `ModuleDataStoreMode` moved into `DotNetCloud.Core` (a manifest field; `Core` cannot reference `Core.Data`), namespace retained
  - ✓ New **`DotNetCloud.Core.Packaging`** library: format, archive hardening, Ed25519 signing and the verification pipeline split out of `Core.Server` (no EF, no ASP.NET); the installer stays in `Core.Server`
  - ✓ `tools/DotNetCloud.ModulePackaging` + its 52 tests now live in `DotNetCloud-ModuleStore`, referencing `DotNetCloud.Core`/`Core.Packaging` **as packages**; removed from `DotNetCloud.sln`/`CI.slnf`
  - ✓ `scripts/pack-module-sdk.ps1` packs the new `DotNetCloud.Core.Packaging` too, and the store's `scripts/pack-module.ps1` runs the in-repo packer (no platform checkout)
  - ✓ Verified: packer builds in both repos, its 52 tests pass against the packaged contracts, and the 175 manifest/packaging tests in `Core.Server.Tests` stay green
- ✓ **Shared deploy helper; store site deploy moved to the store repository**
  - ✓ `scripts/lib/SiteDeployment.psm1`: the release/`current` junction swap, robocopy, retention, rollback and smoke-check machinery extracted from `deploy-sites.ps1` into one module (`Invoke-SiteDeployment -Definitions <map>`)
  - ✓ `scripts/deploy-sites.ps1` now describes only `www.dotnetcloud.net` (its content, `deploy/sites/www/web.config`, smoke paths, redirects)
  - ✓ `DotNetCloud-ModuleStore` owns `deploy/web.config` + `scripts/deploy-site.ps1` for `modules.dotnetcloud.net`, importing the shared module from a sibling checkout (`-DotNetCloudRoot`)
  - ✓ Verified: both scripts parse, `-ListReleases` runs, and the store site dry-run composes a release from `site/`, `index/`, `packages/`, `publishers.json`, `yanked.json` + its own `web.config`
  - ✓ Unified the detached-signature field on `file` across the packer (B1) and the store
- ✓ Phase B3 — core package installer + remote store client (decision D6)
  - ✓ Packaging primitives moved into `DotNetCloud.Core.Server/Packaging` (BouncyCastle on the server) so the installer and the packer share one verifier without a project cycle
  - ✓ `IModuleStoreService` + `LocalModuleFeedStoreService` (local feed `index.json`, containment-checked resolution, `yanked.json`)
  - ✓ `RemoteModuleIndexStoreService`: signed index fetch (signature verified against pinned keys), 1 h disk cache with stale/offline fallback, mirrors, `generatedAt` replay protection (`AllowIndexRollback` escape hatch), origin-restricted downloads, size-capped streaming download, package cache, signature written from the signed entry
  - ✓ `ModuleStoreServiceFactory` selects the source from `Modules:Store:IndexUrl` (server DI and CLI)
  - ✓ Admin-editable store URL (2026-11-14): **Admin → Settings → Module store** writes `dotnetcloud.core`/`ModuleStoreIndexUrl`; `ModuleStoreSettingsProvider` layers it over `Modules:Store:IndexUrl` (30 s cache, invalid values ignored) and `ConfiguredModuleStoreService` re-resolves the source per operation, so a saved URL applies to the admin store page and `module install --from-store` **without a restart**. The disk index cache is tied to the source URL (a changed URL is not served the previous store's catalogue). Trust keys stay configuration-only. 10 new tests (`ModuleStoreSettingsProviderTests` + the cache-source guard)
  - ✓ `ModulePackageInstaller` state machine: verify → review → acknowledge → provision → stage → swap → record → start → health-check → rollback; `install-receipt.json` written per installed module
  - ✓ Verification hardening on every install path: pinned trusted key ids with revocation, SHA-256 + Ed25519 re-verification, archive safety, staged-manifest identity check, `manifest.id` = install directory name
  - ✓ Rollback: the replaced version is retained under `modules/.previous/<id>/<version>`, `module rollback` swaps it back, and a withdrawn (yanked) version is refused (F16); `.staging`/`.previous` are skipped by discovery
  - ✓ Isolated data store provisioned before the swap; a provisioning failure leaves the previous install untouched; a failed health check restores the previous binaries and record (first-install failures remove both)
  - ✓ CLI: `module install --file|--from-feed|--from-store [--version] [--allow-unverified] [--yes]`, `module verify`, `module info`, `module rollback`; the disk-only registration path is kept for bundled deployments
  - ✓ Admin API: `GET modules/store`, `POST modules/store/{id}/inspect`, `POST modules/store/{id}/install` (JSON + reviewed hash + acknowledgements), `POST modules/install/inspect`, `POST modules/install` (multipart + reviewed hash + capability/scope acknowledgements), `POST modules/{id}/rollback`
  - ✓ Admin UI `/admin/store` (upload → review → approve → install) with an explicit unverified acknowledgement; the configured source is shown as **one row per module** (latest published version, with an **Other versions** button that expands the remaining listed versions) and each version keeps its **Review** action; nav entry added
  - ✓ Config `Modules:Store` — `LocalFeedPath`, `IndexUrl`, `Mirrors`, `CachePath`, `IndexCacheTtl`, `DownloadTimeout`, `DownloadBaseUrl`, `DownloadOrigins`, `AllowIndexRollback`, `TrustedKeys`, `RevokedKeyIds`, `AllowUnverified` (default false), `HealthCheckTimeout`, `KeepPreviousVersion`
  - ✓ Store-signed **publisher registry** (2026-12-06): `publishers.json` + `publishers.json.sig` fetched beside the index, verified against the pinned store keys (signature `file` must be `publishers.json`), replay-checked, cached with the index and **fail-closed** (no registry → pinned keys only). `Modules:Store:TrustStoreApprovedKeys` (default **true**) trusts keys the registry approves, so an instance an operator does not control installs third-party modules without a local pin; `Modules:Store:PublishersUrl` overrides the location. Store revocation (`revokedKeys` / key `revokedAt`) is a blocking `SIGNATURE_KEY_REVOKED` issue that `--allow-unverified` cannot bypass and that wins over a local pin; key validity windows are enforced even for pinned keys (`SIGNATURE_KEY_OUTSIDE_VALIDITY`); the tier follows the registry's publisher flags when there is no catalogue entry.
  - ✓ CLI interrogation: `dotnetcloud module trust-check <key-id>` (APPROVED / REVOKED / NOT APPROVED, publisher standing, validity window, key fingerprint, local-pin status) and `module trust-list`; the review DTO carries `TrustSource` (`pinned` / `store-approved` / `none`) and `/admin/store` labels store-approved signatures.
  - ✓ Tests: registry parse/signature/tamper/duplicate-key/invalid-key, revocation, validity window and fingerprint; installer store-approval, kill-switch, fail-closed and revoked-key refusal (47 packaging tests green)
  - ✓ Store side (`DotNetCloud-ModuleStore`): `publishers.json` + `.sig` published, `revokedKeys` honoured; 2026-12-08 adds mandatory `verified` for keyed publishers, append-only key tombstones, two-person key approval and DB-driven registry publication
  - ✓ Signing-key trust-chain remediation (2026-12-08, `docs/security/SIGNING_KEY_TRUST_CHAIN_REMEDIATION_PLAN.md`): cache holds the signed byte pairs and re-verifies on read (S-1); a verified registry signed by a different pinned key can revoke the index key, including on refresh and cache read (S-2); `MinCatalogueGeneratedAt` + `MaxRegistryStaleAge` bound replay and stale store approval (S-4); publisher identity is bound to the verifying key (S-3); `index.json`/`publishers.json` signature `file` and `official ⇒ verified` are enforced (S-5/S-6); pins are validated at startup (S-10); rollback re-verifies the retained package and restore re-verifies store modules before they start (S-14/S-15); a scheduled job verifies the published catalogue with the client verifiers (WS-J)
  - ✓ Trust-chain remediation rolled out (2026-12-08): store `main` merged #10–#15 and the host runs release `20261208-155100`; the served `publishers.json` (`3f3135a5…`, `generatedAt 15:51:32Z`) verifies with `store-2027`, the client's live compatibility test passes against it, and the production client (`8209ce95`, v0.7.6) verified the catalogue for all installed store modules. Live testing added: byte-exact catalogue `.gitattributes` (#11), republish `NullReferenceException` (#12), stalled-publication visibility and retry (#13), retry-replay + `generatedAt` monotonicity (#14), deploy registry/signature guard (#15)
  - ☐ Core self-update chain (`GitHubUpdateService`/updater) — the one WS-K item left; needs its own review
  - ✓ Store cache default fixed for hardened installs (2026-12-01): an unset `Modules:Store:CachePath` now resolves to `{DOTNETCLOUD_DATA_DIR}/store-cache` (the application directory is read-only under `ProtectSystem=strict`, which made **Review** fail for every module with an unhandled 500), the CLI seeds `DOTNETCLOUD_DATA_DIR` so it resolves the same directory, an unwritable cache root now surfaces as `STORE_PACKAGE_UNAVAILABLE` with the `Modules:Store:CachePath` hint, and `/admin/store` shows the server's message instead of a generic failure; 2 new tests (`ResolveAsync_NoCachePathConfigured_UsesDataDirectory`, `ResolveAsync_CachePathIsAFile_ThrowsActionableError`)
  - ✓ Audit: `ModuleInstalled`/`ModuleUpdated` on install and rollback, `ModulePackageVerificationFailed` on rejected and unverified installs
  - ✓ Tests: 55 packaging/installer/store tests (review, trust gates, acknowledgements, hash binding, hostile archive, RID fallback selection, upgrade/rollback retention, health-failure rollback, data-store failure, remote index signature/cache/replay/mirror/download paths) + CLI command-structure coverage
  - ✓ Live end-to-end verification against `https://modules.dotnetcloud.net` (2026-11-08): `module install dotnetcloud.example --from-store --version 1.0.0` verified the index signature, the 31,376,184-byte package hash and the `dotnetcloud-official-2026` package signature, provisioned the isolated schema/principal and started the module (gRPC health 200); `module list` shows it as the only `Trust = Store` row
  - ✓ RID fallback fixed (found by that run): a portable `files/linux-x64` package now installs on a distro host (`ubuntu.24.04-x64`) via OS-family + architecture matching; 8 unit tests
- 🔄 Phase B4 — websites (`www` + `modules`) on **self-hosted IIS (`portal6`)** — **both sites live on the release/`current` layout (2026-11-08)**: `DotNetCloud-Website` and `DotNetCloud-Modules` point at `<root>\current` junctions (`releases\20261108-081731`); Cloudflare Pages dropped (no Cloudflare account); TLS renewal is automated by Certify The Web. Remaining: the pre-launch gate choice; CI deploys deferred until chosen
  - ✓ **Pre-launch gate decision (2026-11-09): no gate.** The store stays public — review + `store-2026` index signature + publisher signature/trust tier are the controls; an IIS IP/Domain Restrictions allow-list remains the one-config fallback. CI deploys still deferred (needs a deployment credential on the host)
  - ✓ `modules.dotnetcloud.net` is live on `portal6` (IIS 10, Let's Encrypt, `C:\inetpub\Apps\DotNetCloud-Modules`): store frontend, signed catalogue, `.dncpkg`/`.sig` served as `application/octet-stream`
  - ✓ The live catalogue is consumed by a real server end-to-end (index → signature → download → hash → package signature → provision → start), 2026-11-08
  - ✓ `deploy/sites/www/web.config` + `deploy/sites/modules/web.config` — default document, compression, cache policy (no-cache root, 60 s catalogue, 30 d icons, 365 d packages), MIME maps for `.dncpkg`/`.sig`/`.json`/webp/woff/woff2/svg, `http`→`https` and apex→`www` 301s, security headers
  - ✓ `scripts/deploy-sites.ps1` — `-Site www|modules|all`, configurable sources, `releases/<yyyyMMdd-HHmmss>/` + `current` junction swap, `robocopy /MIR`, `-Rollback`/`-RollbackTo`, `-ListReleases`, `-WhatIf`, `-Verify`/`-VerifyOnly`, `-KeepReleases`, non-zero exit on failure
  - ✓ `docs/admin/SITES.md` — IIS site/app-pool/host-header creation, MIME maps, rewrite rules, Certify The Web renewal, deploy + rollback procedure, post-deploy smoke list, troubleshooting
  - ✓ Smoke checks (2026-11-08, from an external host): every page 200 (incl. `modules.html`, `package.html`, `publisher.html`), catalogue + `.sig` + `publishers.json` + `yanked.json` 200, package probe `application/octet-stream` with the published SHA-256, `http`→`https` 301 on both sites, apex→`www` 301, cache policy per path (`no-cache` / 60 s / 30 d / 365 d), gzip on HTML
  - ✓ URL Rewrite module installed (winget-published MSI, SHA-256 verified, `msiexec /qn` exit 0) — it had never been on the host, and deploying the rules without it made **every** request 500 for ~2 min (see plan finding 13)
  - ✓ Both IIS physical paths moved to `<root>\current`; deploy is now `scripts/deploy-sites.ps1 -Site all` (verified end-to-end from the operator side over WinRM)
  - ✓ `www` store page: `DotNetCloud-WebSite/modules.html` (isolation model, trust tiers, config/install/verify/rollback commands, what is published today, yanked-version note) + **Modules** nav entry and **Module Store** footer link on all six pages; verified locally in light and dark mode, and live
  - ✓ Docs/link updates: `README.md` website line names both sites; `.github/copilot-instructions.md` "Domain Information" rewritten for the two live sites (instruction-file diff pending explicit user approval)
  - ✓ Automated certificate renewal — handled by **Certify The Web** (`Certify Management Agent` service, owns `dotnetcloud.net`/`modules.dotnetcloud.net`/`llabmik.net`/`messagebase.net`), validating through its own HTTP challenge listener; current pair expires 2027-02-05. Note recorded that a webroot-based challenge would fail here (extensionless files are not served, `404.17`), so do not add a second ACME client or switch to webroot validation without testing
  - ✓ First-party module packages published to the live store (2026-11-09): `dotnetcloud.ai` 2.0.0 and `dotnetcloud.bookmarks` 1.2.0 added alongside `dotnetcloud.email` 1.2.0 and `dotnetcloud.example` 1.0.0–1.0.2 (`trustTier: official`) — catalogue rebuilt and signed (`store-2026`), `validate` 6 packages OK, `verify-index` clean; site root + `current` junctions updated (index last), served `index.json`/`.sig` byte-identical to the verified local files, and both packages downloaded from the public URL pass `dotnetcloud module verify` ("signed by a trusted key `dotnetcloud-official-2026`")
  - ✓ Pre-launch gate choice — **no gate** (2026-11-09, D7): the store is public by design; review + index/package signatures + derived trust tier are the controls
- 🔄 Phase C — dogfood migration, **Example** module (started 2026-11-07)
  - ✓ Sandboxed host: Kestrel endpoint, module-private DataProtection keys, `module.json` topology, `DOTNETCLOUD_MODULE_DB_CONNECTION_STRING`, self-migration with retry
  - ✓ v2 manifest: publisher `dotnetcloud`, `dataStore: isolated`, `handlesUserErasure: true`, capabilities/events in v2 fields
  - ✓ `ExampleUserErasureHandler` (one user's notes only, idempotent) + 7 tests; manifest-file guard tests
  - ✓ First signed package published: `dotnetcloud.example` 1.0.0, sha256 `138ed9dedce9b9b7a0de15b47d484554e0c327368d9a5c268539eeb477e4961b`; catalogue signed with `store-2026`
  - ☐ Iframe UI plane (RCL page still in-core)
  - ☐ `userConsentScopes` declared (store currently reports "no personal data access")
  - ☐ Decouple RCL/Data/Widget `ProjectReference`s from `Core.Server`
- ☐ Phases B5 / C (remaining modules) / D per the plan

---

## Phase 2: Chat & Notifications

**Goal:** Real-time messaging + Android app.

**Expected Duration:** 10-14 weeks

### Phase 2 Overview

This phase implements real-time chat, announcements, push notifications, and the Android client. It includes:

1. Chat module (channels, DMs, typing indicators, presence, file sharing in chat)
2. Announcements module (organization-wide broadcasts)
3. Chat Web UI (Blazor)
4. Desktop client chat integration
5. Android MAUI app (chat, generic background alerts)
6. Push notifications (FCM) and the app's own background alert poll
7. SignalR real-time delivery integration
8. Comprehensive testing and documentation

### Milestone Criteria

- [ ] Users can create channels and send/receive messages in real time
- [ ] Direct messages work between two users
- [ ] Typing indicators and presence (online/offline/away) display correctly
- [ ] Files can be shared inline in chat messages
- [ ] Announcements can be posted and viewed organization-wide
- [ ] Generic background alerts reach Android devices (app's own poll; no push transport involved)
- [ ] Android MAUI app connects, authenticates, and displays chat
- [ ] Desktop client shows chat notifications
- [ ] All unit and integration tests pass
- [ ] Chat works across web, desktop, and Android simultaneously

---

## Phase 2.1: Chat Core Abstractions & Data Models

### DotNetCloud.Modules.Chat Project

**Create chat module project and core domain models**

#### Project Setup

- ✓ Create `DotNetCloud.Modules.Chat` class library project
- ✓ Create `DotNetCloud.Modules.Chat.Data` class library project (EF Core)
- ✓ Create `DotNetCloud.Modules.Chat.Host` ASP.NET Core project (gRPC host)
- ✓ Create `DotNetCloud.Modules.Chat.Tests` test project (MSTest)
- ✓ Add projects to `DotNetCloud.sln`
- ✓ Configure project references and `InternalsVisibleTo`

#### Chat Module Manifest

- ✓ Create `ChatModuleManifest` implementing `IModuleManifest`:
  - ✓ `Id` → `"dotnetcloud.chat"`
  - ✓ `Name` → `"Chat"`
  - ✓ `Version` → `"1.0.0"`
  - ✓ `RequiredCapabilities` → `INotificationService`, `IUserDirectory`, `ICurrentUserContext`, `IRealtimeBroadcaster`
  - ✓ `PublishedEvents` → `MessageSentEvent`, `ChannelCreatedEvent`, `ChannelDeletedEvent`, `UserJoinedChannelEvent`, `UserLeftChannelEvent`
  - ✓ `SubscribedEvents` → `FileUploadedEvent` (for file sharing in chat)

#### Channel Model

- ✓ Create `Channel` entity:
  - ✓ `Guid Id` primary key
  - ✓ `string Name` property
  - ✓ `string? Description` property
  - ✓ `ChannelType Type` property (Public, Private, DirectMessage, Group)
  - ✓ `Guid? OrganizationId` FK (null for DMs)
  - ✓ `Guid CreatedByUserId` FK
  - ✓ `DateTime CreatedAt` property
  - ✓ `DateTime? LastActivityAt` property
  - ✓ `bool IsArchived` property
  - ✓ `string? AvatarUrl` property
  - ✓ `string? Topic` property
  - ✓ Soft-delete support (`IsDeleted`, `DeletedAt`)
- ✓ Create `ChannelType` enum (Public, Private, DirectMessage, Group)

#### Channel Member Model

- ✓ Create `ChannelMember` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid ChannelId` FK
  - ✓ `Guid UserId` FK
  - ✓ `ChannelMemberRole Role` property (Owner, Admin, Member)
  - ✓ `DateTime JoinedAt` property
  - ✓ `DateTime? LastReadAt` property (for unread tracking)
  - ✓ `Guid? LastReadMessageId` FK (for precise unread marker)
  - ✓ `bool IsMuted` property
  - ✓ `bool IsPinned` property
  - ✓ `NotificationPreference NotificationPref` property
- ✓ Create `ChannelMemberRole` enum (Owner, Admin, Member)
- ✓ Create `NotificationPreference` enum (All, Mentions, None)

#### Message Model

- ✓ Create `Message` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid ChannelId` FK
  - ✓ `Guid SenderUserId` FK
  - ✓ `string Content` property (Markdown-supported text)
  - ✓ `MessageType Type` property (Text, System, FileShare, Reply)
  - ✓ `DateTime SentAt` property
  - ✓ `DateTime? EditedAt` property
  - ✓ `bool IsEdited` property
  - ✓ `Guid? ReplyToMessageId` FK (threaded replies)
  - ✓ `Message? ReplyToMessage` navigation property
  - ✓ Soft-delete support (`IsDeleted`, `DeletedAt`)
- ✓ Create `MessageType` enum (Text, System, FileShare, Reply)

#### Message Attachment Model

- ✓ Create `MessageAttachment` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid MessageId` FK
  - ✓ `Guid? FileNodeId` FK (reference to Files module `FileNode`)
  - ✓ `string FileName` property
  - ✓ `string MimeType` property
  - ✓ `long FileSize` property
  - ✓ `string? ThumbnailUrl` property
  - ✓ `int SortOrder` property

#### Reaction Model

- ✓ Create `MessageReaction` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid MessageId` FK
  - ✓ `Guid UserId` FK
  - ✓ `string Emoji` property (Unicode emoji or custom emoji code)
  - ✓ `DateTime ReactedAt` property
  - ✓ Unique constraint: (`MessageId`, `UserId`, `Emoji`)

#### Mention Model

- ✓ Create `MessageMention` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid MessageId` FK
  - ✓ `Guid? MentionedUserId` FK (null for @channel/@all)
  - ✓ `MentionType Type` property (User, Channel, All)
  - ✓ `int StartIndex` property (position in message text)
  - ✓ `int Length` property
- ✓ Create `MentionType` enum (User, Channel, All)

#### Pinned Message Model

- ✓ Create `PinnedMessage` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid ChannelId` FK
  - ✓ `Guid MessageId` FK
  - ✓ `Guid PinnedByUserId` FK
  - ✓ `DateTime PinnedAt` property

#### Data Transfer Objects (DTOs)

- ✓ Create `ChannelDto`, `CreateChannelDto`, `UpdateChannelDto`
- ✓ Create `ChannelMemberDto`, `AddChannelMemberDto`
- ✓ Create `MessageDto`, `SendMessageDto`, `EditMessageDto`
- ✓ Create `MessageAttachmentDto`
- ✓ Create `MessageReactionDto`
- ✓ Create `TypingIndicatorDto`
- ✓ Create `PresenceDto`
- ✓ Create `UnreadCountDto`

#### Event Definitions

- ✓ Create `MessageSentEvent` implementing `IEvent`
- ✓ Create `MessageEditedEvent` implementing `IEvent`
- ✓ Create `MessageDeletedEvent` implementing `IEvent`
- ✓ Create `ChannelCreatedEvent` implementing `IEvent`
- ✓ Create `ChannelDeletedEvent` implementing `IEvent`
- ✓ Create `ChannelArchivedEvent` implementing `IEvent`
- ✓ Create `UserJoinedChannelEvent` implementing `IEvent`
- ✓ Create `UserLeftChannelEvent` implementing `IEvent`
- ✓ Create `ReactionAddedEvent` implementing `IEvent`
- ✓ Create `ReactionRemovedEvent` implementing `IEvent`

#### Event Handlers

- ✓ Create `MessageSentEventHandler` implementing `IEventHandler<MessageSentEvent>`
- ✓ Create `ChannelCreatedEventHandler` implementing `IEventHandler<ChannelCreatedEvent>`

---

## Phase 2.2: Chat Database & Data Access Layer

### DotNetCloud.Modules.Chat.Data Project

**Create EF Core database context and configurations**

#### Entity Configurations

- ✓ Create `ChannelConfiguration` (IEntityTypeConfiguration)
  - ✓ Table name via naming strategy (`chat.channels` / `chat_channels`)
  - ✓ Index on `OrganizationId`
  - ✓ Index on `Type`
  - ✓ Soft-delete query filter
- ✓ Create `ChannelMemberConfiguration`
  - ✓ Composite unique index on (`ChannelId`, `UserId`)
  - ✓ FK relationships to `Channel`
- ✓ Create `MessageConfiguration`
  - ✓ Index on (`ChannelId`, `SentAt`) for efficient channel message loading
  - ✓ Index on `SenderUserId`
  - ✓ FK to `Channel`, FK to `ReplyToMessage` (self-referencing)
  - ✓ Soft-delete query filter
- ✓ Create `MessageAttachmentConfiguration`
  - ✓ FK to `Message`
  - ✓ Index on `FileNodeId`
- ✓ Create `MessageReactionConfiguration`
  - ✓ Composite unique index on (`MessageId`, `UserId`, `Emoji`)
  - ✓ FK to `Message`
- ✓ Create `MessageMentionConfiguration`
  - ✓ FK to `Message`
  - ✓ Index on `MentionedUserId`
- ✓ Create `PinnedMessageConfiguration`
  - ✓ FK to `Channel`, FK to `Message`
  - ✓ Unique index on (`ChannelId`, `MessageId`)

#### ChatDbContext

- ✓ Create `ChatDbContext` class extending `DbContext`:
  - ✓ `DbSet<Channel> Channels`
  - ✓ `DbSet<ChannelMember> ChannelMembers`
  - ✓ `DbSet<Message> Messages`
  - ✓ `DbSet<MessageAttachment> MessageAttachments`
  - ✓ `DbSet<MessageReaction> MessageReactions`
  - ✓ `DbSet<MessageMention> MessageMentions`
  - ✓ `DbSet<PinnedMessage> PinnedMessages`
- ✓ Configure automatic timestamps (`SentAt`, `JoinedAt`, etc.)
- ✓ Create design-time factory for migrations

#### Migrations

- ✓ Create PostgreSQL initial migration
- ✓ Create SQL Server initial migration

#### Database Initialization

- ✓ Create `ChatDbInitializer`:
  - ✓ Seed default system channels (e.g., `#general`, `#announcements`)
  - ✓ Configure default channel settings

---

## Phase 2.3: Chat Business Logic & Services

### DotNetCloud.Modules.Chat Project (Services)

**Core chat business logic**

#### Channel Service

- ✓ Create `IChannelService` interface:
  - ✓ `Task<ChannelDto> CreateChannelAsync(CreateChannelDto dto, CallerContext caller)`
  - ✓ `Task<ChannelDto> GetChannelAsync(Guid channelId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<ChannelDto>> ListChannelsAsync(CallerContext caller)`
  - ✓ `Task<ChannelDto> UpdateChannelAsync(Guid channelId, UpdateChannelDto dto, CallerContext caller)`
  - ✓ `Task DeleteChannelAsync(Guid channelId, CallerContext caller)`
  - ✓ `Task ArchiveChannelAsync(Guid channelId, CallerContext caller)`
  - ✓ `Task<ChannelDto> GetOrCreateDirectMessageAsync(Guid otherUserId, CallerContext caller)`
- ✓ Implement `ChannelService`
- ✓ Add authorization checks (owner/admin for updates/deletes)
- ✓ Validate channel name uniqueness within organization

#### Channel Member Service

- ✓ Create `IChannelMemberService` interface:
  - ✓ `Task AddMemberAsync(Guid channelId, Guid userId, CallerContext caller)`
  - ✓ `Task RemoveMemberAsync(Guid channelId, Guid userId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<ChannelMemberDto>> ListMembersAsync(Guid channelId, CallerContext caller)`
  - ✓ `Task UpdateMemberRoleAsync(Guid channelId, Guid userId, ChannelMemberRole role, CallerContext caller)`
  - ✓ `Task UpdateNotificationPreferenceAsync(Guid channelId, NotificationPreference pref, CallerContext caller)`
  - ✓ `Task MarkAsReadAsync(Guid channelId, Guid messageId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<UnreadCountDto>> GetUnreadCountsAsync(CallerContext caller)`
- ✓ Implement `ChannelMemberService`
- ✓ Enforce owner/admin authorization for membership management actions
- ✓ Prevent removal or demotion of the last channel owner
- ✓ Validate mark-as-read message belongs to target channel
- ✓ Include `@channel` and `@all` in mention unread-count calculations

#### Message Service

- ✓ Create `IMessageService` interface:
  - ✓ `Task<MessageDto> SendMessageAsync(Guid channelId, SendMessageDto dto, CallerContext caller)`
  - ✓ `Task<MessageDto> EditMessageAsync(Guid messageId, EditMessageDto dto, CallerContext caller)`
  - ✓ `Task DeleteMessageAsync(Guid messageId, CallerContext caller)`
  - ✓ `Task<PagedResult<MessageDto>> GetMessagesAsync(Guid channelId, int page, int pageSize, CallerContext caller)`
  - ✓ `Task<PagedResult<MessageDto>> SearchMessagesAsync(Guid channelId, string query, CallerContext caller)`
  - ✓ `Task<MessageDto> GetMessageAsync(Guid messageId, CallerContext caller)`
- ✓ Implement `MessageService`
- ✓ Parse mentions from message content (`@username`, `@channel`, `@all`)
- ✓ Create mention notification dispatching
- ✓ Enforce message length limits

#### Reaction Service

- ✓ Create `IReactionService` interface:
  - ✓ `Task AddReactionAsync(Guid messageId, string emoji, CallerContext caller)`
  - ✓ `Task RemoveReactionAsync(Guid messageId, string emoji, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<MessageReactionDto>> GetReactionsAsync(Guid messageId)`
- ✓ Implement `ReactionService`
- ✓ Enforce channel membership for add/remove reaction operations
- ✓ Normalize emoji input before persistence and event publication
- ✓ Verify reaction event payload consistency (`ReactionAddedEvent`, `ReactionRemovedEvent`)

#### Pin Service

- ✓ Create `IPinService` interface:
  - ✓ `Task PinMessageAsync(Guid channelId, Guid messageId, CallerContext caller)`
  - ✓ `Task UnpinMessageAsync(Guid channelId, Guid messageId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<MessageDto>> GetPinnedMessagesAsync(Guid channelId, CallerContext caller)`
- ✓ Implement `PinService`
- ✓ Enforce channel membership and channel existence for pin/unpin/list operations
- ✓ Validate pinned message belongs to the target channel
- ✓ Preserve deterministic pinned-message ordering by `PinnedAt` descending

#### Typing Indicator Service

- ✓ Create `ITypingIndicatorService` interface:
  - ✓ `Task NotifyTypingAsync(Guid channelId, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<TypingIndicatorDto>> GetTypingUsersAsync(Guid channelId)`
- ✓ Implement `TypingIndicatorService` (in-memory, time-expiring)
- ✓ Validate channel id input and cancellation-token flow
- ✓ Prune expired and empty channel typing state during reads/cleanup

#### Chat Module Lifecycle

- ✓ Create `ChatModule` implementing `IModule`:
  - ✓ `InitializeAsync` — register services, subscribe to events
  - ✓ `StartAsync` — start background tasks (typing indicator cleanup)
  - ✓ `StopAsync` — drain active connections
- ✓ Register all services in DI container

---

## Phase 2.4: Chat REST API Endpoints

### DotNetCloud.Modules.Chat.Host Project (Controllers)

**REST API for chat operations**

#### Channel Endpoints

- ✓ `POST /api/v1/chat/channels` — Create channel
- ✓ `GET /api/v1/chat/channels` — List channels for current user
- ✓ `GET /api/v1/chat/channels/{channelId}` — Get channel details
- ✓ `PUT /api/v1/chat/channels/{channelId}` — Update channel
- ✓ `DELETE /api/v1/chat/channels/{channelId}` — Delete channel
- ✓ `POST /api/v1/chat/channels/{channelId}/archive` — Archive channel
- ✓ `POST /api/v1/chat/channels/dm/{userId}` — Get or create DM channel

#### Channel Member Endpoints

- ✓ `POST /api/v1/chat/channels/{channelId}/members` — Add member
- ✓ `DELETE /api/v1/chat/channels/{channelId}/members/{userId}` — Remove member
- ✓ `GET /api/v1/chat/channels/{channelId}/members` — List members
- ✓ `PUT /api/v1/chat/channels/{channelId}/members/{userId}/role` — Update member role
- ✓ `PUT /api/v1/chat/channels/{channelId}/notifications` — Update notification preference
- ✓ `POST /api/v1/chat/channels/{channelId}/read` — Mark channel as read
- ✓ `GET /api/v1/chat/unread` — Get unread counts for all channels

#### Message Endpoints

- ✓ `POST /api/v1/chat/channels/{channelId}/messages` — Send message
- ✓ `GET /api/v1/chat/channels/{channelId}/messages` — Get messages (paginated)
- ✓ `GET /api/v1/chat/channels/{channelId}/messages/{messageId}` — Get single message
- ✓ `PUT /api/v1/chat/channels/{channelId}/messages/{messageId}` — Edit message
- ✓ `DELETE /api/v1/chat/channels/{channelId}/messages/{messageId}` — Delete message
- ✓ `GET /api/v1/chat/channels/{channelId}/messages/search` — Search messages

#### Reaction Endpoints

- ✓ `POST /api/v1/chat/messages/{messageId}/reactions` — Add reaction
- ✓ `DELETE /api/v1/chat/messages/{messageId}/reactions/{emoji}` — Remove reaction
- ✓ `GET /api/v1/chat/messages/{messageId}/reactions` — Get reactions
- ✓ Map reaction endpoint service denials/not-found/validation to deterministic REST responses (403/404/400)

#### Pin Endpoints

- ✓ `POST /api/v1/chat/channels/{channelId}/pins/{messageId}` — Pin message
- ✓ `DELETE /api/v1/chat/channels/{channelId}/pins/{messageId}` — Unpin message
- ✓ `GET /api/v1/chat/channels/{channelId}/pins` — Get pinned messages
- ✓ Map pin endpoint service denials/not-found to deterministic REST responses (403/404)

#### Typing Endpoints

- ✓ Map typing endpoint validation failures to deterministic REST responses (400)

#### File Sharing Endpoints

- ✓ `POST /api/v1/chat/channels/{channelId}/messages/{messageId}/attachments` — Attach file to message
- ✓ `GET /api/v1/chat/channels/{channelId}/files` — List files shared in channel

#### API Verification

- ✓ Add controller/API verification tests for response envelope and deterministic denial-path status mapping

---

## Phase 2.5: SignalR Real-Time Chat Integration

### Real-Time Messaging via SignalR

**Integrate chat module with core SignalR hub**

#### Chat SignalR Methods

- ✓ Register chat event handlers in `CoreHub`:
  - ✓ `SendMessage(channelId, content, replyToId?)` — client sends message
  - ✓ `EditMessage(messageId, newContent)` — client edits message
  - ✓ `DeleteMessage(messageId)` — client deletes message
  - ✓ `StartTyping(channelId)` — client starts typing
  - ✓ `StopTyping(channelId)` — client stops typing
  - ✓ `MarkRead(channelId, messageId)` — client marks channel as read
  - ✓ `AddReaction(messageId, emoji)` — client adds reaction
  - ✓ `RemoveReaction(messageId, emoji)` — client removes reaction

#### Server-to-Client Broadcasts

- ✓ `NewMessage(channelId, messageDto)` — broadcast to channel members
- ✓ `MessageEdited(channelId, messageDto)` — broadcast edit
- ✓ `MessageDeleted(channelId, messageId)` — broadcast deletion
- ✓ `TypingIndicator(channelId, userId, displayName)` — broadcast typing
- ✓ `ReactionUpdated(channelId, messageId, reactions)` — broadcast reaction change
- ✓ `ChannelUpdated(channelDto)` — broadcast channel metadata change
- ✓ `MemberJoined(channelId, memberDto)` — broadcast new member
- ✓ `MemberLeft(channelId, userId)` — broadcast member removal
- ✓ `UnreadCountUpdated(channelId, count)` — broadcast unread count

#### Connection Group Management

- ✓ Add users to SignalR groups per channel membership
- ✓ Remove users from groups when leaving channels
- ✓ Update groups on channel creation/deletion
- ✓ Handle reconnection (re-join all channel groups)

#### Presence Integration

- ✓ Extend existing presence tracking for chat-specific status:
  - ✓ Online, Away, Do Not Disturb, Offline
  - ✓ Custom status message support
- ✓ Broadcast presence changes to relevant channel members
- ✓ Create `PresenceChangedEvent` for cross-module awareness

---

## Phase 2.6: Announcements Module

### DotNetCloud.Modules.Announcements

**Organization-wide broadcast announcements**

#### Announcement Model

- ✓ Create `Announcement` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid OrganizationId` FK
  - ✓ `Guid AuthorUserId` FK
  - ✓ `string Title` property
  - ✓ `string Content` property (Markdown)
  - ✓ `AnnouncementPriority Priority` property (Normal, Important, Urgent)
  - ✓ `DateTime PublishedAt` property
  - ✓ `DateTime? ExpiresAt` property
  - ✓ `bool IsPinned` property
  - ✓ `bool RequiresAcknowledgement` property
  - ✓ Soft-delete support
- ✓ Create `AnnouncementPriority` enum (Normal, Important, Urgent)

#### Announcement Acknowledgement

- ✓ Create `AnnouncementAcknowledgement` entity:
  - ✓ `Guid Id` primary key
  - ✓ `Guid AnnouncementId` FK

---

## Shared File Folder Workstream

#### Group Foundation

- ✓ Add `IGroupDirectory` capability contract
- ✓ Add `IGroupManager` capability contract
- ✓ Implement `GroupDirectoryService` in Core.Auth
- ✓ Implement `GroupManagerService` in Core.Auth
- ✓ Add focused Core.Auth tests for group query and membership management flows
- ✓ Add protected built-in `All Users` group semantics and backfill logic
- ✓ Add admin group CRUD and membership API surfaces
- ✓ Add admin group management UI
- ✓ Add core-host integration coverage for group admin endpoints

#### Shared Folder Integration

- ✓ Harden Files permission evaluation for user, team, and group shares
- ✓ Add mounted-access listing path for team/group shared content
- ✓ Add admin shared-folder definitions and path validation
- ✓ Add admin shared-folder CRUD API, group assignment, and scan controls
- ✓ Add admin shared-folder web UI for CRUD, group assignment, scan actions, and constrained source picking
- ✓ Back admin shared-folder Rescan Now and Reindex actions with a maintenance worker and Files-module reindex dispatch
- ✓ Default admin source-folder browsing to the platform filesystem root while still honoring configured relative-source bases when present
- ✓ Surface virtual `_DotNetCloud` root with mounted shared folders
- ✓ Always pin the virtual `_DotNetCloud` root to the top of the Files browser and the Photos/Music/Video media-source browsers
- ✓ Give the virtual `_DotNetCloud` root a distinct cloud icon so it reads as virtual rather than an ordinary folder
- ✓ Enforce read-only behavior for mounted shared-folder paths
- ✓ Add group-aware mounted-folder search indexing and navigation
- ✓ Add shared-folder media source selection for Music, Photos, and Video
- ✓ Add media shared-source scan verification coverage
- ✓ Add media-library shared-source API verification coverage
- ✓ Add core-host media-library shared-source endpoint integration coverage
- ✓ Add shared-folder admin endpoint integration coverage
- ✓ Add `_DotNetCloud` browsing and mounted read-only integration coverage
- ✓ Live-verify admin shared-folder creation on mint22 and confirm non-admin mounted access in a separate browser session
- ✓ Keep sync clients ignoring `_DotNetCloud` admin shares in v1
- ☐ Delete cleanup: remove search documents, media sources, and indexed media entities
  - ✓ Add `ISearchFtsClient.RemoveDocumentAsync` for targeted document removal
  - ✓ Gather `MountedNodeEntry` data before cascade delete for deterministic GUID computation
  - ✓ Remove search index documents for all mounted files/folders
  - ✓ Create `AdminSharedFolderDeletedEvent` for cross-module cleanup notification
  - ✓ Add `AdminSharedFolderCleanupStatus` model for progress tracking
  - ☐ Remove orphaned `MediaLibrarySource` entries referencing deleted shares
  - ☐ Remove indexed `UserTrack`/`UserVideo`/`Photo` entities from deleted shares
  - ☐ Add cleanup status endpoint and admin UI progress panel
  - ✓ `Guid UserId` FK
  - ✓ `DateTime AcknowledgedAt` property
  - ✓ Unique constraint: (`AnnouncementId`, `UserId`)

#### Announcement Service

- ✓ Create `IAnnouncementService` interface:
  - ✓ `Task<AnnouncementDto> CreateAsync(CreateAnnouncementDto dto, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<AnnouncementDto>> ListAsync(CallerContext caller)`
  - ✓ `Task<AnnouncementDto> GetAsync(Guid id, CallerContext caller)`
  - ✓ `Task UpdateAsync(Guid id, UpdateAnnouncementDto dto, CallerContext caller)`
  - ✓ `Task DeleteAsync(Guid id, CallerContext caller)`
  - ✓ `Task AcknowledgeAsync(Guid id, CallerContext caller)`
  - ✓ `Task<IReadOnlyList<AnnouncementAcknowledgementDto>> GetAcknowledgementsAsync(Guid id, CallerContext caller)`
- ✓ Implement `AnnouncementService`

#### Announcement Endpoints

- ✓ `POST /api/v1/announcements` — Create announcement (admin)
- ✓ `GET /api/v1/announcements` — List announcements
- ✓ `GET /api/v1/announcements/{id}` — Get announcement
- ✓ `PUT /api/v1/announcements/{id}` — Update announcement (admin)
- ✓ `DELETE /api/v1/announcements/{id}` — Delete announcement (admin)
- ✓ `POST /api/v1/announcements/{id}/acknowledge` — Acknowledge announcement
- ✓ `GET /api/v1/announcements/{id}/acknowledgements` — List who acknowledged

#### Real-Time Announcements

- ✓ Broadcast new announcements via SignalR to all connected users
- ✓ Broadcast urgent announcements with visual/audio notification
- ✓ Update announcement badge counts in real time

---

## Phase 2.7: Push Notifications Infrastructure

### Push Notification Service

**FCM push support for mobile clients, plus the app's own generic background alerts**

#### Notification Abstractions

- ✓ Create `IPushNotificationService` interface:
  - ✓ `Task SendAsync(Guid userId, PushNotification notification)`
  - ✓ `Task SendToMultipleAsync(IEnumerable<Guid> userIds, PushNotification notification)`
  - ✓ `Task RegisterDeviceAsync(Guid userId, DeviceRegistration registration)`
  - ✓ `Task UnregisterDeviceAsync(Guid userId, string deviceToken)`
- ✓ Create `PushNotification` model:
  - ✓ `string Title` property
  - ✓ `string Body` property
  - ✓ `string? ImageUrl` property
  - ✓ `Dictionary<string, string> Data` property (custom payload)
  - ✓ `NotificationCategory Category` property
- ✓ Create `DeviceRegistration` model:
  - ✓ `string Token` property
  - ✓ `PushProvider Provider` property (FCM)
- ✓ Create `PushProvider` enum (FCM)
- ✓ Create `NotificationCategory` enum (ChatMessage, ChatMention, Announcement, FileShared, System)

#### Abandoned third-party push route — ❌ REMOVED (declined 2026-09-18; fully removed from the repository 2026-09-20)

> **Nothing here is pending.** The route that required every user to install and configure a separate push
> distributor app was declined by the operator, and has since been **deleted** — pipeline, provider, options,
> admin settings UI, tests, docs and the phone-side app. Background alerts ship as the app's own poll
> (`docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md`). Do not start this work without a fresh operator decision.

#### FCM Provider — superseded: FCM is being removed entirely (2026-09-18)

> Historical record only. **FCM is not a live or planned transport** — the client ships no Google
> messaging dependency. Do not add FCM work, do not add a `google-services.json`, and do not
> configure `Chat:Push:Fcm`; mobile alerts come from the app's own poll.

- ✓ Create `FcmPushProvider` implementing `IPushNotificationService`:
  - ✓ Configure Firebase Admin SDK credentials (FcmPushOptions: ProjectId, CredentialsPath, bound from config)
  - ✓ Implement message sending via FCM HTTP v1 API
  - ✓ Handle token refresh and invalid token cleanup
  - ✓ Implement batch sending for efficiency (FcmHttpTransport with concurrent Task.WhenAll dispatch)
- ✓ Create FCM configuration model
- ✓ Add admin UI for FCM credential management (PushNotificationSettings.razor admin page)

#### Push Provider — ❌ REMOVED (2026-09-20)

> The second (non-FCM) push provider, its transport abstraction and its options class were deleted, together
> with the `endpoint` field on the device-registration payload. `NotificationRouter` now routes by device to
> the FCM provider only. Nothing is pending here; see the 2026-09-20 entry in "Recent Work".

#### Notification Routing

- ✓ Create `NotificationRouter`:
  - ✓ Route notifications based on user's registered device provider
  - ✓ Support multiple devices per user
  - ✓ Respect user notification preferences (per-channel mute, DND)
  - ✓ Implement notification deduplication (don't notify if user is online)
- ✓ Create notification queue for reliability (background processing)
- ☐ Honour the per-reminder delivery method: `ReminderTriggeredEvent` carries no
  `ReminderMethod`, so the core fans a due reminder out to every configured channel and an
  "email only" reminder still raises an in-app notification. Needs the method on the event (or a
  per-user reminder preference lookup) before the fan-out can skip channels.

#### Push Notification Endpoints

- ✓ `POST /api/v1/notifications/devices/register` — Register device for push
- ✓ `DELETE /api/v1/notifications/devices/{deviceToken}` — Unregister device
- ✓ `GET /api/v1/notifications/preferences` — Get notification preferences
- ✓ `PUT /api/v1/notifications/preferences` — Update notification preferences
- ✓ `POST /api/v1/notifications/{id}/send` — Send test notification

---

## Phase 2.8: Chat Web UI (Blazor)

### DotNetCloud.Modules.Chat UI Components

**Blazor chat interface for the web application**

#### Channel List Component

- ✓ Create `ChannelList.razor` sidebar component:
  - ✓ Display public, private, and DM channels
  - ✓ Show unread message counts and badges
  - ✓ Highlight active channel
  - ✓ Show channel search/filter
  - ✓ Display channel creation button
  - ✓ Show user presence indicators
  - ✓ Support drag-to-reorder pinned channels

#### Channel Header Component

- ✓ Create `ChannelHeader.razor`:
  - ✓ Display channel name, topic, and member count
  - ✓ Show channel actions (edit, archive, leave, pin/unpin)
  - ✓ Display member list toggle button
  - ✓ Show search button for in-channel search

#### Message List Component

- ✓ Create `MessageList.razor`:
  - ✓ Display messages with sender avatar, name, and timestamp
  - ✓ Support Markdown rendering in messages
  - ✓ Show inline file previews (images, documents)
  - ✓ Display reply threads (indented/linked)
  - ✓ Show message reactions with emoji counts
  - ✓ Support infinite scroll (load older messages)
  - ✓ Show "new messages" divider line
  - ✓ Display system messages (user joined, left, etc.)
  - ✓ Show edited indicator on edited messages

#### Message Composer Component

- ✓ Create `MessageComposer.razor`:
  - ✓ Rich text input with Markdown toolbar
  - ✓ `@mention` autocomplete (users and channels)
  - ✓ Emoji picker
  - ✓ File attachment button (integrates with Files module upload)
  - ✓ Reply-to message preview
  - ✓ Send button and Enter key handling
  - ✓ Typing indicator broadcast on input
  - ✓ Paste image support (auto-upload)

#### Typing Indicator Component

- ✓ Create `TypingIndicator.razor`:
  - ✓ Show "User is typing..." or "User1, User2 are typing..."
  - ✓ Animate typing dots
  - ✓ Auto-expire after timeout

#### Member List Panel

- ✓ Create `MemberListPanel.razor`:
  - ✓ Display channel members grouped by role (Owner, Admin, Member)
  - ✓ Show online/offline/away status per member
  - ✓ Support member actions (promote, demote, remove)
  - ✓ Display member profile popup on click

#### Channel Settings Dialog

- ✓ Create `ChannelSettingsDialog.razor`:
  - ✓ Edit channel name, description, topic
  - ✓ Manage members (add/remove/change role)
  - ✓ Configure notification preferences
  - ✓ Delete/archive channel option
  - ✓ Show channel creation date and creator

#### Direct Message View

- ✓ Create `DirectMessageView.razor`:
  - ✓ User search for starting new DM
  - ✓ Display DM conversations list
  - ✓ Show user online status
  - ✓ Group DM support (2+ users)

#### Chat Notification Badge

- ✓ Create `ChatNotificationBadge.razor`:
  - ✓ Display total unread count in navigation
  - ✓ Update in real time via SignalR
  - ✓ Distinguish mentions from regular messages
  - ✓ Clear badge when messages are read (via SignalR sync)

#### Quick Reply

- ✓ Add quick reply popup from notification
- ✓ Send reply via REST API
- ✓ Show typing indicator while composing

#### Regression Validation

- ✓ Run Phase 2.9 regression checklist pass (`dotnet test`: 2013 total, 0 failed)
- ✓ Run Phase 2.9 quick-reply regression pass (`dotnet test`: 71/71 SyncTray tests pass)

#### Release Hardening

- ✓ Accessibility pass for interactive chat UI controls (`title`/`aria-label` updates across `ChannelList`, `AnnouncementList`, `MessageList`, `DirectMessageView`)
- ✓ Empty-state copy improvements for channel, DM, announcement, and message views
- ✓ Error-state handling with `ErrorMessage` support in `ChannelList`, `MessageList`, and `AnnouncementList`
- ✓ Loading skeletons/states for `ChannelList` and `AnnouncementList`
- ✓ Settings UI confirms `IsMuteChatNotifications` is wired in `SettingsWindow` (`CheckBox` binding + tooltip)

---

## Phase 2.10: Android MAUI App

### DotNetCloud.Clients.Android Project

**Android app using .NET MAUI**

#### Project Setup

- ✓ Create `DotNetCloud.Clients.Android` .NET MAUI project
- ✓ Configure Android-specific settings (minimum SDK, target SDK)
- ✓ Set up build flavors: `googleplay` and `fdroid` — both share the same alert code path and differ by application id only
- ✓ Add to solution file
- ✓ Configure app icon and splash screen

#### Authentication

- ✓ Create login screen
- ✓ Implement OAuth2/OIDC authentication flow (system browser redirect)
- ✓ Fix Android OAuth callback chooser registration so only one `DotNetCloud` app target handles `net.dotnetcloud.client://oauth2redirect`
- ✓ Allow Android OAuth token exchange and follow-on API clients to accept self-signed certificates for private LAN hosts such as `mint22.kimball.home`
- ✓ Fix Android post-login white screen by routing successful login to `//Main/ChannelList` and keeping Shell navigation / bound collection updates on the UI thread
- ✓ Implement token storage (Android Keystore)
- ✓ Implement token refresh
- ✓ Support multiple server connections

#### Chat UI

- ✓ Create channel list view (tabs: Channels, DMs)
- ✓ Create message list view with RecyclerView-style virtualization
- ✓ Create message composer with:
  - ✓ Text input
  - ✓ Emoji picker
  - ✓ File attachment (camera, gallery, file picker)
  - ✓ `@mention` autocomplete
- ✓ Create channel details view (members, settings)
- ✓ DM presence dots in channel list (green online / gray offline; live updates from both web and native peers; snapshot on load + resync on reconnect)
- ✓ Implement pull-to-refresh for message history
- ✓ Auto-scroll to newest message on real-time arrival when the user is pinned to the bottom (reading history is never interrupted)
- ✓ Support dark/light theme

#### Real-Time Connection

- ✓ Implement SignalR client connection
- ✓ Handle connection lifecycle (connect, reconnect, disconnect)
- ✓ Background connection management — `ChatConnectionService` is a sticky but **unpromoted** service: the `dataSync` foreground service was removed outright on 2026-09-12 because Android 15/16 caps `dataSync` to a rolling 24-hour budget and the resulting kill loop was structural, not tunable. Background alerts do not come from this service: `ChatAlertJobService` (job 3108) polls the server while the app is closed.
- ✓ Handle Doze mode and battery optimization

#### Push Notifications

- ✓ Integrate Firebase Cloud Messaging (FCM) for `googleplay` flavor
  - **Superseded (2026-09-18):** this is **no longer a pending task**. FCM never worked in this build (no `google-services.json` → `FirebaseApp` never initialises → no token), and the operator has decided FCM is **removed outright** rather than configured — no fallback, no behind-a-flag build. Do not create a Firebase project; alerts come from the app's own background poll.
- ✓ Integrate the second (non-FCM) push transport for the `fdroid` flavour — ❌ **removed 2026-09-20** (see above).
- ✓ Create notification channels (Chat, Mentions, Announcements)
- ✓ Implement notification tap handlers (open specific chat)
- ✓ Display notification badges on app icon

#### Offline Support

- ✓ Cache recent messages locally (SQLite or LiteDB)
- ✓ Queue outgoing messages when offline
- ✓ Sync on reconnection
- ✓ Display cached data while loading

#### Photo Auto-Upload (File Integration)

- ✓ Detect new photos via MediaStore content observer
- ✓ Upload via Files module API (chunked upload)
- ✓ Configurable: WiFi only, battery threshold
- ✓ Progress notification during upload

#### File Browser

- ✓ Create `IFileRestClient` interface (browse, upload, download, quota, folder CRUD)
- ✓ Implement `HttpFileRestClient` with chunked upload protocol and envelope unwrapping
- ✓ Create `FileBrowserViewModel` with folder navigation, file picker upload, camera capture (photo + video), download-and-open, delete, quota display
- ✓ Create `FileBrowserPage.xaml` UI with toolbar, CollectionView, swipe-to-delete, upload progress, quota bar
- ✓ Register `IFileRestClient` → `HttpFileRestClient` in DI (AddHttpClient)
- ✓ Add Files tab to `AppShell.xaml` (between Chat and Settings)

#### Media Auto-Upload (Photos + Videos)

- ✓ Create `IMediaAutoUploadService` interface (start, stop, scan-now)
- ✓ Implement `MediaAutoUploadService` scanning both photos and videos from MediaStore
- ✓ Organize uploads into `InstantUpload/YYYY/MM` folder hierarchy (default on)
- ✓ Configurable upload folder name (default: "InstantUpload")
- ✓ Upload via `IFileRestClient` (chunked upload with folder parentId)
- ✓ Add `ChannelIdMediaUpload` notification channel in `MainApplication.cs`
- ✓ Register `IMediaAutoUploadService` → `MediaAutoUploadService` in DI
- ✓ Request Android 13+ `READ_MEDIA_IMAGES`/`READ_MEDIA_VIDEO` at runtime (Fix card in Settings; watcher previously saw an empty gallery)
- ✓ Replace watermark fingerprint prefs with SQLite dedup index (`media_upload.db3`, key = name|size|dateAddedSec)
- ✓ Server-side dedup seed (walks `AutoUpload` tree once per process; skips name+size already present)
- ✓ Serialize scans (semaphore) so loop / observer / manual sync cannot race
- ✓ Cap each pass at 40 items with a 1-minute backlog cadence
- ✓ Smallest-first candidate ordering (`OrderBy(c => c.Size)`) so a single huge file cannot block the queue
- ✓ Skip media items larger than 500 MB (`MaxSingleItemBytes`) and log the count
- ✓ Start the in-process watcher from `MainApplication.OnCreate` so auto-upload survives process restarts without relying on the UI lifecycle
- ✓ Route `ILogger` output to logcat (`AndroidLogLoggerProvider`) so background-service decisions are diagnosable in the field
- ✓ Verify `dataSync` FGS 24-h budget is not consumed (media watcher runs in-process with no service; chat `dataSync` FGS removed entirely)
- ✓ Chat `dataSync` FGS removed outright: `ChatConnectionService` no longer declares a foreground service type — promotion branch, `OnTimeout(int)` override and `BuildNotification()` deleted, `AndroidForegroundServicePolicy` (temporary kill-switch) and `MediaUploadForegroundService` (dead code) removed, `FOREGROUND_SERVICE_DATA_SYNC` manifest permission dropped. The Android 15/16 `dataSync` 24-h budget is now **unspendable**, so the `ForegroundServiceDidNotStopInTimeException` crash loop is structurally eliminated rather than gated. Verified on device: `startForegroundCount=0`, no `foregroundServiceType`, SignalR still connects
- ✓ P5 headless background sync: persisted one-shot `JobScheduler` job (`MediaUploadJobService`, id 3107; Wi-Fi only) wakes the app to scan while it is closed — no foreground service, so no `dataSync` budget use
- ✓ Adaptive background cadence: the job re-arms itself every 5 minutes while media is still queued and hourly once the queue is empty (a periodic job cannot do this — `SetPeriodic` has a 15-minute platform floor)
- ✓ Bound OS deferral with `SetOverrideDeadline(delay + 2 min)` — a min-latency-only one-shot job was observed deferred indefinitely (`TIME=-1m50s` while `RUNNABLE`, bucket ACTIVE)
- ✓ Verified the full adaptive cycle on device with the app dead: 5-minute re-arm fired on its own, drained the queue, then returned to the hourly cadence
- ✓ Abstract background scheduling via `IBackgroundMediaSync` so `SettingsViewModel` stays testable on plain `net10.0`; schedule/cancel follows the auto-upload toggle
- ✓ Verified headless on device: job survives reboot, cold-starts with the app dead, and uploads a photo captured while the app was closed; zero foreground services
- ✓ Single media path (2026-09-12): removed the Files-tab camera entirely — the platform camera app owns capture, MediaStore owns the gallery, and the watcher is the only upload path. Deleted `CapturePhotoCommand`/`CaptureVideoCommand` and their spool/upload helpers, the `PendingUploads` queue, `ResolveUploadTargetFolderAsync` (no callers) and the Files-tab pending badge. This also removed a second upload path that honoured only the `enabled` preference and ignored the Wi-Fi-only, charging-only, battery-threshold, 500 MB cap and quota gates. Permissions `CAMERA` and `ACCESS_FINE_LOCATION` dropped; no MediaStore writes, so no Samsung MediaStore-insert `SIGSEGV` risk. Verified on device: permissions absent from the package, no camera UI, watcher still uploading, zero foreground services
- ✓ Debug interpreter disabled (2026-09-12): `AndroidUseInterpreter` set to `false` in the Debug PropertyGroup. The `open_from_bundles`/`strcasecmp` native-crash family was caused by the interpreter resolving field/method types lazily on the executing thread (Release/AOT was never affected). Six of the seven recorded crashes had no `Incremental` field, so they were NOT fast-deploy artifacts. Soak: 12 headless cold starts, 12 distinct pids, **0 crashes**, 0 new dropbox entries, screen unlocked and Doze `ACTIVE` throughout
- ✓ Debug native-crash config merged and released (2026-09-16, PR #143 → `62f26f85`, v0.6.09): the merged change also sets `AndroidEnablePreloadAssemblies=true` (assemblies preloaded up front on the startup thread rather than on demand from the first thread that needs them) and documents the full crash chain above the property. Rebased onto `main` and conflict-resolved against the already-merged interpreter line; post-rebase Debug arm64 build 0 warnings / 0 errors, Android tests 334 passed / 1 skipped, shipped APK `versionName 0.6.09` / `versionCode 16`. ⚠️ Preload is **not** individually proven — a preload-only run with the interpreter still on did not stop the crashes (2 of 9 forced headless starts), so its value with the interpreter off is unproven; it costs ~3 s of Debug startup and more RSS, so revisit (soak both variants or drop it) if Debug cold-start memory matters
- ✓ Music player crash fixed (2026-09-12): `MusicPlayerService.AudioSessionId` read the live `MediaPlayer` (`_mediaPlayer?.AudioSessionId`), and the 1-second position timer read it from a thread-pool thread — so a tick landing in the track-switch window (previous player `Release()`d but still referenced) threw `Java.Lang.IllegalStateException`, which is unhandleable from a timer callback and aborted the process (`SIGABRT`). Reproduced live at 8 track changes. Fixed by caching the session id (`OnTrackPrepared`), publishing `null` before `Release()`, degrading `CurrentPosition`/`Duration` instead of throwing, and making the timer + equalizer handlers exception-proof. Also fixed a partial-wake-lock leak (a new lock per `OnStartCommand`, never released) and a background `StartForegroundService` crash path in `UpdateNotification`. Verified: 26+ track changes across two artists/albums → 39 audio sessions, 0 crashes, exactly 1 wake lock (`acquired 1 / released 0`), pid unchanged
- ✓ Music playback stopped mid-album — expired stream token was never refreshed (2026-09-18): device logs showed the album failing at the track boundary — `MediaHTTPConnection: [0] - response code = 401` (confirmed server-side: `OpenIddict.Validation` logged **"The authentication demand was rejected because the token was expired."** at 07:58:04.768 for `RequestPath=/api/v1/files/548771d5-a1d1-b35b-a7a3-d82bc6b034b6/content` — expired, not revoked, and not a missing header), then `MediaPlayerNative: error (1, -1005)` → `MediaPlayer error: Unknown (extra: -1005)` — after which `OnPlayerError` took its terminal branch (`CurrentTrack`/album/playlist cleared, no retry, no message, foreground notification stuck on "Loading…"). Android's `MediaPlayer` fetches the audio stream itself, so unlike every other call it never passes through `AuthenticatedHttpClientHandler`; `MusicPlayerService` reused the bearer token captured in `PlayAsync` for the whole queue, so a token that expired while an album played 401'd the next track's stream request. Fixed: `ResolveStreamTokenAsync` re-resolves a token before **every** track via `ITokenRefreshService` (forced when the remaining lifetime is shorter than the track), `MusicViewModel.GetCredentialsAsync` refreshes proactively instead of handing out the stored token (falling back to it if the refresh returns nothing), a stream failure retries the same track once with a forced refresh, and a permanent failure raises the new `IMusicPlayerService.PlaybackFailed` event, which the Music tab renders in its existing error banner. Verified on device (R5CWC356B2K): clean stream (`response code = 200`) on start; a **natural track end** auto-advanced with `ResolveStreamTokenAsync: token resolved (forceRefresh=False, refreshed=False)` and kept playing; and with a deliberately rejected token (temporary fault injection, since reverted) the identical `401 → error (1, -1005)` now logs `OnPlayerError: stream error Unknown/-1005 — retry 1/1 with a refreshed access token`, re-resolves `forceRefresh=True, refreshed=True` and continues on `response code = 200` — the pre-fix sequence ended playback permanently. Android tests 382 passed / 1 skipped; arm64 Debug build 0 warnings / 0 errors

#### Android Distribution

- ✓ Configure Google Play Store build (signed APK/AAB)
- ✓ Configure F-Droid build (reproducible, no proprietary deps)
- ✓ Create direct APK download option
- ✓ Write app store listing description

#### Play Store Efficiency Compliance (Feb 2027)

Google Play begins enforcing efficiency/quality rules in **Feb 2027** (optimized DEX code,
memory/bitmap limits, background-resource behavior). Release builds now enable R8 DEX
optimization + AOT + SDK/framework trimming (`AndroidLinkMode=SdkOnly`; app assemblies are
NOT trimmed because the client deserializes `required`-member DTO records via reflection
JSON — full trimming breaks that at runtime, verified on-device). Image buffers are
single-materialized; in-memory image caches are released on `OnTrimMemory`; and the app now
ships **zero** `dataSync` foreground services — the chat connection runs unpromoted (push
handles background delivery), so the Android 15+ FGS timeout cannot be reached at all.
Zero-tap sign-in (Apr 2027) and the API 36 target bump are tracked separately (deferred).

- ✓ Enable R8 DEX optimization + AOT + SDK/framework trimming for Release (`PublishTrimmed`, `AndroidLinkMode=SdkOnly`, `AndroidEnableR8`, `RunAOTCompilation`) — app assemblies kept intact to preserve reflection JSON for `required`-member DTOs
- ✓ Surface + resolve trim warnings; only sanctioned suppressions are documented MAUI XAML string bindings (`IL2026`) and the `SettingsViewModel` module-rescan reflection site (`IL2075`)
- ✓ Single-materialize full-resolution image bytes in `ImageViewerViewModel.LoadImageAsync` (no per-access buffer copy)
- ✓ Release in-memory `ThumbnailCache`/`AlbumArtCache` entries on `MainApplication.OnTrimMemory` (disk retained)
- ✓ Chat `dataSync` FGS eliminated — `ChatConnectionService` declares no foreground service type, so there is no `OnTimeout` deadline to miss and no `dataSync` budget to exhaust
- ✓ Chat connection runs with no foreground service at all (push handles background delivery) — verified `startForegroundCount=0` with SignalR connected
- ✓ Pause SignalR reconnect attempts while the app is backgrounded
- ✓ Update `docs/clients/android/DISTRIBUTION.md` Release build + F-Droid recipe (MAUI workload, restore prebuild)
- ✓ On-device Release E2E passed 2026-09-07 (Samsung R5CWC356B2K): startup/AOT clean, session restore + SignalR, Files/Calendar/Notes/AI/Settings load data, Rescan Modules reflection path runs, background FGS gating verified (`dumpsys activity services` shows no idle chat FGS), memory reclaimed when backgrounded (`dumpsys meminfo`)
- ✓ F-Droid flavor build + background-alert smoke test — **RESOLVED 2026-09-18**: the `fdroid` flavour builds (0 warnings) and is verified on device; the abandoned push dependency was dropped (the pinned package never existed on nuget.org). **Superseded 2026-09-20:** both flavours now use the same poll-based alert path, so there is no per-flavour push difference to test.
- ☐ Play Console Android Vitals / pre-launch report confirmation — DEFERRED: requires uploading a release-signed AAB to Play Console; set `KEYSTORE_FILE`/`KEYSTORE_ALIAS`/`KEYSTORE_PASS` env vars and build with signing enabled (`-p:AndroidKeyStore=true`) first.

#### Music Tab

- ✓ Create `MusicPage.xaml` with browsing UI (artists, albums, tracks, playlists)
- ✓ Create `MusicViewModel` with tab switching, pagination, infinite scroll, alphabet index
- ✓ Create `IMusicRestClient` / `HttpMusicRestClient` (search, listing, playback reporting, EQ presets)
- ✓ Create `IMusicPlayerService` / `MusicPlayerService` (Android `MediaPlayer` background playback)
- ✓ Create `MusicPlaybackService` (Android foreground service with `WakeLock` + notification)
- ✓ Create `IAlbumArtCache` / `AlbumArtCache` (two-tier: memory LRU + disk)
- ✓ Create `IEqualizerService` / `AndroidEqualizerService` (native `AudioEffect.Equalizer`)
- ✓ Implement EQ preset save/load/apply (server presets + virtual band mapping)
- ✓ Remove Android equalizer (2026-10-21): native `AudioEffect.Equalizer` was unreliable across devices, so the EQ button/view, band sliders, preset UI, `IEqualizerService`/`AndroidEqualizerService`, Android EQ REST client methods and `MODIFY_AUDIO_SETTINGS` were removed. Server preset API and Blazor EQ are unchanged.
- ✓ Implement repeat modes (Off / One / All) with visual indicator
- ✓ Colour-code the repeat control by mode (Off = red, One = yellow, All = green) — emoji label replaced with a `MaterialIcons` glyph so `TextColor` applies, and `RepeatModeColor` tints both icon and label
- ✓ Fix music auto-advance: playing a track from the list queues the full displayed list so `RepeatMode.Off` advances through the queue instead of stopping after one song
- ✓ Fix `MEDIA_ERROR_SERVER_DIED (-38)` feedback loop that froze the app at track transitions (break error→Stop→error recursion)
- ✓ Use a fresh `MediaPlayer` per track (release+recreate) and retry the same track on -38 so the _very next_ song plays
- ✓ Make auto-advance run exactly once per song end (once-per-end `PlayNextAfterEnd` + stale-player handler detach/guards) so the next song is always the one below in the list — no random skips
- ✓ Play through the whole All Tracks list: playback auto-fetches the next page(s) as it nears the loaded end so the queue continues in display order
- ✓ Highlight the currently playing song in the track list (`TrackIsCurrentConverter` + row background)
- ✓ Implement now-playing bar with album art, seek slider, play/pause/next/prev controls
- ✓ Implement album art loading via `IAlbumArtCache` with fallback placeholder
- ✓ Implement search: toggle search icon in title bar, debounced server-side search by current tab (artists/albums/tracks), results replace collection, restore on close
- ✓ Implement search guards: infinite scroll disabled during search, tab-switch closes search, back navigates away from search first
- ✓ Add 16 unit tests for search toggle, close/restore, endpoint routing, error handling, tab-switch closure
- ✓ Android back button mirrors the in-page back affordances (contextual ◀/← arrow, search panel) instead of leaving the app — see "System Back Navigation" below
- ✓ Alphabet index rail: letters use Android's `monospace` family (capital `I` has serifs, `J` has a hook) and the rail column is widened to 32 px, so `I` and `J` are visually distinct
- ✓ Alphabet index rail tap feedback: the tapped letter highlights immediately (accent pill via `AlphabetLetterHighlightConverter`) and a centred overlay spinner shows while further pages load from the server (`IsLetterJumpLoading`); the highlight clears when the view switches
- ✓ Alphabet index rail — on-device confirmed 2026-10-10 (R5CWC356B2K): I/J distinct in the rail, tapping an unloaded letter highlights it instantly with a centred spinner while pages load, and the highlight clears on tab switch

#### Chat Alert Sound (Android)

The Android client produced **no audible alert at all** for an incoming chat message: system notifications
are deliberately suppressed while the app is visible, and the in-app ding the web client has was never
ported — so a message arriving on screen was completely silent, and a backgrounded process could be
frozen while the server still considered the device online (which suppresses its push).

- ✓ `IChatSoundPlayer` / `AndroidChatSoundPlayer` — plays the web client's own `chat-ding.mp3` (packaged as `Platforms/Android/Resources/raw/chat_ding.mp3`) through `SoundPool` tagged `USAGE_NOTIFICATION`, so the ding follows the same silent/DND and volume rules as a notification instead of the media stream
- ✓ `ChatAlertPolicy` produces **exactly one** alert per message: in-app ding while the app is visible, system notification while it is not; muted channels never alert, and a user's own message echo never dings
- ✓ Wired into `SignalRChatClient`'s `NewMessage` handler; the sound is loaded at connect so the first message of a process is not swallowed while it decodes, and the current user is resolved from the id_token so own messages stay silent
- ✓ "Message Sound" switch in Settings → Chat Notifications (preference `chat_message_sound_enabled`, default on) which previews the ding when switched on
- ✓ 10 unit tests (`ChatAlertPolicyTests`); on-device verified (R5CWC356B2K, 2026-09-17): a live remote message logged `decision=InAppSound` and the audio device recorded the SoundPool player `event:started`
- ✓ **Background alerts have a working transport (2026-09-19):** `ChatAlertJobService` (job **3108**) polls `GET /api/v1/chat/alerts` while the app is closed, with `ChatAlertAlarmReceiver` covering Doze and the in-app SignalR path covering the foreground. Delivered, deployed and live-verified — see the Android Chat Alerts entry above. (FCM is **not** the answer: the client ships no Google messaging dependency.)

#### Calendar Tab — Multi-Event Day List

Tapping a day cell in the Calendar tab's month/week grid opened an event only when that day held **exactly
one** event (the cell showed just an "N events" count). A day with several events did nothing at all, so those
events could not be opened, and there was no way to add another event to a day you had tapped.

- ✓ Day cell taps are routed by event count (`CalendarViewModel.SelectDayCommand`): one event opens its detail page as before, several open the day list, none does nothing
- ✓ Day list (bottom sheet) shows that day's events ordered by start time — time range, title and location per row — with the day header (e.g. "Sunday, September 20, 2026") and an event count, plus a "No events on this day" empty state
- ✓ Tapping a row opens the event's detail page; the detail page's existing **Back** button returns to the day list, which stays open behind it and re-syncs from the server on return
- ✓ **"+ New Event"** button in the day list opens the event editor with the start date preset to that day (`Date=yyyy-MM-dd` navigation parameter added to `EventEditViewModel`, so the editor no longer always starts on today)
- ✓ Dismissed three ways: the sheet's own Back button, tapping the dimmed calendar behind it (scrim), or the Android system back press — `SystemBackNavigation` is now attached to the Calendar page (`CanHandleSystemBack` / `HandleSystemBackAsync`). The Back button is rendered as an amber chip (`#422006` fill, `#F59E0B` border, bold `#FBBF24` text) so it stands out from the blue event times rather than blending in with them
- ✓ List scrolls vertically when a day holds more events than fit: the `CollectionView` occupies the `*` row of the fixed-height (460 dp) sheet, leaving a ~305 dp viewport — proven on device with 6 events on one day (RecyclerView reported `scrollable=true`, swipe revealed the last row)
- ✓ Event times in the day list **and the day view** now render in the device's local time zone via the new `LocalTimeConverter` (previously the day view printed raw UTC values, so events showed the wrong clock time); the Day view list is also ordered by start time
- ✓ Day cells now read "1 event" / "N events" (was "1 events") and hide the count label entirely for empty days
- ✓ 18 unit tests: `CalendarViewModelTests` (tap routing by count, start-time ordering, multi-day events listed on each day they cover, day-list refresh from the server, back-press handling, `OccursOn` UTC handling) and `LocalTimeConverterTests`
- ✓ Verified on device (R5CWC356B2K, 2026-09-18): day list opens from the month **and** week grids, a single-event day still opens its details directly, event → Back returns to the list, Back button / scrim / system back all dismiss it, "+ New Event" opens the editor on 20 Sep, a 6-event day scrolls; zero crashes, Android tests 378 passed / 1 skipped. Temporary test events were removed afterwards and the day counts restored

#### Calendar Reminder Alerts — Duplicates & Wording

A reminder configured a long way before an event produced a burst of identical notifications that each had to be dismissed, and the notification text repeated the configured offset rather than the time remaining (a one-week reminder read "Starts in 168 hours").

- ✓ Alarm identity (`PendingIntent` request code + notification id) is now derived from a process-stable hash (`CalendarAlarmIdentity`, FNV-1a) — the previous `string.GetHashCode()` / `HashCode.Combine` values changed on every app start, so old alarms could never be replaced or cancelled and accumulated until they all fired together
- ✓ The set of armed alarms is persisted (`CalendarReminderAlarmStore`), so cancellation is exact for **any** offset and `CancelAllReminders` actually cancels (it previously only cleared a preferences key)
- ✓ A reminder that became due while the app was not running is delivered **once** (`CalendarReminderPlanner` catch-up) and never re-planned; previously a long-lead reminder re-fired on every calendar load, boot and SignalR reconnect
- ✓ Notification text comes from the real time remaining (`CalendarReminderText`), not the configured offset
- ✓ The editor's reminder picker no longer shifts every label by one ("1 day before" stored 2 hours and the 1-day slot was unreachable), and a custom offset set in the web UI is preserved instead of silently cleared
- ✓ 33 new unit tests (`CalendarReminderAlarmTests`); Android suite 479 pass / 1 skip; arm64 Debug build 0 warnings / 0 errors
- ☐ On-device E2E (R5CWC356B2K) — pending
- ⏳ Not yet pushed — these commit with the phone-E2E follow-up; the server half of the same investigation went first so `cloud.kimball.home` could deploy

#### System Back Navigation (Android Back Button)

MAUI 10.0.90 never routes a back press to `Page.OnBackButtonPressed` for a Shell drawer page: the framework
only enables its own back callback when it has a navigation stack of its own to unwind, and a drawer page is the
root of its Shell section. Each tab therefore registers its own AndroidX `OnBackPressedCallback` via
`Platforms/Android/AndroidBackPressScope` + `Views/SystemBackNavigation`, kept disabled whenever the tab has
nothing to go back to — so the system still plays its back-to-home animation from a tab root and the Shell keeps
ownership of the drawer and of pushed pages. The decision lives in the ViewModel
(`CanHandleSystemBack` / `HandleSystemBackAsync`) so it stays unit-testable.

- ✓ Shared mechanism: one scope per tab, enabled only while the tab is visible and the ViewModel reports in-page back state
- ✓ Chat — back dismisses the "Begin Chatting" welcome overlay, then leaves the app
- ✓ Files — back goes up one folder (the in-page ← button); a pushed page (image viewer) still owns its own back press
- ✓ Music — back closes the search panel, then steps back out of artist/album/playlist-scoped views
- ✓ Notes — back closes the note preview (the pre-existing, never-invoked `OnBackButtonPressed` override was removed)
- ✓ AI — back returns from an open conversation to the conversation list
- ✓ Calendar — back closes the open day list (the multi-event day sheet), then leaves the app; Settings has no in-page back state and is deliberately unchanged (back leaves the app)
- ✓ 19 unit tests (Music 9, Notes 4, AI 4, Calendar 2) covering the priority order and each back target; every tab verified on-device (R5CWC356B2K, 2026-09-13; Calendar 2026-09-18)

---

## Phase 2.11: Chat Module gRPC Host

### DotNetCloud.Modules.Chat.Host Project

**gRPC service implementation for chat module**

#### Proto Definitions

- ✓ Create `chat_service.proto`:
  - ✓ `rpc CreateChannel(CreateChannelRequest) returns (ChannelResponse)`
  - ✓ `rpc GetChannel(GetChannelRequest) returns (ChannelResponse)`
  - ✓ `rpc ListChannels(ListChannelsRequest) returns (ListChannelsResponse)`
  - ✓ `rpc SendMessage(SendMessageRequest) returns (MessageResponse)`
  - ✓ `rpc GetMessages(GetMessagesRequest) returns (GetMessagesResponse)`
  - ✓ `rpc EditMessage(EditMessageRequest) returns (MessageResponse)`
  - ✓ `rpc DeleteMessage(DeleteMessageRequest) returns (Empty)`
  - ✓ `rpc AddReaction(AddReactionRequest) returns (Empty)`
  - ✓ `rpc RemoveReaction(RemoveReactionRequest) returns (Empty)`
  - ✓ `rpc NotifyTyping(TypingRequest) returns (Empty)`
- ✓ Create `chat_lifecycle.proto` (start, stop, health) — lifecycle RPCs included in ChatLifecycleService

#### gRPC Service Implementation

- ✓ Create `ChatGrpcService` implementing the proto service
- ✓ Create `ChatLifecycleService` for module lifecycle gRPC
- ✓ Create `ChatHealthCheck` health check implementation

#### Host Program

- ✓ Configure `Program.cs`:
  - ✓ Register EF Core `ChatDbContext`
  - ✓ Register all chat services
  - ✓ Map gRPC services
  - ✓ Map REST controllers
  - ✓ Configure Serilog
  - ✓ Configure OpenTelemetry

---

## Phase 2.12: Testing Infrastructure

### Unit Tests

#### DotNetCloud.Modules.Chat.Tests

- ✓ `ChatModuleManifestTests` — Id, Name, Version, capabilities, events (10 tests)
- ✓ `ChatModuleTests` — lifecycle (initialize, start, stop, dispose) (15 tests)
- ✓ `ChannelTests` — model creation, defaults, validation (10 tests, in ModelTests.cs)
- ✓ `MessageTests` — model creation, defaults, soft delete (10 tests, in ModelTests.cs)
- ✓ `ChannelMemberTests` — role enum, notification preferences (7 tests, in ModelTests.cs)
- ✓ `MessageReactionTests` — uniqueness, emoji validation (3 tests, in ModelTests.cs)
- ✓ `MessageMentionTests` — mention types, index/length validation (5 tests, in ModelTests.cs)
- ✓ `EventTests` — all event records, IEvent interface compliance (10 tests)
- ✓ `EventHandlerTests` — handler logic, logging, cancellation (8 tests, in EventTests.cs)
- ✓ `ChannelServiceTests` — CRUD operations, authorization checks, name uniqueness validation
- ✓ `MessageServiceTests` — send, edit, delete, pagination, search, mentions, attachments (29 tests)
- ✓ `ReactionServiceTests` — add, remove, duplicate handling (7 tests)
- ✓ `PinServiceTests` — pin, unpin, list (5 tests)
- ✓ `TypingIndicatorServiceTests` — notify, expire, list (5 tests)
- ✓ `AnnouncementServiceTests` — CRUD, acknowledgement tracking (18 tests)

### Integration Tests

- ✓ Add chat API integration tests to `DotNetCloud.Integration.Tests`:
  - ✓ Channel CRUD via REST API (create, list, get, update, delete, archive, DM, duplicate-name conflict, not-found)
  - ✓ Message send/receive via REST API (send, paginated list, get, edit, delete, search, search-empty validation)
  - ✓ Member management via REST API (add, list, update role, remove, notification preference, unread counts, mark read)
  - ✓ Reactions via REST API (add, get, remove)
  - ✓ Pins via REST API (pin, unpin, list)
  - ✓ Typing indicators via REST API (notify, get)
  - ✓ File attachment via REST API (add attachment, list channel files)
  - ✓ Announcement CRUD and acknowledgement (create, list, get-404, update, delete, acknowledge, get acknowledgements)
  - ✓ Push notification registration (register, empty-token-400, invalid-provider-400)
  - ✓ End-to-end flow test (create→member→message→react→pin→read)
  - ✓ Module health and info endpoints
- ✓ ChatHostWebApplicationFactory with InMemory DB and NoOp broadcaster
- ✓ Fixed CreatedAtAction route mismatch (SuppressAsyncSuffixInActionNames)
- ✓ Fixed duplicate AnnouncementController route conflict
- ✓ 47 integration tests, all passing

---

## Phase 3: Contacts, Calendar & Notes

### Objective

Deliver Contacts (CardDAV), Calendar (CalDAV), and Notes (Markdown) as process-isolated modules with standards-compliant sync, cross-module integration, and migration tooling.

> **Detailed plan:** `docs/PHASE_3_IMPLEMENTATION_PLAN.md`

### Phase 3.1: Architecture And Contracts

#### Core DTOs & Contracts

- ✓ Contact DTOs (person/org/group, phone/email/address, metadata)
- ✓ Calendar DTOs (calendar, event, attendee, recurrence, reminders)
- ✓ Note DTOs (note document, folder, tag, note metadata)

#### Event Contracts

- ✓ ContactCreated/Updated/DeletedEvent
- ✓ CalendarEventCreated/Updated/DeletedEvent
- ✓ NoteCreated/Updated/DeletedEvent

#### Capability & Validation

- ✓ Capability interfaces and tier mapping for Contacts, Calendar, Notes
- ✓ Validation rules and error code extensions for new domains

### Phase 3.2: Contacts Module

#### Module Projects

- ✓ Create `DotNetCloud.Modules.Contacts` (core logic)
- ✓ Create `DotNetCloud.Modules.Contacts.Data` (EF Core context)
- ✓ Create `DotNetCloud.Modules.Contacts.Host` (gRPC host)

#### Data Model

- ✓ Contact, ContactGroup, Address, PhoneNumber, EmailAddress, CustomField entities
- ✓ EF configurations with multi-provider naming strategies
- ✓ Initial migrations (PostgreSQL + SQL Server)

#### REST API

- ✓ CRUD endpoints for contacts and groups
- ✓ Bulk import/export (vCard format)
- ✓ Search endpoint with full-text support

#### CardDAV

- ✓ Principal and addressbook discovery
- ✓ vCard GET/PUT/DELETE
- ✓ Sync token and change tracking

#### Features

- ✓ Contact avatar upload and attachment metadata
- ✓ Contact sharing model (user/team scoped permissions)

#### Process Isolation (gRPC)

- ✓ Contacts module runs as separate process (removed from Core.Server ProjectReferences)
- ✓ ContactsGrpcService extended with Groups, Sharing, Related Entities RPCs
- ✓ contacts_service.proto extended with all API surface RPCs
- ✓ ContactsGrpcApiClient (gRPC-based IContactsApiClient) in Core.Server
- ✓ Core.Server removes in-process AddContactsServices, uses gRPC client
- ✓ Publish Contacts.Host to modules/ directory via publish-module-hosts.ps1

### Phase 3.3: Calendar Module

#### Module Projects

- ✓ Create `DotNetCloud.Modules.Calendar` (core logic)
- ✓ Create `DotNetCloud.Modules.Calendar.Data` (EF Core context)
- ✓ Create `DotNetCloud.Modules.Calendar.Host` (gRPC host)

#### Data Model

- ✓ Calendar, CalendarEvent, Attendee, RecurrenceRule, Reminder, ExceptionInstance entities
- ✓ EF configurations with multi-provider naming strategies
- ✓ Initial migrations (PostgreSQL + SQL Server)

#### REST API

- ✓ CRUD endpoints for calendars and events
- ✓ RSVP / invitation management
- ✓ Calendar sharing and event search/filter

#### CalDAV

- ✓ Calendar discovery and collections
- ✓ iCalendar GET/PUT/DELETE
- ✓ Sync token and change tracking

#### Features

- ✓ Recurrence engine and occurrence expansion service
- ✓ Reminder/notification pipeline (in-app + push)

#### Additional Deliverables

- ✓ gRPC service (11 RPCs) for core ↔ module communication
- ✓ iCalendar RFC 5545 import/export service

#### Process Isolation (gRPC)

- ✓ Calendar module runs as separate process (removed from Core.Server ProjectReferences)
- ✓ CalendarGrpcService extended with UpdateCalendar, DeleteCalendar, SearchEvents, Shares RPCs
- ✓ calendar_service.proto extended with all API surface RPCs
- ✓ CalendarGrpcApiClient (gRPC-based ICalendarApiClient) in Core.Server
- ✓ Core.Server removes in-process AddCalendarServices, uses gRPC client
- ✓ Publish Calendar.Host to modules/ directory via publish-module-hosts.ps1

#### Calendar Recurrence UI + Organization Support (Phases 1-5)

- ✓ Recurrence picker (Daily/Weekly/Biweekly/Monthly/Yearly) with end date in event editor
- ✓ All-day event toggle with conditional time inputs
- ✓ Color swatch picker with preset colors + custom hex
- ✓ URL field in event editor
- ✓ Event description field — multiline Markdown (Blazor MarkdownEditor with preview; Android editor preview toggle + Markdown rendering in event detail)
- ✓ Modal-based editing: Event, Calendar, Day Details, Delete Confirmation
- ✓ Month grid polish: max 3 events per cell, "+X more" link, time badges, all-day styling
- ✓ Today button in calendar toolbar
- ✓ OrganizationId on Calendar entity + EF configuration + index
- ✓ IOrganizationDirectory capability interface (Restricted tier)
- ✓ OrganizationDirectoryService implementation in Core.Auth
- ✓ Org membership authorization in CalendarService and CalendarEventService
- ✓ CalendarShareService rejects sharing on org calendars
- ✓ REST GET /api/v1/calendars?organizationId={guid} filter
- ✓ gRPC proto: organization_id in CalendarMessage, CreateCalendarRequest, ListCalendarsRequest
- ✓ CalendarGrpcService maps org fields to/from DTOs
- ✓ CalendarModuleManifest registers IOrganizationDirectory capability
- ✓ Module manifest (manifest.json)
- ✓ Attendee management UI in event editor (email, name, role, status)
- ✓ Attendee contact search via Contacts gRPC (autocomplete dropdown in event editor)
- ✓ Contacts added to RequiredModules for availability guarantee
- ✓ SearchContacts gRPC RPC in contacts_service.proto
- ✓ ContactsGrpcClient in Calendar.Host with Unix socket support
- ✓ REST GET /api/v1/calendars/contacts/search endpoint
- ✓ ContactSearchResultDto and SearchContactsAsync in ICalendarApiClient
- ✓ Debounced attendee search (300ms) with contact selection and manual fallback
- ✓ ContactId preserved as EventAttendee.UserId for cross-module link resolution
- ✓ Reminder configuration UI in event editor (method dropdown, minutes input, add/remove)
- ✓ Org picker dropdown in toolbar (My Calendars / Organization filter)
- ✓ Org badge in calendar editor modal (shows org name when creating under org)
- ✓ Monthly BYDAY position recurrence builder (First/Second/Third/Fourth/Last + day-of-week picker)
- ✓ Multi-day event spanning bars in month grid (CSS grid-column span)
- ✓ OrganizationCalendarAuthorizationTests (11 tests: org member, manager, non-member, coexistence)
- ✓ RecurrenceLogicTests (28 tests: RRULE build/parse, BYDAY, round-trip)
- ✓ 179 passing calendar tests (0 failures)

### Phase 3.4: Notes Module

#### Module Projects

- ✓ Create `DotNetCloud.Modules.Notes` (core logic)
- ✓ Create `DotNetCloud.Modules.Notes.Data` (EF Core context)
- ✓ Create `DotNetCloud.Modules.Notes.Host` (gRPC host)

#### Data Model

- ✓ Note, NoteVersion, NoteFolder, NoteTag, NoteLink, NoteShare entities
- ✓ EF configurations with multi-provider naming strategies
- ✓ Initial migrations (PostgreSQL + SQL Server)

#### REST API

- ✓ CRUD endpoints for notes (~25 REST endpoints)
- ✓ Move/copy, tagging, search, version history endpoints

#### gRPC Service

- ✓ 10 RPCs: CreateNote, GetNote, ListNotes, UpdateNote, DeleteNote, SearchNotes, CreateFolder, ListFolders, GetVersionHistory, RestoreVersion
- ✓ Module lifecycle service (Initialize, Start, Stop, HealthCheck, GetManifest)
- ✓ Module manifest (manifest.json)

#### Features

- ✓ Markdown rendering pipeline with XSS sanitization
- ✓ Rich-editor integration (MarkdownEditor Blazor component)
- ✓ Editor sizing + toolbar behaviour: the editing area is height-constrained to the viewport (the form fills the pane and the editor scrolls internally), the formatting toolbar is scroll-locked, and toolbar buttons format the highlighted text instead of replacing it (wrap actions surround the selection, line actions prefix every highlighted line, block inserts land after the selection)
- ✓ Cross-entity link references (Files, Calendar, Contact, Note)
- ✓ Note sharing model (ReadOnly/ReadWrite per-user)
- ✓ Version history with restore
- ✓ View a previous version's title and rendered Markdown content from the History panel (per-version View/Hide toggle), with loading and failure feedback when the history request runs
- ✓ "Shared with Me" refetches the note list on every click (silent refresh, no full-page spinner) so a note shared while the module is open appears immediately; the click also clears the folder filter, which would otherwise hide every shared note
- ✓ Optimistic concurrency via ExpectedVersion
- ✓ Note folder assignment: choose a folder while creating/editing a note, and move/unfile an existing note (patch semantics via `UpdateNoteDto.ClearFolder`, folder must belong to the note owner); sidebar note cards tag the folder name in small red text
- ✓ Android note folder picker wired to the same contract (folder list in create **and** edit mode, move between folders, "None (unfiled)" → `ClearFolder`) — implemented + committed on `fix/notes-folder-assignment`, 334 Android tests + arm64 build green; **verified on-device** (R5CWC356B2K, 2026-09-15) — the first on-device pass exposed a broken folder-chip row (raw DTO text instead of folder names), fixed in `fix/android-notes`
- ✓ 50 passing tests (module lifecycle, CRUD, search, versioning, folders, sharing)

### Phase 3.5: Cross-Module Integration

- ✓ Unified navigation entries and module registration in Blazor shell
- ✓ Add collapsed app-shell sidebar hover labels (`title`/`aria-label`) so icon-only navigation matches Files module behavior
- ✓ Shared notification patterns for invites, reminders, mentions, shares
- ✓ Cross-module link resolution (events↔contacts, notes↔events/contacts)
- ✓ Consistent authorization, audit logging, and soft-delete behavior
- ✓ Align Contacts, Calendar, and Notes collapsed sidebars with the Tracks-style icon-first navigation pattern and hide expanded-only panes/actions while collapsed

### Phase 3.6: Migration Foundation

- ✓ Import contract interfaces and pipeline architecture
- ✓ vCard and iCalendar migration parsers/transformers
- ✓ Notes import adapter (markdown/plain exports)
- ✓ Dry-run mode with import report and conflict summary

### Phase 3.7: Testing And Quality Gates

#### Unit Tests

- ✓ Contacts module test suite (domain, handlers, validators)
- ✓ Calendar module test suite (domain, handlers, recurrence)
- ✓ Notes module test suite (domain, handlers, sanitization)

#### Integration Tests

- ✓ REST endpoint tests for all three modules
- ✓ CardDAV interoperability tests
- ✓ CalDAV interoperability tests

#### Security Tests

- ✓ Authorization bypass attempts
- ✓ Tenant isolation verification
- ✓ Markdown XSS / unsafe content tests

#### Performance

- ✓ Large contact list benchmarks
- ✓ Recurring event expansion benchmarks

### Phase 3.8: Documentation And Release Readiness

- ✓ Admin docs for Contacts, Calendar, Notes configuration
- ✓ User guides for import, sharing, sync, troubleshooting
- ✓ API docs for all new REST and DAV endpoints
- ✓ Upgrade/release notes with migration caveats

---

## Phase 4: Project Management (Tracks)

> Module ID: `dotnetcloud.tracks` | Namespace: `DotNetCloud.Modules.Tracks`
> Detailed plan: `docs/PHASE_4_IMPLEMENTATION_PLAN.md`

### Phase 4.1: Architecture And Contracts

- ✓ `TracksDto.cs` — DTOs for Board, BoardList, Card, Label, Assignment, Comment, Attachment, Sprint, TimeEntry, Dependency
- ✓ `TracksEvents.cs` — BoardCreated, BoardDeleted, CardCreated, CardMoved, CardUpdated, CardDeleted, CardAssigned, CardCommentAdded, SprintStarted, SprintCompleted
- ✓ `ITracksDirectory` capability interface (Public tier)
- ✓ `TRACKS_` error codes in `ErrorCodes.cs`
- ✓ Unit tests for new DTOs and events
- ✓ `ITeamDirectory` capability interface (Restricted tier) — cross-module team read access
- ✓ `ITeamManager` capability interface (Restricted tier) — cross-module team write access
- ✓ `TracksTeamDto`, `TracksTeamMemberDto`, `CreateTracksTeamDto`, `UpdateTracksTeamDto`, `TransferBoardDto` DTOs
- ✓ `TracksTeamMemberRole` enum (Member, Manager, Owner)
- ✓ `TeamCreatedEvent`, `TeamDeletedEvent` events
- ✓ Tracks team error codes: `TracksTeamNotFound`, `TracksNotTeamMember`, `TracksInsufficientTeamRole`, `TracksTeamHasBoards`, `TracksAlreadyTeamMember`

### Phase 4.2: Data Model And Module Scaffold

- ✓ `DotNetCloud.Modules.Tracks/` — TracksModule.cs, TracksModuleManifest.cs
- ✓ `DotNetCloud.Modules.Tracks.Data/` — TracksDbContext, 17 entity models (incl. Team), EF configurations, 2 migrations
- ✓ `DotNetCloud.Modules.Tracks.Host/` — gRPC host scaffold
- ✓ Solution integration (DotNetCloud.sln)
- ✓ Planning poker: PokerSession + PokerVote entities, DTOs, events, EF configs, gRPC RPCs, error codes
- ✓ `TeamRole` entity (TeamId FK → Team, UserId, TracksTeamMemberRole) — Option C: Core teams + Tracks role overlay
- ✓ `Team` entity (Id, Name, Description, CreatedAt, CreatedByUserId) — stores team metadata
- ✓ `TeamConfiguration.cs` — FK cascade from TeamRoles, index on Name
- ✓ `TeamRoleConfiguration.cs` — unique index on (CoreTeamId, UserId), string conversion for Role
- ✓ `Board.TeamId` (nullable Guid) — cross-DB reference to Core team, no FK enforcement

### Phase 4.3: Core Services And Business Logic

- ✓ BoardService — CRUD boards, members/roles, archive
- ✓ ListService — CRUD lists, reorder, WIP limits
- ✓ CardService — CRUD cards, move, assign, priority, due dates, archive
- ✓ LabelService — CRUD labels, assign/remove from cards
- ✓ CommentService — CRUD comments, Markdown content
- ✓ ChecklistService — CRUD checklists/items, toggle completion
- ✓ AttachmentService — File links, external URLs
- ✓ DependencyService — Dependencies, BFS cycle detection
- ✓ SprintService — CRUD sprints, start/complete
- ✓ TimeTrackingService — Timer, manual entry, rollup
- ✓ ActivityService — Mutation logging, activity feed
- ✓ Authorization logic (Owner/Admin/Member/Viewer)
- ✓ Unit tests (112 tests)
- ✓ TeamService — Option C implementation (Core teams + Tracks role overlay)
  - ✓ Team CRUD via ITeamManager capability
  - ✓ Member add/remove/update role via ITeamManager + TeamRoles
  - ✓ Board transfer (personal ↔ team)
  - ✓ GetEffectiveBoardRole (direct member + team-derived role, higher wins)
  - ✓ Graceful degradation when ITeamDirectory/ITeamManager not available
- ✓ TeamDirectoryService — ITeamDirectory implementation (Core.Auth)
- ✓ TeamManagerService — ITeamManager implementation (Core.Auth)
- ✓ DI registration for ITeamDirectory + ITeamManager in AuthServiceExtensions

### Phase 4.4: REST API And gRPC Service

#### REST API (40+ endpoints — 10 controllers)

- ✓ BoardsController — CRUD + activity + members + labels + export/import (15 endpoints)
- ✓ ListsController — CRUD + reorder (5 endpoints)
- ✓ CardsController — CRUD + move + assign + labels + activity (10 endpoints)
- ✓ CommentsController (4 endpoints)
- ✓ ChecklistsController + items (6 endpoints)
- ✓ AttachmentsController (3 endpoints)
- ✓ DependenciesController (3 endpoints)
- ✓ SprintsController — CRUD + start/complete + cards (9 endpoints)
- ✓ TimeEntriesController — CRUD + timer (5 endpoints)
- ✓ TeamsController — CRUD teams + members + role management (9 endpoints, Owner/Manager-gated)

#### gRPC

- ✓ TracksGrpcService — 7 RPCs implemented + 4 poker RPCs implemented in Phase 4.7
- ✓ TracksControllerBase — auth helpers, envelope methods, IsBoardNotFound()

#### Tests

- ✓ 58 controller/gRPC unit tests (199 total Tracks tests, incl. 29 TeamServiceTests)

#### Deferred

- ✓ Cross-module integration (file attachment events via FileDeletedEventHandler + ICardAttachmentCleanupService) → completed in Phase 4.6

### Phase 4.5: Web UI (Blazor)

- ✓ Board list page (grid/list, create dialog)
- ✓ Board kanban view (drag-and-drop)
- ✓ Card detail slide-out panel
- ✓ Sprint management (planning, backlog, progress)
- ✓ Sprint Planning Workflow UX:
  - ✓ Sprint selector in card detail panel
  - ✓ Sprint backlog view (expandable card list per sprint)
  - ✓ Quick-add cards to sprint (card picker dialog)
  - ✓ Sprint filter on kanban board
  - ✓ Sprint badge on kanban cards
  - ✓ Sprint Planning View (side-by-side backlog/sprint, capacity bar, member workload)
  - ✓ Burndown chart (SVG-based SprintBurndownChart.razor)
  - ✓ Velocity chart (SVG-based VelocityChart.razor)
  - ✓ Sprint completion dialog (summary, incomplete card handling)
  - ✓ Sprint report API client methods (GetSprintReportAsync, GetBoardVelocityAsync)
- ✓ Board settings (members, labels, archive)
- ✓ Team management (create/edit teams, roles, members)
- ✓ Filters and search
- ✓ Real-time SignalR updates (Blazor ITracksSignalRService event subscriptions, completed in Phase 4.6)
- ✓ Responsive layout
- ✓ CSS consistent with theme
- ✓ ITracksApiClient / TracksApiClient HTTP service
- ✓ Module UI registration + DI setup
- ✓ tracks-kanban.js drag-drop JS interop
- ✓ Hierarchy level indicator banner on kanban board (Product/Epic/Feature/Item level labels)
- ✓ Card type badges (Epic/Feature/Item/SubItem) on kanban cards
- ✓ Depth-based visual styling for hierarchy levels (color-coded column borders)
- ✓ Product Creation Wizard (multi-step: Name → Color/Settings → Members → Review)
- ✓ WorkItem Creation Wizard (multi-step: Type/Title → Details → Assignments → Review)
- ✓ Context-aware type pre-selection in wizard based on current hierarchy level

### Phase 4.6: Real-time And Notifications

- ✓ TracksRealtimeService — IRealtimeBroadcaster delegation, board/team group broadcast
- ✓ TracksRealtimeEventHandler — 12 event types (card/board/sprint/team lifecycle)
- ✓ TracksNotificationService — Card assignment, sprint, team membership notifications via INotificationService
- ✓ ITracksSignalRService + NullTracksSignalRService — Blazor component event interface
- ✓ MentionParser — GeneratedRegex @username extraction with IUserDirectory resolution
- ✓ FileDeletedEventHandler + ICardAttachmentCleanupService — Cross-module file cleanup
- ✓ TracksPage.razor.cs — Real-time event subscriptions (card, list, comment, sprint, member actions)
- ✓ TracksModule.cs — Full event handler registration (13 event subscriptions in InitializeAsync)
- ✓ TracksServiceRegistration — DI for realtime, notification, SignalR, cleanup services
- ✓ 39 new unit tests (238 total Tracks tests)

### Phase 4.7: Advanced Features

- ✓ Board templates (Kanban, Scrum, Bug Tracking, Personal TODO) — `BoardTemplateService`, `BoardTemplatesController`, seeded on startup
- ✓ Card templates — `CardTemplateService`, `CardTemplatesController`
- ✓ Due date reminders (background service) — `DueDateReminderService` (IHostedService)
- ✓ Board analytics (cycle time, workload) — `AnalyticsService.GetBoardAnalyticsAsync`
- ✓ Team analytics — `AnalyticsService.GetTeamAnalyticsAsync`
- ✓ Sprint reports (velocity, burndown data) — `SprintReportService`
- ✓ Bulk operations (multi-select cards) — `BulkOperationService` (move/assign/label/archive), `BulkOperationsController`
- ✓ Poker gRPC RPCs — StartPokerSession, SubmitPokerVote, RevealPokerSession, AcceptPokerEstimate (deferred from 4.4)
- ✓ Unit tests — 92 new tests; 291 total Tracks tests passing

### Phase 4.8: Testing, Documentation And Release

#### Unit Tests

- ✓ Service coverage (all 11 services)
- ✓ Authorization tests
- ✓ Dependency cycle detection tests

#### Integration Tests

- ✓ REST API endpoint tests
- ✓ gRPC service tests

#### Security Tests

- ✓ Board role authorization
- ✓ Tenant isolation
- ✓ Markdown XSS prevention

#### Performance

- ✓ Large board (1000+ cards)
- ✓ Reorder operations

#### Documentation

- ✓ Admin docs (module config, permissions)
- ✓ User guide (boards, cards, sprints, time tracking)
- ✓ API documentation (all endpoints)
- ✓ README roadmap status update

### Phase 4.9: Dual-Mode Rework (Personal + Team)

> Detailed plan: `docs/TRACKS_DUAL_MODE_REWORK_PLAN.md`

#### Phase A: Data Model & Mode System

- ✓ `BoardMode` enum (Personal, Team)
- ✓ `Mode` property on Board entity (default Personal)
- ✓ Sprint planning fields (`DurationWeeks`, `PlannedOrder`)
- ✓ `ReviewSession` entity
- ✓ `ReviewSessionParticipant` entity
- ✓ `PokerSession.ReviewSessionId` FK
- ✓ `ReviewSessionStatus` enum
- ✓ EF configuration & DbSets

#### Phase B: Service Layer — Mode & Sprint Planning

- ✓ Mode-aware `BoardService` guards (`EnsureTeamModeAsync`)
- ✓ `SprintPlanningService` (year plan, adjust, cascade)
- ✓ Backlog service additions (sprint filter on `ListCards`)
- ✓ `ReviewSessionService` (start/join/leave/setCard/poker/end)
- ✓ `PokerService` vote status method

#### Phase C: API Layer Changes

- ✓ Board mode parameter on `POST /api/v1/boards`
- ✓ Sprint wizard endpoints (plan CRUD, adjust)
- ✓ Backlog endpoints (sprint filter)
- ✓ `ReviewSessionController` (8 endpoints)
- ✓ Poker vote status endpoint
- ✓ gRPC proto updates

#### Phase D: Real-Time / SignalR

- ✓ Review session SignalR broadcasts
- ✓ Client-side SignalR events for review

#### Phase E: UI — Personal Mode Simplification

- ✓ Board creation dialog with mode selection (Personal/Team toggle)
- ✓ Mode badge on board cards in list view
- ✓ Conditional sidebar in TracksPage (hide sprints/planning for Personal)
- ✓ Sprint panel hidden for Personal boards
- ✓ Sprint filter hidden on KanbanBoard for Personal boards
- ✓ Sprint badge hidden on cards for Personal boards
- ✓ 35 comprehensive Phase E tests

#### Phase F: UI — Sprint Planning Wizard

- ✓ Multi-step wizard component
- ✓ Wizard view in TracksPage
- ✓ 61 comprehensive Phase F tests

#### Phase G: UI — Backlog & Sprint Views

- ✓ Backlog View component (BacklogView.razor + code-behind)
- ✓ Sprint-filtered Kanban view (sprint tabs in KanbanBoard.razor)
- ✓ Backlog view in TracksPage (enum, sidebar nav, mode guard)
- ✓ 47 comprehensive Phase G tests

#### Phase H: UI — Year Timeline / Gantt View

- ✓ Timeline View component
- ✓ Timeline view in TracksPage
- ✓ 44 comprehensive Phase H tests

#### Phase I: UI — Live Review Mode

- ✓ Review Session Host Controls
- ✓ Review Session Participant View
- ✓ Review Session entry in TracksPage
- ✓ 54 comprehensive Phase I tests

#### Phase J: Tests

- ✓ Data model & entity validation tests (7 tests)
- ✓ Mode-aware service tests (7 tests)
- ✓ Sprint planning wizard edge case tests (7 tests)
- ✓ Review session edge case tests (8 tests)
- ✓ Poker vote status tests (4 tests)
- ✓ Controller integration tests (3 tests)
- ✓ Security tests (15 tests)
- ✓ Performance tests (5 tests)
- ✓ Additional integration tests (3 tests)
- ✓ 62 new tests in `PhaseJ_ComprehensiveTests.cs`; 801 total Tracks tests passing

### Phase 4.10: Hierarchy Expansion Rewrite (docs/TRACKS_HIERARCHY_EXPANSION.md)

- ✓ Unified WorkItem entity with type discriminator (Epic/Feature/Item/SubItem), replacing separate Board/Card models
- ✓ Six-level hierarchy: Organization → Product → Epic → Feature → Item → SubItem with self-referencing ParentWorkItemId
- ✓ Polymorphic Swimlane with ContainerType/ContainerId (Product or WorkItem), gap-based positioning (gap=1000, spacing=1024)
- ✓ Product entity replaces Board; ProductMember replaces BoardMember; Label ownership stays at Product level
- ✓ New services: ProductService, WorkItemService, SwimlaneService, SprintService, SprintPlanningService, AnalyticsService, + 10 others
- ✓ New DTOs: ProductDto, WorkItemDto, SwimlaneDto, SprintDto, etc. replacing BoardDto/CardDto/BoardSwimlaneDto
- ✓ New events: ProductCreatedEvent, WorkItemCreatedEvent, WorkItemMovedEvent, etc. replacing Board/Card event types
- ✓ Cross-module event wiring updated in Chat module (TracksActivityChatHandler, ChatModule, manifests)
- ✓ Realtime services updated: ITracksSignalRService, ITracksRealtimeService, TracksInProcessSignalRService, TracksRealtimeService
- ✓ Tracks.Host gRPC service adapted to new service layer
- ✓ UI compiled and adapted — KanbanBoard, WorkItemDetailPanel, TracksPage, ProductListView, SprintPanel, etc.
- ✓ Core.Tests, Chat.Tests, Integration.Tests updated for new DTOs/events (0 errors)
- ☐ Tracks.Tests excluded from CI build — 248 errors, needs full rewrite for new service/controller layer
- ✓ All source and retained test projects build with 0 errors (DotNetCloud.CI.slnf)

### Phase 4.10a: Tracks gRPC Process Isolation & Sprint Planning Chat

#### gRPC UI Migration

- ✓ Migrate ~35 Tracks UI files from HTTP ITracksApiClient to Core gRPC interface
- ✓ Remove HTTP ITracksApiClient registration from Core.Server Program.cs
- ✓ Replace AddTracksUiServices with individual in-process registrations
- ✓ Add EventsJson to Core WebhookSubscriptionDto
- ✓ Fix dual-definition DTO conflicts (SetTransitionRuleDto, WebhookSubscription, SprintDiscussionDto)

#### Sprint Planning Discussion Chat

- ✓ SprintDiscussion entity with dual-scoped FKs (SprintId OR ReviewSessionId)
- ✓ SprintDiscussionConfiguration (EF config with indexes + cascade deletes)
- ✓ PostgreSQL + SQL Server migrations (AddSprintDiscussion)
- ✓ SprintDiscussionDto + SendSprintDiscussionDto (Core + Models)
- ✓ SprintDiscussionService (CRUD, validation, real-time broadcast)
- ✓ SprintDiscussionsController (4 REST endpoints)
- ✓ 4 discussion RPCs in tracks_service.proto + 6 message types
- ✓ Core ITracksApiClient discussion methods
- ✓ TracksGrpcApiClient discussion methods + proto-to-DTO mapper
- ✓ ITracksRealtimeService broadcast methods + TracksRealtimeService impl
- ✓ ITracksSignalRService discussion events + TracksInProcessSignalRService impl
- ✓ SprintPlanningView discussion panel (UI + code-behind)
- ✓ ReviewSessionHost discussion panel (UI + code-behind)
- ✓ ReviewSessionParticipant discussion panel (UI + code-behind)
- ✓ Discussion CSS in TracksPage.razor.css

#### Tests

- ✓ SprintDiscussionServiceTests (8 tests: CRUD, validation, pagination, broadcast)
- ✓ TracksGrpcApiClientTests (4 tests: method existence, proto mapping)
- ✓ All 145 Tracks tests passing (0 failures)

---

## Phase 5: Media (Photos, Music, Video)

### Sub-Phase A: Shared Media Infrastructure (Steps 5.1–5.2)

#### Step 5.1 — Media Streaming Middleware & Shared Types

- ✓ `MediaType` enum (Photo, Audio, Video) in `DotNetCloud.Core/DTOs/Media/MediaType.cs`
- ✓ `GeoCoordinate` record in `DotNetCloud.Core/DTOs/Media/GeoCoordinate.cs`
- ✓ `MediaMetadataDto` record in `DotNetCloud.Core/DTOs/Media/MediaMetadataDto.cs`
- ✓ `MediaItemDto` record in `DotNetCloud.Core/DTOs/Media/MediaItemDto.cs`
- ✓ `MediaThumbnailDto` record and `MediaThumbnailSize` enum in `DotNetCloud.Core/DTOs/Media/MediaThumbnailDto.cs`
- ✓ `IMediaStreamingService` interface in `DotNetCloud.Core/Capabilities/IMediaStreamingService.cs`
- ✓ `IMediaMetadataExtractor` interface in `DotNetCloud.Core/Capabilities/IMediaMetadataExtractor.cs`
- ✓ `MediaStreamingMiddleware` with HTTP Range-request support (206 Partial Content) in `Core.ServiceDefaults/Middleware/`
- ✓ Unit tests: 19 middleware tests + 26 DTO/capability tests

#### Step 5.2 — Metadata Extraction Framework

- ✓ `ExifMetadataExtractor` (ImageSharp 3.x TryGetValue API) in `Core.ServiceDefaults/Media/`
- ✓ `AudioMetadataExtractor` (TagLibSharp 2.3.0) in `Core.ServiceDefaults/Media/`
- ✓ `VideoMetadataExtractor` (FFprobe JSON parsing) in `Core.ServiceDefaults/Media/`
- ✓ `MediaServiceCollectionExtensions` DI registration (keyed services by MediaType) in `Core.ServiceDefaults/Media/`
- ✓ NuGet: `TagLibSharp 2.3.0` and `SixLabors.ImageSharp 3.1.12` in ServiceDefaults.csproj
- ✓ Unit tests: 12 EXIF + 10 audio + 9 video + 7 DI registration tests
- ✓ All 136 new tests passing (396 total)

### Sub-Phase B: Photos Module (Steps 5.3–5.7)

- ✓ Step 5.3 — Photos Architecture & Contracts
- ✓ Step 5.4 — Photos Data Model & Migrations
- ✓ Step 5.5 — Photos Core Services
- ✓ Step 5.6 — Photo Editing & Slideshow
- ✓ Step 5.7 — Photos API & Web UI

### Sub-Phase C: Music Module (Steps 5.8–5.14)

- ✓ Step 5.8 — Music Architecture & Contracts
- ✓ Step 5.9 — Music Data Model & Migrations
- ✓ Step 5.10 — Music Library Scanning
  - ✓ **Bug fix (2026-05-12):** Restored cross-owner copy in `LibraryScanService.IndexFileAsync`. When another user already indexed a file, metadata is cloned to the current user's library (skipping expensive TagLib/ffmpeg extraction). Copy is strictly read-only on source data — only CREATEs new records for the current owner. Safety audit log added to verify source track is never modified.
  - ✓ **Bug fix (2026-05-13):** Added missing `.Include(t => t.Album)` to both cross-owner copy EF Core queries. Without this, `sourceTrack.Album` was always null even when `AlbumId` was set, causing album metadata to never be cloned (all tracks showed `(none)` for album).
- ✓ Step 5.11 — Music Core Services
- ✓ Step 5.12 — Music Streaming & Equalizer
- ✓ Step 5.13 — Subsonic API Compatibility
- ✓ Step 5.14 — Music API, gRPC & Blazor UI
  - ✓ **Enhancement (2026-10-13):** now-playing track shown in the browser tab title (`♪ Song — Band`, `⏸` when paused). The override survives Blazor page navigation (`MutationObserver` in `music-player.js`) and is cleared when playback stops or on logout (`GlobalMusicPlaybar`).
  - ✓ **Fix (2026-10-26):** the now-playing tab title is scoped to the Music module and to actual playback — `GlobalMusicPlaybar.UpdateTabTitleAsync` requires `Playback.IsPlaying` + `NowPlaying` + `MusicRoutes.IsMusicUrl(Navigation.Uri)` and follows `Navigation.LocationChanged`, so navigating to another module (or the queue finishing) restores that page's own title; `clearNowPlayingTitle` no longer stomps a title Blazor already wrote; the `⏸` paused variant is gone. Tests: `MusicRoutesTests` (11).
  - ✓ **Change (2026-11-03):** the `♪` glyph is no longer prefixed to the now-playing tab title — it is plain `{Song} — {Band}`.
  - ✓ **Enhancement (2026-11-03):** every track row now exposes a visible **Add to playlist** action — new shared `TrackActionsMenu` component (`playlist_add` icon; `MaterialSvgIcons` entry) opens a dropdown headed _Add to playlist_ listing the caller's own playlists with track counts, plus **New playlist…** (create-and-add) and **Add to queue**; replaces the previous `⋯` menu and adds a confirmation toast for added / already-in-playlist / failed outcomes.
  - ✓ **Fix (2026-11-03):** the global playbar no longer covers the bottom of full-height pages — new `--global-player-height` variable (0 / 80px with `.has-global-player` / 64px ≤768px) is subtracted by `.chat-layout` (restores the Chat message composer), `.files-page-layout`, `.calendar-page-layout`, `.notes-page-layout` and `.contacts-page-layout`, and `.has-global-player .page-content` pads by it.
  - ✓ **Enhancement (2026-10-23):** `GlobalMusicPlaybar` repeat control is colour-coded by mode — Off = red, One = yellow, All = green — via `MaterialIcon` (`repeat` / `repeat_one`, added to `MaterialSvgIcons`) and the `gmp-repeat-mode-off/one/all` classes in `app.css`; icon and label share the mode colour

### Per-Device Music EQ Default — feature/local-eq-selection

- ✓ `LocalEqState` — device-local EQ snapshot (preset ID + preset name + 10 band gains) with JSON round-trip, validation, and preset resolution by ID then case-insensitive name (`src/Modules/Music/DotNetCloud.Modules.Music/Services/LocalEqState.cs`)
- ✓ `MusicPlaybackState.ApplyEqSnapshot` + `HasLocalEqOverride` — applies an EQ snapshot without a server round trip; a device-local override prevents `LoadEqPresetsAsync` from replacing the default with the server value
- ✓ `GlobalMusicPlaybar` — reads `dotnetcloud.music:eq-state` from `localStorage` on first load and writes through on every EQ change (apply preset, slider, reset, save, delete, set-default); server `player.eq-bands` and `ActiveEqPresetId` remain the fallback seed for machines with no local state
- ✓ Default EQ now applied at playback start (previously only the band array was restored, and only when the EQ panel was opened)
- ✓ 17 new unit tests (`LocalEqStateTests` + `MusicPlaybackStateTests` additions); 404 Music tests passing
- ☐ Live E2E verification in two browser profiles (different local defaults, server fallback on a fresh profile) — pending before commit (repo rule #1)

### Media Library Auto-Discovery Prompt (Video + Music) — feature/auto-media-scanning

- ✓ `IMediaLibraryScanner.DiscoverNewMediaFilesAsync` — read-only "new files" discovery (no import)
- ✓ `MediaDiscoveryResult` DTO (`src/Core/DotNetCloud.Core/DTOs/Media/MediaDiscoveryResult.cs`)
- ✓ Shared discovery pass in `MediaFolderImportService` reused by the full scan and the new detection method
- ✓ Video module (`VideoPage`): first-visit-per-browser-session background detection, "New Videos Available" modal (Scan Now / Not Now), in-modal progress, auto-refresh + summary notice after import, one-time no-sources setup hint
- ✓ Music module (`MusicPage`): mirrored "New Music Available" flow, including MusicBrainz enrichment after import
- ✓ 3 new `MediaFolderImportServiceTests` cases (detection counts without mutation; empty sources; Files module unavailable)
- ☐ Live E2E verification (new files → modal → Scan Now → page refresh) — pending before commit (repo rule #1)

### Media Library Auto-Discovery Prompt (Photos) — fix/more-blazor-improvements

- ✓ `PhotosScanProgressState` — per-user scan progress tracker for the Photos module (`src/Modules/Photos/DotNetCloud.Modules.Photos/Services/PhotosScanProgressState.cs`), mirroring `VideoScanProgressState` / Music `ScanProgressState`
- ✓ Registered as a singleton in both `AddPhotosServices` (module host) and `AddPhotosUiServices` (Blazor UI)
- ✓ Photos module (`PhotosPage`): first-visit-per-browser-session detection over the configured photo library sources, "New Photos Available" modal (Scan Now / Not Now), in-modal live progress + Stop, gallery refresh + summary notice after import, one-time no-sources setup hint, and a "New Photos" view prompt for photos indexed since the last visit
- ✓ Session semantics identical to Video/Music: `sessionStorage` keys `dnc.media-hint.photos` (setup hint, once per tab) and `dnc.media-prompt.photos` (3-minute import cooldown); last-visit baseline persisted via the `media-library` user setting `photos-last-seen`
- ✓ Library Settings: shared `RunLibraryImportAsync` import core (Settings "Scan Now" + prompt both use it), live scan progress panel and Stop Scan button
- ✓ 12 new `PhotosScanProgressStateTests` (start/complete/cancel, per-user isolation, progress routing)
- ☐ Live E2E with new photos present (no unindexed photos existed at deploy time) — user to confirm

### Sub-Phase C.1: MusicBrainz Metadata Enrichment

#### Phase A — Data Model Changes (Migration)

- ✓ Add MusicBrainz enrichment fields to Artist model (MusicBrainzId, Biography, ImageUrl, WikipediaUrl, DiscogsUrl, OfficialUrl, LastEnrichedAt)
- ✓ Add MusicBrainz enrichment fields to MusicAlbum model (MusicBrainzReleaseGroupId, MusicBrainzReleaseId, LastEnrichedAt)
- ✓ Add MusicBrainz enrichment fields to Track model (MusicBrainzRecordingId, LastEnrichedAt)
- ✓ Update EF Core configurations with max lengths and indexes
- ✓ Create AddMusicBrainzEnrichment migration

#### Phase B — MusicBrainz + Cover Art Archive Services

- ✓ `IMusicBrainzClient` / `MusicBrainzClient` — typed HTTP client with rate limiting
- ✓ `ICoverArtArchiveClient` / `CoverArtArchiveClient` — album art fetcher
- ✓ `IMetadataEnrichmentService` / `MetadataEnrichmentService` — orchestrator

#### Phase C — Scan Progress Infrastructure

- ✓ `LibraryScanProgress` DTO
- ✓ Update `LibraryScanService` with progress reporting
- ✓ `ScanProgressState` — scoped Blazor state service
- ✓ Post-scan enrichment background worker with shared per-user progress/cancellation tracking and remaining cover-art lookup counts

#### Phase D — API Endpoints

- ✓ Enrichment endpoints on MusicController
- ✓ Scan progress endpoint

#### Phase E — Blazor UI Updates

- ✓ Scan progress UI overhaul
- ✓ Album enrichment UI
- ✓ Artist enrichment UI
- ✓ Settings: enrichment toggles
- ✓ Settings scan panel keeps showing background enrichment progress after navigation and displays remaining album-art lookups
- ✓ Artist grid pager toolbar — improved layout, button styling, page info text formatting

#### Phase F — Service Registration + Configuration

#### Phase F — Service Registration + Configuration

- ✓ Register new services and HTTP clients
- ✓ Configuration section for enrichment settings

#### Phase G — Comprehensive Unit Tests

- ✓ `MusicBrainzClientTests` (23 tests)
- ✓ `CoverArtArchiveClientTests` (15 tests)
- ✓ `MetadataEnrichmentServiceTests` (30 tests)
- ✓ `LibraryScanProgressTests` (12 tests)
- ✓ `ScanProgressStateTests` (8 tests)
- ✓ `MockHttpMessageHandler` shared test infrastructure
- ✓ `TestHelpers` updated with enrichment seeding helpers

### Sub-Phase D: Video Module (Steps 5.15–5.18)

- ✓ Step 5.15 — Video Contracts & Data Model
- ✓ Step 5.16 — Video Core Services (74 tests passing)
- ✓ Step 5.17 — Video Streaming & API
- ✓ Step 5.18 — Video Web UI

#### Video Player Rebuild (self-contained HTML5 player)

- ✓ Replace Blazor+JS hybrid player with single JS-owned HTML5 player (`video-player.js` → `window.DotNetCloudVideoPlayer`); Blazor renders only `#video-player-root`
- ✓ Add playback-rate control (0.5x–2x) via OSD speed menu
- ✓ Add next/previous episode navigation (OSD buttons + N/P keys + auto-advance on ended) in TV seasons and movie franchises
- ✓ Add alternate audio stream selection — `GET /api/v1/videos/{id}/streams`, `audioStreamIndex` on `/stream` + `/stream/seek`
- ✓ Backend: `AudioStreamInfo`, `VideoAudioStreamDto`, `ProbeStreamsAsync`, audio-index threading through `FfmpegArgumentBuilder`/`IVideoTranscodingService`/`VideoTranscodingService`/`VideoController`
- ✓ Blazor: `VideoPage` hosts only the player container; new `OnError`/`OnStrategy`/`OnEnded`/`OnNavigateEpisode` JSInvokables; `NavigateEpisodeAsync` + testable `ComputeNextEpisodeIndex` helper
- ✓ Cancel background ffmpeg when leaving the video player — `video-player.js` `cancelServerStream` (fired from `destroy()` + `pagehide`) posts to `POST /api/v1/videos/cancel-stream/{videoId}`; all Blazor teardown paths (Close, section switch, navigate away, series/season nav) route through JS destroy; `HlsStreamWatchdog` cancels abandoned HLS streams after `HlsIdleTimeoutSeconds` (default 300) with no segment requests
- ✓ Fix double-video when opening a video from the home widget / deep link — `video-player.js` now clears any stale `.dnc-player` from `#video-player-root` before building (guarantees a single player even if the page re-inits), and `LoadPlayerScriptsAsync` no longer re-injects/re-executes the player script on every visit (the IIFE re-run was resetting the player module's `instance`, so a second init could not remove the first player and two players stacked)
- ✓ Tests: `ParseCodecInfo` audio-stream parsing, `FfmpegArgumentBuilder` audio-map, `ComputeNextEpisodeIndex` (video suite 169 passing)

### Sub-Phase E: Integration & Quality (Steps 5.19–5.20)

- ✓ Step 5.19 — Cross-Module Integration
  - ✓ `FileUploadedPhotoHandler` with `IPhotoIndexingCallback` (9 image MIME types)
  - ✓ `FileUploadedMusicHandler` with `IMusicIndexingCallback` (15 audio MIME types)
  - ✓ `FileUploadedVideoHandler` with `IVideoIndexingCallback` (12 video MIME types)
  - ✓ `IMediaSearchService` + `MediaSearchResultDto` (cross-module search)
  - ✓ Notification handlers: `AlbumSharedNotificationHandler`, `PlaylistSharedNotificationHandler`, `VideoSharedNotificationHandler`
  - ✓ Dashboard DTOs: `MediaDashboardDto`, `VideoContinueWatchingDto`, `RecentMediaItemDto`
  - ✓ 8 new `CrossModuleLinkType` values (Photo, PhotoAlbum, MusicTrack, MusicAlbum, MusicArtist, Playlist, Video, VideoCollection)
  - ✓ Callback implementations: `PhotoIndexingCallback`, `MusicIndexingCallback`, `VideoIndexingCallback`
  - ✓ `VideoService.CreateVideoAsync` with duplicate detection and event publishing
- ✓ Step 5.20 — Testing & Documentation (test suites complete)
  - ✓ Photos: 119 tests (12 handler + 6 notification + 6 callback = 24 new)
  - ✓ Music: 156 tests (12 handler + 9 notification + 4 callback = 25 new)
  - ✓ Video: 105 tests (12 handler + 9 notification + 10 service + 5 callback = 31 new, replaced 3 basic)
  - ✓ Core: 410 tests (16 new cross-module DTO tests)
  - ✓ Align Photos, Music, and Video collapsed sidebars with the Tracks-style pattern, including layout shrink behavior and persisted collapse state for Video
  - ☐ Security tests, performance tests, admin/user docs — deferred

### Sub-Phase F: Media Content Deduplication (Canonical Data Model)

**Objective:** Eliminate per-user duplication of music/video metadata and binary assets by introducing content-addressed canonical tables shared across all users.

#### Phase 1: Foundation — Shared Cache Infrastructure

- ✓ Create `ContentAddressedStorage` utility in `DotNetCloud.Core/Storage/` (SHA-256 hash-addressed, 2-level directory prefix)
- ✓ Add `ContentHash` property + DB column + index to `Video` entity
- ✓ Add `Files:Storage:MediaCachePath` config key support

#### Phase 2: Music Canonical Deduplication

**Canonical Entity Models (music schema, no OwnerId):**

- ✓ `CanonicalTrack` (ContentHash PK, all intrinsic audio properties, MusicBrainzRecordingId, ISRC, BPM, Composers)
- ✓ `CanonicalAlbum` (Id PK, Title, Year, CoverArtHash, MusicBrainz IDs, TotalDurationTicks)
- ✓ `CanonicalArtist` (Id PK, Name, SortName, MusicBrainzId, Biography, external URLs)
- ✓ `CanonicalGenre` (Id PK, Name unique)
- ✓ `CanonicalTrackArtist` (TrackContentHash + ArtistId composite PK, IsPrimary)
- ✓ `CanonicalTrackGenre` (TrackContentHash + GenreId composite PK)
- ✓ `CanonicalAlbumArtist` (AlbumId + ArtistId composite PK, IsPrimary)

**User Junction Models (per-user, lightweight):**

- ✓ `UserTrack` (Id, OwnerId, FileNodeId, CanonicalTrackHash, CanonicalAlbumId, ContentHash, PlayCount, soft-delete, dates)
- ✓ `UserArtist` (Id, OwnerId, CanonicalArtistId, soft-delete, dates)
- ✓ `UserAlbum` (Id, OwnerId, CanonicalAlbumId, soft-delete, dates)

**EF Core Configurations:**

- ✓ All canonical entity configurations with unique constraints and optimized indexes
- ✓ All user junction configurations with FK cascades and query filters

**DbContext Updates:**

- ✓ `MusicDbContext` — added DbSets and `OnModelCreating` configurations for all canonical + user junction tables

**Album Art Service Updates:**

- ✓ `AlbumArtService` — migrated from per-album-ID file caching to `ContentAddressedStorage` (hash-based dedup, no copy needed for identical art)

**Enrichment Service Updates:**

- ✓ `MetadataEnrichmentService` — uses `ContentAddressedStorage` for album art from Cover Art Archive

**Service Updates:**

- ✓ `MusicAlbumService` — accepts `ContentAddressedStorage`, resolves cover art via content hash

**DI Registration:**

- ✓ `ContentAddressedStorage` registered as singleton in `MusicServiceRegistration.cs`

**Service Migrations (Music — Dual-Write):**

- ✓ `LibraryScanService` — `IndexFileAsync` checks canonical_tracks by ContentHash first, creates canonical records if missing, then creates UserTrack junction + dual-write to old tables
- ✓ `LibraryScanService.TryIndexFromExistingOwnerAsync` — simplified to canonical lookup (no per-user cloning)
- ✓ `LibraryScanService` helpers migrated to canonical tables
- ✓ `TrackService` — all queries join `UserTrack` + `CanonicalTrack`
- ✓ `ArtistService` — all queries join `UserArtist` + `CanonicalArtist`
- ✓ `MusicAlbumService` — all queries join `UserAlbum` + `CanonicalAlbum`
- ✓ `MetadataEnrichmentService` — enrichment writes to canonical tables
- ✓ `MusicIndexingCallback` — simplified via canonical lookup
- ✓ `RecommendationService` — canonical joins for track queries
- ✓ `PlaybackService` — updates `UserTrack.PlayCount`

#### Phase 3: Video Canonical Deduplication

**Canonical Entity Models (video schema, no OwnerId):**

- ✓ `CanonicalVideo` (ContentHash PK, all intrinsic video properties, thumbnail hash, embedded metadata fields)
- ✓ `CanonicalVideoMetadata` (VideoContentHash PK, resolution, codecs, bitrate, container format)
- ✓ `CanonicalTmdbData` (TmdbId PK, TMDB enrichment data, external poster hash)
- ✓ `CanonicalVideoSeries` (Id PK, shared series metadata, poster hash, TMDB IDs)
- ✓ `CanonicalVideoSeason` (Id PK, series FK, season number, poster hash, TMDB data)
- ✓ `CanonicalVideoEpisode` (Id PK, season FK, VideoContentHash, episode number, title)
- ✓ `CanonicalSubtitle` (Id PK, VideoContentHash FK, language, format, content)
- ✓ `CanonicalVideoSeriesItem` (Id PK, SeriesId FK, VideoContentHash, sort order)

**User Junction Models (per-user, lightweight):**

- ✓ `UserVideo` (Id, OwnerId, FileNodeId, CanonicalContentHash, IsFavorite, ViewCount, soft-delete, dates)

**EF Core Configurations:**

- ✓ All canonical/video configurations with unique constraints and optimized indexes

**DbContext Updates:**

- ✓ `VideoDbContext` — added DbSets and configurations for all canonical + user video tables

**Service Migrations (Video — Dual-Write):**

- ✓ `VideoService.CreateVideoAsync` — checks `CanonicalVideos` by ContentHash first, creates `UserVideo` junction
- ✓ `VideoService` — all query methods join `UserVideo` + `CanonicalVideo`
- ✓ `VideoIndexingCallback` — cross-owner lookup via canonical system
- ✓ `VideoThumbnailService` — stores posters in `ContentAddressedStorage` by hash
- ✓ `VideoEnrichmentService` — TMDB enrichment writes to `CanonicalTmdbData` (shared)
- ✓ `VideoSeriesService` — series/season/episode CRUD operates on canonical tables with dual-write
- ✓ `SubtitleService` — subtitles stored in `CanonicalSubtitle` with dual-write

**Phase 3.3 — Per-User Video Collection Tables:**

- ✓ `UserVideoCollection` model (Id, OwnerId, Name, Description, dates)
- ✓ `UserVideoCollectionItem` model (CollectionId, CanonicalContentHash, SortOrder)
- ✓ EF Core configurations with unique constraints and FK cascades
- ✓ `VideoDbContext` updated with new DbSets

**Phase 4.1 — Embedded MusicBrainz ID Extraction:**

- ✓ `AudioMetadata` DTO extended with 9 new fields (MusicBrainzTrackId, MusicBrainzArtistId, MusicBrainzAlbumId, MusicBrainzReleaseGroupId, MusicBrainzReleaseArtistId, MusicBrainzDiscId, ISRC, BPM, Composers)
- ✓ `MusicMetadataService.BuildMetadata` extracts MBIDs from Xiph comments (FLAC/Vorbis) and ID3v2 TXXX frames (MP3)

**Phase 4.2 — ffprobe Container Tag Extraction:**

- ✓ `VideoThumbnailService.ExtractMetadataAsync` extracts `format.tags` (title, IMDB, TMDB, date, language) onto `CanonicalVideo` embedded fields
- ✓ Canonical video metadata stored in `CanonicalVideoMetadata` table

**Phase 4.3 — Direct MBID Lookups:**

- ✓ `MetadataEnrichmentService.EnrichTrackAsync` — 3-level priority: direct MBID → artist MBID search → text search; ±2s duration verification
- ✓ `MetadataEnrichmentService.EnrichAlbumAsync` — 4-level priority: RG MBID → release MBID → artist MBID search → text search
- ✓ `MetadataEnrichmentService.EnrichArtistAsync` — 2-level priority: MBID GET → text search
- ✓ `MetadataEnrichmentService.EnrichAlbumsWithoutArtAsync` — queries canonical albums
- ✓ `IMusicBrainzClient` — new `SearchReleaseGroupByArtistMbidAsync`, `SearchRecordingByArtistMbidAsync`

**Phase 4.4 — TMDB Search Improvements:**

- ✓ `TmdbClient.SearchMovieAsync` uses `&primary_release_year=` + `&include_adult=false`
- ✓ `ITmdbClient`/`TmdbClient` — new `SearchMovieByImdbIdAsync` via `/find/{imdbId}?external_source=imdb_id`
- ✓ `VideoEnrichmentService.ExtractYear` — fixed regex to avoid false positives ("The 400 Blows")
- ✓ `VideoEnrichmentService` — 3-level enrichment priority (EmbeddedTmdbId → EmbeddedImdbId → search)

**Phase 4.5 — TV Series TMDB Enrichment:**

- ✓ TV series search passes `&first_air_date_year=` + `&include_adult=false`
- ✓ Episode-level matching: user episode videos matched to canonical episodes by episode number

**Phase 5 — Service-Layer Verification:**

- ✓ `VideoGrpcServiceImpl` — verified: no direct DbContext access, all through services
- ✓ `MusicGrpcServiceImpl` — verified: no direct DbContext access, all through services
- ✓ `WatchProgressService` — fixed to resolve canonical video IDs
- ✓ `VideoService.MapFromCanonical` — correct canonical + user-junction DTO mapping

**Build Verification:**

- ✓ `dotnet build DotNetCloud.CI.slnf` — zero compilation errors
- ✓ All existing tests pass with updated constructor parameters

---

## Sub-Phase G: Media Whole-File Storage (Photos + Music + Video)

**Reference:** `docs/MEDIA_WHOLE_FILE_STORAGE_PLAN.md`
**Status:** ✅ Implemented + deployed (2026-10-08) — build + unit tests green; read/conversion and GC paths verified live on mint22 (client-side upload + sync checks pending).

**Objective:** Store immutable media (`image/*`, `audio/*`, `video/*`) as a single whole-file blob instead of 4 MB
content-addressed chunks, so reads stream the blob directly with no temp-file reassembly. Documents keep the chunk pipeline.

**Schema:**

- ✓ `FileVersion.IsChunked` (`bool`, default `true`) + `HasDefaultValue(true)` + index `ix_file_versions_is_chunked`
- ✓ PostgreSQL migration `AddFileVersionIsChunked`; SQL Server migration `AddFileVersionIsChunked_SqlServer`
- ✓ `dotnet ef migrations has-pending-model-changes` clean for both providers

**Storage primitives:**

- ✓ `FileStorageClassifier` (`IsImmutableMedia`, `IsWholeFileEligible`) — MIME prefix + extension fallback
- ✓ `IFileStorageEngine.WriteFromStreamAsync` (atomic staged write + rename, length verification, `chmod 600`)
- ✓ `IFileStorageEngine.EnumerateStoragePathsAsync` (`IAsyncEnumerable<string>`)
- ✓ `FileUploadOptions.WholeFileMediaStorage` (default `true`)

**Conversion + serve:**

- ✓ `IWholeFileStorageService` / `WholeFileStorageService` (DB-gated `IsChunked` flip + chunk-mapping release)
- ✓ `ChunkSequenceReadStream` (bounded file handles during reassembly)
- ✓ `DownloadService` — direct blob stream, lazy conversion on first read, ZIP copy, whole-file auto-repair
- ✓ `ChunkedUploadService.CompleteUploadAsync` + `FilesGrpcService.CompleteUpload` convert eligible media
- ✓ `VersionService.RestoreVersionAsync` + gRPC `RestoreVersion` copy `IsChunked` (chunk links only for chunked sources)

**Deletion / GC:**

- ✓ `WholeFileBlobCleanup.DeleteIfUnreferencedAsync` (version/node reference check, trashed nodes included)
- ✓ `TrashCleanupService`, `VersionRetentionEnforcer` (+ all 5 call sites), `UserDeletedEventSubscriber` reap blobs
- ✓ `WholeFileBlobSweepService` — periodic reconciler for unreferenced `files/` blobs and `*.tmp-*` scratch files

**Integrity hardening (2026-10-08):**

- ✓ `IFileStorageEngine.GetLengthAsync` — blob length without opening the file
- ✓ Conversion releases chunks only behind a byte-exact blob: truncated blobs are replaced, the write is verified,
  and the blob is re-verified immediately before the `IsChunked` flip
- ✓ `DownloadService` falls back to chunk reassembly when a whole-file blob is missing but chunks survive
- ✓ `WholeFileBlobIntegrityService` / `WholeFileBlobIntegrityAuditService` — 12-hourly audit of live whole-file
  versions; recoverable vs unrecoverable defects logged + surfaced in the background-service tracker
- ✓ `scripts/audit-whole-file-blobs.sh` — on-demand audit (first production run: 13 whole-file versions, 12 healthy,
  1 unrecoverable)
- ✓ `VideoController` returns `content_unavailable` with an actionable message; player error card shows the server reason
- ✓ `dotnetcloud backup manifest [--output <file>] [--no-chunks] [--storage-root <dir>]` — TSV storage index
  (per-version `file` rows + ordered `blob` rows per chunk) so backups of the extensionless, content-addressed
  storage tree stay interpretable without a live database; reports missing/truncated whole-file blobs
- ✓ `dotnetcloud backup` generates the manifest first and embeds it (`manifest/storage-manifest.tsv`, `--no-manifest`
  opts out) and excludes the backup directory + in-progress archive from the data-directory walk
- ✓ CLI `sudo` re-exec passes the resolved configuration directory as `--config-dir <dir>` (an elevated run previously
  lost `DOTNETCLOUD_CONFIG_DIR` and fell back to `/etc/dotnetcloud`); `--config-dir` is accepted in any position, the
  re-exec repeats the entry assembly for muxer launches (`dotnet dotnetcloud.dll …`), and help/version requests no
  longer prompt for a password (`dotnetcloud backup --help`)

**Tests (938 Files tests green):**

- ✓ Classifier, conversion service, download/ZIP/auto-repair, upload completion (REST + gRPC), blob cleanup,
  retention, sweep, integrity audit, storage-engine write/enumerate/length, model default
- ✓ CLI 180 tests green — storage manifest, backup archive exclusions, `--config-dir` argument handling, sudo re-exec
  argument construction (config directory + muxer entry assembly)
  **Verification:**

- ✓ `dotnet build DotNetCloud.CI.slnf` zero errors with the NuGet audit enabled (`SixLabors.ImageSharp` bumped
  4.0.0 → 4.1.2 to clear the seven advisories published 2026-10-07)
- ✓ Files 926 / Music 387 / Photos 292 / Video 213 / Core.Server 799 tests pass
- ✓ Deployed to mint22 (`sudo ./scripts/deploy.sh --force --verify`: 15/15 targets, hashes verified, migrations applied,
  v0.6.13, `/health/ready` Healthy 14/14)
- ✓ Live (conversion): the Video module host converted 3 pre-existing chunked `.mp4` files on first read
  (`Converted version … (24/15/3 chunk(s) released)`); byte-exact blob sizes; chunk pool 589 M → 428 M; 0 orphan rows
- ✓ Live (orphan sweep): seeded unreferenced + scratch files deleted, referenced blob kept
  (`blob sweep: scanned 6, deleted 1 unreferenced, removed 1 scratch file(s)`)
- ☐ Live (upload + sync): new `.mp4` converts at upload completion; `.docx` stays chunked; delete removes the blob;
  media re-sync shows no content-hash change — needs a client-side check

---

## Final Release: Blazor-Side Fixes (2026-08-02)

**Objective:** Pre-release polish batch — media scan efficiency, SyncTray sleep resilience, and UI/UX cleanup.

### Media Scan — Skip Already-Enriched Content

- ✓ `DailyVideoEnrichmentService` — skips videos that already have a TMDB ID (`CanonicalTmdbData` present), preventing daily re-enrichment of videos with good metadata
- ✓ `VideoEnrichmentBackgroundQueue` — enrichment worker no longer re-fetches metadata for videos that already have TMDB enrichment data
- ✓ Music enrichment — verified 30-day `LastEnrichedAt` cooldown is respected across all enrichment paths (no daily re-fetch of enriched albums/artists/tracks)

### SyncTray — Wake-From-Sleep Handling

- ✓ New `SyncResumeService` background service — detects OS resume (Windows `SystemEvents.PowerModeChanged` + Linux `SIGCONT`) and restarts sync engines with fresh connections
- ✓ Registered in SyncTray DI (`App.axaml.cs`); disposed cleanly on shutdown
- ✓ SyncTray tests pass (123)

### UI Cleanup — Sign Out / Logout

- ✓ Removed redundant "Sign out" link from home page (`Home.razor`) — topbar "Logout" is the single logout path
- ✓ Topbar Logout now opens a confirmation modal (`ConfirmDialog`) before signing out — new `LogoutButton` component + `logout-confirm.js` helper

### Video Metadata — Manual Edit (parity with Music)

- ✓ Backend: `VideoDto` extended with editable metadata fields (Title, Overview, Year, Genres, TmdbRating)
- ✓ `IVideoService.UpdateMetadataAsync` + `VideoService` implementation (canonical tables, dual-write)
- ✓ `VideoController` — `PUT /api/v1/videos/{videoId}/metadata` endpoint
- ✓ New `VideoMetadataEditDialog` component — edit title/overview/year/genres, re-fetch from TMDB (`force`)
- ✓ Wired into `VideoPage` detail view with "Edit Metadata" action

**Verification:** Full solution build `DotNetCloud.CI.slnf` ✅ (0 errors). Tests: Video 154 ✅, Music 382 ✅, SyncTray 123 ✅, UI.Shared 62 ✅.

## Video — Fast-Track Enrichment for Small Uploads (2026-08-28)

**Objective:** When a user adds ≤5 videos in quick succession, TMDB metadata/posters are fetched in minutes instead of waiting for the daily enrichment job. Larger batches (>5) keep the existing daily-job behavior.

### Fast-Track Enrichment

- ✓ `VideoEnrichmentJob` — extended with optional `VideoIds` (scoped job) and `IsFastTrack` flag
- ✓ `VideoEnrichmentBackgroundService` — `RunFastTrackAsync` enriches only the specified video IDs; fast-track jobs skip scan-progress reporting, never touch the user's scan cancellation token, and skip the series-enrichment pass
- ✓ `QuickVideoEnrichmentService` — module-host background service that polls for recently added unenriched videos and enqueues a scoped fast-track job for quiet bursts of 1–5 videos
- ✓ `QuickVideoEnrichmentPolicy` — pure decision logic (threshold 5, 60s quiet period, 10min lookback, 30s poll interval)
- ✓ Registered in `AddVideoServices` only (module host), NOT in `AddVideoUiServices`
- ✓ Tests: `QuickVideoEnrichmentPolicyTests`, `QuickVideoEnrichmentServiceTests`, `VideoEnrichmentBackgroundServiceTests` (18 new tests)

**Verification:** Full solution build `DotNetCloud.CI.slnf` ✅ (0 errors). Video tests 209 ✅.

---

## Phase 9: AI Assistant

### Step 9.1 — Core AI Interfaces & Module Scaffold

- ✓ `ILlmProvider` capability interface in `DotNetCloud.Core/Capabilities/`
- ✓ Core DTOs: `LlmRequest`, `LlmResponse`, `LlmResponseChunk`, `LlmModelInfo`, `LlmMessage` in `DotNetCloud.Core/AI/`
- ✓ `AiModule` (IModuleLifecycle) + `AiModuleManifest` (IModuleManifest)
- ✓ Models: `Conversation`, `ConversationMessage`
- ✓ Events: `ConversationCreatedEvent`, `ConversationMessageEvent`, `ConversationCreatedEventHandler`
- ✓ Service interfaces: `IAiChatService`, `IOllamaClient`
- ✓ `manifest.json` for AI module

### Step 9.2 — Data Layer & Ollama Provider

- ✓ `AiDbContext` with EF Core (Conversation + ConversationMessage entities)
- ✓ Entity configurations: `ConversationConfiguration`, `ConversationMessageConfiguration`
- ✓ `OllamaClient` — HTTP client for Ollama REST API (chat, streaming, model listing, health)
- ✓ `AiChatService` — Conversation management, message persistence, LLM routing
- ✓ `AiServiceRegistration` — DI setup with configurable Ollama base URL
- ✓ `IAiSettingsProvider` / `AiSettingsProvider` — DB-backed settings with IConfiguration fallback

### Step 9.3 — Module Host & REST API

- ✓ `DotNetCloud.Modules.AI.Host` — Standalone web host (Program.cs)
- ✓ `AiChatController` — REST API: conversations CRUD, send message, streaming SSE, model listing
- ✓ `AiHealthCheck` — Ollama connectivity health check
- ✓ `InProcessEventBus` — Standalone event bus for module isolation
- ✓ `appsettings.json` configured for Ollama (default `http://localhost:11434/`), default model `gpt-oss:20b`

### Step 9.4 — Unit Tests

- ✓ `AiModuleTests` — Module lifecycle (7 tests)
- ✓ `AiChatServiceTests` — Conversation CRUD, message sending, model listing (11 tests)
- ✓ `OllamaClientTests` — HTTP client with mocked handler (7 tests + 3 additional)
- ✓ All 28 tests passing

### Step 9.5 — Blazor UI Chat Panel

> **Superseded 2026-11-09 by Step 9.9:** the chat UI is now served by the module host inside a
> sandboxed iframe (`/apps/dotnetcloud.ai/`); the in-core Blazor page was deleted.

- ✓ Chat-style AI assistant panel component (`AiChatPage.razor`, mounted at `/apps/ai`)
- ✓ Streaming response rendering (gRPC streaming via `SendMessageStreamingAsync`, "Generating…" indicator, live reasoning block)
- ✓ Conversation history sidebar (list, new chat, rename, delete)
- ✓ Queue-position status ("In queue: position X of Y") + **Abort/Cancel button** while queued/generating (FIFO queue, 2026-09-01)
- ✓ Auto-scroll to the newest streamed token (collocated `AiChatPage.razor.js`, 2026-09-01)
- ✓ Model selection moved to admin-configured `DefaultModel` — user-facing model selector intentionally removed (per `docs/AI_REQUEST_QUEUEING_PLAN.md`)

### Step 9.6 — Admin Settings & Multi-Provider Support

> **Superseded 2026-11-09 by Step 9.9:** the settings now live in the core's module settings plane
> (`dotnetcloud.ai`), encrypted at rest, and are edited from the module's admin page; the Blazor
> admin component and the `SystemSettings` seeds were removed.

- ✓ `AiAdminSettingsViewModel` — Settings model (Provider, ApiBaseUrl, ApiKey, OrgId, DefaultModel, MaxTokens, Timeout)
- ✓ `AiAdminSettings.razor` / `.razor.cs` — Blazor admin settings page with provider-aware UI
- ✓ `IAiSettingsProvider` / `AiSettingsProvider` — DB-backed settings (SystemSettings table) with IConfiguration fallback
- ✓ `OllamaClient` uses dynamic base URL from `IAiSettingsProvider` (no restart needed)
- ✓ `AiChatController` uses `IAiSettingsProvider` for default model
- ✓ Fix system settings persistence under global no-tracking EF configuration so `/admin/settings` updates and deletes save correctly in production
- ✓ DB seed: 7 AI settings in `DbInitializer` (Provider, ApiBaseUrl, ApiKey, OrgId, DefaultModel, MaxTokens, RequestTimeoutSeconds)
- ✓ `DbInitializer` upgraded to backfill missing settings on existing databases
- ✓ Provider selection: Ollama (local), OpenAI, Anthropic
- ✓ Auth fields shown/hidden based on provider (Ollama = no key needed, cloud = key required)
- ☐ Full OpenAI-compatible request routing (header auth, different API paths)
- ☐ Full Anthropic-compatible request routing
- ☐ Per-user API key storage (encrypted)
- ☐ Rate limiting per user

### Step 9.7 — Module Integration (Pending)

- ☐ Notes module: summarize, expand, translate, grammar check
- ☐ Chat module: message summarization, smart replies
- ☐ Files module: content summarization, document Q&A

### Step 9.8 — Android AI Tab: Rich Markdown Rendering

- ✓ Markdig pinned as a direct dependency in `DotNetCloud.Client.Android.csproj` (CPM 1.3.2)
- ✓ `Ai/MarkdownHtmlFormatter.cs` — pure Markdig → themed HTML document renderer (CommonMark + tables + lists; raw HTML escaped; CSP `default-src 'none'`)
- ✓ `Converters/MarkdownHtmlConverters.cs` — `MarkdownHtmlConverter` + `IsRichMarkdownConverter`
- ✓ `Controls/MarkdownWebView.cs` — auto-height WebView; http/https links open in the system browser; all other navigation blocked
- ✓ `Controls/MarkdownWebView.cs` — built-in conversion hint + working auto-height: the render is probed (document token → painted via `requestAnimationFrame`, then measured) instead of relying on `Navigated`, which MAUI suppresses for inline HTML. While the WebView converts the document, the control keeps the **raw text** (same lightweight formatter the streaming bubble uses) on top of it with a "Rendering…" spinner hint, so the answer never appears as a blank or clipped bubble (2026-09-17)
- ✓ `AiPage.xaml` — completed assistant messages render as HTML (WebView) when they contain block Markdown; inline-only messages stay on the lightweight `Label`/`FormattedString` path; streaming bubble unchanged
- ✓ `MarkdownHtmlFormatterTests` — headings, lists, tables, fenced code, raw-HTML escaping, `NeedsHtmlRendering`
- ✓ Stream-silence watchdog only arms after the first content/thinking chunk — a slow cold Ollama model load (gemma4:12b can take >60s to the first token) no longer cancels the request (mirrors Blazor `AiChatPage`; Android `AiViewModel`, 2026-09-01)
- ✓ "Generating…" indicator now keyed on the **answer** text, not on thinking: with a reasoning model the thought-process block fills in within seconds, and the old `string.IsNullOrEmpty(StreamingThinking)` guard suppressed the indicator for the whole reasoning phase — the answer area sat blank for minutes with no sign of progress (2026-09-17)

### Step 9.9 — Sandboxed module (Track C, 2026-11-09)

- ✓ **Data plane:** `AiDbContext` is schema-neutral and both provider migration sets carry no schema qualification or `CREATE SCHEMA`; `AiDbInitializer` baselines an adopted schema with an empty history and then self-migrates into the provisioned schema.
- ✓ **Sandboxed host:** `module.json` topology, module-private DataProtection ring under `DOTNETCLOUD_MODULE_DATA_DIR`, scoped connection string, no cookie scheme (identity is the core-signed `dnc-user-assertion`), `AiExceptionFilter` answers 401 (not 500) without an assertion, and the core database is no longer opened.
- ✓ **Manifest v2:** publisher `dotnetcloud`, `dataStore: "isolated"`, `handlesUserErasure: true`, capabilities narrowed to `IAuditLogger`, no consent scopes (audit exposes no personal data), no cross-module events, iframe app + Home-page widget, Material icon `smart_toy`.
- ✓ **Settings plane:** the seven provider settings now live in `ModuleSettings` (`dotnetcloud.ai`) and are read through the module API; secret `ApiKey` is encrypted by the core (`IModuleSettingCipher`) and never returned by a listing. Admin API `GET/PUT/DELETE api/v1/core/admin/modules/{id}/settings` + a module-detail settings panel edit them. The obsolete `SystemSettings` seeds were removed.
- ✓ **Module-hosted UI:** `wwwroot/index.html` + `assets/ai-ui.js`/`.css` (streaming chat, queue position, thought-process block, abort, rename/delete, copy as Markdown/formatted, in-frame help) and `wwwroot/widget/` (conversation count + last activity via the new `GET api/v1/ai/conversations/stats`). The markdown renderer escapes everything and only emits text nodes and a fixed element set.
- ✓ **Erasure:** `AiUserErasureHandler` deletes conversations (including soft-deleted ones) and their messages, idempotently per request id.
- ✓ **Decoupled:** no `Core.Server`/`UI.Web`/CLI reference remains; the Blazor chat/admin/help components and the `DotNetCloud.Modules.AI.Widget` project are deleted and the library is a plain class library.
- ✓ **Tests:** model-drift/schema-neutrality guards, erasure matrix, UI asset guards, shipped-manifest v2 assertions, settings-store secret/list/delete tests, admin module service tests — 53 AI tests and the full CI suite green.
- ✓ **Packaged:** `dotnetcloud.ai` 2.0.0 packs deterministically and self-verifies (`pack` → `inspect`: manifest v2, LICENSE/README/CHANGELOG, both RIDs, wwwroot app + widget + bridge).
- ✓ **Live install (2026-11-09, dev server):** startup adopted the legacy `ai` schema (`sandboxStatus: Active`, 1 conversation preserved) and 15/15 modules reported healthy; the signed 2.0.0 package then installed over the bundled copy (`trustTier: Store`) and stayed healthy.
- ✓ **Capabilities:** the manifest declares `IAuditLogger` + `IModuleSettings` (`GetSetting` is capability-gated); a **Capabilities** panel (grant/revoke, audited) was added to the module detail page because store-tier modules are never auto-granted.
- ✓ **Auth gate:** `AiRequireUserAssertionFilter` requires a verified assertion on every REST action; the live API answers 401 without one (this closed a regression where `health/ollama` and `settings` were anonymous after the cookie scheme was removed).
- ✓ **Settings migration:** `ModuleSettingsPlaneMigrator` moves a converted module's existing `SystemSettings` values into the module settings plane at startup (credentials as secrets, no overwrite, empty values skipped) and removes the stale rows; live run copied 4 values and removed 7 rows, so the operator's `DefaultModel` and provider endpoint are honoured again. Six tests.
- ✓ **Dark mode:** module frames now follow the shell's `dark-mode` class (the host read a `data-theme` attribute the shell never sets) and a `MutationObserver` pushes `dnc:theme` live; documented in `MODULE_UI_HOSTING.md` §4 with a drift-guard test.
- ✓ **Full-bleed module pages:** `app.css` no longer caps the module iframe at the 1400px reading width (the opt-out only matched in-core layouts, which are invisible from the shell); guarded by `ModuleAppPageLayoutTests`.

### Step 9.10 — Context management, file access and admin operations (in progress — `docs/AI_CONTEXT_AND_ACCESS_PLAN.md`, 2026-12-25)

- ✓ Ollama settings applied (q8_0 KV cache, fit target 512 MiB, keep-alive 30m, explicit parallel / loaded-model limits) and verified — 2026-12-31 on monolith: 49/49 layers on GPU at 65 536 ctx, KV q8_0 (544 + 255 MiB), prefill 491 tok/s, decode 62.2 tok/s, warm reload 8.2 s, `n_slots = 1`; 581 MiB free VRAM with Samsung Magician exited (268–338 MiB with it running); `OLLAMA_HOST` kept at `0.0.0.0` for the cloud module host
- ✓ Token-based context budget replacing the 48 000-char truncation; `prompt_eval_count` persisted per message
- ✓ `IAiContextManager`: four compaction trigger points, session-state block, rolling summary, watermark; background queue lane
- ✓ Context usage indicator (current / allowed total) in the chat UI, SSE `context` frames and the **Compact now** button
- ✓ Files prerequisite: module-facing list/download resolve through `IPermissionService` (shares visible, incl. folder inheritance)
- ✓ Tool-calling plumbing (Core DTOs, proto, entity columns + PostgreSQL/SQL Server migrations, `OllamaChatRequest.tools`, capped tool executor with result trimming, `AiChatService` agent loop, Ollama round-trip tests)
- ✓ Arithmetic tools (`docs\AI_CONTEXT_AND_ACCESS_PLAN.md` Part F): `calculate(expression)` (decimal, in-module) and `table_sum(source, sheet, column)` (CSV/TSV, ODS, XLSX, reconciliation flag) — 2026-12-31 merged `main` into the branch and ported both onto the main `IAiTool` contract (`Services/Tools/CalculateTool.cs`, `TableSumTool.cs`, `DecimalExpressionEvaluator`, `SpreadsheetModel`, `SpreadsheetReaders`), registered in `AiServiceRegistration`, prompt rule `ArithmeticToolsKnowledge` in `AiContextPromptBuilder`, `AiToolDefaults.MaxSchemaTools` 12 → 14; AI tests 327 pass. Live F4 acceptance still pending
- ☐ Default grounding system prompt — the B10 text in `docs\AI_CONTEXT_AND_ACCESS_PLAN.md`
- ☐ `web_search` + Tier-1 tools (`current_datetime`, `extract_text`, `my_profile`)
- ☐ `web_search` tool-loop evidence (18/18 Woolaroc with tools vs 0/21 without; checkbook 6/6 with `table_sum`)
- ✓ AI file tools (`files.search/list/get_meta/read`) behind `IFileDirectory` + `files:read` consent, untrusted document wrapping, per-access audit, bounded text reads and consent-required SSE prompt
- ✓ `AiGrpcService` moved onto the user-assertion accessor
- ✓ `DotNetCloud.Admin.Operations` library + `IAdminOperations` capability (Administrator role check), allowlist, confirmation, audit, admin mode, admin-mode toggle/confirmation UI, `Conversation.Mode` + `AdminOperationConfirmations` migrations, AI + core tests
- ✓ AI access & tools plan Part A (`docs/AI_ACCESS_AND_TOOLS_PLAN.md`): `files.create` / `files.append` / `files.update` behind `IFileWriter` + `files:write` consent with two-phase `FileWriteConfirmations` (PostgreSQL + SQL Server migrations), SSE/REST/UI prompt card, audit, bounds, payload hash, 3-write budget; manifest 2.2.0 + CHANGELOG
- ✓ Part B: shared `AdminOperationCatalog` (23 allowlisted ops, ReadOnly/Mutating/Destructive risk tiers, typed module/component arguments, no shell/path args), core extended handlers (data stores, default content, backups), grouped admin tools (`admin.module`, `admin.logs`, `admin.system`, `admin.maintenance`) + `admin.cli.help`, session-state hint, schema cap test
- ✓ Part C: user-assertion renewal (`RenewUserAssertion` RPC, `iat` + `Renew`, 12 h `ui` / 1 h chain caps, SDK refresh interceptor + 45 s keep-alive, AI completion queue carries the holder)
- ✓ Part D: `ExtractFileText` / `ExtractSheet` / `SearchContent` RPCs (+ REST façade), `files.read_document` / `files.sheet` / `files.search_content` / `files.read_many` tools, 6-read budget, 11-tool chat schema cap
- ✓ CI test fixes after AI 2.2.0 (2026-12-27): shipped-manifest guard expects `IFileWriter` for `dotnetcloud.ai`; `EnqueueBackgroundAsync_NeverJumpsAnInteractiveItem` keeps the second interactive item gated while asserting, so the background item cannot start before the continuation is scheduled
- ☐ Live verification of the above (pack `dotnetcloud.ai` 2.2.0, grant `IFileWriter`, approve `files:write`, end-to-end chat checks)

---

## Phase 6: Email & Bookmarks

### Phase 6.1 — Skeletons + Contracts ✅

#### Step 6.1.1 — NuGet Packages

- ✓ MailKit 4.16.0, Google.Apis.Gmail.v1 1.73.0.3987, Google.Apis.Auth 1.73.0, AngleSharp 0.17.1
- ✓ All packages added to Directory.Packages.props

#### Step 6.1.2 — Bookmarks Module Projects

- ✓ `DotNetCloud.Modules.Bookmarks/` — Core project (SDK=Razor, net10.0)
- ✓ `DotNetCloud.Modules.Bookmarks.Data/` — Data project (SDK=default, net10.0)
- ✓ `DotNetCloud.Modules.Bookmarks.Host/` — Host project (SDK=Web, net10.0)
- ✓ BookmarksModuleManifest.cs — Id="dotnetcloud.bookmarks"
- ✓ BookmarksModule.cs — IModuleLifecycle
- ✓ Models: BookmarkFolder, BookmarkItem, BookmarkPreview
- ✓ Events: BookmarkCreatedEvent, BookmarkUpdatedEvent, BookmarkDeletedEvent
- ✓ Services: IBookmarkService, IBookmarkFolderService, IBookmarkImportExportService, IBookmarkPreviewService
- ✓ UI: \_Imports.razor, BookmarksPage.razor (minimal shell)
- ✓ manifest.json

#### Step 6.1.3 — Email Module Projects

- ✓ `DotNetCloud.Modules.Email/` — Core project (SDK=Razor, net10.0)
- ✓ `DotNetCloud.Modules.Email.Data/` — Data project (SDK=default, net10.0)
- ✓ `DotNetCloud.Modules.Email.Host/` — Host project (SDK=Web, net10.0)
- ✓ EmailModuleManifest.cs — Id="dotnetcloud.email"
- ✓ EmailModule.cs — IModuleLifecycle
- ✓ Models: EmailAccount, EmailMailbox, EmailThread, EmailMessage, EmailAttachment, EmailRule, EmailRuleConditionGroup, EmailRuleCondition, EmailRuleAction
- ✓ Events: 6 event types (AccountAdded/Removed, ThreadCreated, MessageReceived, Sent, RuleTriggered)
- ✓ Services: IEmailAccountService, IEmailProvider, IEmailRuleService, IEmailSyncService, IEmailSendService
- ✓ EmailCredentialEncryptionService — IDataProtector with per-user sub-purpose
- ✓ UI: \_Imports.razor, EmailPage.razor

#### Step 6.1.4 — Infrastructure Wiring

- ✓ Both modules added to DotNetCloud.sln and DotNetCloud.CI.slnf
- ✓ Core.Server/Program.cs — DbContext registrations, service registrations, Blazor assembly references
- ✓ Core.Server.csproj — Project references for all 6 new projects
- ✓ ErrorCodes.cs — 18 new error codes (Bookmarks + Email)
- ✓ Build: 0 errors

### Phase 6.2 — Bookmarks CRUD ✅

#### Step 6.2.1 — Service Implementation

- ✓ BookmarkService — Full CRUD with soft-delete, URL normalization, search event publishing
- ✓ BookmarkFolderService — Full CRUD with cascade soft-delete
- ✓ BookmarkImportExportService — HTML import (Netscape format) and export with AngleSharp

#### Step 6.2.2 — REST API

- ✓ BookmarksController — List/Get/Create/Update/Delete/Search for bookmarks and folders
- ✓ Import/Export endpoints
- ✓ Preview endpoints (Fetch/Get)
- ✓ Envelope response format following existing module patterns

#### Step 6.2.3 — Search Integration

- ✓ SearchIndexRequestEvent published after Create (Index), Update (Index), Delete (Remove)
- ✓ BookmarksSearchableModule — ISearchableModule for Bookmark entities

#### Step 6.2.4 — Database

- ✓ EF Core migration: InitialCreate generated for BookmarksDbContext

### Phase 6.3 — Bookmarks Rich Previews ✅

#### Step 6.3.1 — SafeUrlFetcher

- ✓ SSRF-safe HTTP pipeline: scheme validation, IP blocklist, DNS re-validation
- ✓ Custom ConnectCallback for socket-level IP validation
- ✓ Manual redirect loop (max 5), each redirect re-validated
- ✓ Timeouts: Connect=5s, Overall=15s
- ✓ Response size limit: 1 MB
- ✓ Content-Type whitelist: text/html, application/xhtml+xml

#### Step 6.3.2 — BookmarkPreviewFetchService

- ✓ AngleSharp HTML parsing with OG/Twitter card extraction
- ✓ Metadata priority: OG → Twitter → standard HTML elements
- ✓ Favicon, preview image, canonical URL resolution
- ✓ Auto-update bookmark title if user hasn't set custom one
- ✓ Stale preview refresh: background batch refresh (7+ days old, 50 per batch)

### Phase 6.4 — Email Account Management ✅

- ✓ EmailAccount CRUD with credential encryption (EmailAccountService + EmailCredentialEncryptionService)
- ✓ ImapSmtpEmailProvider — IMAP/SMTP operations via MailKit
- ✓ GmailEmailProvider — Gmail API operations via Google.Apis.Gmail.v1
- ✓ Gmail OAuth start/complete endpoints (configuration-based)
- ✓ EF Core migration: InitialCreate generated for EmailDbContext
- ✓ Account management UI (Blazor) — Add IMAP/SMTP and Gmail OAuth forms in EmailPage.razor

### Phase 6.5 — Email Sync Ingest ✅

- ✓ IEmailProvider abstraction with ImapSmtpEmailProvider and GmailEmailProvider
- ✓ EmailSyncBackgroundService with PeriodicTimer (5-min interval)
- ✓ Mailbox discovery, sync status tracking, provider-to-DB upsert
- ✓ Full MIME message normalization to EmailMessage/EmailThread entities — Thread building via Message-Id/In-Reply-To/References headers, body preview extraction with MIME part traversal, attachment records, deleted message detection, sync watermark tracking in both ImapSmtpEmailProvider + GmailEmailProvider
- ✓ Thread UI (Blazor) — Thread list and thread detail with message display in EmailPage.razor

### Phase 6.6 — Send/Compose ✅

- ✓ SMTP send via ImapSmtpEmailProvider (MailKit SmtpClient)
- ✓ Gmail send via GmailEmailProvider (Gmail API)
- ✓ EmailSendService — resolves provider, creates sent-message record, publishes EmailSentEvent
- ✓ Compose UI with contact autocomplete (Blazor) — EmailComposeForm with recipient parsing, subject, body in EmailPage.razor

### Phase 6.7 — Rules/Filters ✅

- ✓ Email rule evaluation engine (priority-ordered, All/Any condition match, stop-processing flag)
- ✓ Rules CRUD API + nested condition groups/conditions/actions
- ✓ Manual rule run (RunRulesAsync) against unread messages
- ✓ Provider action application (mark read, move, label, archive, star)
- ✓ Rule editor UI (Blazor) — EditRuleForm with condition group builder and action selector in EmailPage.razor

### Phase 6.8 — Search Integration ✅

- ✓ ISearchableModule for Email (EmailSearchableModule — EmailThread entities)
- ✓ ISearchableModule for Bookmarks (BookmarksSearchableModule — Bookmark entities)
- ✓ SearchIndexRequestEvent published on bookmark CRUD
- ✓ SearchIndexRequestEvent published on email thread creation/update during sync (both providers)
- ✓ EmailSentEvent + EmailRuleTriggeredEvent published for search indexing
- ✓ Cross-module search quality verification — Both ISearchableModule implementations verified, search index events fire from all CRUD/sync paths, IEventBus wired into both email providers

### Phase 6.9 — Email Attachments ✅

- ✓ `IAttachmentStorage` interface with `StoreAsync`, `OpenReadAsync`, `DeleteAsync`, `GetSizeAsync`
- ✓ `AttachmentStorageResult` record (StorageKey, ContentHash, Size, StoredAt)
- ✓ `FileSystemAttachmentStorage` — content-addressable SHA-256 prefix directory storage
- ✓ `AttachmentStorageOptions` with configurable base path and 25 MB max size
- ✓ Services registered in EmailServiceRegistration.cs (IAttachmentStorage, CleanupTempAttachmentsBackgroundService)
- ✓ IMAP sync downloads attachment content via MimeKit, stores via IAttachmentStorage, populates StorageKey/ContentHash
- ✓ Gmail sync downloads attachment content via Gmail API `Users.Messages.Attachments.Get`, stores via IAttachmentStorage
- ✓ Inline image (Content-ID) support for both providers
- ✓ `GET /api/v1/email/attachments/{attachmentId}/download` endpoint with ownership verification
- ✓ `POST /api/v1/email/upload-attachment` endpoint with 25 MB limit enforcement
- ✓ `POST /api/v1/email/attachments/{attachmentId}/detach` endpoint publishing `EmailAttachmentDetachedEvent`
- ✓ `IEmailApiClient` / `EmailApiClient` — DownloadAttachmentAsync, UploadAttachmentAsync, DetachAttachmentAsync
- ✓ `EmailSendRequest.Attachments` property + `EmailAttachmentRef` record for outbound attachments
- ✓ IMAP/SMTP SendAsync with MIME multipart attachment support via MimeKit BodyBuilder
- ✓ Gmail SendAsync switched from manual string MIME to MimeKit with attachment support
- ✓ EmailSendService persists attachment records after successful send
- ✅ Compose form attachment UI (EmailComposeForm.razor): InputFile upload, attachment chips with remove, upload progress indicator
- ✓ Clickable attachment download chips with file type icons and formatted size in EmailPage.razor
- ✓ "Save to Files" (detach) button on attachment chips
- ✓ `EmailAttachmentDetachedEvent` registered in EmailModuleManifest
- ✓ `CleanupTempAttachmentsBackgroundService` — hourly cleanup of orphaned files older than 24h
- ✓ EmailSearchableModule includes attachment filenames in searchable content
- ✓ Attachment UI styling: download chips, compose attachment items, upload progress, save-to-files button
- ✓ Build: 0 errors, all email tests pass

---

## Phase 8: Full-Text Search Module (from FULL_TEXT_SEARCH_IMPLEMENTATION_PLAN.md)

### Phase 2: Search Module Scaffold ✅

#### Step 2.1 — Project Structure

- ✓ `DotNetCloud.Modules.Search/` — Business logic project (.csproj, services, extractors, events)
- ✓ `DotNetCloud.Modules.Search.Data/` — EF Core data project (.csproj, models, configurations, DbContext)
- ✓ `DotNetCloud.Modules.Search.Host/` — gRPC host + REST controllers (.csproj, Program.cs, proto, controllers)
- ✓ All 3 projects added to solution

#### Step 2.2 — SearchDbContext & Index Table Model

- ✓ `SearchIndexEntry` entity (Id, ModuleId, EntityId, EntityType, Title, Content, Summary, OwnerId, OrganizationId, CreatedAt, UpdatedAt, IndexedAt, MetadataJson)
- ✓ `IndexingJob` entity (Id, ModuleId, Type, Status, StartedAt, CompletedAt, DocumentsProcessed, DocumentsTotal, ErrorMessage)
- ✓ `SearchIndexEntryConfiguration` — Composite unique index, owner/org/module/type/date indexes
- ✓ `IndexingJobConfiguration` — Status/Type as string conversion, status/module indexes
- ✓ `SearchDbContext` — DbSets for SearchIndexEntries and IndexingJobs

#### Step 2.3 — Provider-Specific ISearchProvider Implementations

- ✓ `PostgreSqlSearchProvider` — ILIKE fallback (native tsvector/tsquery for production PostgreSQL)
- ✓ `SqlServerSearchProvider` — Contains() fallback (native FREETEXT for production SQL Server)
- ✓ All providers: IndexDocument (upsert), RemoveDocument, Search (with pagination, sorting, facets, permission scoping), ReindexModule, GetIndexStats

#### Step 2.4 — SearchModuleManifest & SearchModule

- ✓ `SearchModuleManifest` — Id: "dotnetcloud.search", Name: "Search", Version: "1.0.0"
- ✓ `SearchModule` — IModuleLifecycle implementation with Initialize/Start/Stop/Dispose
- ✓ Event subscription: SearchIndexRequestEvent handler registered on init

#### Step 2.5 — Services

- ✓ `SearchQueryService` — Query execution wrapper with empty-query short-circuit, stats, reindex delegation
- ✓ `ContentExtractionService` — Orchestrates IContentExtractor instances, MIME type selection, content truncation (100KB max)
- ✓ `SearchIndexingService` — Channel<T>-based background queue (capacity 1000), processes index/remove events
- ✓ `SearchReindexBackgroundService` — BackgroundService, 24h interval, creates IndexingJob records

#### Step 2.6 — Content Extractors

- ✓ `PlainTextExtractor` — text/plain, text/csv
- ✓ `MarkdownContentExtractor` — text/markdown with regex-based syntax stripping
- ✓ `PdfContentExtractor` — application/pdf via PdfPig
- ✓ `DocxContentExtractor` — DOCX via DocumentFormat.OpenXml
- ✓ `XlsxContentExtractor` — XLSX via DocumentFormat.OpenXml (shared string table resolution)

#### Step 2.7 — Event Handler

- ✓ `SearchIndexRequestEventHandler` — Handles SearchIndexRequestEvent (Remove action via ISearchProvider)

#### Step 2.8 — gRPC & REST

- ✓ `search_service.proto` — 5 RPCs: Search, IndexDocument, RemoveDocument, ReindexModule, GetIndexStats
- ✓ `SearchGrpcService` — gRPC service implementation delegating to SearchQueryService/ISearchProvider
- ✓ `SearchControllerBase` — Base controller with auth, CallerContext, envelope helpers
- ✓ `SearchController` — REST endpoints: GET /search, GET /suggest, GET /stats, POST /admin/reindex, POST /admin/reindex/{moduleId}
- ✓ `InProcessEventBus` — Standalone event bus for module isolation

#### Step 2.9 — Host Program.cs

- ✓ Service registration (module, DbContext, event bus, providers, extractors, services, gRPC, REST, health checks)
- ✓ Middleware pipeline (gRPC, controllers, health, info endpoint)

#### Step 2.10 — Comprehensive Tests

- ✓ `DotNetCloud.Modules.Search.Tests` project (MSTest 4.1.0 + Moq 4.20.72, InMemory EF Core)
- ✓ `SqlServerSearchProviderTests` — Index, upsert, remove, search (text match, pagination, sort, facets, permission scoping, metadata), reindex, stats (32 tests)
- ✓ `SearchQueryServiceTests` — Empty query, valid query delegation, null query, stats, reindex (5 tests)
- ✓ `ContentExtractionServiceTests` — Supported/unsupported MIME types, null handling, extractor errors, truncation, CanExtract (10 tests)
- ✓ `PlainTextExtractorTests` — CanExtract (text/plain, text/csv, case-insensitive), extract text, CSV, empty, unicode (9 tests)
- ✓ `MarkdownContentExtractorTests` — CanExtract, strip headings/bold/italic/links/images/code blocks/inline code/blockquotes/lists/strikethrough/horizontal rules, metadata, StripMarkdown edge cases (17 tests)
- ✓ `SearchIndexingServiceTests` — Enqueue, process remove, process index, unknown module, document not found, pending count, dispose, stop without start (8 tests)
- ✓ `SearchIndexRequestEventHandlerTests` — Remove action, index action, null provider (3 tests)
- ✓ `SearchModuleTests` — Manifest properties, lifecycle (init/start/stop/dispose), event bus subscription/unsubscription, initial state, null context (10 tests)
- ✓ `SearchModuleManifestTests` — All manifest properties and counts (9 tests)
- ✓ `SearchDbContextTests` — CRUD for SearchIndexEntry and IndexingJob, all fields persisted, nullable fields, status transitions, auto-generated IDs (9 tests)
- ✓ All 116 tests passing

### Phase 3: Module Search API Integration ✅

#### Step 3.1 — Search RPCs Added to Module Protos

- ✓ `files_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument
- ✓ `chat_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument
- ✓ `notes_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument
- ✓ `contacts_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument
- ✓ `calendar_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument
- ✓ `photos_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument
- ✓ `music_service.proto` — GetSearchableDocuments, GetSearchableDocument, MusicSearchableDocument
- ✓ `video_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument
- ✓ `tracks_service.proto` — GetSearchableDocuments, GetSearchableDocument, SearchableDocument

#### Step 3.2 — gRPC Service Implementations for Search RPCs

- ✓ `FilesGrpcService` — Maps FileNode entities to SearchableDocument
- ✓ `ChatGrpcService` — Maps Message entities to SearchableDocument
- ✓ `NotesGrpcService` — Maps Note entities to SearchableDocument
- ✓ `ContactsGrpcService` — Maps Contact entities to SearchableDocument

---

## Database / Server Outage Resilience ✅

> **Canonical plan:** `docs/DB_OUTAGE_RESILIENCE_PLAN.md` — branch `fix/database-offline-recovery`. Implemented 2026-08-23. When the database server or DotNetCloud service goes offline: Core.Server keeps the process alive, fails fast (HTTP 503) and auto-reconnects; module hosts stay running and report degraded via health checks; Android shows a global offline banner, serves cached reads, queues writes and auto-flushes on recovery; SyncTray classifies failures as `Offline` (gray tray icon), backs off exponentially and auto-recovers.

### Phase A — Centralized DB Resilience Policy

- ✓ `DbResiliencePolicy` helper (`src\Core\DotNetCloud.Core.Data\Extensions\DbResiliencePolicy.cs`) — unified retry (5×, 2s cap), 15s command timeout, provider-specific wiring
- ✓ Rewired `DataServiceExtensions.ConfigureDbContext`, `ModuleDbContextConfiguration.Configure`, `DefaultDbContextFactory`, Core.Server `ConfigureModuleDbContext`, CLI `ServiceProviderFactory.ConfigureModuleDbContext`

### Phase B — Server Availability State + 503 Gate + Reconnect

- ✓ `DatabaseConnectivityState` (volatile cached availability + change event)
- ✓ `DbConnectionFactory` (`IDbConnectionFactory` implementation)
- ✓ `DatabaseReconnectMonitor` (background probe, 5s down / 15s up polling, auto-reconnect)
- ✓ `DatabaseAvailabilityHealthCheck` (registered with `database` tag → `/health/ready`)
- ✓ `DatabaseUnavailableMiddleware` (HTTP 503 `DATABASE_UNAVAILABLE` with `Retry-After`, allowlist for `/health`, `/metrics`, `/root-ca.crt`, `/_framework`, `/favicon.ico`)
- ✓ `Program.cs` wiring: singleton state/factory + hosted monitor + health check registration; middleware gate after `UseAntiforgery()`

### Phase C — Module Hosts

- ✓ All DB-backed module hosts use `DbResiliencePolicy` (Files, Chat, Calendar, Notes, Music, Photos, Video, AI, Bookmarks, Email, Tracks, Contacts, Search); About has no DB
- ✓ Module health checks DB-aware + exception-safe (`DbHealthProbe` — `SELECT 1` via `CanConnectAsync`, 5s cap, never throws → `Unhealthy` on DB down): Files, Chat, Calendar, Notes, Music, Photos, Video, AI, Bookmarks, Email, Tracks, Contacts, Search (new `SearchHealthCheck`), Example
- ✓ Bookmarks + Example eager DB init wrapped in retry/backoff; module continues running (degraded) if DB is down at startup instead of crashing

### Phase D — Client HTTP Hardening (Fail Fast)

- ✓ `SocketsHttpHandler.ConnectTimeout` = 10s in `OAuthHttpClientHandlerFactory.CreatePooledHandler`
- ✓ New `TimeoutHandler` (time-to-first-byte; 30s default / 60s for sync clients) — does NOT abort streaming bodies
- ✓ Wired into `DotNetCloudApiClient`, `IOAuth2Service`, `DotNetCloudSync` named client, and `SyncContextManager` throttled pipeline
- ✓ `SendWithRetryAsync` treats timeouts as transient (`TaskCanceledException`/`HttpRequestException`) and respects caller cancellation

### Phase E — Android

- ✓ `IServerReachabilityService` / `ServerReachabilityService` (probes `/health/live`, distinct from device internet; 60s online / 20s offline polling)
- ✓ `ConnectivityViewModel` + `ConnectivityBannerView` (global red banner over the Shell via ContentPage-wrapped Grid)
- ✓ `MauiProgram` registrations + `TimeoutHandler` on all typed HTTP clients (chat, files, music, album art, thumbnails, calendar, notes, update)
- ✓ `App.OnStart` starts reachability monitoring; `OfflineSyncService` flushes on server-recovery event + 30s periodic retry (gated by reachability + queue count)
- ✓ `SignalRChatClient` manual reconnect with backoff after automatic retries exhausted, gated by reachability
- ✓ View-model error handling hardened (Music VM now uses `ApiExceptionHelper.GetUserFriendlyMessage`); existing VMs already try/catch/finally + no auto-login navigation

### Phase F — SyncTray

- ✓ `SyncEngine.SyncAsync` classifies connectivity failures (`HttpRequestException`/timeout/socket) as `SyncState.Offline`; disk-full still `Error` + paused; genuine cancellation → `Idle`
- ✓ `RunPeriodicScanAsync` exponential offline backoff (15s → 5min cap), reset on success
- ✓ `TrayViewModel.UpdateAggregateState` maps `Offline` → gray `TrayState.Offline` + tooltip "server unreachable, retrying automatically"

### Verification

- ✓ `dotnet build` passes: Core.Data, Core.Server, CLI, Client.Core, SyncTray, all 15 module hosts, Android (arm64)
- ✓ Targeted tests pass: Files 760, Chat 1311, SyncTray 130, Client.Core 293 (3 pre-existing environmental failures), Core.Server 605 (1 pre-existing)
- ☐ Manual live-outage simulations (server 503/recover, module degraded, SyncTray gray icon, Android banner + queue flush) — see §11 of the plan
- ✓ `CalendarGrpcService` — Maps CalendarEvent entities to SearchableDocument
- ✓ `PhotosGrpcServiceImpl` — Maps Photo entities to SearchableDocument
- ✓ `MusicGrpcServiceImpl` — Maps Track/Artist/Album to MusicSearchableDocument
- ✓ `VideoGrpcServiceImpl` — Maps Video entities to SearchableDocument
- ✓ `TracksGrpcService` — Maps Card/Board/Label entities to SearchableDocument

#### Step 3.3 — SearchIndexRequestEvent Publishing on CRUD

- ✓ `FileService` — CreateFolder (Index), Rename (Index), Move (Index), Delete (Remove)
- ✓ `MessageService` (Chat) — Send (Index), Edit (Index), Delete (Remove)
- ✓ `NoteService` — Create (Index), Update (Index), Delete (Remove)
- ✓ `ContactService` — Create (Index), Update (Index), Delete (Remove)
- ✓ `CalendarEventService` — Create (Index), Update (Index), Delete (Remove)
- ✓ `PhotoService` — Create (Index), Delete (Remove)
- ✓ `VideoService` — Create (Index), Delete (Remove)
- ✓ `CardService` (Tracks) — Create (Index), Update (Index), Move (Index), Delete (Remove)
- ✓ `LibraryScanService` (Music) — IndexFile (Index)
- ✓ `TrackService` (Music) — Delete (Remove), IEventBus injected

#### Step 3.4 — Comprehensive Tests

- ✓ `ContactServiceSearchIndexTests` — 4 tests (create, update, delete, event properties)
- ✓ `CalendarEventServiceSearchIndexTests` — 3 tests (create, update, delete)
- ✓ `MessageServiceSearchIndexTests` — 3 tests (send, edit, delete)
- ✓ `NoteServiceSearchIndexTests` — 3 tests (create, update, delete)
- ✓ `PhotoServiceSearchIndexTests` — 2 tests (create, delete)
- ✓ `VideoServiceSearchIndexTests` — 2 tests (create, delete)
- ✓ `TrackServiceSearchIndexTests` — 2 tests (delete, event properties)
- ✓ `CardServiceSearchIndexTests` — 4 tests (create, update, move, delete)
- ✓ All 23 tests passing, zero regressions

### Phase 4: Indexing Engine ✅

#### Step 4.1 — Background Indexing Pipeline

- ✓ `SearchIndexingService` — Channel-based queue with Start/Stop lifecycle, batch processing
- ✓ Module lookup from `ISearchableModule` registry, null-safe document retrieval
- ✓ Content extraction pipeline integration (`ContentExtractionService`)
- ✓ Error handling — individual failures don't stop the queue

#### Step 4.2 — Search Reindex Background Service

- ✓ `SearchReindexBackgroundService` — Full reindex and per-module reindex
- ✓ Batch processing with configurable size (default 200)
- ✓ `IndexingJob` creation with status tracking (Pending → Running → Completed/Failed)
- ✓ Orphaned entry cleanup for unregistered modules

#### Step 4.3 — Event Handler Integration

- ✓ `SearchIndexRequestEventHandler` — Routes Index events to indexing service, Remove events to provider
- ✓ Null-safe for both provider and indexing service injection

#### Step 4.4 — Comprehensive Tests

- ✓ `SearchIndexingServicePhase4Tests` — 8 tests
- ✓ `SearchIndexRequestEventHandlerPhase4Tests` — 6 tests
- ✓ `SearchReindexBackgroundServicePhase4Tests` — 16 tests
- ✓ `ContentExtractionPipelinePhase4Tests` — 8 tests
- ✓ `IndexingPipelineIntegrationTests` — 5 tests
- ✓ All 43 Phase 4 tests passing (212 total search tests)

### Phase 5: Search Query Engine ✅

#### Step 5.1 — Query Parsing

- ✓ `SearchQueryParser` — Parses raw input into `ParsedSearchQuery`
- ✓ Keywords, quoted phrases, `in:module`, `type:value`, `-exclusion` syntax
- ✓ Edge case handling (empty quotes, standalone dashes)

#### Step 5.2 — Provider-Specific Query Translation

- ✓ `ParsedSearchQuery.ToPostgreSqlTsQuery()` — & operators, <-> phrases, ! exclusions
- ✓ `ParsedSearchQuery.ToSqlServerContainsQuery()` — AND/AND NOT keywords
- ✓ Special character sanitization per provider

#### Step 5.3 — Cross-Module Result Aggregation

- ✓ `SearchQueryService` — Parser integration, filter extraction from query syntax
- ✓ Short-circuit on empty or filter-only queries
- ✓ All three database providers upgraded with parsed query support

#### Step 5.4 — Snippet Generation

- ✓ `SnippetGenerator.Generate()` — Contextual window with `<mark>` highlighting
- ✓ `SnippetGenerator.HighlightTitle()` — Title term highlighting
- ✓ XSS prevention via HtmlEncode before mark tag insertion

#### Step 5.5 — Provider Upgrades

- ✓ PostgreSQL — ILIKE term matching, exclusion WHERE clauses, relevance scoring
- ✓ SQL Server — Contains() fallback, exclusions, relevance scoring
- ✓ All providers: title highlighting, snippet generation, metadata deserialization

#### Step 5.6 — Comprehensive Tests

- ✓ `SearchQueryParserTests` — 28 tests
- ✓ `ParsedSearchQueryTests` — 20 tests
- ✓ `SnippetGeneratorTests` — 18 tests
- ✓ `SearchQueryEngineIntegrationTests` — 25 tests
- ✓ `CrossModuleResultAggregationTests` — 20 tests
- ✓ `SearchQueryServicePhase5Tests` — 14 tests
- ✓ All 343 search tests passing

### Phase 6: REST + gRPC API ✅

#### Step 6.1 — REST SearchController

- ✓ `SearchController` — GET /search, GET /suggest, GET /stats, POST /admin/reindex, POST /admin/reindex/{moduleId}
- ✓ Authentication & authorization (admin-only for stats/reindex)
- ✓ Standard envelope response format, CallerContext permission scoping

#### Step 6.2 — gRPC SearchGrpcService

- ✓ `SearchGrpcService` — Search, IndexDocument, RemoveDocument, ReindexModule, GetIndexStats RPCs
- ✓ Delegates to SearchQueryService/ISearchProvider

#### Step 6.3 — Enhanced Per-Module Search Endpoints

- ✓ `DotNetCloud.Modules.Search.Client` project — shared gRPC client library
- ✓ `ISearchFtsClient` interface with IsAvailable + SearchAsync
- ✓ `SearchFtsClient` — lazy GrpcChannel, Unix socket support, timeout config, graceful degradation
- ✓ `SearchFtsClientOptions` — SearchModuleAddress + Timeout configuration
- ✓ `SearchClientServiceExtensions` — AddSearchFtsClient DI registration (IConfiguration or address string)
- ✓ Files controller updated — FTS first, fallback to LIKE
- ✓ Chat controller updated — FTS first, fallback to LIKE
- ✓ Notes controller updated — FTS first, fallback to LIKE

#### Step 6.4 — Comprehensive Tests

- ✓ `SearchControllerTests` — 18 tests (search, suggest, stats, reindex endpoints)
- ✓ `SearchGrpcServiceTests` — 18 tests (all 5 RPCs with various scenarios)
- ✓ `SearchFtsClientTests` — 8 tests (IsAvailable, SearchAsync unavailable, graceful degradation, Dispose)
- ✓ `SearchFtsClientOptionsTests` — 6 tests (defaults, address types, timeout)
- ✓ `SearchClientServiceExtensionsTests` — 5 tests (DI registration, lifecycle, Unix socket)
- ✓ `EnhancedModuleSearchTests` — 15 tests (FTS integration, graceful fallback, permissions, pagination)
- ✓ `Phase6ApiIntegrationTests` — 19 tests (REST + gRPC pipeline, cross-module consistency)
- ✓ All 432 search tests passing (89 Phase 6 + 343 previous)

### Phase 7: Blazor UI ✅

#### Step 7.1 — Global Search Bar Component

- ✓ `GlobalSearchBar.razor` — Modal search overlay with Ctrl+K/Cmd+K keyboard shortcut
- ✓ Debounced input (300ms) → calls `/api/v1/search/suggest` for live suggestions
- ✓ Keyboard navigation (↑↓ Enter Esc), recent searches from localStorage
- ✓ Per-module icons/badges in suggestion results
- ✓ `global-search.js` — JS interop for shortcut registration + localStorage management
- ✓ `GlobalSearchBar.razor.css` — Scoped CSS with animations, responsive breakpoints, dark mode

#### Step 7.2 — Search Results Page

- ✓ `SearchResults.razor` — Full results page at `/search?q=...`
- ✓ Left sidebar facet filters with module counts
- ✓ Sort toggle (Relevance / Date)
- ✓ Pagination with URL state management (`NavigationManager.NavigateTo` with replace)
- ✓ Loading, empty, and error states
- ✓ `SearchResults.razor.css` — Scoped CSS for results layout, facets, pagination

#### Step 7.3 — Per-Module Search Result Renderers

- ✓ `SearchResultCard.razor` — Per-module result card with rich metadata display
- ✓ XSS-safe `SanitizeHighlight()` — only allows `<mark>` tags, HTML-encodes everything else
- ✓ Module-specific metadata rendering for 10 modules (Files, Notes, Chat, Contacts, Calendar, Photos, Music, Video, Tracks, AI)
- ✓ Deep-link URL generation for all modules
- ✓ `FormatDate()` relative time, `FormatFileSize()`, `GetFileTypeLabel()` helpers
- ✓ `SearchResultCard.razor.css` — Scoped CSS with hover effects, metadata tags, responsive

#### Step 7.4 — Integration & API Client

- ✓ `DotNetCloudApiClient` — `SearchAsync()` + `SearchSuggestAsync()` methods added
- ✓ MainLayout integration — `<GlobalSearchBar>` in topbar-center with `InteractiveServer` render mode
- ✓ `_Imports.razor` updated with Search components namespace
- ✓ `App.razor` — `global-search.js` script tag added
- ✓ `app.css` — `.topbar-center` flex layout added

#### Step 7.5 — Comprehensive Tests

- ✓ `SearchResultUrlTests` — 23 tests (deep-link URL generation for all 11 modules, icon/name mapping)
- ✓ `SearchHighlightSanitizerTests` — 16 tests (XSS prevention, mark tag preservation, HTML encoding)
- ✓ `SearchDisplayFormatTests` — 23 tests (relative date formatting, file size formatting, MIME type labels)
- ✓ `SearchQueryUrlBuilderTests` — 27 tests (API URL construction, suggest URL, pagination, page URL, DTO validation)
- ✓ `SearchResultMetadataTests` — 28 tests (per-module metadata extraction for all 10 modules, cross-module consistency)
- ✓ `SearchSortAndEdgeCaseTests` — 42 tests (sort parsing, query clamping, edge cases, facets, relevance/date ordering)
- ✓ All 591 search tests passing (159 Phase 7 + 432 previous)

### Phase 8: Testing & Documentation ✅

#### Step 8.1 — Unit Tests (Permission Scoping)

#### Step 8.2 — Integration Tests (End-to-End & Multi-Database)

- ✓ `EndToEndIndexingTests` — 12 tests (index event pipeline, remove event, update event, multi-module, full reindex, module reindex, content extraction, entity deleted before processing, orphaned cleanup, query with in:module, exclusion syntax)

#### Step 8.3 — Performance Benchmarks

- ✓ `PerformanceBenchmarkTests` — 8 tests (index 1000 docs throughput, search 1000 docs latency p50/p95, search 5000 docs with facets, pagination performance, reindex 1000 docs, query parser 10000 parses, snippet generation, concurrent searches 20 parallel)

#### Step 8.4 — Documentation

- ✓ `docs/modules/SEARCH.md` — Module documentation (architecture, features, services, extractors, providers, schema, config, admin, tests)
- ✓ `docs/api/search.md` — API reference (REST endpoints, gRPC RPCs, query syntax, client library, permission model)
- ✓ `docs/architecture/ARCHITECTURE.md` — Section 25: Full-Text Search Architecture
- ✓ Updated `MASTER_PROJECT_PLAN.md` and `IMPLEMENTATION_CHECKLIST.md`
- ✓ All 631 search tests passing (40 Phase 8 + 591 previous)

### Phase 8.5 — Move Search into Core (from MOVE_SEARCH_INTO_CORE_PLAN.md) ✅

Search is a **core capability** (no user-owned domain — it reads/aggregates other modules' data). The index, query engine, and REST API moved into core-owned code; content extraction runs out-of-process so parser libraries never load into the core process.

#### Data Layer

- ✓ `SearchIndexEntry` + `IndexingJob` (+ enums) moved to `DotNetCloud.Core.Data.Entities.Search`, configured via `Configuration/Search/*` with hardcoded `ToTable("...", "core")` (PascalCase on both providers)
- ✓ Wired into `CoreDbContext` (`SearchIndexEntries`, `IndexingJobs` DbSets + `ConfigureSearchModels`)
- ✓ `TimestampInterceptor` excludes `SearchIndexEntry` (source-entity timestamps, DateTimeOffset)
- ✓ Idempotent `AddSearchIndex` migrations generated for both SQL Server and PostgreSQL (guarded `CreateTable`/`CreateIndex`, no-op on existing tables)
- ✓ Old `DotNetCloud.Modules.Search.Data` / `.Data.SqlServer` projects deleted

#### `DotNetCloud.Core.Search` library

- ✓ New class library (mirrors `DotNetCloud.Core.Auth`) with `SearchQueryService`, `SearchQueryParser`, `ParsedSearchQuery`, `SnippetGenerator`, `SearchVisibilityFilterBuilder`, `SqlServerSearchProvider`, `PostgreSqlSearchProvider` (retargeted to `CoreDbContext`)
- ✓ `IExtractionService` abstraction + `AddCoreSearchServices` DI registration (provider auto-selected by `Database:Provider`)

#### Out-of-process extraction worker

- ✓ `DotNetCloud.Core.Search.Extraction` library — `ContentExtractionService` + 10 extractors (PdfPig/NPOI/DocumentFormat.OpenXml live only here)
- ✓ `DotNetCloud.Core.Search.Extraction.Contracts` — `extraction_service.proto` client types
- ✓ `dotnetcloud.extraction` worker host (`Program.cs`, `ExtractionGrpcService`, `ExtractionLifecycleService`, `ExtractionHealthCheck`, `manifest.json`) — discovered/launched by `ProcessSupervisor`
- ✓ `ExtractionGrpcClient` in Core.Server (implements `IExtractionService`, resolves `dotnetcloud.extraction` endpoint)

#### Core.Server integration

- ✓ `SearchController` + `SearchControllerBase` moved to Core.Server (routes unchanged: `api/v1/search*`)
- ✓ `SearchEventSubscriber` rewritten (injects `ISearchProvider`, keeps `IModuleSearchDocumentClient`); initial-index moved to hosted service
- ✓ New `SearchReindexHostedService` (startup + 24h full reindex, module/full triggers, `IndexingJob` tracking, admin progress surface)
- ✓ New channel-backed `SearchIndexingService` (admin-status parity: `pendingQueueCount`, `realtimeProcessed`, `realtimeFailed`)
- ✓ `InProcessAdminSharedFolderReindexDispatcher` → `SearchReindexHostedService.TriggerModuleReindex("files")`
- ✓ `Program.cs`: `AddCoreSearchServices`, `IExtractionService → ExtractionGrpcClient`, `SearchIndexingService`, `SearchReindexHostedService`; removed `ISearchApiClient`/`SearchGrpcApiClient`/search YARP mapping
- ✓ `DbContextSchemaProvider` no longer manages `dotnetcloud.search`

#### Cleanup

- ✓ Deleted `DotNetCloud.Modules.Search`, `.Search.Client`, `.Search.Host`, `.Search.Data`, `.Search.Data.SqlServer`, `tests/DotNetCloud.Modules.Search.Tests`
- ✓ Removed `ISearchableModule`, `ISearchApiClient`, `SearchGrpcApiClient` and all dead `*SearchableModule` implementations (Files/Notes/Email/Bookmarks/Calendar)
- ✓ Module hosts (Files/Notes/Bookmarks/Email/Chat) no longer use `ISearchFtsClient`/`AddSearchFtsClient` — they fall back to LIKE-based search
- ✓ `RequiredModules`/`ProcessSupervisor` no longer special-case `dotnetcloud.search`
- ✓ Solution/slnf/deploy/scan/release scripts updated; legacy `modules/dotnetcloud.search` removed at deploy
- ✓ Boundary rule added to `CLAUDE.md` + `.github/copilot-instructions.md`

#### Tests & Verification

- ✓ New `DotNetCloud.Core.Search.Tests` — 179 tests (parser, snippet, query service, SQL Server provider via CoreDbContext, search entities on CoreDbContext, content extraction + extractors)
- ✓ `dotnet build DotNetCloud.CI.slnf -c Release` succeeds (0 warnings/errors)
- ✓ `DotNetCloud.Core.Data.Tests` (175), `DotNetCloud.Modules.Files.Tests` (757), `DotNetCloud.Core.Tests` (489), `DotNetCloud.Core.Server.Tests` (615) all pass
- ✓ Zero remaining references to `DotNetCloud.Modules.Search`, `ISearchApiClient`, `ISearchableModule`, `SearchGrpcApiClient`, `dotnetcloud.search` (except intentional deploy cleanup)
- ✓ Deployed + live-verified: idempotent `AddSearchIndex` migration recorded; full reindex completes 76,204/76,204 in ~4 min; index queryable; extraction worker healthy (text extraction + corrupt-file absorption); `api/v1/search*` served by Core.Server (401 when unauthenticated); parser libs only in the extraction worker

#### Live-verification fixes (found during deploy test)

- ✓ `SqlServerSearchProvider` — `BeginTransactionAsync` is incompatible with the `SqlServerRetryingExecutionStrategy` used by `CoreDbContext` (throws `InvalidOperationException` on the first query in the transaction). Wrapped transactional operations (`IndexDocumentAsync`, `RemoveDocumentAsync`, `ReindexModuleAsync`) in `CreateExecutionStrategy().ExecuteAsync(...)`.
- ✓ Reindex throughput — per-document `SaveChanges` + transaction (~8 docs/sec) hit the 1-hour reindex timeout and cancelled partway, leaving a partial index. Added batched `BatchIndexAsync` (upsert, 200 docs per `SaveChanges`) to both providers and used it from `SearchReindexHostedService`; full reindex now completes in ~4 minutes. Also added `CleanupOrphanedEntriesAsync` to drop stale entries for modules no longer pulled (chat/contacts/photos/tracks).
- ✓ Removed stale `dotnetcloud.search` row from `[dbo].[InstalledModules]` on the production DB.
- ✓ Search queries were not observable in production — `SearchQueryService` logged only at `LogDebug` (filtered out at Info+). Added Information-level structured logs to `SearchController.SearchAsync` and `SuggestAsync` (`Search query "..." by user ... returned N results` / `Search suggest "..." ... returned N suggestions`); verified a live UI search ("turtle") is captured.
- ✓ UI full search navigated to `/search?q=` (empty query) — `GlobalSearchBar.ViewAllResults()` built the URL **after** `CloseSearch()` cleared `_query`. Fixed by capturing the URL before closing; the full search now fires and is logged.

#### Real-time Search Indexing Bridge (from SEARCH_REALTIME_INDEXING_BRIDGE_PLAN.md)

Global search now updates in near-real-time when searchable content changes (create/update/delete), instead of relying solely on the scheduled full reindex. Module hosts publish `SearchIndexRequestEvent` on their local `IEventBus`; a new hosted-service bridge forwards each event to Core.Server over gRPC, which enqueues it into `SearchIndexingService` for immediate Index/Remove.

- ✓ `SubmitSearchIndex` gRPC RPC added to `module_capabilities.proto` (`SubmitSearchIndexRequest`/`SubmitSearchIndexResponse`) — RPC named `SubmitSearchIndex` to avoid a protoc name collision with the request message type
- ✓ `CoreCapabilitiesServiceImpl.SubmitSearchIndex` — validates action (0/1), enqueues `SearchIndexRequestEvent` into `SearchIndexingService`; invalid action → `Success=false`
- ✓ New `SearchIndexEventBridgeHandler` — forwards `SearchIndexRequestEvent` to Core over gRPC; swallows/rejects failures so indexing can never break module CRUD
- ✓ New `SearchIndexEventBridgeSubscriber` (IHostedService) — subscribes the module host's local `IEventBus` to `SearchIndexRequestEvent` at startup
- ✓ New `AddSearchIndexBridge()` DI extension in `DotNetCloud.Core.Grpc` (mirrors `AddAuditLogger`; no-op without `DOTNETCLOUD_CORE_ENDPOINT`; `TryAddSingleton` gRPC client)
- ✓ Bridge registered in 7 module hosts (Files, Notes, Calendar, Bookmarks, Email, Music, Video); Calendar's existing `CoreCapabilitiesClient` registration switched to `TryAddSingleton` for order independence
- ✓ Notes pull-path fix — `NotesGrpcService.GetSearchableDocuments`/`GetSearchableDocument` query `NotesDbContext` directly (owner-scoped `INoteService` methods returned nothing for a system caller, breaking full reindex + incremental fetch for Notes)
- ✓ Unit tests: `SearchIndexEventBridgeHandlerTests` (4), `CoreCapabilitiesSubmitSearchIndexTests` (3), `NotesGrpcServiceSearchDocumentTests` (4) — all passing
- ✓ `dotnet build DotNetCloud.CI.slnf -c Release` succeeds (0 warnings/errors); module tests all pass (Notes 128, Core.Server 622, Files 757, Calendar 179, Music 387, Video 209)
- ✓ **Live fixes required before real-time writes persisted:** (1) `module-id` gRPC metadata header attached in `SearchIndexEventBridgeHandler` (Core's `AuthenticationInterceptor` rejects calls without it); (2) `.AsTracking()` added to `IndexDocumentAsync` upsert load in both SQL providers (`CoreDbContext` global `NoTracking` made load→mutate→SaveChanges a silent no-op) + regression test
- ✓ Deploy + live-verify (Notes): editing a note title to a unique word (`giraffe`) is indexed and searchable immediately (verified in `[core].[SearchIndexEntries]` — `IndexedAt` updates on edit)
- ☐ Real-time E2E for the other 6 modules (files/bookmarks/calendar/music/video) — note: file **body** text isn't searchable (file `Content` is empty; separate content-extraction gap)

---

## Phase 7: Video Calling & Screen Sharing

### Phase 7.1 — Architecture & Contracts

#### Enums

- ✓ `VideoCallState` enum (`Ringing`, `Connecting`, `Active`, `OnHold`, `Ended`, `Missed`, `Rejected`, `Failed`)
- ✓ `VideoCallEndReason` enum (`Normal`, `Rejected`, `Missed`, `TimedOut`, `Failed`, `Cancelled`)
- ✓ `CallParticipantRole` enum (`Initiator`, `Participant`)
- ✓ `CallMediaType` enum (`Audio`, `Video`, `ScreenShare`)

#### DTOs

- ✓ `VideoCallDto` — response DTO for video calls
- ✓ `CallParticipantDto` — response DTO for call participants
- ✓ `CallSignalDto` — WebRTC signaling data (SDP offer/answer/ICE)
- ✓ `StartCallRequest` — request DTO for initiating calls
- ✓ `JoinCallRequest` — request DTO for joining calls
- ✓ `CallHistoryDto` — response DTO for call history entries

#### Events

- ✓ `VideoCallInitiatedEvent`
- ✓ `VideoCallAnsweredEvent`
- ✓ `VideoCallEndedEvent`
- ✓ `VideoCallMissedEvent`
- ✓ `ParticipantJoinedCallEvent`
- ✓ `ParticipantLeftCallEvent`
- ✓ `ScreenShareStartedEvent`
- ✓ `ScreenShareEndedEvent`

#### Service Interfaces

- ✓ `IVideoCallService` — call lifecycle management
- ✓ `ICallSignalingService` — WebRTC signaling operations

#### Module Manifest

- ✓ `ChatModuleManifest.cs` — added 8 video call published events

### Phase 7.2 — Data Model & Migration

- ✓ `VideoCall` entity
- ✓ `CallParticipant` entity
- ✓ EF configurations (`VideoCallConfiguration.cs`, `CallParticipantConfiguration.cs`)
- ✓ `ChatDbContext` — add `DbSet<VideoCall>` and `DbSet<CallParticipant>`
- ✓ EF migration: `AddVideoCalling`
- ✓ Soft-delete support on `VideoCall`

### Phase 7.3 — Call Management Service

- ✓ `VideoCallService` implementation
- ✓ Call timeout background task (30s ring timeout)
- ✓ `CallStateValidator` — state machine enforcement
- ✓ Service registration in `ChatServiceRegistration.cs`

### Phase 7.4 — WebRTC Signaling over SignalR

- ✓ Extend `CoreHub.cs` with call signaling methods
- ✓ Call-scoped SignalR groups (`call-{callId}`)
- ✓ `CallSignalingService` implementation
- ✓ Input validation (SDP max 64KB, ICE candidate max 4KB)

### Phase 7.5 — Client-Side WebRTC Engine (JS Interop)

- ✓ `video-call.js` — browser WebRTC API interop
- ✓ P2P mesh topology for 2-3 participants
- ✓ STUN/TURN configuration from server
- ✓ Adaptive bitrate

### Phase 7.6 — Blazor UI Components

- ✓ `VideoCallDialog.razor` — main call window
- ✓ `CallControls.razor` — bottom toolbar
- ✓ `IncomingCallNotification.razor` — incoming call toast
- ✓ `CallHistoryPanel.razor` — call log in channel sidebar
- ✓ Extend `ChannelHeader.razor` with call buttons
- ✓ Scoped CSS for all components

### Phase 7.7 — LiveKit Integration (Optional SFU)

- ✓ `ILiveKitService` interface
- ✓ `LiveKitService` implementation
- ✓ `NullLiveKitService` — graceful degradation
- ✓ Auto-escalation for 4+ participants

### Phase 7.8 — STUN/TURN Configuration

- ✓ `IceServerOptions` configuration class
- ✓ Built-in STUN server (RFC 5389, UDP, dual-stack)
- ✓ `IIceServerService` + `IceServerService` implementation
- ✓ API endpoint: `GET /api/v1/chat/ice-servers`
- ✓ Ephemeral TURN credentials (HMAC-SHA1, coturn-compatible)

### Phase 7.9 — REST API & gRPC Updates

- ✓ REST API endpoints for call lifecycle
- ✓ gRPC service updates to `chat_service.proto`
- ✓ Authorization and rate limiting

### Phase 7.10 — Push Notifications for Calls

- ✓ Incoming call push notification (high-priority)
- ✓ Missed call notification
- ✓ Call-ended notification for disconnected participants
- ✓ Extend `NotificationRouter.cs` — bypass online presence suppression for IncomingCall
- ✓ New notification categories: `IncomingCall`, `MissedCall`, `CallEnded`
- ✓ `CallNotificationEventHandler` event handler with `ICallNotificationHandler` interface
- ✓ DI registration and event bus subscription in `ChatModule`
- ✓ Comprehensive tests (37 tests)

### Phase 7.11 — Testing & Documentation

- ✓ Unit tests (120+ new tests)
- ✓ Integration tests
- ✓ Admin guide and user documentation

---

## Phase 11: Auto-Updates

### Phase A: Core Update Infrastructure (Server-Side)

#### Step 11.1 — IUpdateService Interface & DTOs

- ✓ `IUpdateService` interface (`CheckForUpdateAsync`, `GetLatestReleaseAsync`, `GetRecentReleasesAsync`)
- ✓ `UpdateCheckResult` DTO (IsUpdateAvailable, CurrentVersion, LatestVersion, ReleaseUrl, ReleaseNotes, Assets)
- ✓ `ReleaseInfo` DTO (Version, TagName, ReleaseNotes, PublishedAt, IsPreRelease, Assets)
- ✓ `ReleaseAsset` DTO (Name, DownloadUrl, Size, ContentType, Platform)

#### Step 11.2 — GitHubUpdateService Implementation

- ✓ `GitHubUpdateService` — queries GitHub Releases API with MemoryCache (1-hour TTL)
- ✓ Version comparison logic (semantic version + pre-release)
- ✓ Platform asset matching (parse filenames)
- ✓ DI registration in `SupervisorServiceExtensions`

#### Step 11.3 — Update Check API Endpoint

- ✓ `UpdateController` — `GET /api/v1/core/updates/check`, `/releases`, `/releases/latest`
- ✓ Public endpoints (no auth required)

#### Step 11.4 — CLI `dotnetcloud update` Implementation

- ✓ `dotnetcloud update --check` command (check + display)
- ✓ `dotnetcloud update` command (check + download)

#### Step 11.5 — Admin UI Updates Page

- ✓ `Updates.razor` — admin panel page at `/admin/updates`
- ✓ Current version card, latest release card, update history, settings

#### Step 11.6 — Unit Tests (Server-Side)

- ✓ `GitHubUpdateServiceTests` — mock HTTP, version comparison, caching, asset matching
- ✓ `UpdateControllerTests` — response format, edge cases

### Phase B: Desktop Client Auto-Update (SyncTray)

#### Step 11.7 — IClientUpdateService Interface

- ✓ `IClientUpdateService` interface (`CheckForUpdateAsync`, `DownloadUpdateAsync`, `ApplyUpdateAsync`, `UpdateAvailable` event)
- ✓ Reuses `UpdateCheckResult` and `ReleaseAsset` DTOs from `DotNetCloud.Core`

#### Step 11.8 — ClientUpdateService Implementation

- ✓ `ClientUpdateService` — server endpoint check with GitHub fallback
- ✓ Download with `IProgress<double>` reporting
- ✓ Version comparison logic (semver + pre-release)
- ✓ DI registration via `ClientCoreServiceExtensions`
- ✓ Download to user's `~/Downloads/DotNetCloud/updates/` with byte-level `DownloadProgress` (bytes + speed) and `DownloadedUpdate` result
- ✓ SHA256 checksum verification when a release digest is published (mismatch aborts and removes the file)
- ✓ Windows zip apply — extract via `System.IO.Compression`, locate `payload/SyncTray`, launch updater helper

#### Step 11.9 — Background Update Checker (SyncTray)

- ✓ `UpdateCheckBackgroundService` — periodic timer (24h default, configurable)
- ✓ `UpdateAvailable` event → TrayViewModel notification
- ✓ Tray context menu "Check for Updates…" item

#### Step 11.10 — SyncTray Update UI

- ✓ `UpdateDialog.axaml` — dark themed Avalonia window (version cards, status badges, release notes, progress bar)
- ✓ `UpdateViewModel` — check/download/apply commands, platform asset matching
- ✓ Settings "Updates" tab — current version display, auto-check toggle
- ✓ Two-step flow: Download → separate "Restart to apply" action (apply is no longer automatic)
- ✓ Download destination path + file size surfaced; byte-level progress + speed shown; cancel button during download
- ✓ Close guarded while a download/apply is in flight (button disabled + window `OnClosing` cancel)
- ✓ Background auto-download (opt-in `AutoDownloadUpdates` setting) with "Update Downloaded" notification and tray "Restart to apply update…" item

#### Step 11.10.1 — Windows Updater Helper

- ✓ `DotNetCloud.Client.Updater` console project — self-contained single-file, `requireAdministrator` manifest
- ✓ Helper contract `--pid --source --target --exe`: waits for exit → copies files → relaunches
- ✓ `build-desktop-client-bundles.ps1` publishes and embeds `dotnetcloud-updater.exe` in the win-x64 payload

#### Step 11.11 — Desktop Client Update Tests

- ✓ `ClientUpdateServiceTests` — 10 tests (server check, fallback, download, events, error handling)
- ✓ `UpdateCheckBackgroundServiceTests` — 8 tests (event firing, error resilience, lifecycle, defaults)
- ✓ All 18 Phase B tests passing
- ✓ `ClientUpdateServiceTests` — destination + detailed-progress, read-failure cleanup, checksum verify/mismatch tests
- ✓ `UpdateViewModelTests` — background check pre-population and downloaded-state surfacing

### Phase C: Android Client Update Notification

#### Step 11.12 — Android Update Check Service

- ☐ Android-specific update service checking server endpoint
- ☐ Play Store / APK link handling

#### Step 11.13 — Android Update UI

- ☐ Update notification in Android app
- ☐ Settings page update preferences

#### Step 11.14 — Android Update Tests

- ☐ Android update service unit tests

### Phase D: Documentation & Integration

#### Step 11.15 — Auto-Update Documentation

- ✓ `docs/modules/AUTO_UPDATES.md` — feature documentation
- ✓ `docs/user/AUTO_UPDATES.md` — user-facing update configuration guide
- ✓ Architecture doc updates (Phase 8 → Phase 11 split in ARCHITECTURE.md)
- ✓ README.md roadmap table updated with Phase 11

#### Step 11.16 — Integration Testing

- ✓ End-to-end update check flow tests
- ✓ Update releases endpoint integration tests
- ✓ Backward compatibility tests (graceful degradation)

---

## Direct Messaging, Direct Calls & Host-Based Call Management

### Phase A — Database & Model Changes

#### A1. Rename `CallParticipantRole.Initiator` → `Host`

- ✓ Rename enum value in `CallParticipantRole.cs`
- ✓ Update all references in `VideoCallService.cs`
- ✓ Update DTO comment in `ChatDtos.cs` (`CallParticipantDto.Role`)
- ✓ Update all test files (`VideoCallServiceTests`, `CallSignalingServiceTests`, `VideoCallDataModelTests`, `VideoCallGrpcServiceTests`)
- ✓ EF migration to update stored string values (`"Initiator"` → `"Host"`)

#### A2. Add `HostUserId` to `VideoCall` Entity

- ✓ Add `Guid HostUserId` property to `VideoCall.cs`
- ✓ Configure index in `VideoCallConfiguration.cs`
- ✓ Add `HostUserId` to `VideoCallDto`
- ✓ Update `ToVideoCallDto` mapper in `VideoCallService.cs`
- ✓ Set `HostUserId = caller.UserId` in `InitiateCallAsync`
- ✓ EF migration `AddCallHostUserId` (column + data migration from `InitiatorUserId`)

#### A3. DM → Group Auto-Conversion

- ✓ In `ChannelMemberService.AddMemberAsync`, detect 3rd member added to `DirectMessage` channel
- ✓ Auto-convert channel type to `ChannelType.Group`
- ✓ No schema change needed (`Channel.Type` already supports `Group`)

### Phase B — Service Layer: Direct DM & Call Initiation

- ☐ B1. Wire Global User Search for DM Creation
- ☐ B2. Direct Call Initiation by User ID (`InitiateDirectCallAsync`)

### Phase C — Mid-Call Participant Addition

- ☐ C1. `InviteToCallAsync` service method (Host-only validation)
- ☐ C2. SignalR notification for mid-call invite

### Phase D — Host Transfer

- ☐ D1. `TransferHostAsync` service method
- ☐ D2. Auto-transfer Host on leave
- ☐ D3. End-call permission enforcement (Host only)
- ☐ D4. `CallHostTransferredEvent` and SignalR broadcast

### Phase E — UI Integration

- ✓ E1. "New DM" user picker in sidebar
- ✓ E2. "Call User" buttons
- ✓ E3. "Add People" button in active call (Host only)
- ✓ E4. "Transfer Host" in call participant list
- ✓ E5. Updated incoming call notification (mid-call invite)
- ✓ E6. "Add People" to group chat

### Phase F — SignalR Hub Updates

- ☐ F1. New hub methods (`InviteToCallAsync`, `TransferHostAsync`)
- ☐ F2. New client-side event handlers (`HostTransferred`, `CallInviteReceived`)

### Phase G — Tests

- ✓ G1. Unit tests (Host transfer, mid-call invite, DM→Group, direct call, end-call permission)
- ☐ G2. Integration / E2E tests

---

## Tracks Professionalization — Phase B

### B-1: @Mentions in Comments

- ✓ `MentionTypeahead.razor` component with user search dropdown
- ✓ `@` triggers user search typeahead (max 8 results, 300ms debounce)
- ✓ Mentioned user gets notification with link to work item
- ✓ @username rendered as clickable highlighted link in comments
- ✓ `UsersController` search endpoint via `IUserDirectory`
- ✓ `SearchUsersAsync` added to `ITracksApiClient` / `TracksApiClient`
- ✓ Mention-aware comment textarea in `WorkItemDetailPanel`

### B-2: Product Settings Page

- ✓ `ProductSettingsPage.razor` with full settings UI
- ✓ General section: Name, description, color picker, Sub-Items toggle
- ✓ Swimlanes section: Manage default swimlanes (add/remove/reorder/rename, toggle Done)
- ✓ Members section: List members, change roles, remove, add new via user search
- ✓ Labels section: Create/edit/delete product labels
- ✓ Danger Zone: Archive product, Transfer ownership, Delete with confirmation
- ✓ `TracksView.Settings` enum value
- ✓ Settings gear icon in sidebar (product-level and epic-level)

### B-3: Saved Filters / Custom Views

- ✓ `CustomView` entity with migration
- ✓ `CustomViewConfiguration` EF config (tracks schema, unique index)
- ✓ `CustomViewService` data service (CRUD, auth checks)
- ✓ `CustomViewsController` REST endpoints (list, create, update, delete)
- ✓ `CustomViewDto` in TracksDtos.cs
- ✓ `CustomViewsSidebar.razor` sidebar component
- ✓ "Save Current View" dialog with name + shared toggle
- ✓ API client methods (`ListCustomViewsAsync`, `CreateCustomViewAsync`, etc.)

### B-4: Calendar View

- ✓ `WorkItemCalendarView.razor` with month and week views
- ✓ Month view: 7-column grid with items as colored priority bars
- ✓ Week view: 7-column horizontal layout
- ✓ Click item → opens detail panel via `SelectWorkItemByNumber`
- ✓ Drag item to different date → change due date
- ✓ Color-coded by priority level
- ✓ Previous/Next month navigation + "Today" button
- ✓ `TracksView.Calendar` enum value
- ✓ Calendar icon in sidebar (product-level and epic-level)

---

## Tracks Professionalization — Phase C

### C-1: Table / List View

- ✓ `WorkItemListView.razor` + `.razor.cs` + `.razor.css`
- ✓ `TracksView.List` enum value + sidebar icon
- ✓ Sortable columns (click header to sort asc/desc)
- ✓ Column chooser dropdown (show/hide columns)
- ✓ Multi-select checkboxes with bulk action toolbar (archive, delete, move, label, assign, priority, sprint)
- ✓ Inline editing: double-click to edit title, priority, story points
- ✓ Row click → opens detail panel
- ✓ Group by dropdown: None, Assignee, Priority, Swimlane, Sprint, Type
- ✓ Export to CSV from table view
- ✓ Respects filter dropdowns (priority, swimlane, label)
- ✓ `ListProductWorkItemsAsync` API endpoint (GET /api/v1/products/{productId}/work-items)
- ✓ `BulkWorkItemActionAsync` API endpoint (POST /api/v1/products/{productId}/work-items/bulk)
- ✓ `BulkWorkItemActionDto` request DTO
- ✓ API client methods: `ListProductWorkItemsAsync`, `BulkWorkItemActionAsync`

### C-2: Product Dashboard

- ✓ `ProductDashboardView.razor` + `.razor.cs` + `.razor.css`
- ✓ `TracksView.Dashboard` enum value + sidebar icon
- ✓ KPI row: Total Items, Epics, Features, Active Sprints, Done This Week, Avg Cycle Time, Unassigned
- ✓ Status breakdown: SVG donut chart by swimlane with legend
- ✓ Priority breakdown: SVG bar chart (Urgent/High/Medium/Low/None)
- ✓ Workload: SVG horizontal bar chart — story points per assignee
- ✓ Velocity: last 6 completed sprints with progress bars
- ✓ Recently Updated: feed of last 10 changed items with relative timestamps
- ✓ Upcoming Due Dates: feed of items due this week with overdue highlighting
- ✓ `ProductDashboardDto` + `StatusBreakdownDto` + `PriorityBreakdownDto` + `WorkloadDto` + `RecentlyUpdatedItemDto` + `UpcomingDueDateDto`
- ✓ `GetProductDashboardAsync` in AnalyticsService
- ✓ Dashboard API endpoint (GET /api/v1/products/{productId}/dashboard)
- ✓ API client method: `GetProductDashboardAsync`

---

## Tracks Professionalization — Phase D

### D-1: Custom Fields

- ✓ `CustomField` entity with EF config + migration (tracks schema)
- ✓ `WorkItemFieldValue` entity with EF config + migration (composite unique index)
- ✓ `CustomFieldType` enum in DTOs (Text, Number, Date, SingleSelect, MultiSelect, User)
- ✓ `CustomFieldDto`, `CreateCustomFieldDto`, `UpdateCustomFieldDto`, `WorkItemFieldValueDto`, `SetFieldValueDto`, `BatchSetFieldValuesDto`
- ✓ `CustomFieldService`: CRUD field definitions, get/set/batch field values, validation
- ✓ `CustomFieldsController`: `GET/POST/PUT/DELETE /api/v1/products/{id}/custom-fields`
- ✓ Field value endpoints: `GET/PUT/DELETE /api/v1/work-items/{id}/custom-field-values`
- ✓ Field type validation: required fields, type validation, select options validated
- ✓ `WorkItemDto` extended with `CustomFields` list and `MilestoneId`
- ✓ `Product` entity extended with `CustomFields` navigation property
- ✓ `WorkItem` entity extended with `FieldValues` and `MilestoneId` navigation properties

### D-2: Milestones

- ✓ `Milestone` entity with EF config + migration (tracks schema)
- ✓ `MilestoneStatus` enum in DTOs (Upcoming, Active, Completed)
- ✓ `MilestoneDto`, `CreateMilestoneDto`, `UpdateMilestoneDto`, `SetMilestoneStatusDto`
- ✓ `MilestoneService`: CRUD, status transitions, work item counting, progress tracking
- ✓ `MilestonesController`: `GET/POST/PUT/DELETE /api/v1/products/{id}/milestones`
- ✓ Status endpoint: `PUT /api/v1/milestones/{id}/status`
- ✓ Work items linkable to milestones via `MilestoneId` in `UpdateWorkItemDto`
- ✓ `Product` entity extended with `Milestones` navigation property

### D-3: Recurring Work Items

- ✓ `RecurringRule` entity with EF config + migration (tracks schema)
- ✓ `RecurringRuleDto`, `CreateRecurringRuleDto`, `UpdateRecurringRuleDto`
- ✓ `RecurringWorkItemService`: CRUD rules + `ProcessDueRecurringItemsAsync()`
- ✓ `RecurringWorkItemBackgroundService`: runs every 15 minutes via `PeriodicTimer`
- ✓ `RecurringRulesController`: `GET/POST/PUT/DELETE /api/v1/products/{id}/recurring-rules`
- ✓ Manual trigger endpoint: `POST /api/v1/recurring-rules/process`
- ✓ Cron expression parsing via `Cronos` NuGet package
- ✓ Template JSON support: title, description, priority, storyPoints, labels, assigneeIds
- ✓ Created work items link back to rule via `RecurringRuleId`
- ✓ `Product` entity extended with `RecurringRules` navigation property

## Tracks Professionalization — Phase E

### E-1: Comment Reactions

- ✓ `CommentReaction` entity with EF config + migration (composite key CommentId + UserId + Emoji)
- ✓ `CommentReactionDto` and `CommentReactionSummaryDto` in DTOs
- ✓ `AddReactionDto` for reaction creation requests
- ✓ `CommentService` extended: `AddReactionAsync`, `RemoveReactionAsync`, `GetReactionsAsync`, `GetReactionsForCommentsAsync`
- ✓ `CommentsController` extended: `GET /api/v1/comments/{id}/reactions`, `POST /api/v1/comments/{id}/reactions`, `DELETE /api/v1/comments/{id}/reactions/{emoji}`
- ✓ Toggle behavior: add reaction → same emoji again removes it
- ✓ Batch reaction loading for multiple comments via `GetReactionsForCommentsAsync`
- ✓ `TracksDbContext` extended with `CommentReactions` DbSet

### E-2: Share / Guest Access

- ✓ `WorkItemShareLink` entity with EF config + migration (unique token, expiry, active flag)
- ✓ `GuestUser` entity with EF config + migration (email, invite token, status lifecycle)
- ✓ `GuestPermission` entity with EF config + migration (per-work-item access)
- ✓ `SharePermission` and `GuestPermissionLevel` enums
- ✓ `WorkItemShareLinkDto`, `CreateShareLinkDto`, `GuestUserDto`, `InviteGuestDto`, `GrantPermissionDto` in DTOs
- ✓ `ShareLinkService`: generate/revoke share links, validate tokens, list by work item
- ✓ `GuestAccessService`: invite, accept, revoke guests; grant/revoke per-work-item permissions; resolve effective permissions
- ✓ `ShareLinksController`: `GET/POST /api/v1/work-items/{id}/share-links`, `DELETE /api/v1/share-links/{id}`
- ✓ `GuestAccessController`: `GET/POST /api/v1/products/{id}/guests`, `DELETE /api/v1/guests/{id}`, `POST/DELETE /api/v1/guests/{id}/work-items/{id}/permissions`
- ✓ Secure token generation via `RandomNumberGenerator` (32-byte URL-safe Base64)
- ✓ Auto-deactivation of expired share links on validation
- ✓ `TracksDbContext` extended with `WorkItemShareLinks`, `GuestUsers`, `GuestPermissions` DbSets
- ✓ `TracksServiceRegistration` updated with `ShareLinkService`, `GuestAccessService`

### E-3: Product Templates UI

- ✓ `ProductTemplatesController`: `GET /api/v1/product-templates`, `GET /api/v1/product-templates/{id}`, `POST /api/v1/product-templates/{id}/create-product`, `POST /api/v1/products/{id}/save-as-template`, `GET /api/v1/products/{id}/item-templates`, `POST /api/v1/item-templates/{id}/create-item`
- ✓ `TemplateSeedService`: idempotent seeding of 5 built-in templates on first access
- ✓ 5 built-in templates: Software Project, Bug Tracker, Content Calendar, Simple Todo, Hiring Pipeline
- ✓ `TracksServiceRegistration` updated with `TemplateSeedService`

## Tracks Professionalization — Phase F

### F-1: Command Palette

- ✓ `ICommandPaletteService` interface + `CommandPaletteResult` + `PaletteItem` in `DotNetCloud.Modules.Tracks.Services`
- ✓ `CommandPaletteService` in `DotNetCloud.Modules.Tracks.Data.Services` — uses TracksDbContext for fuzzy search
- ✓ `TracksCommandPalette.razor` + `.razor.cs` — modal overlay triggered by Ctrl+K
- ✓ Fuzzy search across work items (by number/title), products
- ✓ Quick actions: New Epic, New Work Item, Go to My Items, Dashboard, Settings, Toggle Dark Mode, Shortcuts
- ✓ Keyboard navigation: Ctrl+K open, Esc close, ↑↓ arrows, Enter select
- ✓ Recent items tracking in localStorage
- ✓ `TracksServiceRegistration` updated with `ICommandPaletteService`

### F-2: CSV Import Wizard

- ✓ `ICsvImportUiService` interface + `CsvParseResult`, `CsvColumnMapping`, `CsvRowError`, `CsvValidationResult`, `CsvImportResult` in Models
- ✓ `CsvImportService` in Data.Services — parse, validate, import CSV with BOM handling and quoted fields
- ✓ `CsvImportUiService` in Data.Services — implements ICsvImportUiService bridging to UI layer
- ✓ `CsvImportWizard.razor` + `.razor.cs` — 5-step wizard: Upload → Preview → Map → Validate → Import
- ✓ Auto-detect delimiter (comma, tab, semicolon, pipe)
- ✓ Column mapping UI with auto-detection from headers
- ✓ Duplicate detection and chunked import (batches of 50)
- ✓ Controller: `POST /api/v1/products/{id}/work-items/import` with dry-run mode
- ✓ `TracksDbContext` + `TracksServiceRegistration` updated

### F-3: Webhooks

- ✓ `WebhookSubscription` entity — URL, Secret (HMAC), EventsJson, IsActive
- ✓ `WebhookDelivery` entity — EventType, PayloadJson, ResponseStatusCode, DurationMs, RetryCount
- ✓ `WebhookSubscriptionConfiguration` + `WebhookDeliveryConfiguration` EF configs
- ✓ `WebhookService` — CRUD subscriptions, GetMatchingSubscriptionsAsync, GenerateSecret, ComputeSignature (HMAC-SHA256)
- ✓ `WebhookDeliveryService` — HTTP POST with `X-DotNetCloud-Signature` header, delivery recording
- ✓ `WebhookRetryBackgroundService` — exponential backoff retry (1min→5min→15min→1h→6h→24h→24h, max 7)
- ✓ `IWebhookDispatchService` in Services + `WebhookDispatchService` in Data.Services
- ✓ `WebhookEventHandler` — subscribes to all Tracks events, dispatches via IWebhookDispatchService
- ✓ `MilestoneReachedEvent` added to `TracksEvents.cs`
- ✓ `WebhooksController` — GET/POST/PUT/DELETE + test endpoint
- ✓ `WebhookDeliveriesController` — paginated delivery log
- ✓ `WebhookManagementPage.razor` — list, add, edit, delete, test webhooks with toast notifications
- ✓ `ITracksApiClient` + `TracksApiClient` extended with webhook methods + `WebhookTestResult`
- ✓ `TracksDbContext` extended with `WebhookSubscriptions`, `WebhookDeliveries`
- ✓ `TracksServiceRegistration` updated with all new services + background service
- ✓ `TracksModule.cs` updated to initialize WebhookEventHandler and subscribe to all events

## Tracks Professionalization — Phase G

### G-1: Product Roadmap

- ✓ `RoadmapItemDto` + `RoadmapDataDto` in TracksDtos.cs
- ✓ `ProductRoadmapView.razor` + `.razor.cs` + `.razor.css` — horizontal timeline with epics/features
- ✓ Group by: Epic (default), Sprint, Assignee
- ✓ Color coding by swimlane color or priority
- ✓ SVG dependency arrows between dependent items
- ✓ Today marker: vertical dashed line with "Today" label
- ✓ Click item opens detail panel; click "Open Full Detail" triggers OnWorkItemSelected
- ✓ Zoom toggle: Month / Quarter / Year view
- ✓ Milestone diamond markers on timeline (from Phase D milestones)
- ✓ Empty state: "No roadmap items. Create epics with due dates to see them here."
- ✓ `TracksView.Roadmap` enum addition to TracksPage
- ✓ Roadmap sidebar nav button (🗺️) in product sidebar
- ✓ Controller: `GET /api/v1/products/{id}/roadmap` in AnalyticsController
- ✓ `GetRoadmapDataAsync()` method in AnalyticsService
- ✓ `StartDate` added to `WorkItem` model, `WorkItemDto`, `CreateWorkItemDto`, `UpdateWorkItemDto`
- ✓ `StartDate` EF index in WorkItemConfiguration
- ✓ `ITracksApiClient` + `TracksApiClient` extended with `GetRoadmapDataAsync()`

### G-2: Automation Rules

- ✓ `AutomationRule` entity — ProductId, Name, Trigger, ConditionsJson, ActionsJson, IsActive, CreatedByUserId, LastTriggeredAt
- ✓ `AutomationRuleConfiguration` EF config with migration
- ✓ `AutomationRuleDto`, `CreateAutomationRuleDto`, `UpdateAutomationRuleDto` in TracksDtos.cs
- ✓ `AutomationRuleService` — CRUD + `EvaluateRulesAsync()` with condition parsing (equals, not_equals, contains, greater_than, less_than)
- ✓ `IAutomationRuleExecutionService` interface in Services
- ✓ `AutomationRuleExecutionService` — executes rule actions (add_label, remove_label, move_to_swimlane, assign, set_priority, set_field, add_comment, notify)
- ✓ `AutomationRuleEventHandler` — subscribes to WorkItemCreated/Updated/Moved/Assigned events via IEventBus
- ✓ `AutomationRulesController` — GET/POST/PUT/DELETE `/api/v1/products/{id}/automation-rules`
- ✓ `AutomationRuleEditor.razor` + `.razor.cs` + `.razor.css` — rule builder in product settings
- ✓ Trigger dropdown with human-readable labels
- ✓ Action builder with dynamic parameters per action type
- ✓ Rule preview: natural language summary
- ✓ 3 pre-built template rules (done_label, urgent_notify, due_reminder)
- ✓ Toggle to enable/disable individual rules
- ✓ `TracksDbContext` extended with `AutomationRules`
- ✓ `TracksServiceRegistration` updated with `AutomationRuleService`, `GoalService`, `IAutomationRuleExecutionService`
- ✓ `TracksModule.cs` updated with `AutomationRuleEventHandler` subscriptions and cleanup

### G-3: Goals / OKRs

- ✓ `Goal` entity — ProductId, Title, Description, Type (objective/key_result), ParentGoalId, TargetValue, CurrentValue, ProgressType, Status, DueDate
- ✓ `GoalWorkItem` junction entity linking work items to goals
- ✓ `GoalConfiguration` + `GoalWorkItemConfiguration` EF configs with migration
- ✓ `GoalDto`, `CreateGoalDto`, `UpdateGoalDto`, `LinkGoalWorkItemDto` in TracksDtos.cs
- ✓ `GoalService` — CRUD + progress calculation (manual/automatic), status auto-computation, link/unlink work items
- ✓ `GoalsController` — GET/POST/PUT/DELETE `/api/v1/products/{id}/goals` + link/unlink endpoints
- ✓ `GoalsList.razor` + `.razor.cs` + `.razor.css` — hierarchical list with expand/collapse, progress bars, status badges
- ✓ Key results nested under objectives with progress indicators
- ✓ Create/edit modal with title, description, target/current values, progress type, due date
- ✓ `GoalDetail.razor` + `.razor.cs` + `.razor.css` — detail panel with progress tracking and status management
- ✓ Manual progress update with current value input
- ✓ Status auto-computation based on progress percentage and due date
- ✓ `TracksDbContext` extended with `Goals`, `GoalWorkItems`
- ✓ `ITracksApiClient` + `TracksApiClient` extended with all goal methods

### G-4: Capacity Planning

- ✓ `SprintCapacityDto`, `MemberCapacityDto`, `ProductCapacityDto` in TracksDtos.cs
- ✓ `GetSprintCapacityAsync()` in AnalyticsService — total/assigned/completed story points per sprint
- ✓ `GetMemberCapacityAsync()` in AnalyticsService — story points per assignee across active sprints
- ✓ `GetProductCapacityAsync()` in AnalyticsService — full capacity overview with overloaded count
- ✓ Controller: `GET /api/v1/sprints/{sprintId}/capacity` in AnalyticsController
- ✓ Controller: `GET /api/v1/products/{productId}/analytics/capacity` in AnalyticsController
- ✓ `CapacityWidget.razor` + `.razor.cs` + `.razor.css` — horizontal bar chart per member
- ✓ Color coding: green (< 60%), yellow (60-90%), orange (90-100%), red (> 100%)
- ✓ Member name + avatar label, story points count, capacity percentage
- ✓ Overloaded badge when members exceed 90% capacity
- ✓ Capacity legend
- ✓ `ITracksApiClient` + `TracksApiClient` extended with `GetProductCapacityAsync()`, `GetSprintCapacityAsync()`

## Tracks Professionalization — Phase H

### H-1: Dark Mode Enhancements

- ✓ Dark mode overrides added to all 11 Tracks CSS files
- ✓ `TracksPage.razor.css` — Kanban columns, cards, card count badges, comment code blocks, empty states, dialogs
- ✓ `ProductDashboardView.razor.css` — KPI cards, chart cards, velocity bars
- ✓ `WorkItemListView.razor.css` — Stats badges, danger buttons
- ✓ `ProductRoadmapView.razor.css` — Loading states, labels
- ✓ `ProductSettingsPage.razor.css` — Member names, icon buttons, transition matrix, WIP inputs
- ✓ `AutomationRuleEditor.razor.css` — Rule cards, empty/loading states
- ✓ `WorkItemFullscreenPage.razor.css` — Denied card, overlay opacity
- ✓ `GoalsList.razor.css` — Goal cards, shadows
- ✓ `CapacityWidget.razor.css` — Widget surface, bar tracks, overload badges
- ✓ `GoalDetail.razor.css` — Detail cards, progress sections, status badges
- ✓ `ChatActivityIndicator.razor.css` — Toast backgrounds, channel events

### H-2: Swimlane Transition Rules

- ✓ `SwimlaneTransitionRule` entity with EF config + composite unique index
- ✓ `SwimlaneTransitionRuleConfiguration` — EF configuration with relationships
- ✓ `SwimlaneTransitionRuleDto` and `SetTransitionRuleDto` in Models
- ✓ `SwimlaneTransitionService` — CRUD transition matrix, validate moves, get allowed targets
- ✓ `TracksDbContext` extended with `SwimlaneTransitionRules` DbSet
- ✓ `TracksServiceRegistration` updated with `SwimlaneTransitionService`
- ✓ `SwimlanesController` extended — GET/PUT transition matrix, GET allowed targets
- ✓ `WorkItemService.MoveWorkItemAsync` checks transition rules before moves
- ✓ `WorkItemsController.MoveWorkItemAsync` returns 409 Conflict for blocked transitions
- ✓ `SwimlaneService.GetSwimlaneByIdAsync()` added
- ✓ `ITracksApiClient` + `TracksApiClient` extended with transition matrix methods
- ✓ `ProductSettingsPage.razor` — Transition Rules section with matrix UI + presets
- ✓ `ProductSettingsPage.razor.cs` — Transition rule state management

### H-3: WIP Limits Enforcement

- ✓ `MoveWorkItemDto.EnforceWipLimit` field added
- ✓ `WorkItemService.MoveWorkItemAsync` checks CardLimit with soft/hard enforcement
- ✓ `WorkItemsController.MoveWorkItemAsync` returns 409 Conflict for blocked WIP moves
- ✓ `KanbanBoard.razor` — WIP warning toast with icon, message, dismiss
- ✓ `KanbanBoard.razor.cs` — `EnforceWipStrictly` parameter, client-side WIP check
- ✓ `ProductSettingsPage.razor` — CardLimit input per swimlane + "Enforce WIP limits" checkbox
- ✓ `ProductSettingsPage.razor.cs` — `SettingsSwimlane.CardLimit`, `_enforceWipStrictly` state
- ✓ WIP toast CSS + transition matrix CSS styles

### H-4: Epic/Feature Swimlane Auto-Creation Fix

- ✓ `SwimlaneService.EnsureWorkItemSwimlanesExistAsync()` — lazy creation on first fetch
- ✓ `GetSwimlanesAsync` calls `EnsureWorkItemSwimlanesExistAsync` for WorkItem containers
- ✓ Replicates product-level swimlanes to epic/feature on first fetch (idempotent, fast-path skip)
- ✓ Falls back to 3 defaults (To Do, In Progress, Done) if product has no swimlanes
- ✓ Retroactively fixes all existing epics/features created before replication was added

### H-5: Side-Panel Kanban Spinner Fix

- ✓ `OpenEpicKanban` / `OpenFeatureKanban` call `StateHasChanged()` after setting `_isLoading = true`
- ✓ `OnOpenKanban` razor handler changed from `InvokeAsync(() => ...)` to `await OpenEpicKanban(...)`

## Required Modules & Schema Separation

> **Reference:** `docs/REQUIRED_MODULES_AND_SCHEMA_SEPARATION_PLAN.md`

### Phase 1 — Authority and database foundation ✓

- ✓ Create `RequiredModules` static registry (`DotNetCloud.Core/Modules/RequiredModules.cs`)
- ✓ Add `IsRequired` to `InstalledModule` entity and EF configuration
- ✓ Generate EF migration `AddIsRequiredToInstalledModule` for CoreDbContext
- ✓ Add `IsRequired` to `ModuleDto`

### Phase 2 — Schema enforcement in naming strategies ✓

- ✓ Update `PostgreSqlNamingStrategy.GetSchemaForModule` to delegate to `RequiredModules.GetSchemaName`
- ✓ Update `SqlServerNamingStrategy.GetSchemaForModule` to delegate to `RequiredModules.GetSchemaName`
- ✓ Update `FilesDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("files")` → `core`
- ✓ Update `ChatDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("chat")` → `core`
- ✓ Update `SearchDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("search")` → `core`
- ✓ Update `ContactsDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("contacts")` → `contacts`
- ✓ Update `CalendarDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("calendar")` → `calendar`
- ✓ Update `NotesDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("notes")` → `notes`
- ✓ Update `TracksDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("tracks")` → `tracks`
- ✓ Update `PhotosDbContext` — replace hardcoded `"photos"` with `GetSchemaForModule("photos")`
- ✓ Update `MusicDbContext` — replace hardcoded `"music"` with `GetSchemaForModule("music")`
- ✓ Update `VideoDbContext` — replace hardcoded `"video"` with `GetSchemaForModule("video")`
- ✓ Update `AiDbContext` — inject `ITableNamingStrategy`, add `HasDefaultSchema("ai")` → `ai`
- ✓ Update all 13 `DesignTimeFactory` files to pass naming strategy
- ✓ Add backward-compatible single-parameter constructors to all 11 DbContexts
- ✓ Build passes with 0 errors; all 21 test projects pass (5,763 tests, 0 failures)

### Phase 3 — Lazy schema creation ✓

- ✓ Create `IModuleSchemaProvider` interface (`DotNetCloud.Core/Modules/IModuleSchemaProvider.cs`)
- ✓ Add `SchemaProvider` field to `ModuleManifestData` (default `"self"`)
- ✓ Create `DbContextSchemaProvider` in `DotNetCloud.Core.Server/Services/` — resolves module DbContexts from DI
- ✓ Create `SelfManagedSchemaProvider` in `DotNetCloud.Core.Data/Services/` — no-op for self-managed modules
- ✓ Create `ModuleSchemaService` in `DotNetCloud.Core.Server/Services/` — dispatches core-managed vs self-managed
- ✓ Register `SelfManagedSchemaProvider` in `DataServiceExtensions.AddDotNetCloudDbContext`
- ✓ Register `DbContextSchemaProvider` + `ModuleSchemaService` in server `ConfigureServices`
- ✓ Gate core server `DbInitializer` on `InstalledModules` status (Enabled/Installing)
- ✓ Trigger schema creation in `SeedKnownModulesAsync` for newly seeded modules
- ✓ Set `IsRequired` on all `InstalledModule` creation paths (seed, setup, CLI install)
- ✓ Update `SetupCommand` — use `RequiredModules.ModuleIds`, guard disabling required modules
- ✓ Update `ModuleCommands` — guard stop/uninstall for required modules
- ✓ Add `"schemaProvider": "core"` to Contacts, Calendar, Notes, AI, Tracks manifest.json files
- ✓ Add `"schemaProvider": "self"` to Example module manifest.json
- ✓ Build passes with 0 errors; all 18 test projects pass (5,104 tests, 0 failures)

### Phase 4 — Seeding and DTO mapping ✓

### Phase 5 — Enforcement in API, CLI, and supervisor ✓

- ✓ `AdminModuleService.StopModuleAsync` — guard against stopping required modules
- ✓ `AdminController.StopModuleAsync` — catch `InvalidOperationException`, return 400 with `MODULE_REQUIRED` code
- ✓ `ProcessSupervisor.SyncDiscoveredModulesToDatabaseAsync` — set `IsRequired` on newly discovered module records
- ✓ `ModuleCommands` — guard stop/uninstall for required modules (already in Phase 3)
- ✓ `SetupCommand` — use `RequiredModules.ModuleIds`, guard disabling required modules (already in Phase 3)

### Phase 6 — install.sh ✓

- ✓ Create `DotNetCloud.Core.Schema` project to host `DbContextSchemaProvider` (later consolidated into Core.Server — see projects-maintenance)
- ✓ `DbContextSchemaProvider` moved to `Core.Server/Services/`; `Core.Schema` project eliminated
- ✓ Move `ModuleSchemaService` to `Core.Data` with `IEnumerable<IModuleSchemaProvider>` dispatch
- ✓ Add `--migrate-only` flag to `SetupCommand` (mutually exclusive with `--beginner`)
- ✓ `RunMigrateOnlyAsync` applies core migrations, syncs module registry, and initializes module schemas
- ✓ Register `DbContextSchemaProvider` via `IModuleSchemaProvider` in both CLI `ServiceProviderFactory` and server `Program.cs`
- ✓ Update `install.sh` fallback warning
- ✓ `SetupCommand` — persist a stable WOPI token signing key during setup and set `config.json` to `root:dotnetcloud 640` so the service can read it
- ✓ `DatabaseSetupHelper` — validate/quote PostgreSQL identifiers (SQL injection + broken-statement hardening)
- ✓ `install.sh` — gate the upgrade path on a successful `dotnetcloud migrate`; pre-release-aware `version_compare`
- ✓ `SystemdServiceHelper` — add `DOTNET_ROOT`, `EnvironmentFile=-/etc/dotnetcloud/env`, and default TMDB key to the unit template
- ✓ `uninstall.sh` — remove the DotNetCloud root CA from the trust store on uninstall
- ✓ `deploy.sh` — write `/opt/dotnetcloud/VERSION` (latest release tag) for correct later install detection
- ✓ SQL Server install support — setup wizard defaults to SQL authentication (password) for SQL Server, provider-neutral migration-failure hints, systemd unit orders after `mssql-server`

### Phase 7 — Update Example module ✓

- ✓ Add `"schemaProvider": "self"` to Example module `manifest.json` (already present)
- ✓ Update `ExampleDbContext` to inject `ITableNamingStrategy` and call `HasDefaultSchema`
- ✓ Update `Program.cs` for self-managed migration pattern (`async Task Main`, config-driven dual-provider DB via `DOTNETCLOUD_CONFIG_DIR`, fail-fast when DB config missing)
- ✓ Add `Npgsql.EntityFrameworkCore.PostgreSQL` and `Microsoft.EntityFrameworkCore.Design` package references
- ✓ Create `ExampleDbContextFactory` for design-time EF tooling
- ✓ Add EF `InitialCreate` migration for the `example` schema
- ✓ Add `ExampleDbContextSqlServerDesignTimeFactory` + SQL Server migration set (`Migrations/SqlServer/`) — canonical dual-provider pattern
- ✓ Remove `UseInMemoryDatabase` fallback + `Microsoft.EntityFrameworkCore.InMemory` package refs from all production module Hosts (fail-fast `InvalidOperationException`)
- ✓ Update `README.md` with schema management documentation

---

## Browser Extension

### Phase 1: Server-Side Extension Support ✅

> All server changes passed `dotnet build DotNetCloud.CI.slnf` and `dotnet test DotNetCloud.CI.slnf`.

#### Step 1.1 — Enable Device Authorization Grant ✅

- ✓ `AllowDeviceCodeFlow()` enabled in `AuthServiceExtensions.cs`
- ✓ Device endpoint URI configured (`/connect/device`)
- ✓ `bookmarks:read` and `bookmarks:write` scopes registered

#### Step 1.2 — Register Extension OIDC Client ✅

- ✓ `dotnetcloud-browser-extension` client registered in `OidcClientSeeder.cs`
- ✓ Public client with device code + refresh token grant types

#### Step 1.3 — Delta Sync Endpoint ✅

- ✓ `GET /api/v1/bookmarks/sync/changes?since=...` with `BookmarkSyncChangesResult`
- ✓ `IBookmarkService.GetSyncChangesAsync()` implemented

#### Step 1.4 — Batch Operations Endpoint ✅

- ✓ `POST /api/v1/bookmarks/batch` with `BatchRequest`/`BatchResponse`
- ✓ `IBookmarkService.BatchAsync()` implemented

### Phase 2: Extension Project Scaffold ✅

#### Step 2.1 — Project Initialization ✅

- ✓ `package.json` — scripts (build, test, typecheck, dev), dependencies
- ✓ `tsconfig.json` — ES2022, strict mode, bundler resolution
- ✓ `jest.config.js` — ts-jest preset
- ✓ `.gitignore`

#### Step 2.2 — Dual Manifests ✅

- ✓ `manifest.chrome.json` (MV3) — permissions, service worker, popup, icons
- ✓ `manifest.firefox.json` (MV3, FF ≥ 109) — browser_specific_settings
- ✓ `vite.config.ts` — dual-browser output via `--mode chrome`/`--mode firefox`

#### Step 2.3 — API Client Layer ✅

- ✓ `src/api/types.ts` — all DTOs (BookmarkItem, BookmarkFolder, SyncChangesResponse, BatchRequest, etc.)
- ✓ `src/api/client.ts` — typed fetch wrapper with all CRUD + sync + batch methods, AbortSignal support, ApiError on non-2xx
- ✓ `src/api/auth.ts` — `getAuthHeaders()` + `isAuthenticated()`

#### Step 2.4 — Auth Modules ✅

- ✓ `src/auth/device-flow.ts` — `initiateDeviceFlow()` + `pollForToken()` (RFC 8628)
- ✓ `src/auth/token-manager.ts` — `getAccessToken()`, `refresh()`, `clearTokens()`, `scheduleRefresh()`, `handleAlarm()`

#### Step 2.5 — Background Service Worker ✅

- ✓ `src/background/service-worker.ts` — alarm handler, install/update hooks, startup refresh scheduling

#### Step 2.6 — Popup Scaffold ✅

- ✓ `src/popup/popup.html` — 380px fixed layout
- ✓ `src/popup/popup.ts` — auth screen + device flow initiation + main UI placeholder
- ✓ `src/popup/styles/popup.css` — full design system (auth screen, main UI, tabs, status footer, spinner)

#### Step 2.7 — Build Scripts ✅

- ✓ `build-extension.ps1` (PowerShell/Windows) — `npm run build` + zip packaging
- ✓ `build-extension.sh` (Bash/Linux) — equivalent for Linux/macOS

#### Step 2.8 — Icons ✅

- ✓ Placeholder icons: 16×16, 48×48, 128×128 PNG

### Phase 3: Authentication ✅

> Phase 3 implements the complete OAuth2 Device Authorization Grant flow (RFC 8628).
> The extension authenticates via device code flow — no passwords stored in the extension.
> Token auto-refresh is scheduled via chrome.alarms before expiry.
> Test coverage: 37 unit tests passing, all build/typecheck clean.

#### Step 3.1 — Device Flow Initiator ✅

- ✓ `src/auth/device-flow.ts` — full RFC 8628 implementation
- ✓ `initiateDeviceFlow(serverUrl)` — POST to `/connect/device` with client credentials and scope
- ✓ `pollForToken(serverUrl, state)` — polls `/connect/token` with proper error handling
- ✓ Error handling: `authorization_pending` (keep polling), `slow_down` (increase interval), `access_denied` (throw), `expired_token` (throw)
- ✓ Token stored via `TokenManager.storeTokens()` on success
- ✓ Verifies scope includes `bookmarks:read` and `bookmarks:write`
- ✓ Supports AbortSignal for cancellation
- ✓ Deadline enforcement: exits when device code expires

#### Step 3.2 — Token Manager ✅

- ✓ `src/auth/token-manager.ts` — full token lifecycle management
- ✓ `TokenManager.storeTokens()` — persists to `chrome.storage.local` + schedules refresh
- ✓ `TokenManager.getTokens()` — reads stored TokenSet
- ✓ `TokenManager.getAccessToken()` — returns valid token, auto-refreshes within 60s of expiry
- ✓ `TokenManager.refresh()` — POST to `/connect/token` with refresh_token; handles `invalid_grant`/`revoked` (clears tokens)
- ✓ `TokenManager.clearTokens()` — removes tokens + clears refresh alarm
- ✓ `TokenManager.scheduleRefresh()` — creates `chrome.alarms` alarm to fire 60s before expiry
- ✓ `TokenManager.handleAlarm(alarm)` — routes `token-refresh` alarm to `refresh()`
- ✓ Background service worker: `chrome.alarms.onAlarm` listener + startup refresh scheduling

#### Step 3.3 — Auth Test Coverage ✅

- ✓ `tests/device-flow.test.ts` — 10 tests (initiation, polling, error handling, abort, deadline)
- ✓ `tests/token-manager.test.ts` — 22 tests (store/get/refresh/clear/schedule/handleAlarm)
- ✓ `tests/auth-api.test.ts` — 5 tests (getAuthHeaders, isAuthenticated, null states)
- ✓ All tests pass with mocked `chrome.*` APIs and fetch interceptor

### Phase 4: Sync Engine ✓

#### Step 4.1 — ID Mapping Store ✓

- ✓ `src/sync/mapping-store.ts` — bidirectional browser↔server ID maps (completed as scaffold)
- ✓ Full bidirectional ID mapping API (getServerId, getBrowserNodeId, setMapping, removeMapping, get/setCursor, clearAll)
- ✓ Full test coverage for mapping store (completed in Phase 6: 18 tests)

#### Step 4.2 — Initial Sync ✓

- ✓ `src/sync/initial-sync.ts` — server-first full sync algorithm
- ✓ Folder tree reconstruction (topological sort, parent-before-child creation)
- ✓ Browser-only bookmark detection + batch create with clientRef→serverId mapping
- ✓ `isInitialSyncInProgress` flag for push-sync guard
- ✓ Service worker integration with auth-driven initialization

#### Step 4.3 — Incremental Push ✓

- ✓ `src/sync/push-sync.ts` — all 4 `chrome.bookmarks` event listeners (onCreated, onRemoved, onChanged, onMoved)
- ✓ Debounced 500ms per node ID to coalesce rapid changes
- ✓ Guards for browser root nodes and in-progress initial sync
- ✓ Pending operations queue for offline periods (flush on reconnect)
- ✓ Server API calls: create/update/delete bookmark, create/update/delete folder, move

#### Step 4.4 — Incremental Pull ✓

- ✓ `src/sync/pull-sync.ts` — 5-min `chrome.alarms` periodic poll
- ✓ Full pull cycle: fetch changes → apply folders → apply bookmarks → process deletions → update cursor
- ✓ Pagination support (hasMore → immediate follow-up cycles)
- ✓ Server-wins conflict resolution (always applies server state)
- ✓ Service worker integration (startPullSync/stopPullSync controlled by auth state)

### Phase 5: Popup UI ✅

#### Step 5.1 — Auth Screen ✅

- ✓ Server URL input + "Connect" button (completed as scaffold)

#### Step 5.2 — Main Popup Structure ✅

- ✓ Header, tab nav, status footer (completed as scaffold)
- ✓ Tab switching logic with dynamic panel loading
- ✓ Error handling per panel with retry button

#### Step 5.3 — Save Panel ✅

- ✓ `SavePanel.ts` — auto-fill URL/title from active tab via `chrome.tabs.query`
- ✓ Folder picker with lazy-loaded indented folder tree (topological sort)
- ✓ Tags input with chip rendering (Enter/comma to add, × to remove)
- ✓ Notes textarea with collapse/expand toggle
- ✓ Save/Update button — detects existing bookmark by URL search, shows "Update Bookmark" for duplicates
- ✓ Success toast with auto-close (800ms) after save
- ✓ Last-used folder persistence via `chrome.storage.local`
- ✓ Fire-and-forget preview trigger after create

#### Step 5.4 — Browse Panel ✅

- ✓ `BrowsePanel.ts` — folder tree navigation with breadcrumb trail
- ✓ Clickable breadcrumb links for backtracking
- ✓ Bookmark list with favicons from Google's favicon service (`www.google.com/s2/favicons`)
- ✓ Folder/bookmark separation with visual divider
- ✓ Infinite scroll (load next 20 on scroll to bottom)
- ✓ Right-click context menu: Open in New Tab, Copy URL, Delete
- ✓ Refresh button to reload current folder
- ✓ Empty state messaging

#### Step 5.5 — Search Panel ✅

- ✓ `SearchPanel.ts` — debounced search (300ms) via `GET /api/v1/bookmarks/search`
- ✓ Results display with favicon, title, domain URL, and folder path breadcrumb
- ✓ Click result → `chrome.tabs.create({ url })` + close popup
- ✓ Empty query → show "Recently Added" bookmarks
- ✓ "No results" state with hint text
- ✓ Search failure state with retry guidance

#### Step 5.6 — Sync Status Footer ✅

- ✓ Real-time sync status with color-coded dot (green = recent, amber = old, red = error, grey = offline)
- ✓ Auto-refresh every 15 seconds
- ✓ Click footer → sync details overlay showing last sync time and synced bookmark count
- ✓ "Sync Now" button in overlay to trigger manual pull cycle
- ✓ Cursor-based time display ("Synced just now", "Synced X min ago", "Synced X hours ago")

### Phase 6: Build, Tests & Docs ✅

#### Step 6.1 — Build Pipeline ✅

- ✓ `vite.config.ts` — dual-browser output (completed as scaffold)
- ✓ `build-extension.ps1` / `build-extension.sh` (completed as scaffold)

#### Step 6.2 — Unit Tests ✅

- ✓ Auth module tests (37 tests, completed in Phase 3)
- ✓ `tests/mapping-store.test.ts` — 18 tests covering set/get/remove/clear/cursor for both bookmark and folder maps, persistence across calls, reverse lookup
- ✓ `tests/initial-sync.test.ts` — 7 tests covering auth guard, folder tree reconstruction, browser-only bookmarks batch, pagination, cursor persistence, isInitialSyncInProgress flag lifecycle
- ✓ `tests/push-sync.test.ts` — 5 tests covering lifecycle (start/stop, idempotency), listener registration for all 4 bookmark events
- ✓ `tests/conflict-resolution.test.ts` — 12 tests covering server-wins (title/URL conflict), deletion handling (bookmark + folder), missing mapping guards, folder application (create/update), bookmark creation, pull cycle guards (no cursor, not authed)
- ✓ All 79 tests pass: `npm test` clean, `npx tsc --noEmit` clean, `npm run build:chrome` clean

#### Step 6.3 — Documentation Updates ✅

- ✓ Updated IMPLEMENTATION_CHECKLIST.md — Phase 6 marked complete
- ✓ Updated MASTER_PROJECT_PLAN.md — Phase 6 status/details updated

#### Step 6.4 — Dependency Hygiene (Dependabot) ✅

- ✓ Replaced `jest` + `ts-jest` + `@types/jest` with Node's built-in `node:test` runner (8 suites, 84 tests)
- ✓ `tsconfig.test.json` + `test-dist/` compile step; `npm test` runs the compiled suites
- ✓ Removed unused `webextension-polyfill` and the now-unreachable `js-yaml` override
- ✓ 331 → 57 npm packages; `glob` / `cross-spawn` gone (Dependabot #38–#41)
- ✓ `npm test`, `npm run typecheck`, `npm run build` all clean

---

## Module Help Sidebar (Standalone Feature)

**Goal:** Add in-app usage help for every module via "Help" link pinned to each module's sidebar.

#### Shared Infrastructure ✅

- ✓ Create `ModuleHelpLink.razor` shared component in `UI.Shared/Components/Navigation/`
- ✓ Create `ModuleHelpLink.razor.css` with help link styling (icon-only when collapsed, separator above)
- ✓ Create `ModuleHelp.razor` parameterized route handler at `/apps/{Module}/help` with breadcrumb, back button, and module-not-found fallback
- ✓ Create `ModuleHelp.razor.css` with help page layout and shared help content styles

#### Module Help Route Wrappers ✅

- ✓ Create 13 route wrappers in `UI.Web/Components/Pages/Modules/Help/` — one per module (Files, Notes, AI, Calendar, Contacts, Chat, Bookmarks, Email, Music, Photos, Tracks, Video, Example)
- ✓ Each wrapper delegates to `<ModuleHelp>` with module-specific help content

#### Module Help Content Components ✅

- ✓ Create 12 help content Razor components — one per module in each module's `UI/` folder
- ✓ Modules with existing docs (Files, Notes, AI, Calendar, Contacts) informed by `docs/user/*.md`
- ✓ Modules without docs (Chat, Bookmarks, Email, Music, Photos, Tracks, Video) have original write-ups
- ✓ All follow standard structure: Overview → Features → How-To → Tips & FAQ

#### Example Module Reference ✅

- ✓ Create `ExampleSidebar.razor` collapsible sidebar with help link pinned at bottom
- ✓ Create `ExampleSidebar.razor.css` with sidebar styling
- ✓ Create `ExampleHelpContent.razor` as reference template for other modules
- ✓ Refactor `ExampleNotesPage.razor` to sidebar + main content layout
- ✓ Create `ExampleNotesPage.razor.css` for layout styling

#### Sidebar Help Link Integration ✅

- ✓ Add help link to `FileSidebar.razor`
- ✓ Add help link to `ChatPageLayout.razor` sidebar
- ✓ Add help link to `ContactsPage.razor` sidebar
- ✓ Add help link to `CalendarPage.razor` sidebar
- ✓ Add help link to `NotesPage.razor` sidebar
- ✓ Add help link to `TracksPage.razor` sidebar
- ✓ Add help link to `PhotosPage.razor` sidebar
- ✓ Add help link to `MusicPage.razor` sidebar
- ✓ Add help link to `VideoPage.razor` sidebar
- ✓ Add help link to `AiChatPage.razor` sidebar
- ✓ Add help link to `BookmarksPage.razor` sidebar
- ✓ Add help link to `EmailPage.razor` sidebar

#### Build & Validation ✅

- ✓ `dotnet build DotNetCloud.CI.slnf` — zero errors
- ✓ All 13 modules have help links in their sidebars
- ✓ All 12 help content components authored and accessible
- ✓ Unknown module route shows "Module not found" gracefully
- ✓ Project references added for modules that needed `UI.Shared`

#### Content Audit &amp; Refresh ✅ (2026-08-27)

- ✓ Audited every module's `{Module}HelpContent.razor` against the module's current UI code, services, and `docs/user/*.md`
- ✓ Removed stale claims (Chat message pinning & cross-channel search, Video playlists, Notes pin/drag, Bookmarks auto-metadata, Calendar event search/timezone/visibility, Email rich text/drafts/signatures, Contacts group management, Photos upload button)
- ✓ Added missing current features (Email rules & accounts, Calendar recurrence & iCal export/import, Files document editor/comments/version history/multi-select, Music visualizer/enrichment/recommendations, Photos editing & library settings, Tracks views & keyboard shortcuts, Video series/subtitles/transcoding/metadata editing)
- ✓ Corrected terminology (Tracks Products→Epics→Features→Items, Favorites star vs heart)
- ✓ Build verified: `dotnet build DotNetCloud.CI.slnf -c Release` — 0 warnings, 0 errors

---

## Closed System Mode

> **Reference:** `docs/CLOSED_SYSTEM_MODE_PLAN.md`

### Phase A: Data Model — `PasswordChangeRequired` Flag ✅

#### Step phase-a.1 — Add `PasswordChangeRequired` property to `ApplicationUser`

- ✓ `bool PasswordChangeRequired { get; set; } = false` property on `ApplicationUser`
- ✓ XML doc comment

#### Step phase-a.2 — Update EF configuration

- ✓ `.IsRequired().HasDefaultValue(false)` for new property

#### Step phase-a.3 — Scaffold EF migration

- ✓ Migration `AddPasswordChangeRequired` adds column to `AspNetUsers` table

### Phase B: Closed System Setting

- ✓ Define `SystemSettingKeys.ClosedSystemEnabled` constant
- ✓ Verify admin can toggle via existing Settings UI

### Phase C: Registration Gate — Block Self-Registration in Closed Mode ✅

- ✓ Add closed-system check to `AuthService.RegisterAsync`
- ✓ Update `AuthController.RegisterAsync` for proper HTTP response (`403 Forbidden`)
- ✓ Update self-registration UI (`Register.razor`) with "registration disabled" message

### Phase D: Password Change on First Login

- ✓ Create `ChangePassword.razor` page
- ✓ Create form-post endpoint for password change
- ✓ Add API endpoint for password change
- ✓ Modify session login flow to redirect when `PasswordChangeRequired`
- ✓ Modify API login flow (`AuthService.LoginAsync`)

### Phase E: Middleware — Enforce Password Change ✅

- ✓ Create `PasswordChangeRequiredMiddleware`
- ✓ Register middleware in pipeline

### Phase F: Admin User Creation UI Updates ✅

- ✓ Update `UserCreate.razor` with `PasswordChangeRequired` checkbox
- ✓ Update `RegisterRequest` DTO

### Phase G: Testing & Verification ✅

- ✓ Unit tests for `AuthService` (5 new tests: closed system register/login scenarios)
- ✓ Integration tests (5 new tests: HTTP-level closed system flow)
- ✓ Manual verification checklist

### Phase H: About Module ✅

#### Step H.1 — About Module Projects

- ✓ `DotNetCloud.Modules.About/` — Core project (SDK=Razor, net10.0)
- ✓ `DotNetCloud.Modules.About.Host/` — Host project (SDK=Web, net10.0)
- ✓ AboutModuleManifest.cs — Id="dotnetcloud.about"
- ✓ AboutModule.cs — IModuleLifecycle (no database, display-only)
- ✓ UI: \_Imports.razor, AboutPage.razor, AboutHelpContent.razor
- ✓ Host: Program.cs, AboutLifecycleService.cs, AboutHealthCheck.cs

#### Step H.2 — About Page Content

- ✓ Overview section — platform description, architecture, license info
- ✓ Version section — reads assembly metadata (InformationalVersion, FileVersion, Runtime, OS, Architecture)
- ✓ Attributions section — complete list of bundled JS libraries (Highlight.js, Butterchurn, QRCode.js, MediaPipe, webextension-polyfill)
- ✓ Attributions section — complete list of NuGet packages with licenses (37 entries)
- ✓ Attributions section — Docker base images

#### Step H.3 — Infrastructure Wiring

- ✓ Both projects added to DotNetCloud.sln and DotNetCloud.CI.slnf
- ✓ Core.Server/Program.cs — Blazor assembly reference
- ✓ Core.Server.csproj — Project references for both projects
- ✓ DotNetCloud.UI.Web.csproj — Project reference for help page
- ✓ ModuleUiRegistrationHostedService.cs — ModuleUiDescriptor entry
- ✓ ModuleHelp.razor — "about" added to ModuleNameMap
- ✓ AboutHelp.razor — Help route page created
- ✓ About.razor — Route wrapper at `/apps/about` with ModulePageHost
- ✓ Build: 0 errors, 0 warnings

---

## Mandatory TOTP for All Users (2026-12-10)

> **Reference:** `docs/MASTER_PROJECT_PLAN.md` → "Mandatory TOTP for All Users"

### Phase A — Admin-Controlled TOTP Requirement ✅

- ✓ `SystemSettingKeys.MfaRequiredForAllUsers` constant (+ default `"false"`)
- ✓ Default `dotnetcloud.core / MfaRequiredForAllUsers` setting seeded by `DbInitializer`
- ✓ Form login redirects unenrolled users to `/auth/mfa-setup?returnUrl=…`
- ✓ `AuthService.LoginAsync` throws `MFA_SETUP_REQUIRED` (no tokens issued)
- ✓ `AuthController` returns `403 MFA_SETUP_REQUIRED`
- ✓ `MfaSetupRequiredMiddleware` redirects every page request while unenrolled (policy cached 30 s)
- ✓ `POST /api/v1/core/auth/mfa/totp/disable` refused (`403 MFA_REQUIRED`) while the policy is on
- ✓ Admin → Settings "Security" card toggle for "Require TOTP for all users"
- ✓ Unit tests (`AuthServiceTests`) + integration tests (`MfaPolicyIntegrationTests`)
- ✓ First-login verification: self-registered and admin-created users (after forced password change)
  start TOTP setup; generated code verifies, session released, next login challenged (`/auth/mfa-verify`)
- ✓ `MfaPolicyDisabledIntegrationTests`: policy off → no enrollment detour; `AdminMfaRequired` alone
  does not affect non-administrators
- ✓ `MFA_SETUP_REQUIRED` documented in `docs/api/AUTHENTICATION.md` and `docs/api/ERROR_HANDLING.md`

### Phase B — User Self-Service TOTP (policy off) ✅

- ✓ `MfaStatusResponse` DTO + `IMfaService.GetStatusAsync`
- ✓ `GetTotpSetupAsync(userId)` — reuses the existing key
- ✓ `RegenerateTotpSetupAsync(userId)` — explicit fresh key; blocked while MFA is enabled
- ✓ `DisableMfaAsync` keeps the authenticator key for reuse and removes recovery codes
- ✓ `GET /api/v1/core/auth/mfa/status` reports real state + `isMfaRequiredForAllUsers`
- ✓ `POST /api/v1/core/auth/mfa/totp/setup?regenerate=true` (`400 MFA_ALREADY_ENABLED` while enabled)
- ✓ Profile page: Set up / Disable buttons, policy notice, confirmation dialog
- ✓ Re-enable asks: reuse the previous authenticator vs. start fresh (`/auth/mfa-setup?regenerate=true`)
- ✓ `MfaServiceTests` + `MfaSelfServiceIntegrationTests`
- ✓ Docs: `AUTHENTICATION.md`, `ERROR_HANDLING.md` (`MFA_ALREADY_ENABLED`)

---

## Virtual File Syncing — Files On-Demand

> **Reference:** `docs/VIRTUAL_FILE_SYNCING_PLAN.md`

### Phase 1 — Server-Side Prerequisites

#### Step 1.1 — Range Header Support on Chunk Download

- ✓ Enable `enableRangeProcessing: true` on chunk download endpoint
- ✓ Add `Accept-Ranges: bytes` response header
- ✓ Chunk endpoint returns `206 Partial Content` for `Range` requests
- ✓ Full-file download (no Range header) still returns `200 OK` unchanged
- ✓ `Content-Range` header present in partial responses (ASP.NET Core automatic)

#### Step 1.2 — `?metadataOnly=true` on Tree Endpoint

- ✓ Add `metadataOnly` query parameter to `GET /api/v1/sync/tree`
- ✓ Add `bool metadataOnly` parameter to `ISyncService.GetFolderTreeAsync`
- ✓ `BuildTreeNodeAsync` skips `ContentHash` when `metadataOnly=true`
- ✓ `SyncController.GetTreeAsync` accepts and forwards `metadataOnly` parameter

### Phase 2 — Core Abstraction Layer ✅

- ✓ `IVirtualFileProvider` interface in `VirtualFiles/` namespace with XML doc comments
- ✓ `HydrationState` enum + `LocalFileRecord.HydrationState` property
- ✓ Schema evolution for `HydrationState` column in `LocalStateDb.RunSchemaEvolutionAsync`
- ✓ `VirtualFileSettings` class + `VirtualFileStorageMode` enum
- ✓ `VirtualFileSyncEngine` class wrapping `ISyncEngine` with mode switch logic
- ✓ DI registration + `NoOpVirtualFileProvider` stub for unsupported platforms

### Phase 3 — Windows Implementation ✅

- ✓ P/Invoke wrappers for Cloud Filter API (`CfApiNative.cs`, `CfApiTypes.cs`)
- ✓ `CloudFilterSyncProvider : IVirtualFileProvider` (with `CloudFilterCallbacks`)
- ✓ DI wiring: `CloudFilterSyncProvider` registered on Windows
- ☐ Shell integration (icon overlays, context menu) — deferred to later phase

### Phase 4 — Linux Implementation ✅

- ✓ FUSE dependency & project setup (LTRData.FuseDotNet, Linux-conditional)
- ✓ `FuseSyncFilesystem : IVirtualFileProvider` + `DotNetCloudFuseOperations : IFuseOperations`
- ✓ Local content cache with LRU eviction (LruCacheManager wired into FUSE read path)
- ✓ Installer integration (fuse3 checks in tools/install.sh)
- ✓ DI registration: `FuseSyncFilesystem` registered on Linux

### Phase 5 — SyncTray UI Integration ✅

- ✓ "Storage Mode" setting in SettingsViewModel + SettingsWindow.axaml
- ✓ Wire VFS lifecycle in App.axaml.cs
- ✓ VFS status in TrayViewModel (tooltip, periodic refresh)

### Phase 6 — Testing & Validation ✅

- ✓ Unit tests for VirtualFileSyncEngine (17 tests)
- ✓ Unit tests for VirtualFileSettings (10 tests)
- ✓ Unit tests for LruCacheManager (12 tests)
- ✓ Unit tests for CloudFilterSyncProvider (8 tests)
- ✓ Contract tests for FuseSyncFilesystem (updated for Phase 4 implementation)
- ✓ Build: 0 errors on Debug + Release. Tests: 253/254 pass

---

## Bug Fixes (2026-07-26)

### Files Module — Scrolling

- ✓ Fix `.files-page-main` CSS `overflow: hidden` → `overflow-y: auto` to enable vertical scrolling when file listings exceed viewport height

### Video Module — Series/Episode Detection

- ✓ Fix `AutoDetectSeriesAsync` loop index bug: loop started at `i=1`, skipping the first path segment. When library source points directly at the show folder (e.g., `_dotnetcloud/TV/Star Trek/Discovery`), the relative scan path is `Season 1/Episode 1.mkv` and the `"Season 1"` folder at index 0 was never checked.
- ✓ Pass `sourceName` to `AutoDetectSeriesAsync` so it can use the library source name as the series name fallback when the season folder is the first path segment (no parent folder to extract series name from)

---

## Notification Fan-Out Unification (2026-08-16)

> **Reference:** `docs/NOTIFICATION_FANOUT_UNIFICATION_PLAN.md` (branch `fix/notification-flow`)

### Phase 1 — Consolidate Producers (close the 5-event gap)

- ✓ `NotificationProducer` — single bell producer for all 8 cross-module events
- ✓ File shared (user-targeted) → bell "File shared with you" (the fix)
- ✓ Quota warning / quota critical → bell system alerts
- ✓ Public link accessed / share expiring → bell to share creator
- ✓ Resource shared / user mentioned / reminder triggered → bell (unchanged titles/types)

### Phase 2 — `NotificationCreatedEvent` + Dispatcher

- ✓ `NotificationCreatedEvent` published by `NotificationService` after `SaveChangesAsync`
- ✓ `INotificationChannel` abstraction + `NotificationFanOutDispatcher` (per-channel failure isolation)
- ✓ `SendToManyAsync` publishes one `NotificationCreatedEvent` per persisted row

### Phase 3 — Channel Implementations

- ✓ `RealtimeNotificationChannel` — SignalR `notification.created` to recipient (bell live refresh)
- ✓ `PushNotificationChannel` — gRPC to Chat module `NotificationRouter` (FCM)
- ✓ `NullEmailChannel` — stub (real email deferred)

### Phase 4 — gRPC Push RPC (Core.Server → Chat)

- ✓ `SendPushNotification` RPC in `chat_service.proto` + `ChatGrpcService`
- ✓ `IChatApiClient.SendPushNotificationAsync` + `ChatGrpcApiClient` implementation
- ✓ Chat `NotificationRouter` owns preference/presence/DND gating — not duplicated in Core

### Phase 5 — Rewire `NotificationEventSubscriber`

- ✓ Subscribes `NotificationProducer` to all 8 events + `NotificationFanOutDispatcher` to `NotificationCreatedEvent`
- ✓ Unsubscribes all 9 subscriptions on shutdown

### Phase 6 — DI Registration + Cleanup

- ✓ Removed `NoOpPushNotificationService` + Core.Server `PushNotifications` namespace (dead code)
- ✓ Deleted 9 obsolete push/in-app handler files
- ✓ Registered 3 fan-out channels (scoped)
- ✓ `GrpcHealthServiceImpl` calendar push fallback now uses `IChatApiClient` (no Core push service)

### Phase 7 — Tests

- ✓ `NotificationProducerTests` — 11 tests (null recipient, quota, public link, share expiry, PIM events)
- ✓ `NotificationFanOutDispatcherTests` — 2 tests (all channels called, throwing channel isolation)
- ✓ `PushNotificationChannelTests` — 7 tests (category mapping per `NotificationType`)
- ✓ `ChatGrpcServicePushTests` — 3 tests (invalid user id, forward to push service, unknown category)
- ✓ Removed obsolete `NotificationHandlerTests.cs` (tested deleted push handlers)

### Phase 8 — Documentation

- ✓ `IMPLEMENTATION_CHECKLIST.md` updated (this section)
- ✓ `MASTER_PROJECT_PLAN.md` updated

### Verification

- ✓ `dotnet build DotNetCloud.CI.slnf -c Release` — 0 errors
- ✓ Core.Server tests: 590 passed
- ✓ Chat tests: 1311 passed
- ✓ Core tests: 489 passed

---

## SOC 2 Type II Compliance (2026-08-18)

> **Reference:** `docs/SOC2_TYPE_II_COMPLIANCE_PLAN.md` — branch `feature/soc2-level-ii-compliance`

### Workstream A — Compliance scanner (offline audit tool)

- ✓ Rewrote `scripts/soc2-compliance-scan.sh` in place with 13 criteria-tagged checks (CC6/CC7, C1, PI1, CC7, C2/P6, P6) + IPv4/.deps/minified-JS false-positive fixes
- ✓ Added `--markdown` (default), `--txt`, and `--ci` (JSON + exit 1 on untriaged findings) output modes
- ✓ Added module & project coverage section (all 15 modules + clients/UI/CLI, 0 missing)
- ✓ Exclusion globs per plan §3.3 (tests, bin, obj, root `modules/`, `wwwroot`, minified, `.deps.json`, Designer.cs); scanner scripts self-excluded; excludes applied **after** include globs (ripgrep last-match-wins — verified: no self-matches, no `wwwroot`/`*.min.js`/`blazor.web.js` blobs); `SOC2_REPORT_DIR` honored to redirect the report
- ✓ Added **Windows-native PowerShell scanner** `scripts/soc2-compliance-scan.ps1` (Select-String, no ripgrep)
- ✓ **Offline-only execution** (2026-08-19): scan runs as an **offline, administrator-run audit** with source available — no server-side execution. Reverted the online implementation (`Soc2ScanCoordinator`, `POST/GET /api/v1/core/admin/soc2/scan`, `/admin/soc2` page + nav item, `Soc2` config, `deploy.sh` shipping step + marker + traverse-ACL grant) so the production service has **no access** to the source repo. Walkthrough: `docs/admin/SOC2_COMPLIANCE_ADMIN_GUIDE.md` §3

### Workstream B — Persisted audit trail (CC4/P7)

- ✓ `AuditLog` entity + `AuditLogConfiguration` (indexes: timestamp, module+timestamp, entity, caller-user)
- ✓ `CoreDbContext` `AuditLogs` DbSet + model configuration
- ✓ Migrations for both providers: `AddAuditLog` (PostgreSQL) + `AddAuditLog_SqlServer` (SQL Server)
- ✓ **Dual-provider migration split** (2026-08-19) — created separate `*.Data.SqlServer` projects for Core + all 14 modules; moved SQL Server migrations + design-time factories into them; removed `ProviderAwareMigrationsAssembly`; wired host/CLI/Core.Server project references + solution/CI filter; full CI build 0 errors, unit tests green
- ✓ Applied `AddAuditLog_SqlServer` (+ 2 pre-existing pending Core migrations) to production SQL Server; verified `dbo.AuditLogs` table + all 10 columns + 0 rows; model snapshot synced (no pending-model-changes)
- ✓ `AuditLogService` (write-through, scoped, mirrors Serilog audit sink)
- ✓ gRPC `CoreCapabilities.LogAudit` rpc + messages + handler in `GrpcHealthServiceImpl`
- ✓ `AuditLoggerGrpcClient` + `AddAuditLogger()` registered in all 15 module hosts
- ✓ Instrumentation: Core.Server auth controllers (Auth, AuthSession, Mfa, UserManagement, Admin) + all 15 modules (`rg "LogAsync" src/Modules` hits in 15/15)

### Workstream C — Retention & disposal (C2/P6)

- ✓ `core.AuditLogRetentionDays` (365) + `core.TrashRetentionDays` (30) system-setting keys
- ✓ `AuditLogPurgeHostedService` — daily batched purge, logs purged count, registered in `Program.cs`

### Workstream D — Upload validation (PI1/CC6)

- ✓ Verified all upload endpoints use `IFileValidationService` (avatar, contacts avatar/attachment, bookmarks import, email attachment, tracks CSV) + `RequestSizeLimit`
- ✓ `IFileValidationService` registered in Core.Server + Bookmarks/Email/Tracks/Contacts hosts

### Workstream E — Dependency remediations (CC7)

- ✓ `dotnet list package --vulnerable --include-transitive` clean (no new advisories)
- ✓ Added dated compensating controls + review date (2026-11-18) to both `NuGetAuditSuppress` entries

### Workstream F — OpenIddict key rotation (CC6/C1)

- ✓ Confirmed automatic `OidcKeyRotationService` (90-day rotation, 120-day retention) registered; explicit `Auth:KeyRotation` defaults in appsettings.json
- ✓ Added `scripts/rotate-oidc-keys.sh` (backup + new signing key + verification)
- ✓ Added admin **Rotate OIDC Keys** button (`/admin/settings`) → `POST /api/v1/core/admin/security/rotate-oidc-keys` (backs up keys, generates signing + encryption keys, sets `core.OidcKeysPendingRestart` flag, cleans old keys, audited)
- ✓ Added **restart-to-activate banner** + **Activate now** button → `POST /api/v1/core/admin/restart` (graceful restart; flag cleared on startup by `OidcKeyRotationService`)
- ✓ systemd units set to `Restart=always` (install.sh + `SystemdServiceHelper`) so graceful restarts recover
- ✓ Documented manual + emergency rotation in `DEPLOYMENT_HARDENING.md` §11 and admin guide §5

### Workstreams G–I — Availability, confidentiality, processing integrity

- ✓ Verified `BackupHostedService` + health endpoints; restore-test runbook in admin guide §6
- ✓ TLS bypass hits verified env-gated; raw SQL verified parameterized (constant SQL, parameterized inputs)
- ✓ PII inventory + data-subject procedure documented

### Workstream J — Privacy (P1–P8)

- ✓ `docs/security/PII_INVENTORY.md` — PII categories, field-level table, retention/disposal, DSAR procedure

### Workstream K — Client hardening (CC6/C1)

- ✓ Verified `EncryptedFileTokenStore`, `AndroidKeyStoreTokenStore`, TLS validation, updater signature checks (static audit)

### Workstream L — Control matrix, evidence + auditor report

- ✓ `docs/security/SOC2_CONTROL_MATRIX.md`
- ✓ `docs/security/SOC2_TYPE_II_AUDITOR_REPORT.md` (draft template)
- ✓ `docs/security/SOC2_AUDITOR_GUIDE.md`, `docs/admin/SOC2_COMPLIANCE_ADMIN_GUIDE.md` (already present, referenced)

### Verification

- ✓ `dotnet build` — Core.Server, Core.Data, Core.Grpc, all 15 module hosts (0 errors)
- ✓ Scanner `--markdown` report generated; module coverage 15/15 + clients/UI/CLI, 0 missing
- ✓ `dotnet list package --vulnerable` clean
- ✓ Core.Server tests pass (597; the 4 online-scan coordinator tests were removed with the revert)
- ✓ Deployed to production (2026-08-19) — online scan removed; scanner is offline-only (admin guide §3)
- ☐ Commit on `feature/soc2-level-ii-compliance` (awaiting user sign-off)

## SyncTray Multi-Folder Sync & Folder Size Limit (2026-08-23)

**Objective:** Allow SyncTray users to register multiple local sync folders per account (each
mapped 1:1 to a chosen remote folder), track registrations server-side, replace the
`.selective-sync.json` "mystery file" with SQLite-backed rules, and add a folder size limit
(default 250 MB) that skips over-limit folders after a one-time per-folder prompt.

### Server — Sync folder registrations

- ✓ `SyncFolderRegistration` entity + EF config + DbSet (`FilesDbContext`)
- ✓ PostgreSQL + SQL Server migrations (`SyncFolderRegistration`, `SyncFolderRegistration_SqlServer`)
- ✓ `ISyncFolderRegistrationService` / `SyncFolderRegistrationService` (list/register/unregister; ownership, folder-type, and remote-overlap validation via `MaterializedPath`)
- ✓ `SyncFoldersController` (`api/v1/files/sync/folders` GET/POST/DELETE)
- ✓ DI registration in `FilesServiceRegistration.AddFilesServices`
- ✓ Recursive `folderId` scoping in `SyncService.GetChangesSinceAsync` / `GetChangesSinceCursorAsync`
- ✓ End-to-end manual verification against a running server (cloud.dotnetcloud.net, 2026-08-23): register/unregister/idempotent re-registration, descendant + ancestor rejection (HTTP 409), disjoint registration, recursive scoped changes — all PASS

### Client — multi-folder model & engine

- ✓ `Guid? ServerFolderId` + `ServerFolderDisplayPath` on `SyncContext` / `SyncContextRegistration` / `AddAccountRequest`
- ✓ `folderId` added to cursor `GetChangesSinceAsync` + sync-folder registration methods in `DotNetCloudApiClient`
- ✓ Folder-scoped `SyncEngine`: scoped tree/changes calls, path-map re-rooting, `EnsureParentFolderAsync` scoped parent
- ✓ `SyncContextManager.AddFolderAsync` (reuses account tokens, no re-auth) + server registration/unregistration/reconcile
- ✓ `SyncFolderOverlapGuard` (bidirectional local overlap)
- ✓ Manual verification (mint-OptiPlex-7010, 2026-08-23): two folders on one account sync independently into distinct remote folders (client `AddFolderAsync` + server registrations + per-root engine verified)
- ✓ Fixed upgrade bug found during testing: `StartContextInternalAsync` now runs `stateDb.InitializeAsync` before `SelectiveSyncConfig.LoadAsync` so the `SyncFolderRules` table is created/evolved on pre-existing DBs

### Client — DB-backed sync folder rules (no `.selective-sync.json`)

- ✓ `SyncFolderRule` table + `RunSchemaEvolutionAsync` upgrade for existing DBs
- ✓ `ILocalStateDb.GetSyncFolderRulesAsync` / `ReplaceSyncFolderRulesAsync`
- ✓ `ISelectiveSyncConfig` / `SelectiveSyncConfig` persist to SQLite (context-scoped)
- ✓ `SyncContextManager` load/save via DB + one-time legacy `.selective-sync.json` import
- ✓ `FolderBrowserViewModel` no longer takes a config-file path
- ✓ Verified (mint-OptiPlex-7010, 2026-08-23): legacy `.selective-sync.json` imported once into `SyncFolderRules` (state.db) and the file removed locally + remotely; no new `.selective-sync.json` created

### Client — folder size limit

- ✓ `SyncFolderSizePlanner` (drill-down/walk-up, maximize included folders, whole-folder exclusion)
- ✓ `LimitFolderSizeEnabled` + `MaxFolderSizeMb` settings + Settings UI
- ✓ `ISyncContextManager.ApplySizeLimitDecisionAsync` (SizeLimit rules)
- ✓ Prompt UX + automatic planner run at sync start (surfaces `SizeLimitDecisionRequested`) — verified end-to-end (mint-OptiPlex-7010, 2026-08-23): planner excludes deepest over-limit folders (parents/root kept), prompt raised once per folder, decision persisted as a `SizeLimit` rule, no re-prompt after decision, over-limit file content not downloaded

### Tests

- ✓ Server: `SyncFolderRegistrationServiceTests`, `SyncServiceTests` (recursive scope), `EntityConfigurationTests`
- ✓ Client: `DotNetCloudApiClientTests`, `SyncEngineTests` (scoped), `SyncFolderOverlapGuardTests`, `SyncFolderSizePlannerTests`, `LocalStateDbTests`, `SelectiveSyncConfigTests`, `FolderBrowserViewModelTests` (ctor)
- ✓ Full suites pass: Files 760, Client.Core 296, SyncTray 130

## SyncTray: Add-Folder Creates Remote Directory (2026-08-24)

**Objective:** When the user adds a local folder in SyncTray, create a matching (same-named,
editable) remote directory on the server by default instead of allowing a whole-account root
mapping. Keeps a "Use an existing remote folder" alternative and shows server-side name-collision
errors inline. Client-only — no server or gRPC changes. Version 0.4.09.

### Client — API surface

- ✓ `ISyncContextManager.CreateRemoteFolderAsync(contextId, name, parentId, ct)` — interface + impl (`SyncContextManager`)
- ✓ Reuses the existing REST `POST api/v1/files/folders` via `DotNetCloudApiClient.CreateFolderAsync`; ensures the access token is loaded before the call

### Client — Add Folder dialog UX

- ✓ Default mode = **create a new remote folder**; "Use an existing remote folder" alternative via radio group
- ✓ Remote folder name pre-populated from the local folder's **leaf name** (editable)
- ✓ Optional parent-folder picker (folder browser, single-select); default = account root ("(top level)")
- ✓ Root (whole-account) mapping removed — `AddFolderResult.RemoteFolderNodeId` is always a real folder ID; `SettingsViewModel.BeginAddFolderFlowAsync` no longer maps `Guid.Empty` → `null`
- ✓ Duplicate-name / server validation errors shown **inline**; dialog stays open (user renames) — no silent reuse
- ✓ Settings Accounts tab wrapped in a `ScrollViewer`; window default height enlarged (480 → 560, min 340 → 420)

### Tests

- ✓ New `AddFolderDialogViewModelTests` (8 tests): leaf-name derivation, missing local folder, existing-mode no-selection, create-mode empty name, create-at-root result, parent + nested path, duplicate-name inline error keeps dialog open, existing-mode uses selected node
- ✓ SyncTray suite passes (145), Client.Core suite passes (297); `dotnet build` clean (0 warnings/errors)

## SyncTray: Reconnect Account (Re-Authentication) (2026-08-24)

**Objective:** When a stored refresh token becomes invalid (`invalid_grant` — e.g. revoked/expired),
let the user obtain fresh tokens **without** removing and re-adding the account, so all sync
folders, selective-sync rules, and size-limit decisions are preserved. Version 0.4.10.

### Client — Core

- ✓ `ISyncContextManager.ReauthenticateAccountAsync(contextId, accessToken, refreshToken, expiresAt, ct)` → `int` (contexts updated)
- ✓ `SyncContextManager` impl: updates every context sharing the account key — saves fresh `TokenInfo` to each context's encrypted token store, refreshes the in-memory `ApiClient.AccessToken` for online contexts, and restarts offline engines via `StartContextInternalAsync` (offline → online) without removing anything
- ✓ Snapshot-before-restart to avoid dictionary-modified-during-enumeration (restart replaces the `_contexts` entry)

### Client — Settings UI

- ✓ "Reconnect" button in the Accounts tab (account card, Actions row) — re-runs the OAuth2 PKCE browser flow against the existing account's server URL and swaps in the fresh tokens
- ✓ `ReconnectError` shown inline in the account card (separate from `AddAccountError`, which only renders in the no-account card)
- ✓ `IsReconnectingAccount` / `CanReconnectAccount` guard the button during the flow

### Tests

- ✓ New `SettingsViewModelTests` reconnect tests (4): no-account error, successful re-auth + refresh, OAuth2 throw → inline error, OAuth2 cancel → inline error
- ✓ SyncTray suite passes (149); `dotnet build` clean (0 warnings/errors)

## SyncTray: Scoped-Folder Exclusion (whole-account vs added folder) (2026-08-24)

**Objective:** When a user adds a local folder that maps to a remote folder INSIDE the whole-account
sync scope (e.g. `/home/benk/Pictures` → server `/Pictures`), only that local folder's content may
sync to that server folder. Previously the whole-account context also synced the same remote subtree
(downloading it into its local mirror, re-uploading it, and reverse-reconciling it) — causing a
destructive feedback loop that deleted the server folder. Version 0.4.11.

### Client — Core

- ✓ `ISyncEngine.ExcludedServerFolderIds` — server folder NodeIds whose subtrees an engine must NOT sync
- ✓ `SyncEngine` prunes excluded subtrees from the fetched server tree each pass (`PruneScopedFolderExclusions`/`PruneNode`), so downloads, remote changes, and reverse reconciliation skip them
- ✓ `SyncEngine` skips matching local paths in the local scan, stale-dir cleanup, and deletion detection (`IsUnderExcludedScopedFolder`) — so a leftover local mirror can't be uploaded back into the excluded server folder
- ✓ `SyncContextManager.ComputeExcludedFolderIds` — a context excludes the `ServerFolderId` of every sibling context of the same account
- ✓ `SyncContextManager` sets exclusions at engine start and refreshes sibling engines (`ApplyScopedFolderExclusions`) after contexts are added/removed/re-authenticated
- ✓ `LoadContextsAsync` pre-registers all contexts (offline) before starting so exclusions are correct at startup
- ✓ `RemoveContextAsync` now deletes the removed context's data directory (state DB, tokens, …) so removed folders/accounts don't leave orphaned directories behind

### Tests

- ✓ New `SyncEngineTests` (2): excluded subtree is not downloaded while siblings still sync; leftover local mirror under an excluded folder is not uploaded
- ✓ Client.Core suite passes (299), SyncTray suite passes (149); `dotnet build` clean (0 warnings/errors)

## SyncTray: gRPC Upload Hang → HTTP Fallback Timeout (2026-08-24)

**Objective:** A gRPC streaming upload that wedges (server stops consuming the stream) previously hung
forever — the file stayed "in sync" with no error and no completion (seen with `Ben2024.gpx`). The
gRPC call now has a size-scaled timeout so it cancels and falls back to the reliable HTTP chunked upload.

### Client — Core

- ✓ `ChunkedTransferClient` wraps the gRPC streaming attempt in a `CancellationTokenSource.CancelAfter` (30s floor + fileSize/3MB/s, 5-minute cap) — a wedged stream cancels and falls through to HTTP, which is proven reliable for all files
- ✓ Verified end-to-end (mint-OptiPlex-7010, 2026-08-24): `Ben2024.gpx` (44 MB, previously stuck with 0 chunks uploaded) synced to `/Pictures/PhoneTrack/` after the fix; `bb-...pdf` (1.17 GB) confirmed present on server

### Tests

- ✓ Client.Core suite passes (299), SyncTray suite passes (149); `dotnet build` clean (0 warnings/errors)

## Username-Based Login (2026-09-05)

**Objective:** Switch sign-in from email to a distinct **username** (`Bill.Jones`, `pat123`, `danh`),
while email becomes an **optional** field. No schema migration — ASP.NET Core Identity already has
`UserName` on `AspNetUsers`; previously the app set `UserName = Email` everywhere. Plan:
`docs/USERNAME_LOGIN_PLAN.md`. Branch: `feature/convert-to-username-login`.

### Domain / Identity

- ✓ `LoginRequest.Email` → `LoginRequest.Username`; `ResetPasswordRequest.Email` → `Username`; `RegisterRequest` gains required `Username` + nullable `Email`; `RegisterResponse.Email`/`UserProfileResponse.Email` nullable; `UserProfileResponse`/`UserDto`/`UserSearchResultDto`/`GroupMemberDto`/`OrganizationMemberDto` expose `Username`
- ✓ `UserDto.Email`/`CreateUserDto.Email`/`UpdateUserDto.Email`/`UserSearchResultDto.Email` nullable; `UpdateUserDto.Email` semantics: null = no change, empty = clear, set = update (normalized)
- ✓ `AllowedUserNameCharacters` = letters, digits, `-`, `.`, `_` (no `@`/`+` so a username can't look like an email)

### Services & Server

- ✓ `AuthService.RegisterAsync` creates users with `UserName = request.Username`, trims/nulls optional email; `LoginAsync` looks up by username (`FindByNameAsync`); `InitiatePasswordResetAsync` accepts username **or** email and skips send when the account has no email; `ResetPasswordAsync` by username; profile returns `Username`
- ✓ MFA QR label prefers username (`UserName ?? Email ?? id`)
- ✓ `AuthController` (legacy JSON API) + `AuthSessionController` (cookie form login) authenticate by username; last-login writes `NormalizedUserName`; redirects carry `username=`
- ✓ OpenIddict authorize/userinfo guard null `email` claim; `email_verified` only true when an email exists; `preferred_username = UserName` authoritative
- ✓ `AdminSeeder` reads `DotNetCloud:AdminUsername` (fallback derives from `AdminEmail` local-part), finds existing admin by username then email
- ✓ `UserManagementService` searches/sorts by username, maps `Username`, and (re)normalizes email on update; non-admin profile updates can't set/clear email
- ✓ New `LegacyUsernameMigration` (idempotent, runs before `AdminSeeder`) rewrites legacy `UserName` (=email) to the sanitized local-part with numeric suffixes for collisions, preserving email

### Web UI / CLI / Clients

- ✓ `Login.razor`, `Register.razor` (username field + optional email), `ForgotPassword.razor` (username-or-email + "no email on file" message), `ResetPassword.razor` (username) updated
- ✓ Admin pages (`UserCreate`, `UserEdit`, `UserList`, `UserDetail`, `Profile`, `Groups`, `Organizations`) show username, guard blank email (`—`)
- ✓ CLI setup prompts for admin username + optional email, writes `AdminUsername`/`adminUsername` to env + config, updates summaries; install scripts (`install.sh`, `install-windows.ps1`) carry `admin_username`/`AdminUsername`
- ✓ Android `LoginViewModel` prefers `preferred_username` over `email` (email may now be absent); SyncTray unchanged (verification only)

### Tests

- ✓ AuthService, UserManagementService, AuthSessionController, AdminSeeder, CLI config tests updated for username login
- ✓ New `LegacyUsernameMigrationTests` (local-part rewrite, suffix collisions, idempotency, preserves email, existing-username collision)
- ✓ New `AuthService` register/forgot-password tests (null email storage, no-email reset does not generate/send)
- ✓ Integration builders (`ApplicationUserBuilder`, `RegisterRequestBuilder`) seed distinct usernames; API integration tests login by username
- ✓ `dotnet build DotNetCloud.CI.slnf` clean (0 warnings/errors); Core.Auth (171), Core.Server (630), CLI (138), API integration (165) suites pass

### Display Name (unique)

- ✓ Display name is collected at registration (web signup + admin "Create User") and editable on the user's `/profile` page — it is the name other users see
- ✓ Display name can never be blank — falls back to the username (registration + profile save) and is trimmed
- ✓ Display name must be unique (case-insensitive) among users — enforced in `AuthService.RegisterAsync`, `UserManagementService.UpdateUserAsync`, and web `Register.razor` with a clear "already in use" message
- ✓ Profile/admin-edit API surfaces the server's error message (`ApiException` thrown by `DotNetCloudApiClient.UpdateUserAsync`; shown on `Profile.razor` and `UserEdit.razor`)
- ✓ Tests: +6 display-name cases (blank→username fallback, trim, duplicate rejection at register/update)

---

## Container Packaging Modernization & Server-Only DB-Init Fixes (2026-09-06)

> Work package on branch `fix/modernize-docker-and-helm-chart` (uncommitted — pending review before commit).

### Docker / Compose / Helm Packaging

- ✓ Modernize `Dockerfile`: publish Core.Server + all 14 module hosts into `/app/publish/modules/<id>`; HTTPS-native Kestrel (8080/5443); unprivileged `app` runtime; BuildHost `bin\Debug` glob workaround (dotnet/msbuild#12546)
- ✓ Modernize `docker-compose.yml` (Production env, shared data volume for one Data-Protection key ring, DB + HTTPS healthchecks)
- ✓ Modernize Helm chart (bundled PostgreSQL via new `templates/postgresql.yaml`, wait-for-postgres init, distinct labels, tuned probes, uid 1654)
- ✓ Update `.dockerignore` (`.nuget/` + literal-backslash `bin\Debug`-style dir exclusion)
- ✓ Add `deploy/docker/entrypoint.sh` — self-signed cert generated once into the persisted data volume (stable across image rebuilds; no per-build host re-trust)
- ✓ Verify compose e2e (14 modules healthy; Contacts/Bookmarks/Email/Notes/Music pages + APIs load) and Helm e2e in kind (deployment Ready 1/1)

### Server-Only DB Initialization Fixes (Docker/Helm never run `dotnetcloud migrate`)

- ✓ `DbContextSchemaProvider.EnsureSchemaAsync`: apply EF migrations first; model-based creation only as adoption fallback (fixes `42P07` duplicate `core.*`/legacy tables, e.g. `core.Notes` + `notes.Notes`)
- ✓ `RecordMigrationAsAppliedAsync`: provider-aware SQL (fixes `42601` — was hardcoded SQL Server `[…]` INSERT on PostgreSQL)
- ✓ Register Contacts/Bookmarks/Email DbContexts in Core.Server so the schema provider creates their tables on server-only installs
- ✓ Contacts: `20260906081246_PromoteContactsToRequiredModule` migration moves `contacts.*` → `core`
- ✓ Music: rebase `InitialCreate` (`20260906084702`) from the current model — adds `UserTrackId` FKs + `CanonicalArtist.LogoUrl` (fixes `42703`)

### Follow-ups (this branch: `fix/first-boot-ef-race`)

- ✓ Fix first-boot schema race — two changes:
  - `ProcessSupervisor.StartAllModulesAsync` now ensures every discovered module's schema exists (via `ModuleSchemaService` → `DbContextSchemaProvider`) **before** spawning any module host.
  - `ModuleSchemaService` now serializes schema operations **per module**. Root cause: on a fresh DB `ProcessSupervisor` and `ModuleUiRegistrationHostedService.SeedKnownModulesAsync` both call `EnsureModuleSchemaAsync` for the same module concurrently, so two EF `MigrateAsync` runs collided with `42P07` ("relation … already exists") and left schemas half-created (tracks got only 2 of its tables) → module hosts then hit transient `42P01` until a container restart. Per-module locking makes first boot deterministic and self-healing.
- ✓ Rebase stale Music `.Data.SqlServer` migration chain — removed the 5-migration legacy chain (PascalCase `Tracks`/`TrackId` design era) + stale snapshot and regenerated `20260906184453_InitialCreate` from the current model — SQL Server parity with the Postgres `.Data` rebase (`20260906084702_InitialCreate`): `user_tracks`/`canonical_*`, `CanonicalArtist.LogoUrl`, `PlaylistTracks_UserTrackId`, `NEWSEQUENTIALID()` defaults.
- ✓ Tests: `ModuleSchemaServiceTests` (same-module concurrency serialized; different-module parallelism preserved)
- ✓ Live-verified (fresh-DB compose, `down -v` → `up`, local image `ghcr.io/llabmik/dotnetcloud:0.1.0-alpha`): first boot produced **0** `42P01`/`42P07`/migration failures, all **14** module hosts running with **RestartCount=0** (no container restart needed), `tracks` schema fully migrated (41 tables — previously 2), HTTPS login page + `/health/live` 200.
- ✓ Review + commit this work package (per repo rules: build clean, tests pass, live-verified first; committed on `fix/first-boot-ef-race` — no PR created; user handles the PR)

---

## Module Error Recovery (2026-09-06)

> Work package on branch `fix/module-error-recovery`. Canonical plan: `docs/MODULE_ERROR_RECOVERY_PLAN.md`.

### Problem

A module page throwing (unhandled exception during render/lifecycle) left the entire content area errored; after that, clicking to another module appeared to do nothing until the user refreshed the browser. Root cause: one layout-level `ErrorBoundary` wrapped the whole `@Body`, and Blazor boundaries stay in the errored state across route changes (the layout is persistent) — only a full refresh rebuilt the circuit.

### Fix — auto-recover on navigation + per-module error isolation

- ✓ `src/UI/DotNetCloud.UI.Web/Components/Shared/ErrorDisplay.razor` — added configurable `DismissText` parameter (default `"Try Again"`)
- ✓ `src/UI/DotNetCloud.UI.Web/Components/Layout/MainLayout.razor` — recover the layout `ErrorBoundary` on every `Navigation.LocationChanged` (subscribe in `OnInitializedAsync`, unsubscribe in `Dispose`; `PersistingComponentStateSubscription` preserved)
- ✓ `src/UI/DotNetCloud.UI.Web/Components/Shared/ModulePageHost.razor` — each module page renders inside its own `<ErrorBoundary>` (content-area only, so sidebar/top bar stay interactive); module retry button reads **"Reload module"**; recovers on navigation (handles same-module query-string deep links too)
- ✓ Builds clean — `UI.Web` + `Core.Server` 0 warnings / 0 errors; `DotNetCloud.UI.Shared.Tests` 62/62 pass
- ✓ Live-verified on mint22 dev (`https://mint22:5443/`):
  - Test A (module error isolation + cross-module recovery): Files showed inline error with **"Reload module"** while sidebar/top bar stayed clickable; Files → **Chat rendered without refresh** ✅
  - Test B (layout boundary auto-recovery, non-module page): Home error showed **"Try Again"** (default text unchanged); navigating away rendered normally without refresh ✅
- ✓ Temporary test throws removed; final clean deploy live — `/health/ready` Healthy, **14/14 modules**
- ✓ Tracking docs updated (targeted edits on disk): `MASTER_PROJECT_PLAN.md` + this checklist

## Module Home Widgets (2026-09-06 / 2026-09-07)

> Work package on branch `feature/module-widgets`. Canonical plan: `docs/MODULE_WIDGETS_PLAN.md`.

- ✓ Files widget UX refinement (branch `fix/file-widget`): storage quota bar moved to the **bottom** of the widget (below the recent-files list) and clearly labeled — "Storage Quota" title + usage caption ("X used of Y") + percent, styled as a separated footer (`app.css` `.widget-quota` now uses top border/margin; bar gets `role="progressbar"` with `aria-valuenow` via new `FilesWidget.PercentValue`)
- ✓ Files widget file click opens the file (branch `fix/files-widget`): widget link appends `open=true`, `Files.razor` forwards it as `OpenFile`, and `FileBrowser` opens the node through `HandleNodeDoubleClick` (preview, document editor, or owning module) after Collabora discovery — previously the deep link stopped at the containing folder (search-result behaviour), so nested files never opened

### Shared Infrastructure

- ✓ `WidgetUiRegistry` (`src/UI/DotNetCloud.UI.Web/Services/WidgetUiRegistry.cs`) — register/unregister widgets, sorted by sort order, `OnChange` notification
- ✓ `WidgetCard` shared shell (`src/UI/DotNetCloud.UI.Shared/Components/DataDisplay/WidgetCard.razor` + `.razor.css`) — header (icon + title + "Open" link) + body slot
- ✓ `WidgetUiRegistrationHostedService` (`src/Core/DotNetCloud.Core.Server/Initialization/WidgetUiRegistrationHostedService.cs`) — read-only 15s poll; registers widgets only for modules whose `InstalledModules` status is `Enabled` (installed/enabled gating, same as the sidebar); never seeds `InstalledModules`
- ✓ `Program.cs` — `AddSingleton<WidgetUiRegistry>()` + `AddHostedService<WidgetUiRegistrationHostedService>()`
- ✓ `Home.razor` — "Your Apps" section replaced by the widgets grid (`WidgetCard` + `DynamicComponent`); top summary cards retained; grid live-updates on registry change; **refresh icon button** force-reloads all widget data (remount via `@key`)
- ✓ Global widget CSS in `app.css` (`widget-card`, `widget-grid`, list/empty/loading states, section header, refresh button); Material icons added (`event`, `contacts`, `photo`, `note`, `mail`, `task_alt`, `refresh`)

### Widget Projects (12) + Icons

- ✓ All 12 widget projects (`DotNetCloud.Modules.<Module>.Widget`) — Files, Video, Music, Photos, Notes, Chat, Tracks, Calendar, Contacts, Bookmarks, Email, AI
- ✓ Widget header icons match the sidebar module icons (emoji, per user request)
- ✓ Chat widget presence dots (2026-09-11, branch `fix/blazor-improvements`) — 4-state online dots on Direct Message rows only (same colors/labels as the chat sidebar); seeded on load via `IPresenceTracker.GetOnlineStatusAsync` and live-updated from `IChatMessageNotifier.UserPresenceChanged`; shared `ChannelPresenceMapping` helper + 5 unit tests; dot CSS in scoped `ChatWidget.razor.css` (`.presence-dot`, auto-bundled into `DotNetCloud.Core.Server.styles.css` — no `app.css` cache-buster needed)

### Clickable Items / Deep Links

- ✓ Files → `/apps/files?fileId={id}&_nav={nonce}` (opens containing folder)
- ✓ Video → `/apps/video?videoId={id}` · Music → `/apps/music?albumId={id}` · Tracks → `/apps/tracks/item/{ProductId}/{ItemNumber}`
- ✓ Calendar → `/apps/calendar?eventId={id}` · Bookmarks → opens external `{Url}` in a new tab
- ✓ Notes (`noteId`→`SelectNoteAsync`), Chat (`channelId`→select channel), Photos (`photoId`→lightbox), Contacts (`contactId`→`SelectContactAsync`), Email (`threadId`→open thread) — wrapper `[SupplyParameterFromQuery]` → module page `[Parameter]` wiring added

### Server Methods (per-user scoped)

- ✓ In-process: `GetRecentPhotosAsync`, `GetRecentNotesAsync`, `GetRecentChannelsAsync`, `GetMyUpcomingDueItemsAsync`
- ✓ Full gRPC chains: Contacts `GetRecentContacts`, Calendar `GetUpcomingEvents`, Bookmarks `GetRecentBookmarks`, Email `GetRecentThreads` (+ `GetThread`), AI `GetConversationStats`
- ✓ Per-user scoping audited (owner-only or shared-with-me; gRPC handlers derive user from `request.UserId`; widgets never fall back to a system/empty user)
- ✓ Calendar widget fix: gRPC dates were parsed `Kind=Local` → Npgsql crash ("only UTC is supported") → RPC threw → widget showed "No upcoming events". Now normalized to UTC in the handler + service, and `GetUpcomingEventsAsync` routes through `OccurrenceExpansionService` so **recurring events are discovered** too
- ✓ Email gRPC `ListAccounts` scoped by `user_id` (was a system caller)

### Tests & Verification

- ✓ 43 new unit tests (42 service/registry + 1 calendar recurrence) — Photos 224, Notes 133, Bookmarks 24, AI 39, Contacts 137, Calendar 184, Chat 1315, Tracks 205, Core.Server 637, UI.Shared 62 — all passing
- ✓ `dotnet build DotNetCloud.CI.slnf -c Release` clean — 0 warnings / 0 errors
- ✓ Deployed to mint22 (server + module hosts, hash-verified) and live-verified: widget icons match sidebar; Files `Test2.txt` deep link opens its containing folder; Calendar widget shows the 9/10 9:00 AM event (and recurring events); empty states correct; Email "No account configured"; refresh button reloads widget data; per-widget error isolation holds
- ✓ Committed + pushed on `feature/module-widgets` (no PR created — the user handles the PR)

## Home Widget Customization: Three Styles + Per-User Layout (2026-09-12)

> Work on branch `feature/crazy-widgets`. Canonical plan: `docs/HOME_WIDGET_CUSTOMIZATION_PLAN.md`.
> Implements the follow-up deferred in `docs/MODULE_WIDGETS_PLAN.md` §2.7.

### Model & Persistence (Core)

- ✓ `HomeWidgetPreferences` + `HomeWidgetPreferenceItem` — versioned JSON blob (`src/Core/DotNetCloud.Core/DTOs/Home/`)
- ✓ `HomeWidgetStyles` — tokens `strictly-business` / `art-department` / `hard-copy`; default = **art-department**; unknown tokens normalize to the default
- ✓ `HomeWidgetPreferencesSettings` — `LoadAsync` / `SaveAsync` / `Serialize` / `Deserialize` under `home-widgets`/`preferences`; malformed JSON, unknown styles and newer schema versions all fall back to defaults instead of throwing
- ✓ `HomeWidgetLayoutResolver` — pure `Resolve` (order + visibility, hidden widgets retained so they keep their slot) and `BuildPreferences` (retains slots for uninstalled modules so a reinstall restores position)

### Style Variants (CSS)

- ✓ `widgets.variants.css` — Art Department + Hard Copy, every selector prefixed `[data-widget-style="<token>"]`; `@property` / `@keyframes` stay global (CSS cannot attribute-scope at-rules)
- ✓ `.dark-mode` kept **outermost** — it lives on `html`/`body`, above `.widgets-section`; naive prefixing silently killed all 29 dark-mode rules
- ✓ Art Department block moved out of `app.css`; Strictly Business base shell restored from the former scoped `WidgetCard.razor.css` (the base must be global, or scoped CSS would permanently outrank the variants)
- ✓ `App.razor` — links `widgets.variants.css?v=20260912-01`, `app.css?v=20260912-02`
- ✓ Widget-card icons migrated from raw emoji to `MaterialIcon` (Material Icons mandate); `ModuleIconProvider` now accepts fully-qualified `dotnetcloud.<id>` module IDs

### Home Page UI

- ✓ `HomeWidgetLayoutService` (UI.Web, scoped) — loads once per circuit, optimistic mutations, serialised writes
- ✓ `HomeWidgetCustomizer.razor` — style radio group, drag **and** arrow-key reorder, visibility checkboxes, two-step reset, `aria-live` status
- ✓ `Home.razor` — stamps `data-widget-style`, renders only visible widgets in the user's order
- ✓ `MaterialSvgIcons` — added `tune` + `drag_indicator` (both were missing and would have rendered as text)
- ✓ **Bug fix (2026-09-13) — "moving widgets errors out"** — the reorder handlers captured the `@for` loop index. A lambda such as `() => MoveAsync(index, -1)` closes over the loop _variable_, so when the click finally fires `index` is already `Slots.Count`: **Move up** ran `Slots[Slots.Count]` → `ArgumentOutOfRangeException` → Blazor circuit error, while **Move down** and drag/drop silently did nothing (both ends resolved to the same captured value). Handlers now bind to the per-iteration `slot` (module id) — `MoveAsync(slot, delta)` / `DropAsync(targetModuleId)` — so no index is captured anywhere in the markup

### Tests

- ✓ 31 new `Core.Tests` (preferences round-trips / malformed payloads / resolver ordering + visibility)
- ✓ 18 `HomeWidgetLayoutServiceTests` (registry order, persistence round-trips, reorder boundaries by module id, `GetPosition`, optimistic state on failed write, registry churn)
- ✓ Drag/drop reorder is addressed by module id, not index — `MoveToModuleAsync(fromModuleId, targetModuleId)` replaced `MoveToAsync(fromIndex, toIndex)`, so a re-render between drag start and drop can never move the wrong widget (unknown ids are a no-op, never a throw)
- ✓ 20 new icon allow-list data rows, incl. resolving every widget icon through `ModuleIconProvider` so a missing SVG path fails the test instead of rendering as text
- ✓ Deployed + live-verified on mint22 (2026-09-12)
- ✓ Merged to `main` via PR #132 (`2873de89`, created by the user) — commits `61836982` + `6ebaf303`; the branch was deleted on merge

### Post-Release Bug Fix — Widget Reorder (2026-09-13)

> Follow-up to the section above; found when the user exercised the customization panel on the deployed v0.6.05 build.

- ✓ Root cause: `HomeWidgetCustomizer.razor`'s `@for` loop handlers (`() => MoveAsync(index, -1)`, `() => DropAsync(index)`, `() => _draggingIndex = index`) captured the loop **variable**, so by the time an event fired `index == Slots.Count` → **Move up** evaluated `Slots[Slots.Count]` → `ArgumentOutOfRangeException` (unhandled Blazor circuit error), while **Move down** / drag-drop silently no-oped
- ✓ Handlers now bind to the per-iteration `slot` local (`MoveAsync(slot, ±1)`, `DropAsync(slot.ModuleId)`, `_draggingModuleId = slot.ModuleId`) — no index is captured in markup
- ✓ `MoveToModuleAsync(fromModuleId, targetModuleId)` replaced the index-based `MoveToAsync(fromIndex, toIndex)`; drag/drop is addressed by module id, so unknown/stale ids are a no-op instead of a throw
- ✓ `GetPosition(moduleId)` added; a no-op move no longer announces a new position in the `aria-live` status
- ✓ `HomeWidgetLayoutServiceTests` 13 → 18 (drag earlier/later, dropped on itself, unknown ids both ends, `GetPosition`, middle-widget Move↓); `Core.Server.Tests` 778 passed / 2 skipped, `Core.Tests` 532 passed
- ✓ Generated Razor source inspected (`EmitCompilerGeneratedFiles`) — every handler lambda now references `slot`, none reference the loop variable
- ✓ Deployed 2026-09-13: `sudo ./scripts/deploy.sh --force --verify` — 15/15 targets, hashes verified, migrations OK, `/health/ready` HTTP 200, service active, v0.6.05 (`MoveToModuleAsync` + new status strings present in the deployed `DotNetCloud.UI.Web.dll`)
- ✓ Live-verified by the user 2026-09-13 in the browser — drag **and** Move up/down both reorder, and the order sticks ("working good now")
- ✓ Committed `a369baa5` and pushed `origin/feature/crazy-widgets` — re-created after PR #132 deleted it, so the branch is now `main` + this fix only (1 commit, 6 files). No PR created — the user handles the PR.

## Side Navbar Improvements: Open-in-New-Tab Icons + Desktop Sync Client (2026-09-07)

> Work on branch `fix/side-navbar-improvements`.

### Sidebar "Open in New Tab" Icons

- ✓ Hover-reveal `open_in_new` icon on each app/module sidebar item (and About) in `NavMenu.razor` — Home and the admin section are excluded; the affordance is hidden in the icon-only (collapsed) rail
- ✓ Added `open_in_new` (and `download`) Material SVG paths to `MaterialSvgIcons.cs`
- ✓ `.nav-external` hover-reveal CSS + collapsed-rail hide in `app.css`

### Desktop Sync Client Item + Download Page

- ✓ Static "Desktop Sync Client" sidebar item in the bottom group, pinned directly above About → routes to `/apps/synctray` (login required)
- ✓ `/apps/synctray` page (`UI.Web/Components/Pages/DesktopSync.razor` + `.razor.css`, server-rendered in the interactive-server shell): human-focused "Your files, always in reach / Why you'd want it / Download / Getting connected" (no Avalonia/gRPC jargon)
- ✓ Downloads are direct links to the **GitHub latest release** (`github.com/LLabmik/DotNetCloud/releases/latest`) per OS (Windows ZIP / Linux), macOS shown as "Coming soon" — **no server-side GitHub proxy / update-API dependency, no asset fetching**, nothing hosted on the local server
- ✓ "Open in new tab" icon is hidden for the currently active item (`.nav-link.active ~ .nav-external` display:none)
- ✓ Full per-format **installation instructions** on the page (Windows ZIP, Linux tar.gz, .deb, .rpm, AppImage) incl. uninstall + AppImage FUSE note

### Release pipeline: publish more client formats on tags

- ✓ Added `tools/packaging/build-desktop-client-rpm.sh` (client RPM builder, mirrors .deb layout; RPM filenames can't contain hyphens → version tilde-mapped)
- ✓ `release.yml`: after the ZIP/tar.gz bundle step, now also builds + checksums + attaches `.deb`, AppImage, and `.rpm` (Ubuntu runner installs `rpm` to get `rpmbuild`)
- ✓ Windows = ZIP only (accurate today; MSIX deferred — requires a code-signing cert before it's installable)
- ☐ Next tagged release will carry tar.gz / zip / .deb / AppImage / .rpm

### Tests & Verification

- ✓ `MaterialSvgIconsTests` (icons used by the sidebar/page resolve to real SVG path data; `open_in_new` + `download` paths added)
- ✓ UI.Shared suite green (72 passing); UI.Web / UI.Web.Client / Core.Server build clean (0 warnings / 0 errors)
- ✓ Redeployed to dev server mint22 (`/opt/dotnetcloud`, health = Healthy); hover icons + `/apps/synctray` page live-verified by the user in the browser
- ✓ Committed + pushed on `fix/side-navbar-improvements`

---

## Admin Broadcast — Dismissible Modal for Blazor Users (2026-09-12)

**Reference:** `docs/ADMIN_BROADCAST_PLAN.md` · **Branch:** `feature/admin-broadcast`

Lets an administrator push a short message to every logged-in web user, shown as a dismissible modal dialog
(e.g. "the server reboots at 22:00 UTC"). Persisted so late logins and post-restart reconnects still see it.
Blazor-only by design — Android/desktop clients never join the broadcast group.

### Data & service

- ✓ `AdminBroadcast` + `AdminBroadcastDismissal` entities (`Entities/Admin/`), dismissal FK is cascade-delete
- ✓ `AdminBroadcastSeverity` / `AdminBroadcastStatus` enums + DTOs (`DotNetCloud.Core/DTOs/AdminBroadcastDtos.cs`)
- ✓ EF configurations (`Configuration/Admin/`): max lengths, snake_case index names, unique `(BroadcastId, UserId)`
- ✓ `CoreDbContext`: 2 DbSets + `ConfigureAdminBroadcastModels(...)`
- ✓ Migrations for both providers: `20260912111356_AddAdminBroadcast` (PostgreSQL) and
  `20260912111409_AddAdminBroadcast_SqlServer`
- ✓ `IAdminBroadcastService` + `AdminBroadcastService` — create/send-now/schedule/list/delete/active/dismiss/publish-pending
- ✓ Delete removes the broadcast **and** its dismissal rows (no orphaned flags), and notifies clients

### Realtime, API & scheduler

- ✓ `CoreHub.JoinAdminBroadcastGroupAsync()` — fixed, parameterless group join (`admin-broadcast`)
- ✓ `RealtimeNotificationClient` joins the group on start + on reconnect; handles `admin.broadcast` /
  `admin.broadcast.removed`
- ✓ `IRealtimeNotificationClient`: `AdminBroadcastReceived` / `AdminBroadcastRemoved` events
- ✓ `AdminBroadcastsController` (`api/v1/core/admin/broadcasts`, RequireAdmin) — GET history, POST create,
  POST `{id}/send-now`, DELETE `{id}`; all mutations audited
- ✓ `BroadcastsController` (`api/v1/core/broadcasts`, authenticated) — GET active, POST `{id}/dismiss`
- ✓ `AdminBroadcastSchedulerHostedService` — 30-second poll delivering scheduled broadcasts, outage-tolerant

### UI

- ✓ `AdminBroadcastModal` (modal host) rendered `InteractiveServer` in `MainLayout` inside `AuthorizeView`
- ✓ `/admin/broadcast` admin page: compose card, `Send now` / `Schedule`, history table, `Send now` + `Delete`
  (delete behind a confirmation dialog)
- ✓ Message body is Markdown: `MarkdownEditor` in the admin composer; preview-only `MarkdownEditor`
  (`IMarkdownRenderer`, sanitized) in the user modal, exactly like the Notes read-only view (2026-09-13)
- ✓ Viewer message region is height-capped (`55vh`) and scrolls vertically on overflow; severity banner shows a
  text label with an `alert-info` variant for Info
- ✓ `DotNetCloudApiClient`: 6 broadcast methods
- ✓ Admin nav entry with `<MaterialIcon Icon="campaign" />`; `campaign` SVG path added to `MaterialSvgIcons.cs`

### Tests & verification

- ✓ `AdminBroadcastServiceTests` (18 tests), `AdminBroadcastsControllerTests`, `BroadcastsControllerTests`
- ✓ `CoreHubTests.JoinAdminBroadcastGroupAsync_AddsConnectionToFixedBroadcastGroup`
- ✓ `MaterialSvgIconsTests` row-set for the broadcast icons (`campaign`, `info`, `warning`, `error`, `send`, `schedule`)
- ✓ Core.Server 760 passed · UI.Shared 91 passed · Core.Data 177 passed
- ✓ `dotnet build DotNetCloud.CI.slnf -c Release` — 0 warnings / 0 errors
- ✓ Deployed to mint22: 15/15 targets, 1 pending migration applied, hashes verified, version 0.6.05
- ✓ `/health/ready` HTTP 200 · both endpoints HTTP 401 unauthenticated · new tables present · scheduler started
- ✓ Browser E2E (confirmed by the user on the deployed build): modal appears on Send; dismissal persists across
  reload; Delete closes an open modal; scheduled delivery within 30 s; expiry hides the message
- ✓ Markdown message browsing E2E (mint22, 2026-09-13): composer preview + user modal render H2 / bold / list /
  link; the modal message region scrolls vertically on overflow

### Follow-up fixes — Sent timestamp & dismissal reliability (2026-09-13)

**Branch:** `fix/admin-broadcast`

- ✓ **Root cause fixed:** `PublishPendingAsync` / `SendNowAsync` mutated entities loaded through
  `CoreDbContext`'s global `QueryTrackingBehavior.NoTracking` without `.AsTracking()`, so the `SentAtUtc` stamp
  was never written. Broadcasts stayed "pending" and the 30-second scheduler re-delivered them **indefinitely** —
  which is also why a dismissed message kept reappearing for users
- ✓ `.AsTracking()` added to both queries (11th occurrence of this repo-wide pattern; see repo memory)
- ✓ History Status now reads `Scheduled <local time>` instead of a bare `Scheduled`
- ✓ `Sent` column now populates once a scheduled broadcast is delivered
- ✓ History auto-refreshes every 30 seconds (same cadence as the scheduler) so Status / Sent / Dismissed update
  without pressing Refresh
- ✓ `Send now` / `Delete` buttons aligned via the standard `.data-table .actions` cell
- ✓ Regression tests on a **NoTracking** context plus a fresh-context read-back (the pre-existing tests shared a
  tracking context with the service and therefore hid the bug): `SendNowAsync_WhenPending_PersistsSentAtUtc`,
  `PublishPendingAsync_WhenDelivered_DoesNotDeliverAgainOnTheNextTick` — both **fail without the fix**
- ✓ `AdminBroadcastServiceTests` 32/32 · Core.Server 780 passed / 0 failed
- ✓ Deployed to production (cloud): 15/15 targets, 0 pending migrations, hashes verified, `/health/ready` 200,
  14/14 modules Healthy, `_framework/blazor.web.js` 200
- ✓ Live-verified by the user on the deployed build

## Files Module — Delete Progress Spinner (2026-09-17)

**Branch:** `fix/more-blazor-improvements`

Moving several files to the trash runs one request per node, so a multi-file delete can take a noticeable
amount of time. The confirmation dialog used to close instantly and the listing stayed untouched until the
last request returned, leaving the user with no feedback at all. Both Files-module delete paths now show a
spinner plus progress text while they work.

### File browser — "Move to trash?" dialog

- ✓ `FileBrowser.razor` — the confirmation dialog stays open while the delete runs: its body switches to a
  `.delete-progress` spinner + status text, the close (X) and Delete/Cancel buttons are hidden, and overlay
  clicks are ignored (`CancelDelete` returns early while `_isDeleting`)
- ✓ `FileBrowser.razor.cs` — `ConfirmDeleteAsync` sets `_isDeleting`/`_deleteStatus`, updates the progress
  text per node, and closes the dialog in `finally` (a failed delete can never strand it); a failed delete is
  logged and still falls through to the refresh so the listing matches server state
- ✓ Covers every entry point: bulk "🗑️ Trash" on a multi-selection, the item context menu, the gallery tile
  delete and the preview delete button
- ✓ `FindNodeName` resolves the current file's name (browser listing or tag view) for the status text

### Trash bin — permanently deleting the selection

- ✓ `TrashBin.razor.cs` — `DeleteSelected` reports per-item progress via `_isDeletingSelected`/`_deleteStatus`
  and deletes one node at a time; `IsBusy` now includes it, so the toolbar and row actions (including
  `Restore`) are locked while it runs
- ✓ `TrashBin.razor` — the existing progress banner is reused for deletes through a new `trash-deleting`
  variant

### Shared helper, styles & tests

- ✓ `UI/FilesDeleteProgress.cs` — `internal static BuildStatus(index, count, name)` → "Deleting report.pdf…"
  (single item) / "Deleting 2 of 5: report.pdf…" (multi-item), falling back to a name-less count
- ✓ `FilesDeleteProgress.GetHoldTimeMs(elapsedMs)` — a delete can never close the dialog before **1000 ms**
  have passed since the progress state appeared, so the spinner is always seen; deletes that genuinely take
  longer are never delayed
- ✓ Forced first render — `StateHasChanged()` followed by `await Task.Delay(1)` before the work starts.
  Without it, a delete that runs without yielding (39 files did exactly that during testing) only ever
  dispatched its final "dialog closed" render, so no spinner reached the browser however long it took
- ✓ Select-mode action row — `🗑️ Trash` moved to the right end of `.bulk-actions-bar` (after Move / Copy /
  Download ZIP / Tag) and pinned there with `.bulk-actions-bar-delete { margin-left: auto }`
- ✓ `app.css` — new `.delete-progress` rules (spinner sized for a dialog) and `.trash-deleting` sharing the
  `.trash-restoring` banner rules; `App.razor` cache-buster bumped to `app.css?v=20260917-01`
- ✓ `FilesDeleteProgressTests` — 12 unit tests; `DotNetCloud.Modules.Files.Tests` 800/800 pass
- ✓ `dotnet build DotNetCloud.sln` — 0 warnings / 0 errors
- ✓ Deployed to mint22 (repeatedly while iterating): 15/15 targets, hashes verified, migrations up to date,
  version 0.6.09, `/health/ready` HTTP 200 · `delete-progress` + `trash-deleting` + `FilesDeleteProgress`
  confirmed in the deployed `DotNetCloud.Modules.Files.dll` and `app.css`
- ✓ Browser E2E (mint22 dev, 2026-09-17) — the 39-file delete (Select all → 🗑️ Trash → Delete) shows the
  spinner with progress text, and the row now has `Move · Copy · Download ZIP · Tag` with `🗑️ Trash` pinned
  at the right. **Note:** the first two test attempts were against **production** (`cloud.dotnetcloud.net`),
  which does not run this build — hence the old button order in the screenshot. Always confirm which
  environment is being tested (dev `https://mint22:5443/` vs production `https://cloud.dotnetcloud.net/`)
  before debugging a UI report.

## Files Module — Rename & ZIP Download Modals (2026-10-26)

**Branch:** `fix/quick-blazor-fixes`

The rename field rendered as an inline `.create-folder-dialog` bar at the top of the file browser (easy to miss and it
scrolled with the page), and a multi-item ZIP download gave no feedback at all while the server built the archive.

- ✓ `FileBrowser.razor` — rename is now a `dialog-overlay` / `dialog` modal (header with title + close, labelled
  `form-control` input, Cancel / **Rename** footer); `data-enter-submit` sits on the dialog so Enter submits, the primary
  button is first in the footer (the shared handler clicks the first matching button), and `data-autofocus-first` focuses
  the input
- ✓ `FileBrowser.razor` — new blocking "Preparing download" modal (`dialog-progress` spinner row) while a ZIP is built
- ✓ `FileBrowser.DownloadSelectedAsZipAsync` — sets `_isPreparingDownload` + status text, forces a first render
  (`StateHasChanged()` + `await Task.Delay(1)`), always closes the modal in `finally`, and routes failures to the existing
  "Download too large" modal (now also catches JS-interop exceptions instead of leaving the UI stuck)
- ✓ `UI/FilesDownloadProgress.cs` — `BuildStatus(count)` ("Preparing download…" / "Preparing 5 items for download…") and
  `GetHoldTimeMs(elapsedMs)` with a 700 ms minimum-visible hold, mirroring `FilesDeleteProgress`
- ✓ `app.css` — new `.dialog-progress` spinner row rules (sized for a dialog)
- ✓ `FilesDownloadProgressTests` — 6 unit tests; `DotNetCloud.Modules.Files.Tests` 1005/1005 pass

## Files Module — Quota Refresh After Upload / Empty Trash (2026-09-17)

**Branch:** `fix/more-blazor-improvements`

The Files sidebar quota bar showed the pre-action usage after an upload or after emptying the trash until the
page was reloaded, even though the server had already updated the stored usage.

**Root cause (found on the first round of live testing):** the sidebar re-read was missing, but adding it
was not enough — `QuotaService.GetOrCreateQuotaAsync` read the quota row **with EF change tracking**. The
Files UI services are registered in-process in Core.Server with a scoped `QuotaService`, so in a Blazor
Server circuit that context lives as long as the session: EF returned the copy tracked on the first read
(page load) for every later query, ignoring the values the Files module host had written. Only a page
reload (new circuit → new `DbContext`) showed the true usage.

### File browser — quota re-read after usage-changing operations

- ✓ `FileBrowser.HandleUploadComplete` — re-reads the quota once the upload dialog reports completion
  (covers the chunked upload dialog, drag-and-drop, clipboard paste and the new-document dialogs)
- ✓ `FileBrowser.HandleTrashChanged` — re-reads the quota alongside the trash count, so empty trash and
  permanent deletes (which free storage server-side via `TrashService` → `DecrementQuotaAsync`) update the
  sidebar bar immediately; also applies when the trash view is reloaded from the Trash sidebar section
- ✓ `ConfirmFolderPicker` — a **copy** duplicates bytes into the user's storage
  (`FileService.CopyAsync` → `AdjustUsedBytesAsync`), so the quota is re-read there too; a move leaves usage
  unchanged and is deliberately not refreshed
- ✓ `LoadQuotaAsync` split into `LoadQuotaAsync()` (initial load, clears to null on failure) and
  `RefreshQuotaAsync()` (post-operation, keeps the last known values on a transient failure) over a shared
  `LoadQuotaCoreAsync`, so a failed refresh can never blank the bar to “— used · Unlimited”
- ✓ `ChunkedUploadServiceTests.UploadFlow_CompletedUpload_QuotaReflectsUploadedSize` — the real
  `QuotaService` wired in: initiate (reserve) → upload chunk → complete, asserting `FileQuotas.UsedBytes`
  already equals the uploaded size when `CompleteUploadAsync` returns (the exact contract the sidebar
  refresh depends on)

### Stale quota reads — root cause fix

- ✓ New `Data/QuotaRowHelper.cs` — one documented home for reading the quota row safely:
  `GetCurrentAsync` (`AsNoTracking`, always database values) and `GetForUpdateAsync` (detaches any stale
  tracked copy before the read, so a delta is applied to stored usage)
- ✓ `QuotaService.GetOrCreateQuotaAsync` / `GetQuotaAsync` read through `GetCurrentAsync` — this is the
  call the file-browser sidebar and the Files home widget make
- ✓ `QuotaService.AdjustUsedBytesAsync`, `TryReserveQuotaAsync`, `SetQuotaAsync`, `RecalculateAsync` and
  `TrashService.DecrementQuotaAsync` read through `GetForUpdateAsync` — without it a stale snapshot would be
  the base for `UsedBytes += delta` and the write would **overwrite** the stored usage (a silently wrong
  quota, not just a stale display)
- ✓ `QuotaServiceTests.GetOrCreateQuotaAsync_QuotaChangedByAnotherContext_ReturnsFreshValues` — reproduces
  the reported bug exactly (failed with `expected 1500, actual 500` before the fix)
- ✓ `QuotaServiceTests.AdjustUsedBytesAsync_StaleTrackedCopy_AppliesDeltaToStoredValue`,
  `QuotaServiceTests.TryReserveQuotaAsync_StaleTrackedCopy_ReservesAgainstStoredValue`,
  `TrashServiceTests.PermanentDeleteAsync_StaleTrackedQuotaCopy_DecrementsStoredValue`
- ✓ `DotNetCloud.Modules.Files.Tests` — 805/805 pass
- ✓ `dotnet build DotNetCloud.Modules.Files` — 0 warnings / 0 errors
- ✓ Deployed to mint22 (twice: refresh wiring, then the root-cause fix): 15/15 targets, hashes verified,
  migrations up to date, version 0.6.09, `/health/ready` HTTP 200 · `RefreshQuotaAsync` +
  `LoadQuotaCoreAsync` confirmed in the deployed `/opt/dotnetcloud/server/DotNetCloud.Modules.Files.dll`, and
  `QuotaRowHelper` + `GetForUpdateAsync` + `GetCurrentAsync` in **both**
  `/opt/dotnetcloud/server/DotNetCloud.Modules.Files.Data.dll` and
  `/opt/dotnetcloud/modules/dotnetcloud.files/DotNetCloud.Modules.Files.Data.dll`
- ✓ Browser E2E (mint22 dev, 2026-09-17, verified by the user): after uploading 39 files the quota bar rose
  immediately, and emptying the trash dropped it immediately — no page reload needed

## Photos Module — Viewport-Driven Gallery Paging (2026-09-17)

**Branch:** `fix/more-blazor-improvements`

The gallery used a fixed page size of 60 photos and _guessed_ the total ("if a full page came back there
might be more"), so on a normal screen the grid overflowed, the pager sat below the fold, and the page
count was wrong. The gallery now sizes a page to the screen and reports the real number of pages.

### Page size follows the viewport (`photos-layout.js`)

- ✓ New `wwwroot/photos-layout.js` (ES module, loaded via dynamic `import` from
  `/_content/DotNetCloud.Modules.Photos/photos-layout.js` — allowed by `script-src 'self'`, unlike `eval`)
  with `attach(dotNetRef, gridId)` / `refresh()` / `detach()`
- ✓ Measures the rendered grid after every render: columns from `auto-fill` + the real card rect, rows from
  the available height (`mainRect.bottom - gridRect.top` minus the grid's own padding) **minus the pager
  row**, so a full page fits the screen and the pager stays visible without scrolling
- ✓ A `ResizeObserver` on `.photos-main` re-measures on window resize, sidebar collapse/expand and
  screen change (falling back to a `resize` listener where ResizeObserver is missing), debounced 200 ms,
  and only calls back when the computed page size actually changed (no feedback loop)
- ✓ Grid **and** list view are handled by the same math (the 203 px grid card and the 59 px list row are
  both measured from the live DOM), and the computed size is capped (`PhotosPaging.MaxPageSize`, 500)
- ✓ The set size is cached in `localStorage` (`dotnetcloud.photos:pagesize`) so the first request after a
  reload is already close; the observer corrects it if the screen changed
- ✓ `PhotosPage.OnAfterRenderAsync` attaches/detaches the observer as the grid appears and disappears
  (section switches, the loading spinner), retrying on the next render when the grid isn't mounted yet
- ✓ `[JSInvokable] OnPhotosLayoutChanged` keeps the first visible photo in place across a page-size change
  (`PhotosPaging.ComputePageForResize`) instead of jumping back to page 1
- ✓ Degrades safely: if the script can't load, paging falls back to `PhotosPaging.DefaultPageSize` (60) and
  logs one warning (never one per render)

### Accurate totals + first/last page buttons

- ✓ `IPhotoService.CountPhotosAsync` / `PhotoService.CountPhotosAsync` — the real row count for the caller, so
  the pager no longer estimates the total from whether a full page came back
- ✓ `PhotosPaging` (`internal static`, unit-tested) — `NormalizePageSize`, `ComputeTotalPages`, `ClampPage`,
  `ComputePageForResize`, `SlicePage`
- ✓ The pager reads `Page X of Y` from the real total and walks **First · Previous · Next · Last**, with
  First/Last disabled on the first/last page
- ✓ Page size is applied everywhere the grid is paginated: Gallery (server-paged, re-fetched per page),
  Favorites / album contents / Shared with me / search results (loaded in full, sliced client-side)
- ✓ The page index is clamped whenever the total shrinks (delete, section switch) and reset when the search
  box is cleared, so "Page 7 of 6" can no longer be shown
- ✓ `MaterialIcon` `first_page` / `last_page` SVG paths added to `MaterialSvgIcons` + `MaterialSvgIconsTests`
  rows (a missing path renders the icon name as text) — `DotNetCloud.UI.Shared.Tests` 115/115
- ✓ Pager restyled (`display: inline-flex` buttons with icon + label, `margin-top: auto` so it sits at the
  bottom of the main area); labels collapse to icons under 768 px (aria-label/title retained)
- ✓ `DotNetCloud.Modules.Photos.Tests` 280/280 (21 new: `PhotosPagingTests`, `PhotoServiceCountPhotosTests`)
- ✓ `dotnet build` — Photos module, Photos.Data, Photos.Host and Core.Server all 0 warnings / 0 errors
- ✓ Browser E2E (mint22 dev, 2026-09-17, assistant-verified): 1755×921 → 18 photos/page, 6 pages;
  1000×700 → 6 photos/page, 17 pages; list view → 11 rows/page, 10 pages — the pager bottom edge equals the
  viewport bottom and `.photos-main` never overflows in any of them. First/Last/Next/Previous all navigate,
  First+Last disabled on page 1, Next+Last disabled on the last page, and shrinking the window on page 3 of 6
  landed on page 7 of 17 with the _same_ first photo. Collapsing the sidebar re-measured (18 → 21 cards).
  Favorites (empty) correctly shows its empty state with no pager, and the lightbox still opens/closes.

## Files Module — Collabora Editor Fullscreen Toggle (2026-09-17)

**Branch:** `fix/more-blazor-improvements`

The Collabora editor opened in a modal that was already close to viewport-sized (`min(1400px, 100%)`
wide, `calc(100vh - 2rem)` tall), but on a large monitor the 1400 px cap left the document boxed in and
there was no way to give it the whole screen. The editor header now carries a **fullscreen button**
that puts the editor container into the browser's Fullscreen API.

### Editor header button (`DocumentEditor.razor`)

- ✓ Fullscreen toggle rendered before the existing **Close** button, using `MaterialIcon`
  (`fullscreen` / `fullscreen_exit`) — no emoji, no raw SVG (project UI rule)
- ✓ `title` and `aria-label` follow the state (`Fullscreen` / `Exit fullscreen`) via
  `DocumentEditorFullscreen.GetTooltip`
- ✓ The container (`.document-editor-container`) — not the Collabora iframe — is the fullscreen
  element, so the header with the exit control stays on screen
- ✓ `@ref` added to the container so the element is handed to JS once after the first render
- ✓ `:fullscreen` CSS drops the 1400 px cap, the `calc(100vh - 2rem)` height and the corner radius so
  the editor fills the screen edge to edge
- ✓ The Collabora iframe gained `allow="…; fullscreen"` + `allowfullscreen`, so fullscreen requested
  _inside_ the editor (for example slide-show mode) is permitted too

### JS interop (`wwwroot/js/document-editor.js`)

- ✓ New `window.dotnetcloudDocumentEditor` helper (`register` / `enter` / `exit` / `toggle` /
  `isFullscreen` / `dispose`), loaded from `App.razor` with a `?v=20260917-01` cache-buster
- ✓ `fullscreenchange` (plus the `webkit` / `MS` prefixed events) is bridged to the component so the
  button icon and tooltip stay correct after **Esc**, F11 or any browser-initiated exit
- ✓ Fullscreen is reported only when _this_ editor holds it, so a fullscreen request originating in the
  Collabora iframe cannot flip the header button's state
- ✓ `enter`/`exit` tolerate both the promise-based and the legacy callback-style browser APIs, and a
  denied request is swallowed (state is driven by the change event, never by the call's return value)
- ✓ `register`/`dispose` are paired: closing the editor releases the listener and the
  `DotNetObjectReference`, and leaves fullscreen only when this editor holds it

### Code-behind (`DocumentEditor.razor.cs`)

- ✓ `IAsyncDisposable` + `IJSRuntime` injection; interop is best-effort and tolerates `JSException`,
  `JSDisconnectedException`, `InvalidOperationException` and `ObjectDisposedException` (a dead circuit
  must never break editor teardown)
- ✓ `[JSInvokable] OnFullscreenChanged(bool)` keeps the button state in sync; **Close Editor** exits
  fullscreen first, so the browser never stays fullscreen over the page behind the overlay
- ✓ `DocumentEditorFullscreen` (`internal static`, unit-tested) — icon names, tooltip text and JS
  identifiers live in one place

### Icons & tests

- ✓ `MaterialSvgIcons` rows `fullscreen` / `fullscreen_exit` added, plus `MaterialSvgIconsTests` rows —
  `DotNetCloud.UI.Shared.Tests` 117/117
- ✓ `DocumentEditorFullscreenTests` (10 new): both icon/tooltip states, both icons resolve to real SVG
  path data, the JS global is a valid identifier segment, and `DocumentEditor` really exposes a public
  `[JSInvokable] OnFullscreenChanged(bool)` returning `Task` (a rename on either side of the JS bridge
  fails the test instead of silently breaking the button) —
  `DotNetCloud.Modules.Files.Tests` 815/815
- ✓ Build clean (0 warnings / 0 errors) — Files module, UI.Web and both test projects
- ✓ Deployed to mint22 dev (`sudo ./scripts/deploy.sh --force --verify`): 15/15 targets, hashes verified,
  migrations applied, v0.6.09, `/health/ready` HTTP 200; `document-editor.js` served from
  `/_content/DotNetCloud.UI.Web/js/document-editor.js` (200, 5292 bytes)
- ✓ Browser E2E (mint22 dev, assistant-verified, 1755×921 viewport): the toggle renders in the editor
  header before **Close**, and clicking it makes `.document-editor-container` the
  `document.fullscreenElement` at rect `0,0 → 1755×969` — the whole viewport, with the Collabora iframe
  at 1755×927 below the still-visible header, i.e. the 1400 px cap is gone. The button flips to
  `Exit fullscreen` / `fullscreen_exit` (proving the `fullscreenchange` bridge fires into .NET), a
  second click restores the 1400 px wide / 12 px radius modal, and a browser-initiated
  `document.exitFullscreen()` (the same path the **Esc** key takes) flips the button back on its own.
  **Close** while fullscreen releases fullscreen and removes the overlay.
- ☐ Production E2E — open, left to the user on production (`cloud.dotnetcloud.net`)

---

## Notes Module — Screen-Fitted Editor & Selection-Safe Toolbar (2026-09-17)

**Branch:** `fix/more-blazor-improvements`

Editing a note stretched the page vertically and pushed the Markdown toolbar off screen, and every
toolbar button measured the textarea from a stale binding: with text highlighted the list, heading and
block buttons replaced the highlighted block with a canned template.

### Notes editor layout (`NotesPage.razor` / `NotesPage.razor.css`)

- ✓ The edit form is a full-height flex column (`height: 100%`, so a long note shrinks the editor
  instead of stretching the page) whose fixed-height header rows (Save/Delete/Cancel, title/tags/
  folder) keep their size (`flex-shrink: 0`)
- ✓ The Markdown editor takes the remaining height (`FillHeight="true"`) and scrolls internally:
  `.editor-textarea` and `.preview-content` scroll, so the page never grows past the viewport
- ✓ Scoped through `.notes-main ::deep .notes-editor-form` because the element is the `<form>`
  rendered by `<EditForm>` — it carries no CSS-isolation scope attribute of its own (verified in the
  browser: the plain class selector did **not** apply, the page grew to 1352 px with a 60-line note)
- ✓ **Delete** lives in view mode only: edit mode's action row is **Save** + **Cancel** (the
  confirm-dialog delete stays on the note detail view), and the unused handler went with the button

### Editor component (`MarkdownEditor.razor` / `.razor.css`)

- ✓ New `FillHeight` parameter (additive; existing usages are unaffected) adds a `fill-height` class
  that turns the editor into `flex: 1 1 auto` with `min-height: 220px` and zeroes the 300 px
  pane/textarea minimums so the panes scroll instead of stretching
- ✓ The toolbar is `position: sticky; top: 0` and `.markdown-editor` switched from `overflow: hidden`
  to `overflow: clip` (with `hidden` kept as the fallback), because `hidden` creates a scroll
  container that would break sticky positioning; compact editors keep `position: relative`

### Selection-safe toolbar

- ✓ The text edits moved out of JS into `MarkdownTextFormatter` (public static, `MarkdownEditorInterop`
  holds the two JS names), so the rules are unit-testable instead of untestable browser code
- ✓ `ToggleWrap` adds the markers around the highlighted text (or the placeholder between them for a
  collapsed caret) and removes them again when the text is already wrapped, so Bold → Italic → Bold →
  Italic returns to plain text instead of stacking `*******text*******` (strikethrough included);
  marker runs are read as "which formats are on" (one `*` italic, `**` bold, `***` both), a pair
  wrapping a nested pair (`~~**text**~~`) is still found, and asterisks in prose are never treated as
  markers because only marker-only gaps count as a wrapping pair
- ✓ `ToggleLinePrefix` prefixes **every highlighted line** (bullet list, task list, blockquote) and
  toggles the prefix off when every line already has it; blank lines are left blank and a selection
  ending on a line break does not pull in the next line
- ✓ `NumberLines` numbers the highlighted block (`1. `, `2. `, …), renumbers existing numbering and
  removes it when every line is already numbered
- ✓ `SetHeading(level)` headings every highlighted line and toggles off at the same level instead of
  inserting `# Heading` over the selection
- ✓ `InsertBlock` (table, horizontal rule) inserts **after** the selection and keeps the highlight,
  instead of overwriting it; a stale browser range is clamped rather than throwing
- ✓ `markdown-editor.js` reduced to `readState` / `writeState`: it reports the textarea text +
  selection (falling back to the selection captured on blur, for browsers that drop it when the button
  takes focus) and restores the selection after Blazor re-renders the bound value
- ✓ `App.razor` cache-buster bumped to `markdown-editor.js?v=20260917-01`

### Tests & verification

- ✓ `MarkdownTextFormatterTests` (46) + `MarkdownEditorInteropTests` (6) — `DotNetCloud.UI.Shared.Tests`
  169/169; `DotNetCloud.Modules.Notes.Tests` 157/157; build clean (0 warnings / 0 errors)
- ✓ Deployed to mint22 dev (`sudo ./scripts/deploy.sh --force --verify`): 15/15 targets, hashes
  verified, `/health/ready` HTTP 200, new `markdown-editor.js` served (200)
- ✓ Browser E2E (mint22 dev, assistant-verified, 1755×921): with a note open in edit mode the form
  fills the pane and the editor is 554 px tall ending 28 px above the viewport bottom, `.notes-main`
  does not scroll, and the page height equals the viewport
- ✓ Browser E2E, long note: with 60 lines typed the editor rect is unchanged, the textarea's scroll
  height is 1208 px against a 481 px client height (it scrolls internally), the rendered preview
  scrolls in its own pane (969 px in 509 px), and the toolbar stays at y=340 while the textarea is
  scrolled to the bottom — i.e. the toolbar is scroll-locked and the page never grows
- ✓ Browser E2E, formatting: `**apple**` from Bold with "apple" highlighted (selection kept on the
  text at `[2,7]`), `- banana` / `- cherry` from the list button over a two-line highlight (previously
  replaced by `- Item 1` / `- Item 2` / `- Item 3`), the same button again toggles the prefixes off,
  `## cherry` from Heading 2 over a highlighted word, `1. banana` / `2. ## cherry` from the ordered
  list, and the Table button inserts after the highlighted text with the highlight preserved
- ✓ Browser E2E, toggling (the reported bug): highlighting "Hi there!" and pressing **Bold**, **Italic**,
  **Bold**, **Italic** gives `**Hi there!**` → `***Hi there!***` → `*Hi there!*` → `Hi there!`, with the
  selection carried on the text each time; **Strikethrough** twice returns to plain text; and after
  **Strikethrough** then **Bold**, the outer `~~` around `~~**Hi there!**~~` is still found by
  **Strikethrough** and removed, leaving `**Hi there!**`
- ✓ Browser E2E, buttons: view mode shows Edit / Favorite / Share / History / **Delete**, edit mode shows
  only **Save** + **Cancel** (no Delete on the page), and **Cancel** returns to view mode with Delete back
- ✓ Smoke-tested the shared component outside Notes (`/admin/broadcast`): the editor still renders,
  `overflow: clip`, toolbar sticky, no regression for non-fill-height usages
- ✓ Cancel discarded the unsaved test edits (the note still reads "Hi there!")
- ☐ Production E2E — left to the user on production (`cloud.dotnetcloud.net`)

## User Time Format Preference (2026-11-04)

- ✓ Added a **Time Format** selector to the Profile page (12-hour / 24-hour)
- ✓ Persisted the preference via `IUserSettingsService` (`dotnetcloud.ui` / `timeFormat`)
- ✓ `UserTimeFormat` shared constants (`12h`, `24h`, module/key)
- ✓ `BrowserTimeProvider` clock-format helpers + localStorage cache (`dotnetcloud.timeFormat`)
- ✓ `MainLayout` loads and applies the preference at circuit start
- ✓ Applied the preference to user-facing times: Profile, Chat, Calendar (page/widget), AI widget, Files
  (browser, trash, versions, shared-with-me), Photos, Notes, Email, Tracks, Notifications, search results,
  share-expiry tooltips, Example module, and all admin pages (broadcast, OIDC, traffic, modules, users,
  search jobs, shared-folder schedules, default content, chat retention)
- ✓ Server-generated share-expiring notification text uses the recipient's clock preference
- ✓ Consolidated 7 duplicated relative-time helpers into `RelativeTimeFormatter`; added `<RelativeTimestamp>`
  for the repeated relative-text + ISO-tooltip pattern
- ✓ Tests updated: `BrowserTimeProviderTests`, `RelativeTimeFormatterTests` and `MessageListFormatTimeTests`;
  `NotificationProducerTests` green

## Client Download Nav Items: Browser Extension + Android Client (2026-11-05)

- ✓ Added **Browser Extension** sidebar item below Desktop Sync Client → `/apps/browser-extension` (login required)
- ✓ Added **Android Client** sidebar item below Browser Extension → `/apps/android` (login required)
- ✓ New `/apps/browser-extension` page (`UI.Web/Components/Pages/BrowserExtension.razor` + `.razor.css`): overview,
  two-way bookmark sync, Chrome/Firefox install guides and developer-preview source link
- ✓ New `/apps/android` page (`UI.Web/Components/Pages/AndroidClient.razor` + `.razor.css`): overview, feature
  cards, download cards, sideload instructions and connection steps
- ✓ Android page states explicitly that the client **has not yet been published to Google Play or F-Droid**;
  direct APK via GitHub Releases is the only available channel
- ✓ `docs/user/ANDROID.md` installation section updated to match (not yet published; direct APK only)
- ✓ Added `smartphone` SVG path to `MaterialSvgIcons`; `extension` reused for the browser extension
- ✓ Browser Extension page + guides include **Microsoft Edge** install instructions (Chromium build, Load unpacked
  from `edge://extensions`, or Chrome Web Store via "Allow extensions from other stores")
- ✓ `MaterialSvgIconsTests` covers `extension`, `smartphone`, `chat`, `description` and `lock`
- ✓ `dotnet build src/UI/DotNetCloud.UI.Web` clean (0 warnings / 0 errors); `MaterialSvgIconsTests` 85/85 pass

### Module WASM UI parity — Example, Bookmarks, Photos, AI, Email (2026-11-11)

Every sandboxed module UI except Tracks was still a plain JavaScript document. All five are now Blazor
WebAssembly apps served by their own module host, matching the Tracks shape.

- ✓ **Shared browser SDK** — new `src/SDK/DotNetCloud.Modules.Sdk.Web` (plain `net10.0`, references only
  `DotNetCloud.Core`): `ModuleFrameBridge` (theme/locale, media URLs, navigate, title, toast, open-external,
  consent, clipboard, scroll, SSE pump), `ModuleApiClient` (envelope unwrapping, consent-refusal → exception,
  enum names _and_ numbers on read), `ModuleFrameAuthenticationStateProvider` (`GET api/v1/me`), and the shared
  `wwwroot/dncModuleFrame.js` + `dncModuleBoot.js` (bridge started before Blazor; absolute boot URLs).
- ✓ **Per module** — `DotNetCloud.Modules.<X>.Web` (`Microsoft.NET.Sdk.BlazorWebAssembly`, hosting the ported
  Razor UI) plus `DotNetCloud.Modules.<X>.Web.Services` (plain library: typed API client, and for Email the whole
  `EmailState`). The host references the Web project, so `dotnet publish` emits the UI into its `wwwroot`
  (Example **21 MB**, Email **22 MB** with `_framework`); the old `wwwroot/index.html` + `assets/*` are deleted,
  every manifest-declared widget is untouched, and each host gained `GET api/v1/me`.
- ✓ **Example** — notes list/create/delete plus the help panel, one page with a `?view=` switch.
- ✓ **Bookmarks** — sidebar (views, folders, tools), grid/list library with search and pager-free 200-row page,
  detail view with preview metadata, bookmark and folder forms, import, export through a shell tab.
- ✓ **Photos** — paged gallery (grid/list), favorites, timeline, search, albums, shared-with-me, viewer with
  non-destructive edit stack previewed through a CSS transform, add/remove album, album dialog. Thumbnail and
  download URLs are minted with the frame ticket (`bridge.mediaUrl`), and a refused `files:read` opens the
  shell's consent band.
- ✓ **AI Assistant** — conversation sidebar (create/rename/delete with an inline confirm), streaming chat over
  Server-Sent Events pumped by `dncModuleFrame.stream`, thinking block, queue position, abort, watchdog,
  Markdown rendering through the shared sanitising renderer, copy-as-Markdown / copy-as-formatted.
- ✓ **Email** — accounts (IMAP form + Gmail OAuth through a shell tab), mailboxes, thread list, thread detail
  with each message body in a nested `sandbox=""` frame, staged attachments (browser upload **and** the user's
  cloud files), compose/send, rules list + full editor, `?threadId=` / `?gmail=` deep links, inline confirm
  dialog and file browser overlays. Enum-valued payloads stay **numeric**, because this host binds MVC enums as
  numbers.
- ✓ **Tests** — `DotNetCloud.Modules.Sdk.Tests` **51** (8 new: envelope/consent/enum JSON, `params` consent
  array), Example **90**, Bookmarks **47**, Photos **213**, AI **63**, Email **69** (new API-client and state
  helper suites, rewritten WASM asset guards), `Core.Server.Tests` **1693 passed / 2 skipped**, Blazor standards
  gate green, `DotNetCloud.CI.slnf` builds with 0 warnings / 0 errors.
- ✓ **Browser click-through (2026-11-12, dev server)** — the framed Photos app loads and is interactive (library, viewer, all edit controls); the click-through found two defects unit tests could not see: the single-shot frame handshake (fixed, see the edit-flow entry above) and crop refusing to run for photos without a recorded pixel size (fixed by sending normalized fractions).
- ☐ **Next** — click through the remaining frames (Email, AI, Bookmarks, Tracks) against a deployed host, then re-pack/re-publish the affected modules.

#### Photos Library Settings restored through `IMediaLibrary` (2026-11-30)

The WASM conversion dropped the module's Library Settings section (it had used in-process
`IUserSettingsService`/`IMediaLibraryScanner`, which a sandboxed host cannot reach). Settings are back
inside the framed Photos UI without moving source storage or scanning out of the core.

- ✓ **Core capability** — new `IMediaLibrary` capability interface (`Core/Capabilities`), added to
  `CapabilityCatalog` as restricted and mapped to the user's `files:read` consent; nine new
  `module_api.proto` RPCs (`Get`/`SetMediaLibrarySources`, `List`/`GetMediaLibraryFolder`,
  `Start`/`Get`/`CancelMediaLibraryScan`, `Count`/`PruneMediaLibraryItemsNotInSources`). The media type is
  derived from the authenticated module id, so Photos can never read or rewrite Music/Video sources.
- ✓ **Core broker** — `ModuleMediaLibraryService` reads/writes the existing per-user `media-library`
  settings, `MediaLibraryScanCoordinator` runs the core's `IMediaLibraryScanner` beside the request and
  scopes each job to (module, user), and the internal JSON facade mirrors the same RPCs.
- ✓ **Virtual folder browsing** — two new Files gRPC RPCs (`ListMediaFolders`, `GetMediaFolder`) resolve
  the virtual `_DotNetCloud` root and admin shared mounts through `IFileService`, so the picker offers the
  same folders the old in-core page did.
- ✓ **SDK** — `IDncModuleApi` records and methods implemented by the gRPC client, the REST client and the
  in-memory test harness; `DotNetCloud.Modules.Sdk` 0.7.4 repacked into `.sdk-feed`.
- ✓ **Photos host** — `api/v1/library/*` endpoints (sources, folder picker, scan start/status/cancel,
  count/prune, reset) mapping core consent refusals to the shell's `MODULE_CONSENT_REQUIRED` prompt and a
  missing supervisor launch to `503 MEDIA_LIBRARY_UNAVAILABLE`.
- ✓ **Photos WASM UI** — sidebar **Library Settings** view: source list, folder picker (owned +
  `_DotNetCloud` mounts), add/remove with orphan-count confirmation, Save Sources, Scan Now with live
  progress and Stop Scan, Reset Collection, and an empty-library shortcut.
- ✓ **Tests** — Photos **230**, SDK **52**, Core.Server **1786 passed / 2 skipped** (new
  `MediaLibraryScanCoordinatorTests`, media RPC capability-mapping rows and Photos API-client cases);
  `DotNetCloud.CI.slnf` builds with 0 warnings / 0 errors.
- ✓ **Live verification (2026-11-30)** — Library Settings works against a deployed host: the administrator
  granted the store-tier `dotnetcloud.photos` its `IMediaLibrary` capability, the shell recorded `files:read`
  consent, and a scan starts from the sidebar.
- ✓ **Follow-up fixes (`fix/photos-media-library-consent`)** — a capability denial is no longer reported as a
  consent request (`CAP_NOT_GRANTED` keeps its code); the Photos exception filter and controller base send
  `consent-scopes: files:read`; the module-app proxy exposes `error-code`/`consent-scopes` to the
  opaque-origin frame (its absence is why every approval asked for the undeclared `profile` scope); the frame
  title no longer leaks between modules; and SQL Server `DROP SCHEMA` now empties the schema first so
  `dotnetcloud module uninstall --destroy-data` works.
- ✓ **Capability requests seeded at install** — `ModuleGrantSeeder` (shared by `ModulePackageInstaller` and the
  supervisor's startup reconciliation) writes the `Pending`/`Granted` decision rows, so an upgrade that declares
  a new restricted capability is approvable immediately rather than after the next core restart.
- ☐ **Next** — repack the Photos `.dncpkg` (2.1.1) so the Photos-host half of those fixes ships.

#### Documentation — Third-Party Module Sandbox Track D (2026-11-12)

Plan: `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md` (Track D).

- ✓ `docs/guides/MODULE_DEVELOPMENT.md` rewritten around manifest v2, the SDK, packaging and the sandbox (567 → 919 lines); removed the loopback-TCP statement, `GetService<IStorageProvider>()` null-injection, the non-existent `dotnetcloud module grant` command, the `IXxxApiClient`-in-`Core.Server/Grpc/Clients` requirement and the "dynamically loaded Blazor components" section
- ✓ `docs/architecture/ARCHITECTURE.md` §5 rewritten (manifest-v2 document, two independent decisions, `Required`/`Bundled`/`Store` trust tiers, what the sandbox contains, six principles), §12 (module proxy + assertion identity binding), §13 (sandbox entities, no `ModuleCredential` table), and §2's transport table + §3's schema/principal isolation corrected
- ✓ `docs/security/CROSS_MODULE_TRUST.md` truth pass: A4 caveat removed, inter-module dependency map replaced ("no module-to-module dependency"; Contacts → Calendar ref gone), stale `FileUploaded` subscriber table replaced with the real state (`events.subscribes` has no delivery channel yet), consent row added, new browser-side boundary section
- ✓ `docs/modules/{MODULE_SECURITY,MODULE_STORE,MODULE_UI_HOSTING,MODULE_PACKAGING}.md` re-verified against the code; the one gap (SQL Server containment prerequisite) added to `MODULE_STORE.md` §3
- ✓ Deployment docs: PostgreSQL `CREATEROLE` + SQL Server containment + scoped DDL grants (`MODULE_STORE.md` §3), socket/pipe vs `Modules__Transport=Tcp` with Docker volume guidance (`MODULE_SECURITY.md` §9.4, `DEPLOYMENT_HARDENING.md` §9 rewritten), air-gapped `--file`/`--from-feed`/`--allow-unverified`, module-credential backup/restore (`MODULE_SECURITY.md` §11.5)
- ✓ `docs/SECURITY_REVIEW_FINDINGS.md` M-5 (socket permissions undocumented) closed with a pointer to `MODULE_SECURITY.md` §9 and the residual same-OS-user limitation
- ✓ A0 documentation inventory in the plan closed — all eight flagged files re-verified as accurate

#### Email Module — Empty Spam/Trash and Sync on Module Start (2026-12-17)

- ✓ **Empty Trash / Empty Spam** — `DELETE api/v1/email/accounts/{accountId}/mailboxes/{mailboxId}/messages` permanently deletes the folder at the provider (IMAP expunge, Gmail permanent delete) and soft-deletes its local rows; the folder toolbar shows the action only in Trash and Spam.
- ✓ **Sync on module start** — `EmailSyncScheduler` waits for the Email module to be running instead of the fixed 45 s delay and runs its first cycle with `MinAgeSeconds = 0`, so every enabled account syncs immediately when the module starts (and after a module restart).
- ✓ Tests: `DotNetCloud.Modules.Email.Tests` 125/125; `EmailSyncSchedulerTests` 10/10.
- ✓ **Store release 1.2.5 (automated flow prep)** — manifest/CHANGELOG bumped to `1.2.5`; module is sandbox-only (`DOTNETCLOUD_MODULE_*` only, no core config/data dirs, temp files under the module data dir), `Email__AllowPrivateEndpoints` replaces the `DOTNETCLOUD_*` flag, provider logs no longer carry recipients/subjects/senders, `SearchIndexRequestEvent` is declared, `EmailModuleManifest` matches `manifest.json`, README declares the Google endpoints, and `THIRD-PARTY-NOTICES.md` ships in the package (the CLI packer now copies notice documents).
- ✓ **Tests** — `DotNetCloud.Modules.Email.Tests` 126/126 (new `EmailModuleManifestTests`); `DotNetCloud.Core.Packaging.Tests` 56/56; `DotNetCloud.CLI.Tests` pack tests 2/2.
- ✓ **Store release 1.2.5 (published through the automated flow)** — `dotnetcloud.email` 1.2.5 (51,310,620 B, sha256 `c3a51a98…f9b373`, signed `store-2027`) approved and published by the Gitea `publish-module.yml` workflow; live in the catalogue since 2026-12-18T06:01Z. Review exceptions were recorded for the upload warnings (see 1.2.6).
- ✓ **Store release 1.2.6 (warning-free prep)** — removed the unused `mail:read`/`mail:write` consent scopes (no declared service requires them), Gmail OAuth uses a named `IHttpClientFactory` client instead of `new HttpClient`, and attachment/DataProtection/temp directory operations use `DirectoryInfo`/`FileInfo` under the module data dir. Re-scan of the rebuilt package + source: no warnings (only info findings). Tests: Email 126/126.

#### Notes Module — List Continuation & Clickable Viewer Tasks (2026-12-23)

- ✓ **Markdown editor Enter continuation** — pressing Enter on a bullet, ordered, ordered-task, or task-list line inserts the next list marker (`- `, `* `, `+ `, incremented `N. ` / `N. [ ] `, or unchecked `- [ ] `) and preserves indentation; pressing Enter on an empty list item removes its marker instead. JS chains Enter edits so rapid key presses do not read stale text.
- ✓ **Toolbar list buttons on empty lines** — clicking Unordered list, Ordered list, or Task while the caret is on an empty editor line (including a new/blank note) inserts `- `, `1. `, or `- [ ] ` and places the caret after it.
- ✓ **Markdown viewer task toggling** — preview-only `MarkdownEditor` instances can opt in with `AllowTaskToggle`; clicking a rendered task checkbox toggles the matching Markdown task (`[ ]`/`[x]`) and invokes `ContentChanged`. Read-only previews keep checkboxes disabled, and the JS helper disables them again when the flag turns off.
- ✓ **Notes page wiring** — the note detail viewer toggles tasks for editors (owner or ReadWrite share), coalesces rapid clicks per note into one lightweight `UpdateNoteAsync` call with `SkipVersionSnapshot`, and refreshes the note list; the edit form’s split preview also toggles tasks in the draft.
- ✓ **Shared editor scope** — continuation and viewer enhancements live in `DotNetCloud.UI.Shared` (`MarkdownTextFormatter`, `MarkdownEditor`, `markdown-editor.js`), so every consumer can use them.
- ✓ Tests: `DotNetCloud.UI.Shared.Tests` 355/355, `DotNetCloud.Modules.Notes.Tests` 167/167; `DotNetCloud.Modules.Notes` and `DotNetCloud.UI.Web` build clean.

#### SyncTray — First-Run Sync-Mode Picker & Multi-Folder Virtual Sync (2026-12-28)

Plan: `docs/SYNCTRAY_SETUP_SYNC_MODE_PICKER_PLAN.md` — branch `feat/synctray-setup-sync-mode-picker`.

- ✓ **Step 1 — Capability flag** — `IVirtualFileProvider.SupportsVirtualFiles` (`CloudFilterSyncProvider` and `FuseSyncFilesystem` return `true`; `NoOpVirtualFileProvider` returns `false`).
- ✓ **Step 2 — Persisted choice** — `SyncTrayLocalSettings.HasChosenStorageMode` set only after the account add succeeds (never on cancel); `LoadLocalSettings` / `PersistLocalSettingsAsync` round-trip it.
- ✓ **Step 3 — Setup dialog picker** — `AddAccountDialog` shows Physical sync (default) / Virtual sync radio buttons when `showStorageModePicker` is true; Virtual is disabled with a note when unsupported; `AddAccountResult.StorageMode` carries the choice (`null` when hidden, forced to `DownloadAll` when unsupported).
- ✓ **Step 4 — Add-account wiring** — `SettingsViewModel` applies the chosen mode in memory before `AddContextAsync`, records `HasChosenStorageMode` and persists after success, surfaces `SyncState.Error` status as `AddAccountError`, calls `TrayViewModel.RefreshVfsMode()`; `CanAddFolder` stays enabled.
- ✓ **Step 5 — Per-context VFS providers** — `IVirtualFileProviderFactory` / `VirtualFileProviderFactory` (runtime Linux FUSE probe, cached `SupportsVirtualFiles`); `SyncContextManager` creates and initialises a provider per virtual context before engine start, shuts down and disposes on removal (`RemoveContextAsync`) and in `StopAllAsync` (parallel); `ISyncEngine.VirtualFileMode`; `App.axaml.cs` no longer initialises or shuts down a singleton provider; Linux FUSE `fsname` gets a per-folder discriminator; Windows hydration uses `context.TransferClient ?? _chunkedTransfer`.
- ✓ **Step 5b — Virtual → Physical safety** — physical-mode `ScanLocalDirectoryAsync` never queues a `PendingDelete` for `CloudOnly` records and deletes leftover placeholders instead of uploading them; `ReconcileServerTreeAsync` re-downloads `CloudOnly` records whose local file is missing.
- ✓ **Step 6 — Tray VFS timer** — `TrayViewModel.RefreshVfsMode()` starts/disposes the 30-second VFS status timer and is called after the first-run choice.
- ✓ **Step 7 — Windows logoff teardown** — `App.OnExit` disposes the tray icon synchronously on the UI thread before background cleanup; `TrayIconManager.Dispose` is idempotent, UI-thread-guarded `DisposeCore` / `DetachFromApplication`, posted callbacks null-guard `_trayIcon`.
- ✓ **Step 8 — Tests** — new `AddAccountDialogViewModelTests` (5), `SyncContextManagerVfsProviderTests` (7), `VirtualFileProviderFactoryTests` (4); extended `SettingsViewModelTests` (5), `TrayIconManagerTests` (3), `AddFolderDialogViewModelTests` (1); Step 5b `SyncEngineTests` (4). `DotNetCloud.Client.SyncTray.Tests` 163/163 pass; `DotNetCloud.Client.Core.Tests` 354 passed / 7 skipped / 1 failed (pre-existing, unrelated `EncryptedFileTokenStoreTests.DeleteAsync_WhenExistingFileNotWritable_ThrowsUnauthorizedAccess` on Windows). `WINDOWS_BUILD` is now defined for the Client.Core test project on Windows so Linux-only FUSE tests are excluded.
- ✓ **Step 9 — Documentation** — `docs/user/SYNC_CLIENT.md`, `docs/clients/desktop/SETUP.md`, `docs/README.md` entry, this checklist and `MASTER_PROJECT_PLAN.md`.
- ✓ **Manual verification** — Windows Cloud Filter pass (2026-12-28) and Linux FUSE pass (2026-12-29, ✅ PASS — all six handoff items): picker in both modes, FUSE mount + hydration + local create/edit/delete/mkdir/rename, two independent virtual mounts (removing one keeps the sibling), remote delete, new remote file without restart, restart restores, virtual → Download All → Files On Demand with zero server-side loss, Quit / SIGTERM unmount, context removal deletes its data directory. **13 client bugs found on Linux and fixed in the working tree** (FUSE stat ownership, placeholder seeding, folder 409, local rename, scoped-context path fallback, remote-delete bounce-back, Files On Demand → Download All data-loss reset, `UNIQUE` upsert race, virtual-mode download queueing, deleted-change resolution, engine lifetime token, empty-folder materialisation). Record: `docs/development/CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

---

## Admin Email Notifications (2027-01-01)

**Reference:** `docs/ADMIN_EMAIL_NOTIFICATIONS_PLAN.md` · **Branch:** `feat/email-admin-new-user`

- ✓ **Phase A — settings keys & seeding** — `AdminEmail:*` constants + defaults in `SystemSettingKeys`, `AdminEmail:Password` marked secret/fixed (generic `PUT`/`DELETE` rejected, omitted from the generic list), default rows seeded in `DbInitializer.SeedSystemSettingsAsync`.
- ✓ **Phase B — provider & secret protection** — `AdminEmailSettingsProvider` (30 s cache, `IModuleSettingCipher` decrypt, fail-closed, last-good snapshot when the DB read throws).
- ✓ **Phase C — transport, queue, dispatcher** — `SmtpAdminEmailTransport` (10 s timeout), bounded `Channel` dispatcher + hosted worker (due-time retries 5 s / 30 s / 2 min, 15-minute bursty dedupe, 10/hour flood cap with summary mail), recipient resolver with cached last-good list, HTML template renderer, final-failure `SystemAlert` + `LastSendError` + `/admin/system` block, unified SMTP source in `SmtpEmailSender` (stored settings first, `Smtp:` config fallback; `UseStartTls` honoured).
- ✓ **Phase D — admin API & audit** — `GET`/`PUT`/`POST test` at `api/v1/core/admin/email-notifications`; validation mirrored server-side; password never returned/logged; audit per changed key; test endpoint requires `IsConfigured` only, 400 without an email, 1/min per admin.
- ✓ **Phase E — admin UI** — `/admin/email-notifications` page (SMTP card, wired group toggles only, recipients, status pill, test button), nav entry + `forward_to_inbox` icon; `check-blazor-standards.sh` passes.
- ✓ **Phase F — event wiring (v1)** — `AdminEmailEventSubscriber` (`UserCreatedEvent`/`UserDeletedEvent`, `UserDeletedEvent.UserName` added), demo users skipped, backup success/failure + `catch` path wired, DB availability hooked.
- ✓ **Phase G — tests** — provider, validator, template, resolver, test sender, SMTP precedence, dispatcher/hosted service (dedupe, flood cap, retry, failure effects), controller, fixed-row, backup hook and subscriber tests. Core.Auth 283/283, Core.Server 2292 passed / 3 skipped, Core.Data 205/205, Core 684/684, UI.Shared 411/411.
- ✓ **Phase H — docs** — `docs/admin/EMAIL_NOTIFICATIONS.md`, `docs/admin/server/CONFIGURATION.md` note, plan checklist, this checklist and `MASTER_PROJECT_PLAN.md`.
- ✓ **Phase I — relay quota & follow-up event groups (2027-01-01)** — configurable `AdminEmail:DailyRelayLimit` (default 500, 0 = no limit) enforcing the SMTP provider's rolling 24-hour quota (one relay per recipient; reserve → commit/release; persisted in hidden `AdminEmail:RelayUsage`; dispatcher defers sends, test email reports the limit, transactional mail through the same SMTP settings skips); Security (MFA off/backup codes, repeated failed sign-ins, OIDC rotation manual+auto, policy changes), Modules (install/upgrade/verify failed/uninstall/rollback/crash/revocation warnings), Users (disable/enable/password reset/role change + audit) and System (server restart, quota suspension) event hooks wired; `NotifySecurity`/`NotifyModules` toggles rendered; new tests for the counter, deferral, trackers and hooks.
- ✓ **Review round 2 (2027-01-01)** — relay-counter load retry + merge without overwriting the stored window; settings re-validated on read (`Security=None` + username fails closed to `StartTls`, invalid From address / extra recipients rejected); legacy `Smtp:` TLS mapping keeps port-465 implicit TLS and no plaintext downgrade; `ClearPassword` + new password stores the new password; revocation tracker prunes expired signatures; dispatcher cancels its wait timer; `ReleaseAsync` replaces the blocking release. New/updated tests; CI build 0 errors, Core.Auth 309/309, Core.Server 2317 passed / 3 skipped.
- ✓ **Review round 3 (2027-01-01)** — transactional mail only prefers the stored `AdminEmail:*` settings when they are complete (`IsConfigured`; a half-saved host falls back to `Smtp:`); one shared SMTP send path with the hard 10 s budget (no duplicated MailKit code); QUIT is best-effort so a late QUIT cannot duplicate a delivered mail; the dispatcher re-checks the group toggle at delivery; the test sender releases its relay on cancel; `AuthService` creator attribution tested; duplicate untrusted-package events merged. Tests: Core.Auth 315/315, Core.Server 2323 passed / 3 skipped.
- ✓ **Live verification (partial, 2027-01-01)** — real SMTP account configured through the UI: **Send test email** delivered; deleting a user produced the deleted-user mail.
- ☐ **Live verification — remaining** — test mail with the master switch off, new-user mail, deleted-user mail shows the deleting administrator, failing SMTP → retry → audit → `SystemAlert` → `/admin/system`, master switch off silences events, settings + encrypted password survive a restart.

