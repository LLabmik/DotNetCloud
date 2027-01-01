# Local module SDK feed

This folder is the `dotnetcloud-sdk` NuGet source in `NuGet.config` (see the repository root).
It is empty in a clean checkout; the folder itself is tracked so restore does not fail with
`NU1301` when the source path does not exist.

The optional modules (`DotNetCloud.Modules.slnf`) consume `DotNetCloud.Modules.Sdk` as a package,
exactly as a third-party module does. Pack it once per contract change:

```powershell
pwsh ./scripts/pack-module-sdk.ps1
```

That writes `DotNetCloud.Modules.Sdk.<version>.nupkg` here. Published releases also carry the same
package in `<install>/sdk-feed/`, and nuget.org is the public feed for out-of-tree authors
(anonymous restore); GitHub Packages is published as a mirror and needs a GitHub token with
`read:packages`. A module repository does not need this folder at all — it restores the package from
nuget.org directly — or it can bootstrap a local copy:

```powershell
$env:GITHUB_TOKEN = '<token-with-read:packages>'
pwsh ./scripts/sync-sdk-feed.ps1 -Version 0.8.0
```

Do not commit a `.nupkg`. A package can carry MSBuild targets and analyzers, so the feed is build
input: use this one, the release's `sdk-feed`, nuget.org, or GitHub Packages.
