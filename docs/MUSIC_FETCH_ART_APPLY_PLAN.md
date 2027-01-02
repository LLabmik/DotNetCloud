# Music — "Fetch Art → Use This Art" does not show the selected art

**Reported:** 2027-01-01
**Symptom:** in the Music module, open an album, **Fetch Art**, run a search, click
**Use This Art** (or pick a result and **Use Selected**). The modal closes, but the album does
not display the artwork that was chosen.

**Status:** root cause **confirmed** — stale tracked entity in the circuit-scoped `MusicDbContext`.
**Environment:** production, release `v0.8.9` (contains the 2026-11-13 media-cache fix).

---

## 1. The flow as implemented

```
MusicPage (Blazor, rendered in the core server process)
  └─ "Fetch Art" button
       └─ EnrichAlbumAsync(albumId)
            ├─ IMetadataEnrichmentService.EnrichAlbumAsync(...)        (auto path)
            └─ ShowFetchArtModal(album)                                (manual path)
                 └─ FetchArtModal
                      ├─ SearchAsync() → EnrichmentService.SearchArtCandidatesAsync()
                      │        MusicBrainz release groups + TheAudioDB albums
                      └─ ApplySelectedAsync()
                           ├─ EnrichmentService.ApplyArtSelectionAsync(
                           │       albumId, FetchArtApplyRequest, Caller)
                           │     ├─ "MusicBrainz" → ApplyMusicBrainzArtAsync
                           │     │      release group → releases → CAA front cover
                           │     └─ "TheAudioDB"  → ApplyAudioDbArtAsync
                           │            download ThumbnailUrl (or re-search by id)
                           │     • CacheExternalArt → ContentAddressedStorage.Store
                           │     • CanonicalAlbum.HasCoverArt = true, CoverArtHash = hash
                           │     • SaveChanges
                           └─ OnClose.InvokeAsync({ Success = true })
                                └─ MusicPage.OnFetchArtModalClosed
                                     └─ RefreshAlbumAfterArtChangeAsync(albumId)
                                          • AlbumService.GetAlbumAsync(albumId)
                                          • replace DTO in every list + _selectedAlbum
                                          • _artRevision++      (busts ?v= on cover URLs)
```

The image itself is always the same URL shape
`/api/v1/music/albums/{albumId}/cover?v={_artRevision}`:

- the core proxies `/api/v1/music/{**}` to the **music module host** (`MapModuleApiProxies`),
- the module host's `MusicController.GetAlbumCover` calls `MusicAlbumService.GetCoverArtPathAsync`,
- that resolves `CoverArtHash` through the module host's own `ContentAddressedStorage`
  (media cache root from `MediaCachePathResolver`),
- response carries `Cache-Control: no-cache` + a content-hash `ETag`.

So there are **two processes** on the same database and (intended to be) the same media cache:
the **core** writes the image in `ApplyArtSelectionAsync`, the **module host** serves it.

Relevant past fix: `6dec5cf7 fix(media): keep album art and video posters in the persistent media
cache` — resolved the cache root lazily, kept `HasCoverArt`/`CoverArtHash` when the cached file is
missing, added `?v=` busting and `no-cache`/ETag on the cover endpoint.

## 2. What was verified on the running deployment (2027-01-01)

| Check                                                             | Result                                                                                        |
| ----------------------------------------------------------------- | --------------------------------------------------------------------------------------------- |
| Deployed binaries match current `HEAD` (`ffabe373`)               | ✓ yes (built minutes before the restart)                                                      |
| `music.canonical_albums` last `UpdatedAt`                         | last write **2026-11-13** — no album art row changed since the cache fix                      |
| Media cache files (`.media-cache/images/*`)                       | 3 files, all from **2026-11-13**; none newer                                                  |
| Log lines for `MetadataEnrichmentService` / "Applied … cover art" | **none** in the current + previous day logs                                                   |
| `InstalledModules` for `dotnetcloud.music`                        | `DataStoreMode = None`, `SandboxStatus = Active`, `TrustTier = Bundled`                       |
| Module data-store schema (`dnc_dotnetcloud_music_*`)              | **0 tables** — Music data actually lives in schema `music`                                    |
| Music manifest                                                    | v1, bundled, not "required" → resolves the media cache through the same fallbacks as the core |

Reading: none of these local checks show a recent apply, but the report came from **production**
(not this dev install), so they only rule out the split-cache / missing-file theories and confirm
the deployment here is current — they are not evidence about the production trace. Production was
later confirmed to persist the art and serve it correctly (a hard refresh shows it), which points
at the page's own re-read, not at the storage or the endpoint.

## 3. Root cause (confirmed)

**The apply works and the art is persisted and served. The page's re-read after the apply
returns the stale, already-tracked album row, so `HasCoverArt` is still `false` and the UI keeps
the ♫ placeholder until a hard refresh builds a new circuit.**

Mechanism:

1. The Music Blazor page runs in the **core** process. `MusicAlbumService` is **scoped** — in a
   Blazor Server circuit it lives for the whole circuit — and holds one `MusicDbContext`
   (registered `Transient`, so the service keeps that single instance for its lifetime).
2. At page load that context tracks the `CanonicalAlbum` with `HasCoverArt = false`.
3. `FetchArtModal` → `MetadataEnrichmentService` has its **own** `MusicDbContext`; it writes
   `HasCoverArt = true` + the new hash and saves. The database is correct from here on.
4. `OnFetchArtModalClosed` → `RefreshAlbumAfterArtChangeAsync` → `MusicAlbumService.GetAlbumAsync`:
   `_db.UserAlbums.Include(ua => ua.CanonicalAlbum).FirstOrDefaultAsync(...)`.
   **EF Core identity resolution returns the already-tracked `CanonicalAlbum` instance and does
   not overwrite its values with the values just read from the store**, so
   `ca.HasCoverArt` is still `false`.
5. `MapToDtoAsync` builds the DTO from that stale instance → `HasCoverArt = false` → the album
   detail / cards keep rendering the placeholder, even though `_artRevision` was bumped.
6. A hard refresh starts a new circuit with a new `MusicDbContext` → the row is read fresh →
   `HasCoverArt = true` → the new cover shows.

Probe (temporary test, run 2027-01-01 and then removed): seed a `CanonicalAlbum`, read it with
context **A** (tracks `HasCoverArt = false`), update it with context **B** and `SaveChangesAsync`,
then re-read with context **A** — `HasCoverArt` is still `false`. The same query on a fresh
context returns `true`. The probe ran on the EF InMemory provider; production is PostgreSQL
(Npgsql). Identity resolution happens in EF's query pipeline, not in the provider, so the
behaviour is the same on both.

Why the earlier fix did not cover this: commit `6dec5cf7` fixed the _cache path_ split and the
_browser cache_ (`?v=` revision, `no-cache` + ETag), and pointed the modal close at the right
album id. It never made the post-apply read bypass the EF Core change tracker.

## 4. Fix plan

### Step 1 — Make the reads in `MusicAlbumService` untracked

The row is tracked by the page-load list read (`ListAlbumsAsync` / `GetRecentAlbumsAsync`) and
stays tracked for the whole circuit, so **every** read that returns an album DTO hands the stale
instance back — not just the one in the apply trace. `SwitchSection` → `LoadCurrentSectionAsync`
(`MusicPage.razor.cs:503-560`) reloads the album lists in the same circuit, so fixing only
`GetAlbumAsync` would make the art reappear and then vanish again on the next tab click.

- ✓ Add `AsNoTracking()` to every album read query that only builds a DTO:
  `GetAlbumAsync`, `ListAlbumsAsync`, `GetRecentAlbumsAsync`, `ListAlbumsByArtistAsync`,
  `GetStarredAlbumsAsync` (all of them are the same `_db.UserAlbums` +
  `Include(ua => ua.CanonicalAlbum)` shape).
- ✓ Also the two reads inside `MapToDtoAsync` (primary artist, primary genre) — they only build
  the DTO and had the same stale-tracked-entity trap.
- ☐ Leave alone: `DeleteAlbumAsync` and `GetCoverArtPathAsync` (they mutate and save — must stay
  tracked); `ListAlbumAlphabetAsync` / `GetCountAsync` (column projections, cannot be stale);
  `SearchAsync` (only called from the module host, which has a per-request context).

### Step 2 — Regression tests

- ✓ `MusicAlbumServiceTests`: load the album through `ListAlbumsAsync` with context **A** (so
  the row is tracked the way page load tracks it), update `HasCoverArt` + `CoverArtHash` with
  context **B** and save, then assert both `GetAlbumAsync` and `ListAlbumsAsync` through **A**
  return `HasCoverArt = true`. This fails on today's code and passes with `AsNoTracking()`
  (mutation-check by removing one of the calls).
- ✓ Run `tests/DotNetCloud.Modules.Music.Tests` and `dotnet build DotNetCloud.CI.slnf`.

### Step 3 — Verification and docs

- ☐ Reproduce on the running deployment: Fetch Art → search → **Use This Art** must show the
  new cover without a hard refresh, and it must still show after switching to **Albums** /
  **Library** (the list reload path).
- ✓ Update `docs/IMPLEMENTATION_CHECKLIST.md` (✓/☐) and `docs/MASTER_PROJECT_PLAN.md`
  (Quick Status Summary + step Status/Deliverables/Notes) with targeted edits.

## 5. Follow-ups (not part of this fix)

- ☐ **Play bar art latch.** `GlobalMusicPlaybar` latches `_albumArtFailedForAlbumId` per album id
  and uses the bare cover URL (no `?v=`), so a play bar that saw a 404 before the art was applied
  keeps showing its placeholder until a page reload. Re-request on art change and clear the
  latch. Separate file, separate change; check whether it is still visible after Step 1.
- ☐ **Systemic cause.** The core registers the Music services per Blazor circuit, so each one
  keeps its `MusicDbContext` (and its change tracker) alive for the whole circuit — any read
  after another context writes can go stale, not only album art. Moving `AddMusicUiServices` to
  a context factory with short-lived contexts removes the whole class of bug, but that is a
  larger change than this fix.

## 6. Reporter answers (2027-01-01)

- ✓ Environment: **production**, release `v0.8.9`.
- ✓ After **Use This Art**: modal closes with the "Cover art applied!" toast, album still shows
  the ♫ placeholder.
- ✓ A **hard refresh** shows the newly selected art.
- ✓ Happens for every album tried.
