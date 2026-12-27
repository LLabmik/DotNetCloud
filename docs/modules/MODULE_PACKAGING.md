# `.dncpkg` module packaging

> **Status:** implemented 2026-11-07 (phase B1); packer folded into the CLI 2026-11-26 ┬╖ **Tool:**
> `dotnetcloud module pack` in `src/CLI/DotNetCloud.CLI`; the format code is
> `src/Core/DotNetCloud.Core.Packaging` ┬╖ **Plan:** `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`
> ┬º4.6, ┬º4.10, B1
> **Audience:** module authors, store operators, and anyone implementing the installer (B3)

A `.dncpkg` file is a **deterministic, signed ZIP** that contains a module manifest, its licence and
documentation, and one self-contained publish output per runtime identifier. The format is designed
so that a package can be verified _before_ a single entry is extracted, and so that two independent
builders of the same inputs produce the same bytes — and therefore the same signature.

---

## 0. Where module source lives

Modules are split by whether the platform owns them (2026-11-18):

| Group                | Module ids                                                                                                 | Source lives in                                                    |
| -------------------- | ---------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------ |
| **Required**         | `dotnetcloud.files`, `.chat`, `.contacts`, `.calendar`, `.notes`, `.about`, `.extraction`                   | This repository, `src/Modules/**` (and `src/Core/DotNetCloud.Core.Search.Extraction.Host`) |
| **Optional first-party** | `dotnetcloud.example`, `.bookmarks`, `.email`, `.ai`, `.photos`, `.tracks`                              | This repository, `src/Modules/**` (verified against the sealed contracts, below) |
| **Optional first-party (bundled)** | `dotnetcloud.music`, `.video`                                                             | This repository, `src/Modules/**`                                  |
| **Third party**      | anything else                                                                                              | The publisher's own repository                                     |

A required module shares the `core` schema, cannot be disabled or uninstalled, and cannot be replaced
by a store package, so it is **never published to the store** — `validate`/`build` in
`DotNetCloud-ModuleStore` reject a package whose manifest id is in `RequiredModules`.

The optional and third-party modules reference the platform's contract assemblies as **packages**,
not project references — including the optional modules that live in this repository. That is what
keeps co-location from eroding the public contract, and it is how a third party consumes exactly the
same surface:

```powershell
# from a DotNetCloud checkout — writes the single contract package, DotNetCloud.Modules.Sdk, into
# .sdk-feed/ (the default; -Output overrides it). It carries DotNetCloud.Core, .Core.Data,
# .Core.Grpc, .Core.Packaging, .Modules.Sdk, .Modules.Sdk.Web and .UI.Shared as one package with
# two payloads: browser-safe assemblies under lib/net10.0/ and server-only assemblies under
# sdk/host/, which the package's buildTransitive props reference for every consumer that is not a
# browser build.
./scripts/pack-module-sdk.ps1
```

The package is published to **nuget.org** (anonymous restore, no token) and mirrored to **GitHub
Packages** (`https://nuget.pkg.github.com/LLabmik/index.json`, which needs a GitHub token with
`read:packages` because an anonymous restore returns `401`) from `release.yml` after the platform and
optional-module tests pass. nuget.org publishing uses Trusted Publishing: `NuGet/login` exchanges the
job's GitHub OIDC token for a short-lived API key, so no long-lived NuGet key is stored (the account
name is the `NUGET_USER` secret); GitHub Packages uses the workflow's `GITHUB_TOKEN`
(`packages: write`). The same workflow creates the matching `sdk-v<version>` tag from the same
commit, so the contract cannot drift from the platform, and the release tarball also carries the
package in `<tarball>/sdk-feed/` for offline and version-locked builds.
`scripts/sync-sdk-feed.ps1 -Version <version>` copies the pinned package into a local folder from
GitHub Packages (set `GITHUB_TOKEN`), an installed platform, or a local path.

The local `.sdk-feed` is only for building this repository's optional modules against the in-tree
contract; `DotNetCloud.CI.slnf` (the ordinary build) never needs it, while
`DotNetCloud.Modules.slnf` (the optional modules and their tests) does. The version is this
repository's version, pinned as `DotNetCloudSdkVersion` in `Directory.Packages.props`. Pin **0.7.6 or
later** when a module uses `ITeamDirectory` or the file `DeleteFileAsync`/`CreateFolderAsync` calls;
prefer 0.8.0+ for the 10.0.16 dependency security fixes.

A module — server project or browser project — references `DotNetCloud.Modules.Sdk` and nothing
else. A module's browser-side project must keep the server payload out; Blazor WebAssembly projects
are detected automatically, and a browser-consumed class library opts out explicitly:

```xml
<PropertyGroup>
  <DotNetCloudSdkBrowserOnly>true</DotNetCloudSdkBrowserOnly>
</PropertyGroup>
```

The **packer** is a verb of the platform CLI:

- `DotNetCloud.Core.Packaging` holds the format, archive hardening, Ed25519 signature and
  verification pipeline — no EF, no ASP.NET — and `DotNetCloud.Core` holds
  `ModuleManifestLoader`/`ModuleCompatibility`, so the packer validates and writes a package with
  exactly the code the server installs with.
- `src/CLI/DotNetCloud.CLI/Commands/Module*Command.cs` wraps those libraries as
  `dotnetcloud module pack|inspect|keygen|feed`, next to `module verify`, which it extends with the
  packer's `--signature`, `--key`, `--key-file` and `--allow-unverified` options. There is no
  separate tool to install and no second distribution channel.

Cross-module **event contracts** live in `DotNetCloud.Core.Events` (`ChatEvents.cs`,
`FileDeletedEvent.cs`, `TracksEvents.cs`, …) for the same reason: a module that reacts to another
module's event must never reference that module's assembly.

---

## 1. File name and layout

```
<id>-<version>.dncpkg
├── manifest.json        (v2 for non-required modules; v1 accepted for bundled modules until Track C)
├── LICENSE              required
├── README.md            required
├── CHANGELOG.md         required
├── icon.png             optional
└── files/
    ├── linux-x64/       self-contained:false publish output
    └── win-x64/         (one directory per RID)
```

- The file name **is** part of the identity: `<id>` and `<version>` must match the manifest. Module
  ids may contain hyphens, so the parser splits on the **last** hyphen whose suffix is a version —
  `org.example.receipt-scanner-1.2.3.dncpkg` yields `org.example.receipt-scanner` + `1.2.3`.
- `signature.json` **is not** inside the archive. A file cannot sign its own bytes (finding F8); the
  signature is detached as `<package>.sig` — see §3.
- Directories are implicit; the packer never writes directory entries.

### 1.1 Package size: what not to ship

`files/<rid>/` is the host's publish output, and for a module with a framed Blazor WebAssembly UI
most of the bytes are that UI. Two things inflate it by two to three times and neither is needed at
runtime:

- **Pre-compressed static assets.** Blazor writes `.br` and `.gz` next to every `_framework` file.
  The module host serves `wwwroot` with `UseStaticFiles` and no compression provider, so those
  copies are never requested. Turn them off in **both** projects — the host is the root
  static-web-asset project and re-compresses everything it publishes, including the referenced UI:

  ```xml
  <PropertyGroup>
    <EnableDefaultCompressionFormats>false</EnableDefaultCompressionFormats>
  </PropertyGroup>
  ```

  `BlazorEnableCompression` was the switch before .NET 10 and no longer exists — setting it does
  nothing. `DisableBuildCompression` gates only the build-time pass, not the publish one.

- **The platform's server dependencies in a browser build.** `DotNetCloud.Modules.Sdk` does not
  declare EF Core, its SQL Server and PostgreSQL providers, ASP.NET Identity, OpenIddict,
  BouncyCastle or the PKCS package as package dependencies: a NuGet dependency group is per target
  framework, so a WebAssembly consumer would restore them too — 77 extra assemblies in the bundle.
  Reference what your host needs yourself; `Grpc.AspNetCore` already brings the gRPC client the
  module API is built on.

Measured on the first-party modules after both fixes: **42–51 MB** for a two-RID package, against
60–70 MB before, and 115 MB for the Photos module, whose UI is the largest.

A Blazor Server module publishes no WebAssembly payload; an Interactive Auto module still carries
its `.Web.Client` half. The pre-compression and dependency rules above apply to any static output
the host actually publishes.

---

## 2. Determinism

The packer guarantees that the same input tree produces byte-identical output:

| Rule                        | Implementation                                                                |
| --------------------------- | ----------------------------------------------------------------------------- |
| Entry order                 | sorted with `StringComparer.Ordinal` on the entry name                        |
| Timestamps                  | every entry gets `1980-01-01T00:00:00` (ZIP has no time zone, 2 s resolution) |
| Compression                 | `CompressionLevel.Optimal` for every entry                                    |
| Directory entries           | never written                                                                 |
| Owner / permissions / xattr | never recorded                                                                |
| Ignored files               | `.DS_Store`, `Thumbs.db`, `desktop.ini` are skipped                           |

Repository tests pack the same staging directory twice and assert both the byte arrays and the
SHA-256 match, so a regression is caught immediately.

---

## 3. Signing

### 3.1 Scheme (decision, F8)

**The signature is detached and covers `SHA-256(package bytes)`.** Two independent statements must
hold for a package to be accepted:

1. `sha256` in the `.sig` file equals the SHA-256 of the package file on disk.
2. The Ed25519 signature verifies over those 32 digest bytes with a **trusted** public key.

Signing the digest instead of the whole archive keeps signing and verification streaming: a 500 MB
package is never loaded into memory. The security is unchanged — an attacker who rewrites the digest
must also forge an Ed25519 signature over the new digest.

Rejected by design:

- `algorithm` other than `ed25519` — the **key id** selects the algorithm, the field is informational
  and any other value fails.
- a `.sig` naming a different package file (prevents moving a signature between packages).
- a key id the verifier does not trust — unknown keys are never "accepted on faith".

### 3.2 Signature file

```json
{
  "schemaVersion": 1,
  "keyId": "store-2027",
  "algorithm": "ed25519",
  "file": "org.example.receipt-scanner-1.2.3.dncpkg",
  "sha256": "9f2c…",
  "signature": "base64 of 64 bytes"
}
```

### 3.3 Key formats and generation

| Item        | Format                                                              |
| ----------- | ------------------------------------------------------------------- |
| Private key | base64 of the raw **32-byte Ed25519 seed** (written `0600` on Unix) |
| Public key  | base64 of the raw **32-byte Ed25519 public key**                    |
| Key file    | JSON `{ "keyId", "publicKey", "privateKey" }` produced by `keygen`  |

```bash
dotnetcloud module keygen --key-id store-2027 --output keys/store-2027.key.json
```

The public key is what a verifier pins; the private key never leaves the signing environment. Key
management — generation, secret storage, offline backup, rotation with an overlap window and
current+previous pinning — is specified in the store repository's `docs/KEY_MANAGEMENT.md`, and the
verifier accepts an arbitrary set of trusted key ids (see `MODULE_STORE.md` §3).

### 3.4 Why BouncyCastle

.NET 10 has **no** `System.Security.Cryptography.Ed25519` surface, and a libsodium binding would add
a native asset to a cross-platform build tool. `BouncyCastle.Cryptography` is pinned in
`Directory.Packages.props` and is pure managed. Replacing it later is a one-file change
(`Ed25519Signature.cs`); the key and signature formats above are specified independently of it.

---

## 4. Verification pipeline

`verify` (and the installer in B3) runs the checks in this order. A valid signature over an unsafe
archive is still rejected.

| #   | Check                                                         | Failure code                             |
| --- | ------------------------------------------------------------- | ---------------------------------------- |
| 1   | package exists, size ≤ 512 MiB                                | `PACKAGE_NOT_FOUND`, `PACKAGE_TOO_LARGE` |
| 2   | file name is `<id>-<version>.dncpkg`                          | `PACKAGE_FILENAME_INVALID`               |
| 3   | archive opens, structure passes §5                            | `PACKAGE_INVALID_ZIP`, `ARCHIVE_*`       |
| 4   | `manifest.json`, `LICENSE`, `README.md`, `CHANGELOG.md` exist | `PACKAGE_ENTRY_MISSING`                  |
| 5   | at least one `files/<rid>/` binary exists                     | `PACKAGE_ENTRY_MISSING`                  |
| 6   | manifest validates with the **core's own loader**             | `MANIFEST_INVALID`                       |
| 7   | `manifest.id` / `manifest.version` match the file name        | `MANIFEST_MISMATCH`                      |
| 8   | `minCoreVersion` parses and this core satisfies it            | `MANIFEST_INCOMPATIBLE_CORE`             |
| 9   | signature present (unless `--allow-unverified`)               | `SIGNATURE_MISSING`                      |
| 10  | signature is well-formed, `ed25519`, names this file          | `SIGNATURE_INVALID`                      |
| 11  | hash matches the signature's `sha256`                         | `SIGNATURE_HASH_MISMATCH`                |
| 12  | key id is trusted                                             | `SIGNATURE_UNTRUSTED_KEY`                |
| 13  | Ed25519 signature verifies over the digest                    | `SIGNATURE_INVALID`                      |

Step 6 deliberately reuses `ModuleManifestLoader` (the loader the supervisor uses) rather than a
second implementation, so packaging cannot drift from runtime validation. A v1 manifest is accepted
with the non-fatal warning `MANIFEST_LEGACY_V1` — bundled first-party modules keep v1 until Track C
migrates them, while every non-required module must ship v2 at store launch.

---

## 5. Archive hardening (F13)

Signature verification proves _who_ built an archive, not that it is safe to expand. These checks run
before extraction, and extraction re-checks every resolved path against the destination root.

| Limit              | Value     | Rationale                       |
| ------------------ | --------- | ------------------------------- |
| entries            | 20 000    | bounded metadata cost           |
| package size       | 512 MiB   | bounded download                |
| uncompressed total | 2 GiB     | bounded disk use                |
| single entry       | 512 MiB   | bounded single-file expansion   |
| compression ratio  | 200:1     | zip bomb (entries ≥ 1 MiB only) |
| path length        | 200 chars | Windows `MAX_PATH` headroom     |
| path segments      | 16        | bounded depth                   |
| manifest size      | 256 KiB   | bounded parse                   |

Rejected entry names — zip-slip and its cousins:

| Shape                                          | Code                            |
| ---------------------------------------------- | ------------------------------- |
| absolute (`/etc/passwd`), drive letter (`C:`)  | `ARCHIVE_ABSOLUTE_PATH`         |
| `..` segment                                   | `ARCHIVE_PATH_TRAVERSAL`        |
| backslash separator                            | `ARCHIVE_INVALID_NAME`          |
| empty or `.` segment                           | `ARCHIVE_INVALID_NAME`          |
| control characters                             | `ARCHIVE_INVALID_NAME`          |
| trailing dot or space (Windows strips them)    | `ARCHIVE_ALTERNATE_DATA_STREAM` |
| `:` alternate data stream                      | `ARCHIVE_ALTERNATE_DATA_STREAM` |
| reserved device name (`CON`, `NUL`, `COM1`…)   | `ARCHIVE_RESERVED_NAME`         |
| same name twice                                | `ARCHIVE_DUPLICATE_ENTRY`       |
| case-only collision                            | `ARCHIVE_CASE_COLLISION`        |
| symbolic link (unix `S_IFLNK` / reparse point) | `ARCHIVE_SYMLINK`               |

`ModulePackageVerifier.ExtractAsync` resolves `Path.GetFullPath(Path.Combine(root, name))` and
requires the relative path to stay inside the root (no rooted path, no `..` first segment, not the
root itself) before writing.

**Not covered here:** the download path (remote index fetch, SSRF allow-list for index-provided
URLs, `https:`-only, redirect re-checks) and index anti-replay. Those belong to the deferred store
client; the first release installs only from a local file or a local feed directory, so no URL is
involved. See [`MODULE_STORE.md`](MODULE_STORE.md).

---

## 6. Local feed

A local feed is a directory with the package files next to an `index.json`:

```json
{
  "schemaVersion": 1,
  "generatedAtUtc": "2026-11-07T22:13:40Z",
  "packages": [
    {
      "id": "dotnetcloud.example",
      "name": "Example",
      "version": "1.0.0",
      "file": "dotnetcloud.example-1.0.0.dncpkg",
      "size": 21138267,
      "sha256": "12759d5c…",
      "capabilities": [
        "INotificationService",
        "IStorageProvider",
        "IAuditLogger"
      ],
      "userConsentScopes": [],
      "keyId": "dev-local",
      "signature": "base64…"
    }
  ]
}
```

Rules enforced when reading a feed:

- entries are sorted by id then version when written;
- a feed entry's `file` may not resolve outside the feed directory (a feed is data, not authority);
- verification prefers the sibling `<package>.sig` and falls back to the `keyId` + `signature`
  recorded in the index, so a single-file distribution still verifies;
- the package is copied into the feed directory if it came from elsewhere — a feed never records an
  external path.

This format is a trimmed version of the store index (§4.9 of the plan), so the installer's
verification path does not change when the remote index arrives.

---

## 7. Tool reference

```
dotnetcloud module pack    --input <dir> | --project <csproj> --rid <rid> [--rid …]
                           [--configuration Release] [--manifest <path>] [--output <file>]
                           [--sign-key <key.json>] [--feed <dir>] [--no-build]
dotnetcloud module verify  <package> [--signature <file>] [--key id=base64]… [--key-file <path>]…
                           [--allow-unverified]
dotnetcloud module inspect <package> [--signature <file>]
dotnetcloud module keygen  --key-id <id> [--output <file>]
dotnetcloud module feed    list   --feed <dir>
dotnetcloud module feed    verify --feed <dir> --id <id> --version <ver> [--key …] [--allow-unverified]
```

Exit codes: `0` success, `1` verification or usage failure. `pack` always verifies its own output
before reporting success — a package that would be refused at install time is never published.

`pack --project` runs `dotnet publish -c <configuration> -r <rid> --self-contained false -o
<staging>/files/<rid>` for each `--rid`, copies `manifest.json` from `<projectDir>` or
`<projectDir>/..`, and copies `LICENSE`/`README.md`/`CHANGELOG.md`/`icon.png` from the manifest's
directory when present.

---

## 8. Authoring checklist

- ☐ `manifest.json` with `manifestVersion: 2` for a non-required module (see §4.7 of the plan).
- ☐ `LICENSE`, `README.md`, `CHANGELOG.md` next to the manifest.
- ☐ A host project that publishes per RID (`dotnet publish -r <rid>`).
- ☐ `minCoreVersion` set to the oldest core you support (`0.7.0` today).
- ☐ With a framed UI: `EnableDefaultCompressionFormats=false` in the host **and** the browser project,
  and let the host declare its own server dependencies (see §1.1).
- ☐ `dotnetcloud module pack --project … --rid linux-x64 --rid win-x64 --sign-key …`
- ☐ `dotnetcloud module verify <package> --key <your-key-id>=<public-key>` passes.
- ☐ `dotnetcloud module inspect <package>` shows exactly the entries you expect.

---

## 9. CI fixture

`.github/workflows/build-test.yml` (`module-package` job) packs the Example module, signs it with an
ephemeral key, verifies it, inspects it, and uploads the `.dncpkg`, its `.sig` and the local
`index.json` as the `example-module-package` artifact. That artifact is the fixture the installer
tests (B3) consume, and the job fails if determinism, archive safety or manifest validation regresses.

---

## 10. Implemented after B1 / still deferred

| Item                                              | Where | Status                                                  |
| ------------------------------------------------- | ----- | ------------------------------------------------------- |
| store index build + curated key signing           | B2    | ✓ `DotNetCloud-ModuleStore`                             |
| publisher key registry, revocation/yank           | B2/B5 | ✓ registry + `yanked.json`; trust program remains in B5 |
| installer state machine + rollback                | B3    | ✓ [`MODULE_STORE.md`](MODULE_STORE.md)                  |
| local feed + `--file` install, admin review       | B3    | ✓ CLI, admin API and `/admin/store`                     |
| remote index client, mirrors, update checks       | later | ☐ deferred (D6)                                         |
| download URL allow-list (SSRF), redirect re-check | later | ☐ deferred — no download path exists yet                |
| index anti-replay (`generatedAt` monotonic)       | later | ☐ deferred with the client                              |
| provenance attestations (SLSA)                    | B5    | ☐                                                       |
