<#
.SYNOPSIS
Packs the platform contract ("module SDK") package that modules outside this repository compile
against.

.DESCRIPTION
Optional first-party modules and third-party modules are built in their own repositories, so the
contract assemblies they reference must be available as a package instead of project references.
This script produces that package, one .nupkg, from these projects:

    DotNetCloud.Core            interfaces, DTOs, event contracts, capability tiers
    DotNetCloud.Core.Data       EF Core base context, naming strategy, shared entities
    DotNetCloud.Core.Grpc       gRPC interceptor/credential plumbing used by a module host
    DotNetCloud.Core.Packaging  .dncpkg writer, archive safety and signature verification
    DotNetCloud.Modules.Sdk     the supported way to build a sandboxed module host
    DotNetCloud.Modules.Sdk.Web the browser-side half of the module SDK
    DotNetCloud.UI.Shared       Blazor components a module's optional Razor UI reuses

A module references `DotNetCloud.Modules.Sdk` and nothing else. The package carries two payloads:
the browser-safe assemblies under `lib/net10.0/` that NuGet references automatically, and the
server-only assemblies under `sdk/host/` that `buildTransitive/DotNetCloud.Modules.Sdk.props`
references for every consumer that is not a browser build. A browser-consumed class library opts
out with `<DotNetCloudSdkBrowserOnly>true</DotNetCloudSdkBrowserOnly>`.

The seven projects are packed first and then merged, because the two Razor libraries' static web
assets are generated at pack time.

The version is the repository version (`MajorVersion.MinorVersion.PatchVersion` in
Directory.Build.props) unless `-Version` overrides it. Consumers pin it with
`DotNetCloudSdkVersion`, so bump that when this version changes. The release pipeline stamps the
tag, so the SDK a user gets always matches the platform it shipped with.

Distribution: nuget.org is the public feed
(https://www.nuget.org/packages/DotNetCloud.Modules.Sdk) — anonymous restore, no credentials.
GitHub Packages (https://nuget.pkg.github.com/LLabmik/index.json) is published alongside it as a
mirror and needs a GitHub token with `read:packages`; every release also ships the same package in
`<install>/sdk-feed/` for offline and version-locked builds. The `Release` workflow publishes from
the platform `v*` tag — to nuget.org via Trusted Publishing (a short-lived OIDC key) and to GitHub
Packages with its own `GITHUB_TOKEN` (`packages: write`) — and creates the matching `sdk-v*` tag, so
the two cannot drift.

.AUDIT
NuGet dependency auditing is **disabled only for the pack invocations in this script**
(`-p:NuGetAudit=false`). A released tag must stay buildable after an advisory is published against
one of its pinned dependencies: otherwise `TreatWarningsAsErrors` turns a post-release advisory into
a hard pack failure for a version that is already shipped. Auditing stays enabled for every other
build in the repository. Pass `-EnableNuGetAudit` to keep it on here too (useful when validating a
new release before it is tagged).

.PARAMETER Output
Directory that receives the .nupkg files. Default: `<repo>/.sdk-feed`, the folder this repository's
NuGet.config already maps to `dotnetcloud-sdk`, so no `-Output` is needed for the local build.

.PARAMETER Configuration
Build configuration. Default: Release.

.PARAMETER Version
Version to stamp the packages with. Default: the repository version. The release pipeline passes
the tag so the SDK and the platform carry the same number.

.PARAMETER RepoRoot
Checkout to pack. Default: the repository this script lives in. Use it to pack a released tag from
the current script, including tags cut before the scoped audit suppression existed:

    git worktree add C:\temp\v0.7.6 v0.7.6
    ./scripts/pack-module-sdk.ps1 -RepoRoot C:\temp\v0.7.6 -Version 0.7.6 -Output .sdk-feed

.PARAMETER NoBuild
Pack without rebuilding (the projects must already be built).

.PARAMETER EnableNuGetAudit
Keep NuGet dependency auditing enabled for the pack. By default it is scoped off here so a released
tag does not fail on advisories published after it was cut.

.EXAMPLE
./scripts/pack-module-sdk.ps1

Writes DotNetCloud.Modules.Sdk.<repo-version>.nupkg into <repo>/.sdk-feed.

.EXAMPLE
./scripts/pack-module-sdk.ps1 -Output ../DotNetCloud-ModuleStore/.sdk-feed

.EXAMPLE
./scripts/pack-module-sdk.ps1 -RepoRoot C:\temp\v0.7.6 -Version 0.7.6 -Output C:\temp\sdk-feed
#>
[CmdletBinding()]
param(
    [string]$Output,
    [string]$Configuration = 'Release',
    [string]$Version,
    [string]$RepoRoot,
    [switch]$NoBuild,
    [switch]$EnableNuGetAudit
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$contractProjects = @(
    'src/Core/DotNetCloud.Core/DotNetCloud.Core.csproj',
    'src/Core/DotNetCloud.Core.Data/DotNetCloud.Core.Data.csproj',
    'src/Core/DotNetCloud.Core.Grpc/DotNetCloud.Core.Grpc.csproj',
    'src/Core/DotNetCloud.Core.Packaging/DotNetCloud.Core.Packaging.csproj',
    'src/SDK/DotNetCloud.Modules.Sdk/DotNetCloud.Modules.Sdk.csproj',
    'src/SDK/DotNetCloud.Modules.Sdk.Web/DotNetCloud.Modules.Sdk.Web.csproj',
    'src/UI/DotNetCloud.UI.Shared/DotNetCloud.UI.Shared.csproj'
)

$repoRoot = if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
}
else {
    (Resolve-Path -LiteralPath $RepoRoot).Path
}

if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'Directory.Build.props'))) {
    throw "'$repoRoot' is not a DotNetCloud checkout: Directory.Build.props is missing."
}

foreach ($project in $contractProjects) {
    if (-not (Test-Path -LiteralPath (Join-Path $repoRoot $project))) {
        throw "'$repoRoot' does not contain the contract project '$project'. Check -RepoRoot."
    }
}

if ([string]::IsNullOrWhiteSpace($Output)) { $Output = '.sdk-feed' }
$outputPath = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $repoRoot $Output }

New-Item -ItemType Directory -Path $outputPath -Force | Out-Null

# Stage the seven packages, then fold them into the single package. The merge happens at the zip
# level rather than through project references because two members are Razor class libraries whose
# static-web-asset items (scoped-CSS bundle, _content base paths, integrity hashes, fingerprint) are
# generated by the Razor SDK at pack time; a project that merely references them does not pack them.
$stagingPath = Join-Path ([System.IO.Path]::GetTempPath()) ('dotnetcloud-sdk-' + [Guid]::NewGuid().ToString('n'))
New-Item -ItemType Directory -Path $stagingPath -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Browser-safe assemblies stay under lib/<tfm>/ so NuGet references them automatically. Everything
# else is server-only and goes to sdk/host/, wired in by buildTransitive/DotNetCloud.Modules.Sdk.props
# for every consumer that is not a browser build.
$browserAssemblies = @('DotNetCloud.Core', 'DotNetCloud.Modules.Sdk.Web', 'DotNetCloud.UI.Shared')

# Host dependencies that stay in the dependency group: the module API client is part of the contract
# every host calls, so a host cannot work without them, and they are a few hundred kilobytes.
$hostDependenciesInGroup = @('Grpc.Net.Client', 'Google.Protobuf')

# Framework-provided assemblies are never declared as package dependencies. DotNetCloud.Core compiles
# against the legacy Microsoft.AspNetCore.Http.Abstractions 2.3.x package (only for IFormFile in
# FileValidationService) so the browser-safe payload needs no ASP.NET Core framework reference.
# Flowing that dependency into the merged group makes every non-web module library restore 2.3.13
# next to the 10.0.0.0 assembly that the Core.Grpc host payload references from
# Microsoft.AspNetCore.App, which is the MSB3277 conflict in the optional modules. Server consumers
# get the assembly from the framework; a browser consumer never calls FileValidationService.
$frameworkProvidedDependencies = @('Microsoft.AspNetCore.Http.Abstractions')
$packagingProps = Join-Path $repoRoot 'src/SDK/DotNetCloud.Modules.Sdk/packaging/DotNetCloud.Modules.Sdk.props'

function Get-EntryBytes {
    param([System.IO.Compression.ZipArchiveEntry]$Entry)
    $buffer = New-Object System.IO.MemoryStream
    $stream = $Entry.Open()
    try { $stream.CopyTo($buffer) } finally { $stream.Dispose() }
    return $buffer.ToArray()
}

function Read-Nuspec {
    param([string]$PackagePath)
    $archive = [System.IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        $entry = $archive.Entries | Where-Object { $_.FullName -like '*.nuspec' } | Select-Object -First 1
        if (-not $entry) { throw "'$PackagePath' has no nuspec" }
        $document = New-Object System.Xml.XmlDocument
        $stream = $entry.Open()
        try { $document.Load($stream) } finally { $stream.Dispose() }
        return $document
    }
    finally { $archive.Dispose() }
}

function Get-NodeText {
    param([System.Xml.XmlDocument]$Document, [System.Xml.XmlNamespaceManager]$Namespaces, [string]$Path)
    $node = $Document.SelectSingleNode($Path, $Namespaces)
    if ($node) { return $node.InnerText } else { return $null }
}

try {
    foreach ($project in $contractProjects) {
        $projectPath = Join-Path $repoRoot $project
        Write-Host "Packing $project ..."

        # Directory.Build.props sets DocumentationFile from $(AssemblyName), which is empty while the
        # pack target evaluates it, so packing otherwise fails with NU5119 (a file named ".xml" cannot be
        # added). The XML doc is a build artifact, not a package asset, so it is cleared for pack only.
        #
        # NuGet auditing is scoped off for pack only: a released tag must still pack after an advisory
        # is published against a dependency it pinned at the time. Repository-wide auditing is
        # unaffected (Directory.Build.props keeps TreatWarningsAsErrors and auditing on).
        $arguments = @(
            'pack', $projectPath,
            '--configuration', $Configuration,
            '--output', $stagingPath,
            '-p:DocumentationFile='
        )
        if (-not $EnableNuGetAudit) { $arguments += '-p:NuGetAudit=false' }
        if (-not [string]::IsNullOrWhiteSpace($Version)) { $arguments += "-p:Version=$Version" }
        if ($NoBuild) { $arguments += '--no-build' }

        & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "dotnet pack failed for $project (exit $LASTEXITCODE)." }
    }

    $staged = @(Get-ChildItem -Path $stagingPath -Filter '*.nupkg')
    $basePackage = $staged | Where-Object { $_.Name -like 'DotNetCloud.Modules.Sdk.*.nupkg' } | Select-Object -First 1
    if (-not $basePackage) { throw "the staging folder has no DotNetCloud.Modules.Sdk package" }

    $baseDocument = Read-Nuspec -PackagePath $basePackage.FullName
    $baseNamespaces = New-Object System.Xml.XmlNamespaceManager($baseDocument.NameTable)
    $baseNamespaces.AddNamespace('d', $baseDocument.DocumentElement.NamespaceURI)
    $sdkVersion = Get-NodeText -Document $baseDocument -Namespaces $baseNamespaces -Path '/d:package/d:metadata/d:version'

    # path -> bytes, in first-seen order, so the archive is deterministic for the same inputs.
    $entries = [ordered]@{}
    $dependencies = [ordered]@{}
    $hostOnlyDependencies = [ordered]@{}
    $contentFiles = [ordered]@{}

    foreach ($package in $staged) {
        $document = Read-Nuspec -PackagePath $package.FullName
        $namespaces = New-Object System.Xml.XmlNamespaceManager($document.NameTable)
        $namespaces.AddNamespace('d', $document.DocumentElement.NamespaceURI)
        $packageId = Get-NodeText -Document $document -Namespaces $namespaces -Path '/d:package/d:metadata/d:id'
        $isHostPayload = -not ($browserAssemblies -contains $packageId)

        foreach ($dependency in $document.SelectNodes('//d:dependencies/d:group/d:dependency', $namespaces)) {
            $id = $dependency.GetAttribute('id')
            # The member packages are folded into this one, so their inter-package edges disappear.
            if ($id.StartsWith('DotNetCloud.', [StringComparison]::Ordinal)) { continue }
            if ($frameworkProvidedDependencies -contains $id) { continue }

            # Only the browser-safe members' dependencies belong in the merged group, plus the gRPC
            # client the module API contract is built on. NuGet groups are per target framework, so
            # the host payload cannot have its own: whatever is listed here is also restored by a
            # Blazor WebAssembly consumer. The host members' database, identity and crypto
            # dependencies would otherwise ship inside every module's browser bundle - 77 assemblies
            # and ~52 MB on the Photos module. A host declares those itself, as every first-party
            # host already does.
            if ($isHostPayload -and -not ($hostDependenciesInGroup -contains $id)) {
                if (-not $hostOnlyDependencies.Contains($id)) { $hostOnlyDependencies[$id] = $true }
                continue
            }

            if (-not $dependencies.Contains($id)) {
                $dependencies[$id] = @{
                    version = $dependency.GetAttribute('version')
                    exclude = $dependency.GetAttribute('exclude')
                }
            }
        }

        foreach ($file in $document.SelectNodes('//d:contentFiles/d:files', $namespaces)) {
            $include = $file.GetAttribute('include')
            if (-not $contentFiles.Contains($include)) {
                $contentFiles[$include] = $file.GetAttribute('buildAction')
            }
        }

        $archive = [System.IO.Compression.ZipFile]::OpenRead($package.FullName)
        try {
            foreach ($entry in $archive.Entries) {
                $name = $entry.FullName
                if ($name.EndsWith('/')) { continue }
                if ($name -like '_rels/*' -or $name -like 'package/*') { continue }
                if ($name -eq '[Content_Types].xml' -or $name -like '*.nuspec') { continue }
                # Build-output sidecars are not package assets.
                if ($name -like '*.runtimeconfig.json' -or $name -like '*.deps.json' -or $name -like '*.pdb' -or $name -like '*.xml' -and $name -like '*DotNetCloud.*') { continue }
                if ($name -like 'buildTransitive/*.props' -and $name -ne 'buildTransitive/DotNetCloud.UI.Shared.props') { continue }

                $target = $name
                if ($isHostPayload -and $name -like 'lib/net10.0/*') {
                    $target = 'sdk/host/' + $name.Substring('lib/net10.0/'.Length)
                }

                if (-not $entries.Contains($target)) { $entries[$target] = Get-EntryBytes -Entry $entry }
            }
        }
        finally { $archive.Dispose() }
    }

    # Whatever the host payload needed and the browser payload does not is now the host's business.
    $excluded = @($hostOnlyDependencies.Keys | Where-Object { -not $dependencies.Contains($_) })
    if ($excluded.Count -gt 0) {
        Write-Host ('Host-only dependencies left out of the package group: ' + ($excluded -join ', '))
    }

    # The host payload's own wiring plus the imported UI.Shared static-web-asset props.
    $entries['buildTransitive/DotNetCloud.Modules.Sdk.props'] = [System.IO.File]::ReadAllBytes($packagingProps)

    # Dependencies and contentFiles are rebuilt from the union, never taken from one member.
    $metadata = $baseDocument.SelectSingleNode('/d:package/d:metadata', $baseNamespaces)
    foreach ($existing in @($baseDocument.SelectNodes('/d:package/d:metadata/d:dependencies', $baseNamespaces))) {
        [void]$metadata.RemoveChild($existing)
    }
    foreach ($existing in @($baseDocument.SelectNodes('/d:package/d:metadata/d:contentFiles', $baseNamespaces))) {
        [void]$metadata.RemoveChild($existing)
    }

    $dependenciesElement = $baseDocument.CreateElement('dependencies', $baseDocument.DocumentElement.NamespaceURI)
    $groupElement = $baseDocument.CreateElement('group', $baseDocument.DocumentElement.NamespaceURI)
    $groupElement.SetAttribute('targetFramework', 'net10.0')
    foreach ($id in $dependencies.Keys) {
        $dependencyElement = $baseDocument.CreateElement('dependency', $baseDocument.DocumentElement.NamespaceURI)
        $dependencyElement.SetAttribute('id', $id)
        $dependencyElement.SetAttribute('version', $dependencies[$id].version)
        if ($dependencies[$id].exclude) { $dependencyElement.SetAttribute('exclude', $dependencies[$id].exclude) }
        [void]$groupElement.AppendChild($dependencyElement)
    }
    [void]$dependenciesElement.AppendChild($groupElement)
    [void]$metadata.AppendChild($dependenciesElement)

    if ($contentFiles.Count -gt 0) {
        $contentElement = $baseDocument.CreateElement('contentFiles', $baseDocument.DocumentElement.NamespaceURI)
        foreach ($include in $contentFiles.Keys) {
            $fileElement = $baseDocument.CreateElement('files', $baseDocument.DocumentElement.NamespaceURI)
            $fileElement.SetAttribute('include', $include)
            $fileElement.SetAttribute('buildAction', $contentFiles[$include])
            [void]$contentElement.AppendChild($fileElement)
        }
        [void]$metadata.AppendChild($contentElement)
    }

    $nuspecBytes = New-Object System.IO.MemoryStream
    $baseDocument.Save($nuspecBytes)
    $entries['DotNetCloud.Modules.Sdk.nuspec'] = $nuspecBytes.ToArray()

    # Merged packages carry dll, css, js, props and targets, which the base package's declarations
    # do not cover; OPC requires every extension to be declared.
    $contentTypes = @'
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />
  <Default Extension="psmdcp" ContentType="application/vnd.openxmlformats-package.core-properties+xml" />
  <Default Extension="nuspec" ContentType="application/octet" />
  <Default Extension="dll" ContentType="application/octet" />
  <Default Extension="xml" ContentType="application/octet" />
  <Default Extension="props" ContentType="application/octet" />
  <Default Extension="targets" ContentType="application/octet" />
  <Default Extension="css" ContentType="text/css" />
  <Default Extension="js" ContentType="text/javascript" />
  <Default Extension="md" ContentType="text/markdown" />
  <Default Extension="json" ContentType="application/json" />
</Types>
'@
    $entries['[Content_Types].xml'] = [System.Text.Encoding]::UTF8.GetBytes($contentTypes)

    # Structure files come from the base (Sdk) package unchanged: the .rels points at its .psmdcp.
    $baseArchive = [System.IO.Compression.ZipFile]::OpenRead($basePackage.FullName)
    try {
        foreach ($entry in $baseArchive.Entries) {
            if ($entry.FullName.EndsWith('/')) { continue }
            if ($entry.FullName -eq '[Content_Types].xml') { continue }
            if ($entry.FullName -notlike '_rels/*' -and $entry.FullName -notlike 'package/*') { continue }
            $entries[$entry.FullName] = Get-EntryBytes -Entry $entry
        }
    }
    finally { $baseArchive.Dispose() }

    $targetPath = Join-Path $outputPath "DotNetCloud.Modules.Sdk.$sdkVersion.nupkg"
    if (Test-Path -LiteralPath $targetPath) { Remove-Item -LiteralPath $targetPath -Force }

    $target = [System.IO.Compression.ZipFile]::Open($targetPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $entries.Keys) {
            $entry = $target.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal)
            $stream = $entry.Open()
            try { $stream.Write($entries[$name], 0, $entries[$name].Length) } finally { $stream.Dispose() }
        }
    }
    finally { $target.Dispose() }

    Write-Host ''
    Write-Host "Module SDK package written to $outputPath"
    Get-ChildItem -Path $outputPath -Filter '*.nupkg' | Select-Object -ExpandProperty Name
}
finally {
    Remove-Item -LiteralPath $stagingPath -Recurse -Force -ErrorAction SilentlyContinue
}
