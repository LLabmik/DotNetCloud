# Changelog

All notable changes to the Photos module are documented here.

## 2.1.1

Packaging only; the module behaves the same. The two-RID `.dncpkg` drops from 115.6 MB to 44.6 MB.

- **No pre-compressed copies.** The Blazor WebAssembly bundle no longer carries the `.br`/`.gz`
  variants of every `_framework` file. The host serves `wwwroot` with `UseStaticFiles`, which asks
  for the originals, so the copies were never requested — and the host re-compressed everything it
  published.
- **No server-only dependencies in a browser build.** The module SDK no longer declares EF Core and
  its providers, ASP.NET Identity, OpenIddict, BouncyCastle and the PKCS package as package
  dependencies: a NuGet dependency group is per target framework, so a WebAssembly consumer restored
  them too. The host and data projects reference what they need themselves.

## 2.1.0

Library Settings returns to the module UI after the WebAssembly conversion.

- **Library Settings page.** The sidebar's Tools section gains **Library Settings** again: the user's
  scan sources, a folder picker (owned folders plus admin shared folders under `_DotNetCloud`),
  add/remove with an orphan-count confirmation, Save Sources, Scan Now with live progress and Stop
  Scan, and Reset Collection.
- **Nothing moves out of the core.** Sources are still the per-user `media-library` settings and the
  scan is still the core's media importer; the module reaches both through the new
  `IMediaLibrary` capability (`Get`/`SetMediaLibrarySources`, folder browsing, scan start/status/
  cancel, count/prune). The Photos host never talks to the Files module or the core's stores.
- **Manifest.** Requests `IMediaLibrary` (restricted; also needs the user's existing `files:read`
  consent), requires DotNetCloud **0.7.5** or later, and bumps to `2.1.0`.

## 2.0.0

Track C: the module leaves the core and runs as a sandboxed host with its own UI and widget.

- **Data plane.** `PhotosDbContext` and both provider migration sets are schema-neutral (no
  `HasDefaultSchema`, no `EnsureSchema`, no schema-qualified DDL) with their original migration ids
  preserved, and the host self-migrates into the schema the core provisions (`dataStore:
  "isolated"`). `PhotosDbInitializer` baselines an adopted core-managed schema instead of replaying
  `InitialCreate`.
- **Media path rebuilt.** The host no longer references the Files data layer or reads the shared
  storage root. Originals are read through the core's module API (`IFileDirectory`, consent
  `files:read`) on the acting user's behalf; thumbnails are generated lazily on first view because a
  background thread has no user to assert. Only the owner can generate; a shared photo keeps the
  owner's cached previews, and the original answers 404 for anyone else.
- **Erasure.** `PhotosUserErasureHandler` deletes the account's photos, albums, album links,
  metadata, tags, edit records and shares in both directions, idempotently, and never logs the
  account id.
- **Indexing.** The `FileUploadedEvent` subscription is gone (a sandboxed module cannot see another
  module's events). The core's media import calls `IndexPhoto` / `GetIndexedFileNodeIds` /
  `RemoveDeletedPhotos` with a core-signed assertion instead.
- **Module-hosted UI.** `wwwroot/index.html` + `assets/photos-ui.js` (paged library, favourites,
  timeline, search, albums, viewer with non-destructive rotate/flip + save, download,
  remove-from-library, shared-with-me, in-frame help) and `wwwroot/widget/` for the Home-page card.
  The shell's query string is forwarded into the frame, so `?photoId=` / `?album=` open one item.
- **Shared with me.** New `GetSharedWithMe` RPC keeps the Files "Shared with me → Photos" entries
  working now that the core cannot read the module's tables.
- **Decoupled.** No `Core.Server`, `UI.Web` or CLI reference remains; the in-core page, help page,
  layout script and the widget project are gone, and the library is a plain class library.
- **Notifications.** Album-share notifications now fan out to team members from the module itself and
  deep-link into the framed app; the core's duplicate producer for this event is removed.
