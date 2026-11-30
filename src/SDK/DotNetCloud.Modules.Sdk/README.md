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

The package is published to GitHub Packages, not nuget.org. Add the feed once:

```xml
<!-- NuGet.config -->
<configuration>
  <packageSources>
    <add key="github" value="https://nuget.pkg.github.com/LLabmik/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <github>
      <add key="Username" value="<your-github-user>" />
      <add key="ClearTextPassword" value="<a-token-with-read:packages>" />
    </github>
  </packageSourceCredentials>
</configuration>
```

```bash
dotnet add package DotNetCloud.Modules.Sdk --version 0.7.5
```

Pin the version with a central property, and keep it equal to the platform version you are building
against — the core checks a module's `minCoreVersion` before it will load one:

```xml
<PropertyGroup>
  <DotNetCloudSdkVersion>0.7.5</DotNetCloudSdkVersion>
</PropertyGroup>
```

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
