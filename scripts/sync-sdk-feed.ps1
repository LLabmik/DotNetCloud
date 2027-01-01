<#
.SYNOPSIS
Locates the DotNetCloud module contract package and writes it into a local NuGet feed.

.DESCRIPTION
A module compiles against one package, `DotNetCloud.Modules.Sdk`. That package is published to
nuget.org (anonymous restore, no credentials), so a module repository does not need a platform
install: `dotnet add package DotNetCloud.Modules.Sdk` just works. This script is the bootstrap for
repositories that use a local feed folder, and for offline builds against an installed platform;
its download source is the GitHub Packages mirror, which requires a GitHub token with
`read:packages` even though the package is public: an anonymous restore returns 401.

Resolution order:

    1. -From <folder-or-nupkg>            explicit path (highest priority)
    2. $env:DOTNETCLOUD_SDK_FEED          environment override
    3. <install>/sdk-feed                 beside a `dotnetcloud` CLI on PATH
    4. GitHub Packages                    downloaded into the destination feed, using -Token

The destination defaults to the folder the repository's NuGet.config already maps (typically
`.sdk-feed`), so after this script runs `dotnet restore` finds the package. If the version is not
available from any of the four sources, the error names the exact command to run next.

.PARAMETER Version
Platform/SDK version to obtain, for example `0.8.0` or `0.7.6`. Default: `DotNetCloudSdkVersion`
from Directory.Packages.props in the resolved project root.

.PARAMETER Destination
Folder that becomes the local feed. Default: the `sdk-feed` source in NuGet.config (`.sdk-feed` when
there is none), resolved against the project root.

.PARAMETER From
A folder containing `DotNetCloud.Modules.Sdk.<version>.nupkg`, or the .nupkg itself. Use this for an
installed platform: `-From <install>/sdk-feed`.

.PARAMETER ProjectRoot
Module repository root. Default: the nearest ancestor of the current directory that contains
Directory.Packages.props or Directory.Build.props.

.PARAMETER Source
NuGet v3 service index (or flat-container base) used for step 4. Default:
`https://nuget.pkg.github.com/LLabmik/index.json`. Only https is accepted, except for localhost test
servers.

.PARAMETER Username
GitHub user name presented to GitHub Packages. Default: `$env:GITHUB_USER`, or `LLabmik` when that is
unset. GitHub accepts the token owner's user name.

.PARAMETER Token
GitHub token with `read:packages` (classic) or the package read permission (fine-grained). Default:
`$env:GITHUB_TOKEN`. Never pass a token on a shared command line; set the environment variable
instead.

.PARAMETER Force
Download or copy the package even when the destination already has the same id and version.

.EXAMPLE
$env:GITHUB_TOKEN = '<token-with-read:packages>'
pwsh scripts/sync-sdk-feed.ps1 -Version 0.8.0

.EXAMPLE
pwsh scripts/sync-sdk-feed.ps1 -From /opt/dotnetcloud/sdk-feed -Destination .sdk-feed -Version 0.7.6

.EXAMPLE
# Preferred on nuget.org (anonymous restore, no source to add and no token to store).
dotnet add package DotNetCloud.Modules.Sdk --version 0.8.0

.EXAMPLE
# GitHub Packages mirror: add the feed once, then restore directly (no local folder needed).
dotnet nuget add source https://nuget.pkg.github.com/LLabmik/index.json `
  --name dotnetcloud-github -u <github-user> -p <token-with-read:packages> `
  --store-password-in-clear-text
dotnet add package DotNetCloud.Modules.Sdk --version 0.8.0

.NOTES
The package is the same one every release carries in `<install>/sdk-feed/`. Do not mirror or
re-host it: a .nupkg can carry MSBuild targets, so nuget.org, GitHub Packages, or the release's own
feed is the trust anchor.
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Destination,
    [string]$From,
    [string]$ProjectRoot,
    [string]$Source = 'https://nuget.pkg.github.com/LLabmik/index.json',
    [string]$Username = $env:GITHUB_USER,
    [string]$Token = $env:GITHUB_TOKEN,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$packageId = 'DotNetCloud.Modules.Sdk'

function Get-NormalizedVersion {
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return '' }
    $value = $Value.Trim()
    $plus = $value.IndexOf('+')
    if ($plus -ge 0) { $value = $value.Substring(0, $plus) }
    $parts = $value.Split('-', 2)
    $numeric = $parts[0].Split('.')
    while ($numeric.Count -lt 3) { $numeric += '0' }
    $core = ($numeric[0..2] -join '.')
    if ($parts.Count -gt 1) { return "$core-$($parts[1])" }
    return $core
}

function Get-PackageIdentity {
    param([string]$Path)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $archive.Entries | Where-Object { $_.FullName -like '*.nuspec' } | Select-Object -First 1
        if (-not $entry) { return $null }
        $reader = New-Object System.IO.StreamReader($entry.Open())
        try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $document = New-Object System.Xml.XmlDocument
        $document.LoadXml($text)
        $id = $document.GetElementsByTagName('id') | Select-Object -First 1
        $version = $document.GetElementsByTagName('version') | Select-Object -First 1
        if (-not $id -or -not $version) { return $null }
        return [pscustomobject]@{ Id = $id.InnerText; Version = $version.InnerText }
    }
    finally { $archive.Dispose() }
}

function Find-PackageInPath {
    param([string]$Path, [string]$Id, [string]$Version)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) { return $null }

    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        if ([System.IO.Path]::GetExtension($Path) -ne '.nupkg') { return $null }
        $identity = Get-PackageIdentity -Path $Path
        if ($identity -and $identity.Id -ieq $Id -and
            (Get-NormalizedVersion $identity.Version) -ieq (Get-NormalizedVersion $Version)) {
            return (Resolve-Path -LiteralPath $Path).Path
        }
        return $null
    }

    $exact = Join-Path $Path "$Id.$Version.nupkg"
    if (Test-Path -LiteralPath $exact -PathType Leaf) {
        $identity = Get-PackageIdentity -Path $exact
        if ($identity -and $identity.Id -ieq $Id -and
            (Get-NormalizedVersion $identity.Version) -ieq (Get-NormalizedVersion $Version)) {
            return (Resolve-Path -LiteralPath $exact).Path
        }
    }

    foreach ($file in Get-ChildItem -LiteralPath $Path -Filter '*.nupkg' -File) {
        $identity = Get-PackageIdentity -Path $file.FullName
        if ($identity -and $identity.Id -ieq $Id -and
            (Get-NormalizedVersion $identity.Version) -ieq (Get-NormalizedVersion $Version)) {
            return $file.FullName
        }
    }
    return $null
}

function Install-PackageToFeed {
    param([string]$PackagePath, [string]$FeedPath)
    New-Item -ItemType Directory -Path $FeedPath -Force | Out-Null
    $sourcePath = (Resolve-Path -LiteralPath $PackagePath).Path
    $targetPath = Join-Path (Resolve-Path -LiteralPath $FeedPath).Path (Split-Path -Leaf $sourcePath)
    if ($sourcePath -ine $targetPath) {
        Copy-Item -LiteralPath $sourcePath -Destination $targetPath -Force
    }
    return $targetPath
}

function Assert-SafeSource {
    param([string]$Url)
    $uri = [Uri]$Url
    if ($uri.Scheme -eq 'https') { return }
    if ($uri.Scheme -eq 'http' -and ($uri.Host -eq 'localhost' -or $uri.Host -eq '127.0.0.1' -or $uri.Host -eq '::1')) { return }
    throw "Refusing to download packages over '$($uri.Scheme)' from '$($uri.Host)'. Use https, or -From for a local feed."
}

function Get-AuthHeaders {
    if ([string]::IsNullOrWhiteSpace($Token)) { return @{} }
    $user = if ([string]::IsNullOrWhiteSpace($Username)) { 'LLabmik' } else { $Username }
    $pair = "${user}:${Token}"
    $encoded = [Convert]::ToBase64String([System.Text.Encoding]::ASCII.GetBytes($pair))
    return @{ Authorization = "Basic ${encoded}" }
}

function Get-NuGetV3BaseAddress {
    param([string]$ServiceIndex)
    Assert-SafeSource $ServiceIndex
    $uri = [Uri]$ServiceIndex
    if ($uri.AbsolutePath -notlike '*/index.json') {
        return $ServiceIndex.TrimEnd('/') + '/'
    }
    $index = Invoke-RestMethod -Uri $ServiceIndex -Headers (Get-AuthHeaders)
    $resource = $index.resources | Where-Object { $_.'@type' -like 'PackageBaseAddress/3.0.0*' } | Select-Object -First 1
    if (-not $resource) {
        throw "The NuGet source '$ServiceIndex' exposes no PackageBaseAddress/3.0.0 resource."
    }
    return $resource.'@id'.TrimEnd('/') + '/'
}

function Save-PackageFromSource {
    param([string]$Id, [string]$PackageVersion, [string]$ServiceIndex, [string]$FeedPath)
    $baseAddress = Get-NuGetV3BaseAddress $ServiceIndex
    $lowerId = $Id.ToLowerInvariant()
    $lowerVersion = (Get-NormalizedVersion $PackageVersion).ToLowerInvariant()
    $url = "$baseAddress$lowerId/$lowerVersion/$lowerId.$lowerVersion.nupkg"

    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("dnc-sdk-" + [Guid]::NewGuid().ToString('n'))
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
    $tempFile = Join-Path $tempDir "$Id.$PackageVersion.nupkg"
    try {
        Write-Host "Downloading $Id $PackageVersion from $ServiceIndex ..."
        Invoke-WebRequest -Uri $url -OutFile $tempFile -Headers (Get-AuthHeaders)
        $identity = Get-PackageIdentity -Path $tempFile
        if (-not $identity -or $identity.Id -ine $Id -or
            (Get-NormalizedVersion $identity.Version) -ine (Get-NormalizedVersion $PackageVersion)) {
            throw "The downloaded file is not $Id $PackageVersion (found '$($identity.Id) $($identity.Version)')."
        }
        return Install-PackageToFeed -PackagePath $tempFile -FeedPath $FeedPath
    }
    finally {
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Find-ProjectRoot {
    param([string]$Start)
    $current = if ([string]::IsNullOrWhiteSpace($Start)) { (Get-Location).Path } else { (Resolve-Path -LiteralPath $Start).Path }
    while ($true) {
        if ((Test-Path -LiteralPath (Join-Path $current 'Directory.Packages.props')) -or
            (Test-Path -LiteralPath (Join-Path $current 'Directory.Build.props'))) {
            return $current
        }
        $parent = Split-Path -Parent $current
        if ([string]::IsNullOrWhiteSpace($parent) -or $parent -eq $current) { return $null }
        $current = $parent
    }
}

function Get-PinnedVersion {
    param([string]$Root)
    $propsPath = Join-Path $Root 'Directory.Packages.props'
    if (-not (Test-Path -LiteralPath $propsPath)) { return $null }
    [xml]$props = Get-Content -LiteralPath $propsPath -Raw
    $node = $props.SelectSingleNode('//DotNetCloudSdkVersion')
    if ($node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) { return $node.InnerText.Trim() }
    return $null
}

function Get-MappedFeedPath {
    param([string]$Root)
    $configPath = Join-Path $Root 'NuGet.config'
    if (-not (Test-Path -LiteralPath $configPath)) { return '.sdk-feed' }
    [xml]$config = Get-Content -LiteralPath $configPath -Raw
    $adds = $config.SelectNodes('//packageSources/add')
    foreach ($add in $adds) {
        $value = $add.GetAttribute('value')
        if ([string]::IsNullOrWhiteSpace($value)) { continue }
        if ($value -match '^(https?)://') { continue }
        if ($value -match '(^|[\\/])\.?sdk-feed[\\/]?$') { return $value }
    }
    return '.sdk-feed'
}

$projectRoot = Find-ProjectRoot -Start $ProjectRoot
if (-not $projectRoot) { $projectRoot = (Get-Location).Path }

$resolvedVersion = $Version
if ([string]::IsNullOrWhiteSpace($resolvedVersion)) { $resolvedVersion = Get-PinnedVersion -Root $projectRoot }
if ([string]::IsNullOrWhiteSpace($resolvedVersion)) {
    throw "No version given. Pass -Version <platform-version>, or set DotNetCloudSdkVersion in '$projectRoot\Directory.Packages.props'."
}

$feedSetting = if ([string]::IsNullOrWhiteSpace($Destination)) { Get-MappedFeedPath -Root $projectRoot } else { $Destination }
$feedPath = if ([System.IO.Path]::IsPathRooted($feedSetting)) { $feedSetting } else { Join-Path $projectRoot $feedSetting }

$tried = New-Object System.Collections.Generic.List[string]
$packagePath = $null

if ($From) {
    $tried.Add("-From '$From'")
    $packagePath = Find-PackageInPath -Path $From -Id $packageId -Version $resolvedVersion
}

if (-not $packagePath -and $env:DOTNETCLOUD_SDK_FEED) {
    $tried.Add("DOTNETCLOUD_SDK_FEED '$env:DOTNETCLOUD_SDK_FEED'")
    $packagePath = Find-PackageInPath -Path $env:DOTNETCLOUD_SDK_FEED -Id $packageId -Version $resolvedVersion
}

if (-not $packagePath) {
    $cli = Get-Command dotnetcloud -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cli) {
        $installRoot = Split-Path -Parent $cli.Source
        foreach ($candidate in @((Join-Path $installRoot 'sdk-feed'), (Join-Path (Split-Path -Parent $installRoot) 'sdk-feed'))) {
            $tried.Add("install feed '$candidate'")
            $packagePath = Find-PackageInPath -Path $candidate -Id $packageId -Version $resolvedVersion
            if ($packagePath) { break }
        }
    }
    else {
        $tried.Add('install feed beside dotnetcloud on PATH (dotnetcloud was not found)')
    }
}

if (-not $packagePath -and -not $Force) {
    $existing = Find-PackageInPath -Path $feedPath -Id $packageId -Version $resolvedVersion
    if ($existing) {
        $packagePath = $existing
        Write-Host "Already present: $existing"
    }
}

$downloadError = $null
if (-not $packagePath) {
    $tried.Add("package source '$Source'")
    $isGitHubPackages = $Source -match '^https://nuget\.pkg\.github\.com/'
    if ($isGitHubPackages -and [string]::IsNullOrWhiteSpace($Token)) {
        $downloadError = "GitHub Packages requires a token with read:packages; an anonymous request returns 401. Set GITHUB_TOKEN or pass -Token."
    }
    else {
        try {
            $packagePath = Save-PackageFromSource -Id $packageId -PackageVersion $resolvedVersion -ServiceIndex $Source -FeedPath $feedPath
        }
        catch {
            $downloadError = $_.Exception.Message
        }
    }
}

if (-not $packagePath) {
    $lines = @(
        "",
        "Could not locate $packageId $resolvedVersion.",
        "",
        "Looked in:"
    )
    foreach ($entry in $tried) { $lines += "  - $entry" }
    if ($downloadError) { $lines += "  - download error: $downloadError" }
    $lines += @(
        "",
        "Fix it with one of these:",
        "",
        "  1. nuget.org (recommended for an out-of-tree module; anonymous restore, no token)",
        "       dotnet add package $packageId --version $resolvedVersion",
        "     This script is only needed for a local feed folder or an offline build.",
        "",
        "  2. GitHub Packages mirror (needs a GitHub token with read:packages)",
        "       dotnet nuget add source https://nuget.pkg.github.com/LLabmik/index.json ``",
        "         --name dotnetcloud-github -u <github-user> -p <token-with-read:packages> ``",
        "         --store-password-in-clear-text",
        "     then run 'dotnet restore' in this repository; no local folder is needed.",
        "     An anonymous restore returns 401. The token needs read:packages.",
        "",
        "  3. Installed platform (offline, exact match)",
        "       pwsh scripts/sync-sdk-feed.ps1 -From <install>/sdk-feed -Destination `"$feedPath`" -Version $resolvedVersion",
        "",
        "  4. Build from a release tag (maintainer)",
        "       git worktree add <tmp> v$resolvedVersion",
        "       pwsh scripts/pack-module-sdk.ps1 -RepoRoot <tmp> -Version $resolvedVersion -Output `"$feedPath`"",
        "",
        "  5. If $resolvedVersion was never published, the 'Release' workflow publishes it to",
        "     nuget.org and GitHub Packages from the v$resolvedVersion tag; the 'Publish Module SDK'",
        "     workflow (workflow_dispatch) backfills GitHub Packages only.",
        "",
        "  To fetch it into this local folder with this script, set a token and rerun:",
        "       `$env:GITHUB_TOKEN = '<token-with-read:packages>'; pwsh scripts/sync-sdk-feed.ps1 -Version $resolvedVersion"
    )
    Write-Host ($lines -join [Environment]::NewLine) -ForegroundColor Red
    throw "Could not locate $packageId $resolvedVersion. See the remediation above."
}

$installed = Install-PackageToFeed -PackagePath $packagePath -FeedPath $feedPath
Write-Host "Module SDK $resolvedVersion -> $installed"
Write-Host "Feed: $feedPath"
