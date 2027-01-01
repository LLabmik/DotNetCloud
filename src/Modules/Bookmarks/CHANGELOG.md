# Changelog

All notable changes to the Bookmarks module are documented here.

## 1.2.3

Fixes the Home-page widget card reporting "Unable to load bookmarks." while the module app worked.

- **No credentialed fetch in the sandboxed widget.** `widget.js` called
  `fetch(..., { credentials: "include" })`. The widget frame has an opaque origin and the core proxy
  answers `Access-Control-Allow-Origin: null` without `Access-Control-Allow-Credentials`, so the
  browser rejected the response before the widget could read its own API. The frame is
  authenticated by the bridge's `dnc-frame-ticket` header; the fetch now relies on that like the
  other module widgets.

## 1.2.2

Packaging only; the module behaves the same. The two-RID `.dncpkg` drops from 60.9 MB to 42.5 MB.

- **No pre-compressed copies.** The Blazor WebAssembly bundle no longer carries the `.br`/`.gz`
  variants of every `_framework` file. The host serves `wwwroot` with `UseStaticFiles`, which asks
  for the originals, so the copies were never requested — and the host re-compressed everything it
  published.
- **No server-only dependencies in a browser build.** The module SDK no longer declares EF Core and
  its providers, ASP.NET Identity, OpenIddict, BouncyCastle and the PKCS package as package
  dependencies: a NuGet dependency group is per target framework, so a WebAssembly consumer restored
  them too. The host and data projects reference what they need themselves.

## 1.2.0

Track C: the module leaves the core and runs as a sandboxed host with its own UI and widget.

- **Data plane.** `BookmarksDbContext` and both provider migration sets are schema-neutral, and the
  host self-migrates into the schema the core provisions (`dataStore: "isolated"`). Adoption moves
  the historical `bookmarks` schema objects into the generated schema before ownership transfer.
- **Sandboxed host.** `module.json` topology, a module-private DataProtection ring under
  `DOTNETCLOUD_MODULE_DATA_DIR`, the scoped connection string, no cookie scheme, and an exception
  filter that turns a missing assertion into 401 instead of 500.
- **Module-hosted UI.** The module serves `wwwroot/index.html` + `assets/bookmarks-ui.js` (sidebar
  with views/folders/tools, grid and list, search, detail with preview, forms, import, export,
  in-frame help) and `wwwroot/widget/` for the Home-page card.
- **Erasure.** `BookmarksUserErasureHandler` deletes the user's items, folders and previews,
  idempotently per request id.
- **Decoupled.** No `Core.Server`, `UI.Web` or CLI reference remains; the in-core pages, help
  component, Blazor components and widget project are deleted, and the library is a plain class
  library.

## 1.1.x

- Core-hosted module (Blazor page inside `Core.Server`, core-managed migrations).

## 1.0.0

- Initial release: bookmark and folder management, previews, import/export, search indexing.
