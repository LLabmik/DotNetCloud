# MyModule

A DotNetCloud module, scaffolded from the `dotnetcloud-module` template.

| | |
| --- | --- |
| Module id | `org.example.mymodule` |
| Version | `0.1.0` |
| Platform SDK | `__SDK_VERSION__` |
| Data store | none — the module keeps no per-user data |

This skeleton is deliberately small: a lifecycle service, a health check and a manifest. The
**Example** module in the platform repository is the exhaustive reference for capabilities, events,
an isolated data store, a framed UI and the account-erasure contract.

## Build

```bash
dotnet build
```

The module contract (one package, `DotNetCloud.Modules.Sdk`) is published to **nuget.org**, so the
default `NuGet.config` restores it anonymously, with no credentials. It is also mirrored to GitHub
Packages at `https://nuget.pkg.github.com/LLabmik/index.json`; that feed requires a GitHub token with
`read:packages` even though the package is public (an anonymous restore returns `401`). To use the
mirror, uncomment the `dotnetcloud-github` source and mapping in `NuGet.config` and fill in the
`packageSourceCredentials` block with your GitHub user and a token with `read:packages` (do not
commit it).

To build offline against exactly the platform you installed, uncomment the `dotnetcloud-sdk` source
in `NuGet.config`, point it at `<install>/sdk-feed`, and move the `DotNetCloud.*` mapping to that
source.

Pin the platform version with `DotNetCloudSdkVersion` in `Directory.Packages.props`. Use **0.7.6 or
later** for `ITeamDirectory` and the module API file `DeleteFileAsync` / `CreateFolderAsync` calls.

## Run it

A module is a separate process supervised by a running DotNetCloud server, so there is nothing to
`dotnet run` on its own. With the server running in Development:

```bash
dotnetcloud module dev .            # publish, deploy and health-check in one step
dotnetcloud module dev . --watch    # do it again on every save
```

`module dev` refuses outside Development, records an audit entry per deploy, and shows the deployed
build in `dotnetcloud module info`.

## Package and submit

```bash
dotnetcloud module keygen --key-id org.example-2026 --output org.example-2026.key.json
dotnetcloud module pack --project DotNetCloud.Modules.MyModule.Host \
    --rid linux-x64 --rid win-x64 --sign-key org.example-2026.key.json
```

Then follow the submission guide on the DotNetCloud module store, including the source archive the
official tier requires.

## Before you publish

- Replace `org.example.mymodule` with your own reverse-DNS id (assembly name, directory name and
  `manifest.json` must agree), and the publisher block in `manifest.json`.
- Replace `LICENSE` with the licence you distribute the module under, and fill in `CHANGELOG.md`.
- Declare exactly the capabilities and consent scopes the module uses; the store review checks them
  against the package.
