# Repository audit — 2026-12-11

Run with the `ponytail-audit` skill. One-shot report. No code was changed.

**What this repo does:** DotNetCloud is a self-hosted cloud platform written in C# on .NET 10. The core server supervises feature modules (Files, Chat, Tracks, Photos, Music, Video, Email and others), and each module runs as its own process behind gRPC. Users reach it through a Blazor web UI, a Windows/Linux sync client, an Android app and a browser extension.

**Load assumed:** a small team or family on one server. Tens of concurrent users, a handful of module processes on one machine, file libraries in the hundreds of thousands of items, and at least one admin who expects an action button to do what it says. This is not a multi-tenant SaaS scale assumption.

> **Status (2026-12-11, branch `chore/ponytail-audit`):** all ten findings addressed.
> Tests added: `PublicShareControllerTests`, `PublicShareDownloadCountTests`.
> Suites: Core.Server 1879/1882, Files 1024/1024, Tracks 303/303, Video 227/227, Email 109/109.
> Details in `docs/MASTER_PROJECT_PLAN.md` → "Repository Audit Fixes (2026-12-11)".

## Must fix

1. **Public-link download limit counts requests, not downloads**
   (`src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/PublicShareController.cs:L61-L71`,
   `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/ShareService.cs:L278-L281`, `L318-L330`)
   - **What this is:** A public share can have a maximum number of downloads. Every hit on the download URL increases a counter, and the counter blocks the share once it reaches the maximum.
   - **Problem:** The counter increases once per HTTP request, before the file is sent, and with a read-then-write that is not atomic. One browser download that resumes, seeks inside a video, or opens two connections uses several of the allowance. A failed download still uses one. Two downloads at the same moment can both read the same old count and save the same new count, so the limit goes over.
   - **Fix:** Count one download when a full transfer completes, and update with a single `ExecuteUpdateAsync` that increments and enforces the cap in the database (`SET DownloadCount = DownloadCount + 1 WHERE ... AND DownloadCount < MaxDownloads`). Range requests and retries must not count.
   - **If we skip it:** A share limited to 5 downloads dies after one or two real downloads, and the owner cannot tell why. Support load, and a feature that looks broken.

2. **Collabora and versioning settings fall back to defaults, not the last known values**
   (`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/CollaboraSettingsProvider.cs:L194-L201`,
   `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileVersioningSettingsProvider.cs:L161-L168`,
   `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/DefaultUserContentSettingsProvider.cs:L60-L72`)
   - **What this is:** These providers cache admin settings for 30 seconds. A synchronous `Current` property refreshes them with a 2 second cap, so a slow database cannot freeze a page.
   - **Problem:** On timeout the code returns `_cached ?? _baseline.Value`. On a cold cache `_cached` is null, so it returns the compiled defaults. After a restart, while the database is still starting or locked, the first page loads and WOPI token requests use the default Collabora URL and default feature flags. The admin's saved values are silently replaced until the next successful refresh.
   - **Fix:** Return `_cached` when it exists and keep the previous value on failure. Only use `_baseline.Value` before the first successful load, and say so in the log at Warning.
   - **If we skip it:** Document editing points at the wrong Collabora address for a short window after every restart under load, and the symptom is "documents sometimes do not open", which is hard to diagnose.

## Should fix

3. **Admin restart is cancelled when the browser closes**
   (`src/Core/DotNetCloud.Core.Server/Controllers/AdminController.cs:L1376-L1391`)
   - **What this is:** The restart endpoint waits 3 seconds, then stops the host. It returns `202` first so the response is not cut off.
   - **Problem:** The `CancellationToken` parameter is bound to `HttpContext.RequestAborted`. If the admin closes the tab or loses the network in those 3 seconds, the token fires, `Task.Delay` throws, and the method returns without stopping the host. The UI already said "Restarting".
   - **Fix:** Use `CancellationToken.None` and the application lifetime token for the delay. The request token must not control a process-level action.
   - **If we skip it:** The admin sees "restart requested", nothing restarts, and the next steps run against the old build.

4. **Sprint velocity report runs 31 queries, one of them identical every loop**
   (`src/Modules/Tracks/DotNetCloud.Modules.Tracks.Data/Services/AnalyticsService.cs:L112-L165`)
   - **What this is:** `GetVelocityDataAsync` loads the last 10 completed sprints, then loops over them.
   - **Problem:** Inside the loop it makes three queries per sprint. One of them, the product's done swimlanes, does not depend on the sprint, so the same rows are fetched 10 times. That is 31 round trips where 4 would do.
   - **Fix:** Move the swimlane query above the loop and build a `HashSet<Guid>` once. Fetch all sprint items for the 10 sprint ids in one query, group them in memory, and keep the loop for shaping only.
   - **If we skip it:** The analytics page stays snappy on a small database and slowly turns into a 1–2 second page on a real one. Fewer queries cost nothing in readability.

5. **Every video stream request starts an uncancelled cleanup task**
   (`src/Modules/Video/DotNetCloud.Modules.Video.Host/Controllers/VideoController.cs:L856-L864`)
   - **What this is:** When a stream needs a temporary source file, the controller starts `Task.Run` to delete temp files older than 24 hours.
   - **Problem:** It runs per request, has no cancellation token and nothing awaits it, so its exceptions vanish. Ten viewers seeking in a video produce many overlapping directory walks, and on shutdown they keep running against a disposed host.
   - **Fix:** Move the sweep to one hosted service with a timer. If it must stay inline, guard it with a static `Interlocked` flag so only one sweep runs at a time.
   - **If we skip it:** Wasted disk I/O under load, and cleanup failures that nobody can see.

6. **No test covers the public-share download rules**
   (`tests/DotNetCloud.Modules.Files.Tests/`, `src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/PublicShareController.cs`)
   - **What this is:** Public link shares have expiry, an optional password and a download cap. This is anonymous access to user files, the highest-risk endpoint in the module.
   - **Problem:** No test references `PublicShareController`, and `MaxDownloads` has no test at all. The counting bug in finding 1 was free to appear.
   - **Fix:** Add service tests for expiry, password, and the cap (including two concurrent downloads), plus one controller test that a range request does not consume the allowance. Three or four small tests.
   - **If we skip it:** The next edit to this file can quietly reopen anonymous file access or break the cap again.

## Nice to have

7. **`TracksGrpcApiClient` is 10 clients in one class**
   (`src/Core/DotNetCloud.Core.Server/Grpc/Clients/TracksGrpcApiClient.cs`, 158 KB, 188 public methods)
   - **What this is:** The core-side gRPC client for the Tracks module.
   - **Problem:** It mixes products, epics, sprints, work items, comments, attachments, checklists, goals, teams, poker sessions, analytics, webhooks, automations and CSV export. `TracksGrpcService` on the server side mirrors it at 154 KB and 163 methods. Nobody can review a change to one area without scrolling past nine others.
   - **Fix:** Split by job inside the same project: product, sprint, work item, collaboration (comments/attachments/checklists), analytics, automation. Keep one public interface and one gRPC channel.
   - **If we skip it:** Merge conflicts, slow reviews, and helpers that grow in the wrong area.

8. **Three settings providers copy the same 150 lines**
   (`CollaboraSettingsProvider.cs` 303 lines, `FileVersioningSettingsProvider.cs` 270 lines, `DefaultUserContentSettingsProvider.cs` 159 lines, same folder)
   - **What this is:** Each class caches admin settings and offers a synchronous `Current` plus an async `GetAsync`.
   - **Problem:** The gate, the double-checked cache, the cancel-on-timeout block and `Invalidate` are the same code three times. A fix to the fallback problem in finding 2 must be made three times, and one copy will be forgotten.
   - **Fix:** One `CachedSettingsProvider<T>` helper that takes a loader delegate and a baseline. Each provider becomes a thin wrapper naming its settings keys.
   - **If we skip it:** The class of bug in finding 2 returns the next time someone adds a fourth provider.

9. **Dead test file at the tests root**
   (`tests/SignalRPayloadValidator.cs`, 99 lines)
   - **What this is:** A standalone console program that checks JSON deserialization with `Console.WriteLine`.
   - **Problem:** It is not inside any test project, no `.csproj` or solution includes it, and nothing references it. It has never run in CI.
   - **Fix:** Delete it, or move it into the Chat test project as real assertions if it still has value.
   - **If we skip it:** It reads as coverage that does not exist.

10. **Gmail token refresh builds a new `HttpClient` on each call**
    (`src/Modules/Email/DotNetCloud.Modules.Email.Data/Services/GmailEmailProvider.cs:L693-L700`)
    - **What this is:** The OAuth token refresh helper (`RefreshAccessTokenAsync`) posts to Google.
    - **Problem:** `using var http = new HttpClient()` per refresh creates a new connection pool each time, and the post has no timeout or cancellation token. A hung Google endpoint holds the refresh for 100 seconds.
    - **Fix:** Inject `IHttpClientFactory` (the module already registers clients) and pass a cancellation token with a short timeout.
    - **If we skip it:** Rare and small today; under many accounts it turns into socket churn and long stalls in the mail sync loop.

## Verdict

Fix 1 and 2 first. Both give wrong results to users with no error, and both are small changes. 3 costs a single line. 4, 6 and 8 are cheap and stop the same bugs coming back.

## Lean

`-99 lines, -0 dependencies` possible from findings 9 and 1 dead file alone; finding 8 can remove about 150 more.

## Not checked

- The Blazor UI pages (about 700 `.razor` and `.razor.cs` files), the Android and SyncTray views, and the browser extension were not read.
- Email IMAP/SMTP internals, the packaging and signing code, and database migrations were not read.
- No build, no test run, and no load test was performed. Load figures above are reasoning about the code, not measurements.
- Module host configuration per module was only spot-checked (Files, Video, Email). The remaining 11 hosts were not reviewed.
