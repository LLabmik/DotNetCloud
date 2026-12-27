# DotNetCloud Module SDK

The contract a DotNetCloud module compiles against. A module is a **separate process** that the
DotNetCloud core supervises and reaches only over gRPC; this package is everything it needs to be
built, and it is the same surface first-party modules use, so a third-party module is not a
second-class citizen.

Reference one package — `DotNetCloud.Modules.Sdk` — and nothing else. It carries:

| Assembly                         | What it gives you                                                       |
| -------------------------------- | ----------------------------------------------------------------------- |
| `DotNetCloud.Core`               | capability tiers, manifest v2 model and loader, event contracts, DTOs   |
| `DotNetCloud.Core.Grpc`          | credential/auth interceptor, generated module API clients, host binding |
| `DotNetCloud.Core.Data`          | EF Core base context, table-naming strategy, shared entities            |
| `DotNetCloud.Core.Packaging`     | `.dncpkg` writer, archive hardening, Ed25519 signature and verification  |
| `DotNetCloud.Modules.Sdk`        | module lifecycle base, gRPC and REST core API clients, test harness     |
| `DotNetCloud.Modules.Sdk.Web`    | browser-side half: framed API client, iframe bridge                     |
| `DotNetCloud.UI.Shared`          | Blazor components a module's optional Razor UI reuses                   |

## Install

The package is published to **nuget.org** — restore it anonymously, no credentials:

```bash
dotnet add package DotNetCloud.Modules.Sdk --version 0.8.0
```

It is also mirrored to **GitHub Packages** at

```
https://nuget.pkg.github.com/LLabmik/index.json
```

GitHub Packages requires a GitHub token with `read:packages` even though the package is public. An
anonymous restore returns `401 Unauthorized`. Add the source once and let NuGet store the credential:

```bash
dotnet nuget add source https://nuget.pkg.github.com/LLabmik/index.json \
  --name dotnetcloud-github \
  --username <your-github-user> \
  --password <token-with-read:packages> \
  --store-password-in-clear-text
```

`--store-password-in-clear-text` is required on some Windows/.NET combinations; without it
`dotnet nuget add source` can fail to persist the credential. The token can be a classic PAT with
`read:packages` or a fine-grained token with **Packages: Read** for the `LLabmik` owner. A NuGet.org
API key does not work here.

That command writes to your user-level `NuGet.config`. If the module repository's own `NuGet.config`
starts with `<clear />` (the template does), it hides the user-level source; in that case use the
`packageSourceCredentials` block below instead.

If you prefer to keep the credential in the repository's `NuGet.config` (do not commit it), use:

```xml
<!-- NuGet.config — GitHub Packages mirror -->
<packageSources>
  <clear />
  <add key="dotnetcloud-github" value="https://nuget.pkg.github.com/LLabmik/index.json" />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
</packageSources>

<packageSourceMapping>
  <packageSource key="dotnetcloud-github">
    <package pattern="DotNetCloud.*" />
  </packageSource>
  <packageSource key="nuget.org">
    <package pattern="*" />
  </packageSource>
</packageSourceMapping>

<packageSourceCredentials>
  <dotnetcloud-github>
    <add key="Username" value="<your-github-user>" />
    <add key="ClearTextPassword" value="<token-with-read:packages>" />
  </dotnetcloud-github>
</packageSourceCredentials>
```

Then:

```bash
dotnet add package DotNetCloud.Modules.Sdk --version 0.8.0
```

Pin the version with a central property and keep it equal to the platform version you are building
against — the core checks a module's `minCoreVersion` before it will load one:

```xml
<PropertyGroup>
  <DotNetCloudSdkVersion>0.8.0</DotNetCloudSdkVersion>
</PropertyGroup>

<ItemGroup>
  <PackageVersion Include="DotNetCloud.Modules.Sdk" Version="$(DotNetCloudSdkVersion)" />
</ItemGroup>
```

### Version pinning

`DotNetCloudSdkVersion` is the platform version, not an arbitrary SDK build:

| Contract surface                                                                                          | Minimum version |
| --------------------------------------------------------------------------------------------------------- | --------------- |
| Module host, manifest v2, capability tiers, gRPC/REST clients, settings, `InMemoryDncModuleApi`            | 0.7.0           |
| `ITeamDirectory` (`GetTeamAsync`/`GetTeamsForUserAsync`/`IsTeamMemberAsync`), `IDncModuleApi.DeleteFileAsync`, `IDncModuleApi.CreateFolderAsync`, `IFileWriter.DeleteAsync`, `IFileWriter.CreateFolderAsync` | **0.7.6**       |

A module pinned below 0.7.6 will not compile against those members. Bump `DotNetCloudSdkVersion`
when you upgrade the platform; do not mix an SDK from one release with a server from another.

0.7.6 is the minimum for those contract members, but its dependency graph predates the 10.0.16
security fixes (it restores `Microsoft.Extensions.Validation` 10.0.14, which reports NU1903).
Prefer the latest platform patch (0.8.0 or later) when the server can be upgraded. A module pinned to
0.7.6 still builds: the generated `Directory.Build.props` reports NuGet advisories as warnings, not
errors, so a post-release advisory does not block a module that is pinned by design.

### Offline and version-locked builds

Every release also ships the same package in `<install>/sdk-feed/`. To build against exactly the
platform you installed, without a remote feed, add that folder as a local source and map the
contract ids to it:

```xml
<!-- NuGet.config -->
<packageSources>
  <clear />
  <add key="dotnetcloud-sdk" value="/opt/dotnetcloud/sdk-feed" />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
</packageSources>

<packageSourceMapping>
  <packageSource key="dotnetcloud-sdk">
    <package pattern="DotNetCloud.*" />
  </packageSource>
  <packageSource key="nuget.org">
    <package pattern="*" />
  </packageSource>
</packageSourceMapping>
```

`scripts/sync-sdk-feed.ps1 -Version <version>` resolves the pinned package from `-From`,
`DOTNETCLOUD_SDK_FEED`, an installed platform's `sdk-feed/`, or GitHub Packages (set
`GITHUB_TOKEN` with `read:packages`), and writes it into a local folder. A `.nupkg` can carry MSBuild
targets and analyzers that run inside your build, so treat the feed as build input: use nuget.org,
GitHub Packages, or your release's own `sdk-feed/`, and do not mirror or re-host it.

If restore fails with `NU1301`, the configured local source path does not exist; remove that source
or create it with `scripts/sync-sdk-feed.ps1`. If it fails with `NU1101`, the source exists but does
not contain the pinned version. If it fails with `401`, you are restoring from GitHub Packages and
the GitHub token is missing, expired or lacks `read:packages`: rerun the `dotnet nuget add source`
command with a valid token, or restore from nuget.org instead (no token needed).

## One package, two payloads

A module has a server half and, optionally, a browser half, so the package carries both:

- `lib/net10.0/` — browser-safe assemblies (`Core`, `Modules.Sdk.Web`, `UI.Shared`). NuGet
  references these automatically for every consumer.
- `sdk/host/` — server-only assemblies (`Core.Data`, `Core.Grpc`, `Core.Packaging`, `Modules.Sdk`).
  The package's `buildTransitive` props reference these for any consumer that is not a Blazor
  WebAssembly project.

A browser-consumed **class library** (typically `*.Web.Services`) must opt out explicitly, otherwise
the server payload follows it into the browser bundle:

```xml
<PropertyGroup>
  <DotNetCloudSdkBrowserOnly>true</DotNetCloudSdkBrowserOnly>
</PropertyGroup>
```

Third-party dependencies follow the same split, because a NuGet dependency group cannot:

- The **browser-safe** ones (`Microsoft.AspNetCore.Components.*`, `Microsoft.JSInterop`, `Markdig`,
  `AngleSharp`, `HtmlSanitizer`, the `Microsoft.Extensions.*` abstractions) are ordinary NuGet
  dependencies of this package, so a browser build restores only what it can use.
- `Microsoft.AspNetCore.Http.Abstractions` is deliberately **not** declared: `DotNetCloud.Core`
  compiles against the legacy 2.3.x package only so the browser-safe payload needs no ASP.NET Core
  framework reference, but 2.3.x conflicts with the ASP.NET Core 10 framework assembly that
  `DotNetCloud.Core.Grpc` references. Hosts get it from `Microsoft.AspNetCore.App`; a plain library
  that needs `IFormFile` adds `<FrameworkReference Include="Microsoft.AspNetCore.App" />` (or its
  own package reference).
- The **server-only** ones are not declared here: `Microsoft.EntityFrameworkCore` and its SQL Server
  and PostgreSQL providers, `Microsoft.AspNetCore.Identity.EntityFrameworkCore`,
  `OpenIddict.EntityFrameworkCore`, `BouncyCastle.Cryptography` and
  `System.Security.Cryptography.Pkcs`. NuGet groups are per target framework, so declaring them
  would make a WebAssembly consumer restore them too — on the Photos module that was 77 extra
  assemblies and ~52 MB inside the browser bundle. Your host declares what it needs, which is what
  every first-party module does (EF Core and the provider by the data project, gRPC by the host).
- `Grpc.Net.Client` and `Google.Protobuf` stay, because the module API client in `sdk/host/` is built
  on them and every host calls it.

No third-party code is bundled inside the package.

### Turning the pre-compressed copies off

The host serves the framed UI with `UseStaticFiles`, which asks for the originals, so the
`.br`/`.gz` copies Blazor publishes are dead weight — 46 MB of the Photos package. Set this in both
the browser project and the host, or the host re-compresses everything it publishes:

```xml
<EnableDefaultCompressionFormats>false</EnableDefaultCompressionFormats>
```

## What you build

A module is a v2 manifest, one or more data projects, and a host executable that the supervisor
launches and talks to over a Unix socket or named pipe. The supported shapes are:

- `DotNetCloud.Modules.Sdk.Hosting.DncModuleHost` for the host lifecycle;
- `IDncModuleApi` / `DncModuleApiClient` (gRPC) and `DncModuleRestClient` for calling core services,
  gated by the capabilities your manifest declares;
- `InMemoryDncModuleApi` so module tests run without a core.

## Documentation

- [Module packaging](https://github.com/LLabmik/DotNetCloud/blob/main/docs/modules/MODULE_PACKAGING.md) —
  the `.dncpkg` format, `dotnetcloud module pack`, capabilities, and how a module is versioned
  against the platform.
- [Sandbox and store plan](https://github.com/LLabmik/DotNetCloud/blob/main/docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md) —
  the process isolation model and the rules a store-published module must satisfy.
- [Module template](https://github.com/LLabmik/DotNetCloud/tree/main/templates/dotnetcloud-module) —
  a working module you can copy.

## Licence

AGPL-3.0-or-later. Modules built against this package are separate works; see the platform's
licensing notes before distributing one.
