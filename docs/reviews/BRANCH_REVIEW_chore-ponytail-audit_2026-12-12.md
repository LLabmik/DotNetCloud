# Branch review — C# and Blazor production-readiness

- **Branch:** `chore/ponytail-audit`
- **Base:** `main` (`b519adc3`)
- **Range:** `main...HEAD` — 9 commits, 298 files, ~16.7k insertions / ~8.2k deletions
- **Reviewed:** 2026-12-12
- **Reviewer:** GitHub Copilot (senior .NET / Blazor review)

---

## 1. What this change does

Nine audit-fix commits that harden authentication and authorization (MFA disable now requires
re-authentication, password-change and MFA-enrollment are enforced on the API, not just on pages),
close several SSRF/path/logging findings, isolate module child processes (environment allow-list,
credential handed over stdin), and fix a set of Blazor defects (time-zone conversion, `returnUrl`
open redirect, public-share password in the URL, search page state, component disposal).

## 2. Scope, assumed load, and evidence

**Assumed load** (from the deployment docs and the code): one self-hosted server, many concurrent
users on a Blazor Server circuit, ~15 modules each running as a child process, plus desktop / Android
/ browser-extension clients hitting the REST and Subsonic APIs. Judged against that, not against a
single-user script.

**Reviewed in depth**

- Every changed Blazor file (`src/UI/**`, plus the About / Files / Tracks module UI): the full diff,
  the code-behind in context, and the services they inject.
- The new security primitives: `SafeUrlFetcher`, `FileNameSanitizer`, `LocalReturnUrl`,
  `ModuleChildEnvironment`, `SubsonicAuthenticationMiddleware` + `SubsonicCredentialService`,
  `PasswordChangeRequiredMiddleware`, `MfaSetupRequiredMiddleware`, MFA endpoints, claims cache.
- All added C# lines scanned for async anti-patterns (`GetAwaiter().GetResult()`, `Task.Run`,
  `async void`, swallowed exceptions) — 14,203 added lines.

**Evidence run**

- `dotnet build src/UI/DotNetCloud.UI.Web/DotNetCloud.UI.Web.csproj` → **Build succeeded, 0 warnings, 0 errors**.
- `dotnet test tests/DotNetCloud.UI.Shared.Tests` → **316 passed, 0 failed**.

**Not fully checked** (state this, do not assume it is fine): per-module business logic in the large
`FileService` / `ChunkedUploadService` / `WopiService` / client-sync diffs; runtime behaviour of DNS
and IPv6 networking; EF migrations; the desktop client's sync engine beyond its changed call sites.

---

## 3. Issues

### Must fix

#### 1. Scheduled broadcasts are displayed as UTC, labelled as local time

`src/UI/DotNetCloud.UI.Web.Client/Pages/Admin/Broadcast.razor.cs:298`

```csharp
AdminBroadcastStatus.Scheduled when broadcast.ScheduledForUtc is not null =>
    $"Scheduled {TimeProvider.FormatDateTime(broadcast.ScheduledForUtc.Value)}",
```

- **What this is:** an administrator schedules a broadcast; the list shows "Scheduled Dec 20, 2026 10:00".
- **Problem:** `ScheduledForUtc` is a `DateTime` (`AdminBroadcastDtos.cs:61`). The change removed
  `.ToLocalTime()` but passes the raw UTC value to the **`FormatDateTime(DateTime)`** overload, which
  performs **no** time-zone conversion. A user at UTC−5 sees 10:00 when the broadcast actually goes
  out at 05:00 their time. The new `FormatDateTimeUtc` helper — added in this same branch — is the
  right overload and is simply not used here.
- **Fix:** `TimeProvider.FormatDateTimeUtc(broadcast.ScheduledForUtc.Value)`.
- **If we skip it:** administrators schedule at the wrong hour, and the error is invisible (no `UTC` marker).

#### 2. SSRF fetcher re-resolves DNS after validating it (the stated DNS-rebinding defence does not hold)

`src/Core/DotNetCloud.Core/Security/SafeUrlFetcher.cs:329-360`

```csharp
var addresses = await Dns.GetHostAddressesAsync(host, ct);
foreach (var address in addresses)
    if (IsPrivateOrSpecialIp(address)) throw ...;

await socket.ConnectAsync(context.DnsEndPoint, ct);   // <-- resolves the name a SECOND time
```

- **What this is:** every user-supplied URL (chat link previews, bookmark previews) goes through this class.
- **Problem:** the code validates one DNS answer, then connects using the **hostname**, and
  `Socket.ConnectAsync(DnsEndPoint)` performs its own lookup. An attacker who controls the DNS for
  `evil.example` can answer with a public IP for the validation query and with `127.0.0.1` /
  `10.x` / `169.254.169.254` for the connection query. That is exactly the DNS-rebinding attack the
  class comment claims to defeat.
- **Fix:** connect to one of the addresses you just validated; never pass the hostname to the socket.
- **If we skip it:** the SSRF protection degrades to "blocks obvious literals and slow attackers" —
  a targeted attacker reaches internal services, including cloud metadata endpoints.

```csharp
private static async ValueTask<Stream> ValidateAndConnectAsync(
    SocketsHttpConnectionContext context, CancellationToken ct)
{
    var host = context.InitialRequestMessage?.RequestUri?.Host ?? context.DnsEndPoint.Host;
    var addresses = await Dns.GetHostAddressesAsync(host, ct);
    if (addresses.Length == 0)
        throw new HttpRequestException($"Blocked connection: '{host}' did not resolve.");

    if (addresses.Any(IsPrivateOrSpecialIp))
        throw new HttpRequestException("Blocked connection to a private IP.");

    var port = context.DnsEndPoint.Port;
    Exception? last = null;

    foreach (var address in addresses)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            // Connect to the validated address, never the hostname.
            await socket.ConnectAsync(new IPEndPoint(address, port), ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            socket.Dispose();
            last = ex;
            if (ct.IsCancellationRequested) break;
        }
    }

    throw new HttpRequestException($"Could not connect to '{host}'.", last);
}
```

#### 3. SSRF block-list misses IPv6 unique-local addresses

`src/Core/DotNetCloud.Core/Security/SafeUrlFetcher.cs:312-325`

- **What this is:** `IsPrivateOrSpecialIp` decides whether a resolved address is internal.
- **Problem:** the IPv6 branch handles loopback, link-local, site-local, and IPv4-mapped addresses,
  but not **`fc00::/7` unique-local** — the IPv6 equivalent of `10/8` and `192.168/16`. On an
  IPv6-enabled internal network, `http://[fd00:...]/` is currently treated as public.
- **Fix:** add the prefix check (and multicast, which is not a valid HTTP peer).
- **If we skip it:** SSRF over IPv6 reaches hosts the IPv4 block-list was written to protect.

```csharp
if (ip.AddressFamily == AddressFamily.InterNetworkV6)
{
    if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo)
        return true;

    // fc00::/7 — unique local addresses.
    if ((bytes[0] & 0xFE) == 0xFC)
        return true;

    if (ip.IsIPv4MappedToIPv6)
        return IsPrivateOrSpecialIp(ip.MapToIPv4());
}
```

### Should fix

#### 4. Search page ignores URL-only changes to `module` and `page`

`src/UI/DotNetCloud.UI.Web/Components/Pages/SearchResults.razor.cs:60-80`

- **What this is:** `?q=` drives the search; `?module=` and `?page=` are also part of the URL.
- **Problem:** `OnParametersSetAsync` now returns early when the query text is unchanged:

  ```csharp
  if (string.Equals(_query, _lastQuery, StringComparison.Ordinal) && _hasSearched)
      return;
  ```

  So after paging to page 2, pressing **Back** sets `_page = 1` from the URL but keeps page-2
  results on screen. The same happens when the shell opens `/search?q=x&module=notes` while `q` is
  already `x`: the chip and results disagree with the address bar.

- **Fix:** deduplicate on the whole request, not on the query alone.
- **If we skip it:** the back button and deep links show results that do not match the URL — and the
  next "Next page" click re-requests a page the user has already seen.
- **Test:** add a bUnit/component test that changes only `PageParam` and asserts a new request.

```csharp
private string? _lastRequestKey;

protected override async Task OnParametersSetAsync()
{
    _query = QueryParam ?? string.Empty;
    _moduleFilter = ModuleParam;
    _page = PageParam ?? 1;

    if (string.IsNullOrWhiteSpace(_query)) { /* existing reset */ return; }

    var key = RequestKey();
    if (string.Equals(key, _lastRequestKey, StringComparison.Ordinal) && _hasSearched)
        return;

    await ExecuteSearch();
}

private string RequestKey() => $"{_query}\u001f{_moduleFilter}\u001f{_page}";

private async Task ExecuteSearch()
{
    if (string.IsNullOrWhiteSpace(_query)) return;
    _lastRequestKey = RequestKey();
    // ... unchanged
}
```

#### 5. New Bookmarks and Email search deep links go nowhere

`src/UI/DotNetCloud.UI.Shared/Services/SearchResultNavigationHelper.cs:76-77`

- **What this is:** clicking a bookmark or email search hit.
- **Problem:** the helper now emits `?bookmarkId=` and `?messageId=`, but no page reads those names.
  `Bookmarks.razor.cs` reads no query parameter at all, and `Email.razor.cs` only declares
  `threadId` / `gmail` / `reason` (`Email.razor.cs:19-27`). The user lands on the module home page
  and the hit is not opened — a silently broken feature.
- **Fix:** either remove the two arms (fall back to the title search, as before) until the target
  pages accept a parameter, or teach the pages to open the item. The smallest correct change is to
  delete the two lines.
- **If we skip it:** search looks broken for two modules, and the added code is untested (the
  navigation-helper test does not cover these arms or the new `EscapeDataString`).

#### 6. The public-share POST download path has no test

`src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/PublicShareController.cs:74-76`

- **What this is:** the UI switched from `<a href="...?password=...">` to a form POST; the server
  gained `DownloadWithPasswordAsync` taking `[FromForm] string? password`.
- **Problem:** every test in `tests/.../Controllers/PublicShareControllerTests.cs` calls
  `DownloadAsync(Token, password: null)` (the GET). Nothing covers the POST binding, the
  password-in-body contract, or the new `StartsNewTransfer` / continuation-cookie logic — the exact
  logic that decides whether a one-download link can be replayed with `Range: bytes=1-`.
- **Fix:** add controller tests for the POST (correct password returns the file; wrong password
  returns 404; second request with `Range: bytes=1-` and no transfer cookie counts again).
- **If we skip it:** a binding or route regression breaks downloads for every password-protected
  link with a green test suite.

#### 7. MFA-disable dialog can be dismissed while the request is in flight

`src/UI/DotNetCloud.UI.Web.Client/Pages/Profile.razor:270` / `Profile.razor.cs:159-164`

- **What this is:** the new code-entry dialog for disabling TOTP.
- **Problem:** the Cancel button is disabled by `_mfaBusy`, but the overlay click handler
  (`@onclick="CancelDisableMfa"`) and the header close button are not. Cancelling while the request
  runs nulls `_mfaStatus`-adjacent state and then the success path navigates away anyway, so the user
  sees the dialog close, then a forced sign-out.
- **Fix:** guard the method —

  ```csharp
  private void CancelDisableMfa()
  {
      if (_mfaBusy) return;
      _showMfaDisable = false;
      _mfaDisableCode = string.Empty;
      _mfaDisableError = null;
  }
  ```

- **If we skip it:** confusing state flicker on a slow connection; no data loss.

### Nice to have

#### 8. UTC is still shown as local in the share-dialog tooltip

`src/UI/DotNetCloud.UI.Shared/Components/Dialogs/DncShareDialog.razor:269`

`share.ExpiresAt` is `DateTime?` UTC (`DncShareDialogModels.cs:52`). The change removed
`.ToLocalTime()`, so the tooltip now prints raw UTC. Use `TimeProvider.FormatDateTimeUtc(share.ExpiresAt.Value)`
— the same fix as issue #1. (`PublicShare.razor.cs:78` has the same pattern: raw UTC formatted as
`"MMMM d, yyyy"`, one day off for users behind UTC.)

#### 9. Dead code left on the Profile page

`Profile.razor:298` and `Profile.razor.cs:50` — `_confirmDialog` and `<ConfirmDialog @ref=... />` had
exactly one user, the confirm flow this branch replaced. Delete both (verified: no other reference).

#### 10. Icon rule violation in new markup

`Profile.razor:274` — `<button ...>X</button>` should be `<MaterialIcon Icon="close" />` per the
repo's mandatory icon rule. (The sibling dialog already had the same violation; fix both while here.)

#### 11. `CancellationTokenSource` never disposed on the search page

`SearchResults.razor.cs:55,85` — each keystroke creates a `CancellationTokenSource` and only the
latest is ever cancelled; the previous ones live until GC. Implement `IDisposable` and
`_debounceCts?.Dispose()` there.

#### 12. First search runs twice per page load

`SearchResults.OnParametersSetAsync` performs the search during prerender, then the interactive
circuit creates a new instance and searches again — two identical queries per page view. Consider
`sealed`/`prerender: false` for this page or a `[PersistentState]`-style carry-over.

#### 13. A third copy of the file-size formatter with different output

`PublicShare.razor.cs:112-118` still formats sizes itself and prints GB with one decimal, while every
other Files surface now prints two (`FileSizeFormatter`). Move one formatter to `UI.Shared` (make it
public) and use it here.

#### 14. `WorkItemListView.SanitizeFileName` claims parity it does not have

`src/Modules/Tracks/DotNetCloud.Modules.Tracks.Web/UI/WorkItemListView.razor.cs:398-412` — the
comment says "Keep the logic identical to" `FileNameSanitizer`, but the copy omits the `..`
replacement. Either match it or delete the comment; better, expose the SDK helper and call it.

#### 15. `AdminSettingsCache.Current()` blocks a thread-pool thread

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/AdminSettingsCache.cs:80-94` — a
`GetAwaiter().GetResult()` bounded by a timeout. The comment names the limit, so this is a decision,
not a defect — but on a DB outage every caller that hits an expired window blocks for the full
timeout. Keep the timeout short (≤2s) and consider a single in-flight refresh that the others await
rather than each blocking on the gate.

---

## 4. Review areas you asked about

### Correctness and logic

Good: public-share download counting now requires proof of continuation; `LocalReturnUrl` rejects
`//`, `/\`, and absolute URLs and has tests; `FileNameSanitizer` removes `..` and path components;
Subsonic plaintext/token comparison uses `CryptographicOperations.FixedTimeEquals`.

Open: issues #1, #4, #5, #7, #8 above.

### Async / await and thread safety

- No new `async void`, `.Result`, or unbounded sync-over-async in production code. The two blocking
  calls added (`FUSE` file operations, `AdminSettingsCache.Current`) are at API boundaries that
  cannot await and are documented.
- `ProcessSupervisor` moved the health probe off the supervisor loop behind an in-flight set
  (`TryAdd`/`TryRemove`) — correct, and it fixes a real head-of-line blocking bug.
- `Organizations` debounce runs under `InvokeAsync` and discards stale responses by comparing the
  search term — correct; `Dispose` stops the timer.
- `NotificationBell` now survives 5xx/restart without taking the circuit down.
- `SearchResults` still leaves `CancellationTokenSource` instances to GC (#11).

### Dependency injection

- `BrowserTimeProvider`, `ToastService` and `DotNetCloudApiClient` are all registered **scoped**
  (`UI.Web.Client/Program.cs:17-23`) — correct for per-circuit, per-user state; the browser time zone
  is therefore not shared across users.
- The Files settings cache correctly keeps the DI baseline (`Func<T>`) separate from the loaded row,
  and does not cache a failed read — the right call.
- New middleware resolves `IMemoryCache`/`IAntiforgery`/`IMfaService` from the request scope
  (`AuthSessionController`, `MfaSetupRequiredMiddleware`) rather than capturing them — correct.

### State management and component lifecycle

- `NotificationBell` and `Organizations` now dispose their timers; the polling loop is cancelled and
  awaited on dispose — good.
- `SearchResults` gained a lifecycle hook change (`OnInitializedAsync` → `OnParametersSetAsync`) that
  correctly handles same-route query changes, but over-deduplicates (#4).
- `AboutPage.ToggleSidebar` is now `async Task` and awaits JS interop, so the `JSException` /
  `InvalidOperationException` catches actually fire (previously unobserved) — correct, at the cost of
  rendering the collapsed state only after interop returns.

### Rendering efficiency

- No new per-render allocations of note. `_debounceCts` and repeated `StateHasChanged` are bounded.
- The duplicate first search (#12) is the only real waste: two database/search round-trips per
  page view.

### Security

**Fixed by this branch (verified):**

| Area                  | Change                                                                                                                                     |
| --------------------- | ------------------------------------------------------------------------------------------------------------------------------------------ |
| MFA disable           | Requires authenticator code, recovery code, or password (`MfaController.cs:145-180`); all sessions revoked afterwards                      |
| Password change       | Claim-based enforcement; `/api/` and `/connect/` return **403 JSON** instead of being exempt (`PasswordChangeRequiredMiddleware.cs:43-90`) |
| MFA enrollment        | Unenrolled sessions get **403** on `/api/` and `/connect/` (`MfaSetupRequiredMiddleware.cs:89-110`)                                        |
| Open redirect         | One hardened `LocalReturnUrl` used by login, password change, MFA, and notification clicks; rejects `\`                                    |
| Public share password | Moved from query string to POST body (`PublicShare.razor:64-74`)                                                                           |
| Sensitive logging     | Password-reset paths no longer log the identifier/username (`AuthController.cs:279-305`)                                                   |
| Module isolation      | Child env replaced with an allow-list; DB connection string and core dirs no longer inherited (`ModuleChildEnvironment.cs`)                |
| SSRF                  | Scheme/DNS/redirect/size checks centralised in `SafeUrlFetcher` (but see #2, #3)                                                           |
| Log forging           | Per-module `SanitizeForLog` copies now call `Core.LogSanitizer`                                                                            |

**Residual risks:** the SSRF gaps (#2, #3). Note also that `LocalReturnUrl` guarantees _same origin_,
not _same app_: a compromised module can emit a notification `ActionUrl` of `/api/v1/...` and cause a
GET against it when the user clicks. Harmless today (the API is GET-safe for those paths), but worth
restricting to `/apps/`, `/modules/`, `/settings/`, `/profile` if you want defence in depth.

**API surface change:** `POST /api/v1/core/auth/refresh` was removed. All in-repo clients use
OpenIddict `connect/token`, so nothing here breaks — but any third-party client using the old
endpoint will get a 404. Mention it in release notes.

### Maintainability / best practices

- De-duplication in this branch is good (`FileSizeFormatter`, `LocalReturnUrl`, `LogSanitizer`,
  `FileNameSanitizer`); two copies were left behind (#13, #14).
- Code-behind/CSS separation is respected in all new markup; the only convention miss is the literal
  `X` icon (#10).
- Comments explaining _why_ (DNS rebinding, continuation cookies, cache eviction) are genuinely
  useful — the two places where a comment overstates the code (#2, #14) are the exception.

---

## 5. Top risks (short)

1. **Scheduled broadcast times are wrong for every non-UTC administrator** (#1). Visible, silent, easy fix.
2. **The SSRF fetcher is not rebinding-proof and misses IPv6 internal ranges** (#2, #3). This is the
   one that matters if any user can post a URL.
3. **The search page can display results that contradict the URL** (#4) and **two of its deep links
   do nothing** (#5). Users will report both as "search is broken".
4. **The new password-in-body download contract is untested** (#6); a regression there breaks every
   password-protected share link.
5. **Residual: the Files settings cache blocks a thread-pool thread during a DB outage** (#15). Bounded,
   but it is the remaining load-sensitive path.

## 6. Verdict

**Fix 1, 2 and 3 before shipping.** Fix 4–6 in the same PR if cheap. The rest can follow.

**Lean:** about **−20 lines** possible (dead `ConfirmDialog`, two dead deep-link arms, the duplicated
size formatter, the disposable CTS) with no behaviour loss.

**Not checked:** per-module business logic in the larger Files/WOPI/client-sync diffs, EF migrations,
and live DNS/IPv6 behaviour of `SafeUrlFetcher`.

---

## 7. Resolution (2026-12-12)

All 15 findings were addressed in the working tree. Corrections to two review claims are noted.

| # | Status | Change |
| --- | --- | --- |
| 1 | Fixed | `Broadcast.StatusLabel` uses `FormatDateTimeUtc` (`Admin/Broadcast.razor.cs`). |
| 2 | Fixed | `ValidateAndConnectAsync` connects to the validated `IPAddress` (`new IPEndPoint(address, port)`), tries each address, and never passes the hostname to the socket (`SafeUrlFetcher.cs`). |
| 3 | Fixed | IPv6 branch now blocks unique-local `fc00::/7`, multicast and Teredo in addition to link/site-local; `DataRow`s added (`fd00::1`, `fc00::1`, `ff02::1`). |
| 4 | Fixed | `OnParametersSetAsync` dedupes on `query + module + page` via `BuildRequestKey()`; back/forward and module-only URL changes now reload. |
| 5 | Fixed | Removed the dead `bookmarkId` / `messageId` arms; both modules fall back to a title search. The test that asserted the dead link was replaced with two regression tests. |
| 6 | Fixed | Added `DownloadWithPasswordAsync` tests (password reaches `ResolvePublicLinkAsync`; unresolved share → 404). **Correction:** the Range/continuation counting *was* already covered by the existing GET tests. |
| 7 | Fixed | `CancelDisableMfa` returns early while `_mfaBusy`. |
| 8 | Fixed | Share-expiry tooltip uses `FormatDateTimeUtc`. |
| 9 | Fixed | Deleted the unused `_confirmDialog` field and `<ConfirmDialog>` instance. |
| 10 | Fixed | Both dialog close buttons use `<MaterialIcon Icon="close" />`. |
| 11 | Fixed | `SearchResults` implements `IDisposable` and cancels/disposes `_debounceCts`. |
| 12 | Fixed | The search page renders with `prerender: false`, so the first search runs once. |
| 13 | Fixed | `FileSizeFormatter` is now public and `PublicShare` uses it; the local `F1`-GB copy is gone. Added `FileSizeFormatterTests`. |
| 14 | Fixed | `WorkItemListView.SanitizeFileName` now also replaces `..`, matching `FileNameSanitizer`. |
| 15 | No change needed | Both callers already pass a 2-second blocking timeout, which is the recommendation. |

**Verification run after the fixes**

- `dotnet build src/UI/DotNetCloud.UI.Web/DotNetCloud.UI.Web.csproj` — succeeded, 0 warnings.
- `dotnet build src/Modules/Tracks/DotNetCloud.Modules.Tracks.Web/...` — succeeded, 0 warnings.
- `dotnet test tests/DotNetCloud.UI.Shared.Tests` — **317 passed**.
- `dotnet test tests/DotNetCloud.Modules.Chat.Tests` — **1512 passed**.
- `dotnet test tests/DotNetCloud.Modules.Files.Tests` — **1054 passed**.

**Still open by choice:** the `LocalReturnUrl` same-origin-but-not-same-app nuance from §4 (defence in
depth only; no live side effect today).
