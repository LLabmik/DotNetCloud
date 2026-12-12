# Repository audit — 2026-12-11

**What this repo does:** DotNetCloud is a self-hosted cloud platform (.NET 10). A core process supervises feature modules (Files, Chat, Calendar, Music, …) that run as separate processes and talk to the core over gRPC. It ships a Blazor web UI and desktop, Android and browser clients.

**Load I assumed:** one server with a PostgreSQL or SQL Server database, tens to a few hundred users, several module processes on the same host, and multiple desktop/mobile sync clients per user. Findings are judged against that load, not a single-user demo.

This is a one-shot report. No code was changed.

---

## Must fix

### 1. Bookmark previews can be tricked into fetching the server's own internal services (SSRF)

`src/Modules/Bookmarks/DotNetCloud.Modules.Bookmarks.Data/Services/SafeUrlFetcher.cs:177-214`

- **What this is:** When a user saves a bookmark, the server downloads the page to build a preview. A helper, `SafeUrlFetcher`, is supposed to stop the server from fetching private or internal addresses.
- **Problem:** The Bookmarks copy of this helper is missing two checks that the Chat copy has: it does not reject the `0.0.0.0/8` range, and it does not map IPv4-mapped IPv6 addresses (`::ffff:127.0.0.1`) back to IPv4 before the private-range test. On Linux, connecting to `http://0.0.0.0:5443/` reaches the local machine. A bookmark URL of `http://0.0.0.0:5443/health`, or a DNS name that resolves to `::ffff:127.0.0.1`, is fetched from the server and stored as a preview. The same helper is also used by the background "refresh stale previews" sweep, so the user does not have to keep the page open.
- **Fix:** Copy the two missing checks from `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/SafeUrlFetcher.cs:227-253` — reject `bytes[0] == 0`, and call `IsPrivateOrSpecialIp(ip.MapToIPv4())` when `ip.IsIPv4MappedToIPv6`. The better fix is finding 7: keep one shared helper.
- **If we skip it:** Any signed-in user can use the server as a probe into its own loopback services (admin ports, health endpoints, metadata services). This is the classic server-side request forgery hole.

---

## Should fix

### 2. Recurring calendar events shift by one hour after a daylight-saving change

`src/Modules/Calendar/DotNetCloud.Modules.Calendar.Data/Services/OccurrenceExpansionService.cs:133` and `src/Modules/Calendar/DotNetCloud.Modules.Calendar/Models/Calendar.cs:30`

- **What this is:** A repeating event is stored once, with a UTC start time, and expanded into occurrences by `IRecurrenceEngine`.
- **Problem:** The expansion passes the UTC start straight to the engine and never reads `Calendar.Timezone`. That column is written and shown in the DTO but never used for maths. A weekly 09:00 Europe/Berlin event is stored as 08:00 UTC; after 29 March 2026 every occurrence is shown at 10:00 local time. The recurrence tests only check UTC values, so nothing catches it.
- **Fix:** Expand in the calendar's time zone: convert `StartUtc` to the zone, step the rule in local time, and convert each occurrence back to UTC. If that is too large for now, at least document that recurring events follow UTC.
- **If we skip it:** Every repeating meeting, stand-up or appointment moves by an hour twice a year, and users miss it or double-book.

### 3. Bookmark preview logging does not sanitize user input

`src/Modules/Bookmarks/DotNetCloud.Modules.Bookmarks.Data/Services/SafeUrlFetcher.cs:48,54,79,100,106`

- **What this is:** The helper logs the URL and host it was asked to fetch.
- **Problem:** Both values come from a bookmark the user typed, and they are written to the log raw. The Chat copy wraps the same values in `LogSanitizer.Sanitize`, as the repo's own instruction file requires. A URL containing a newline can forge extra log lines (CodeQL `cs/log-forging`).
- **Fix:** Wrap every `{Uri}` / `{Host}` value in `LogSanitizer.Sanitize(...)`, exactly as the Chat copy does.
- **If we skip it:** The code-scanning alert returns, and log-based alerting can be confused by crafted URLs.

### 4. The Subsonic API has no working login and is not reachable at its standard path

`src/Modules/Music/DotNetCloud.Modules.Music.Host/Controllers/SubsonicController.cs:16` · `.../Controllers/MusicControllerBase.cs:13` · `.../Subsonic/SubsonicAuth.cs:10`

- **What this is:** The Music module advertises a Subsonic-compatible API so apps like DSub can stream music.
- **Problem:** Every other Music controller inherits `MusicControllerBase`, which carries `[Authorize]`. `SubsonicController` inherits `ControllerBase` directly and has no `[Authorize]`. The only Subsonic login code, `SubsonicAuth` (MD5 token + salt), is never called anywhere in the repo or the tests. Real Subsonic clients send `u=`, `t=` and `s=` query parameters and cannot present a web session cookie. The core also has no route that forwards `/rest/**` to the Music module. So the documented feature cannot be used by a Subsonic client.
- **Fix:** Either wire `SubsonicAuth` into the controller (resolve the stored app password, validate `t`/`s`, then build the caller) and expose the route through the core, or delete the controller and `SubsonicAuth` and remove the feature claim from the docs.
- **If we skip it:** The feature is dead weight, and if the module host ever gains a direct listener these endpoints serve the whole library without authentication.

### 5. Restore accepts an archive that has no checksum file, despite the comment saying it refuses

`src/Core/DotNetCloud.Core.Server/Services/BackupService.cs:99-118`

- **What this is:** Before overwriting live configuration and data, restore checks the archive against its `.sha256` sidecar file.
- **Problem:** The check runs only `if (File.Exists(checksumSidecar))`. If the sidecar is missing — an old archive, a copy where the sidecar was lost, or a deliberately truncated file — restore proceeds and copies whatever is inside over live config and data. The comment above the code says a mismatch aborts the restore, but absence is not treated as a mismatch.
- **Fix:** Fail closed when the sidecar is missing. If legacy archives must still work, require an explicit `--allow-unverified` flag.
- **If we skip it:** A bad restore silently replaces good configuration and data, and the operator is told it succeeded.

### 6. Copy checks quota and then writes, so parallel copies can exceed the quota

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileService.cs:538-541` and `:578-580`

- **What this is:** Copying a file or folder should count against the user's storage quota.
- **Problem:** `CopyAsync` calls `HasSufficientQuotaAsync` (a plain read), writes the copy, and only then calls `AdjustUsedBytesAsync`. Two copy requests that arrive together both see free space, both copy, and both add to `UsedBytes` afterwards. The upload path already avoids this with `TryReserveQuotaAsync`, whose comment names the race.
- **Fix:** Reserve with `TryReserveQuotaAsync` before writing, and release the reservation if the copy fails — the same pattern as `ChunkedUploadService.InitiateAsync`.
- **If we skip it:** A user can exceed their quota with a handful of parallel copy requests.

### 7. Two copies of `SafeUrlFetcher` that disagree

`src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/SafeUrlFetcher.cs` (320 lines) and `src/Modules/Bookmarks/DotNetCloud.Modules.Bookmarks.Data/Services/SafeUrlFetcher.cs` (265 lines)

- **What this is:** Both modules need the same SSRF-hardened HTTP fetcher.
- **Problem:** They are near-copies that have already drifted: the Bookmarks copy is missing the address checks in finding 1 and the log sanitizing in finding 3. Only the Chat copy has tests. Any future security fix has to be made twice, and the repo shows it already was not.
- **Fix:** Keep one class, put it in `DotNetCloud.Core` (or the module SDK), and have both modules use it. Delete the other copy.
- **If we skip it:** The weaker copy is the one handling user-supplied bookmark URLs.

### 8. The unread badge runs two database queries per channel

`src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ChannelMemberService.cs:289-336`

- **What this is:** `GetUnreadCountsAsync` returns the unread and mention counts for each channel the user belongs to.
- **Problem:** It loops over the user's memberships and runs `CountAsync` for unread and another `CountAsync` for mentions inside the loop. A user in 200 channels runs 400 queries every time the badge is refreshed.
- **Fix:** One grouped query for unread counts and one for mentions, grouped by `ChannelId`. The newer `GetAlertsAsync` in the same file (line 340) already uses a constant number of queries and shows the shape.
- **If we skip it:** Chat gets slow and the database gets hammered for users who join many channels.

### 9. Zip download runs a query per item and per folder

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/DownloadService.cs:425-483` and `:487-518`

- **What this is:** "Download as ZIP" for a selection of files and folders.
- **Problem:** The loop over `nodeIds` loads each node with `FirstOrDefaultAsync` and checks its share permission with a separate call, then `AddFolderToZipAsync` queries the children of every folder it walks. The request allows up to 500 items, so one download can issue more than a thousand round trips.
- **Fix:** Load the requested nodes and their permissions in one query, and fetch each folder level's children with one query (or a recursive CTE) instead of one per folder.
- **If we skip it:** Large ZIP downloads are slow and put heavy load on the database.

### 10. The bookmark preview fetcher has no tests

`tests/DotNetCloud.Modules.Bookmarks.Tests/` (no file mentions `SafeUrlFetcher`)

- **What this is:** The security-sensitive code behind finding 1 and finding 3.
- **Problem:** The Chat copy has `tests/DotNetCloud.Modules.Chat.Tests/SafeUrlFetcherTests.cs`; the Bookmarks copy has no test at all. Changing the private-range checks, or breaking them, fails nothing.
- **Fix:** Add the same hostile-input tests when fixing finding 1: literal private IPs, `0.0.0.0`, IPv4-mapped IPv6, redirects into private ranges, and oversized responses.
- **If we skip it:** Finding 1 can return without anyone noticing.

---

## Nice to have

### 11. Fire-and-forget JS interop inside `try/catch` cannot be caught

`src/Modules/About/DotNetCloud.Modules.About/UI/AboutPage.razor.cs:103`

- **What this is:** The sidebar state is saved with `_ = JSRuntime.InvokeVoidAsync(...)` inside a `try`.
- **Problem:** The call is not awaited, so the `catch` never sees an exception from it, and a failed save is unobserved. The page still looks correct, but the setting silently stops persisting.
- **Fix:** `await JSRuntime.InvokeVoidAsync(...)` inside the `try`, or wrap it in an awaited helper.
- **If we skip it:** A broken JS runtime shows up as a setting that quietly resets.

### 12. A locked file aborts the whole reverse-reconciliation pass

`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:1741`

- **What this is:** The desktop client deletes local copies of files that were removed on the server.
- **Problem:** `File.Delete(record.LocalPath)` is not guarded. On Windows a file held open by another program throws, and the exception exits the reconciliation loop, leaving the rest of the deleted files and their records untouched until the next pass.
- **Fix:** Wrap each delete in `try/catch (IOException)` and log/continue, as the neighbouring directory cleanup already does.
- **If we skip it:** One open file can stall sync cleanup for a whole context.

---

**Verdict:** A careful codebase overall — path handling, package trust, soft delete, chunk reference counting and retention all show deliberate hardening. Fix finding 1 first (security), then finding 2 (user-visible wrong times), then finding 4 (a documented feature that cannot work).

**Lean:** −303 lines possible (drop the duplicate `SafeUrlFetcher` and the unused `SubsonicAuth`), no dependency changes.

**Not checked:** Most of the 5,309 `.cs` files were not read line by line. Not read in depth: the Android client, `SyncEngine.cs` (171 KB) beyond deletion paths, `TracksGrpcService.cs` (155 KB), the Blazor pages, roughly 1,400 migration files, the PowerShell scripts, and the `deploy/`, `helm/` and `docker/` assets. The test suite was not executed, so findings are from reading code, not from a live run.

---

## Resolution (2026-12-11)

All twelve findings were addressed in code. Every change is covered by a test except where noted.

1. **SSRF / logging / duplication / tests (1, 3, 7, 10):** one hardened `SafeUrlFetcher` now lives in `DotNetCloud.Core.Security` and is used by Chat. Bookmarks is built against the packaged module SDK and cannot reference the local Core project, so it keeps a hardened copy with the same address rules and sanitized logs, pinned by `BookmarkSafeUrlFetcherTests`. Full deduplication needs the helper moved into `DotNetCloud.Modules.Sdk` and the package version bumped.
2. **Calendar DST (2):** recurrence is stepped on the calendar's wall clock and each occurrence converted back to UTC; a spring-forward test covers it. All-day events keep the old UTC anchor.
3. **Subsonic (4):** the Music host now authenticates `u` + `p` (plaintext or `enc:` hex) and `u` + `t`/`s` (MD5 token) against a per-user app password. The secret is created or rotated at `POST /api/v1/core/music/subsonic-credential`, stored encrypted with DataProtection, and verified by the core through a new `SubsonicAuth` gRPC service; the core proxies `/rest/**` to the Music host. Identity lockout and one generic failure message prevent username enumeration. Setup is documented in `docs/user/MUSIC.md`.
4. **Restore (5):** a missing `.sha256` sidecar is now a hard failure.
5. **Copy quota (6):** reserves atomically with `TryReserveQuotaAsync` and releases the reservation if the copy fails.
6. **Unread counts (8):** two grouped queries instead of two per channel.
7. **ZIP download (9):** requested nodes, folder subtrees, latest versions and chunks are loaded in batches.
8. **About sidebar (11):** the JS interop call is awaited so a failure is observable.
9. **Sync delete (12):** a locked file no longer aborts reverse reconciliation.

Verification: `DotNetCloud.CI.slnf` builds with 0 warnings and 0 errors; Chat 1509, Calendar 209, Files 1038, Core.Server 1896 (3 skipped), Music 469, Client.Core 321, About 12 and Bookmarks 72 tests pass. Live verification with a real Subsonic client was **not** run in this environment.
