#!/usr/bin/env pwsh
<#
.SYNOPSIS
Uploads the refreshed module store catalogue to the IIS host's store content folder.

.DESCRIPTION
The host keeps its store content folder as a plain copy (no `.git`), so the publish step is a file
upload rather than a pull. Only the files a new version changes are sent, and every one is SHA-256
checked on the far side - a truncated multi-megabyte package must never reach the site.

The deploy host, OS user and store checkout are environment-specific, so they are parameters (or
environment variables) rather than committed defaults. The password is read interactively and never
leaves this process.

.PARAMETER Files
Paths relative to the store checkout to upload. Defaults to one publish: the rebuilt catalogue, its
package documents, the publisher registry, and the package version it introduces.

.EXAMPLE
PS> $env:DOTNETCLOUD_DEPLOY_HOST = '<host>'; $env:DOTNETCLOUD_DEPLOY_USER = '<domain>\<user>'
PS> .\upload-store-catalogue.ps1

Uploads the default publish set and hash-verifies every file.
#>
param(
    [string]$ComputerName = $env:DOTNETCLOUD_DEPLOY_HOST,
    [string]$UserName = $env:DOTNETCLOUD_DEPLOY_USER,
    [string]$LocalRoot = $env:DOTNETCLOUD_MODULESTORE_ROOT,
    [string]$RemoteRoot = 'C:\Src\DotNetCloud.ModuleStore',
    [string[]]$Files
)

$ErrorActionPreference = 'Stop'

if (-not $ComputerName -or -not $UserName) {
    throw 'Pass -ComputerName and -UserName (or set DOTNETCLOUD_DEPLOY_HOST / DOTNETCLOUD_DEPLOY_USER).'
}

if (-not $LocalRoot) {
    # The store repository is a sibling of this one: <parent>/DotNetCloud.ModuleStore.
    $LocalRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../DotNetCloud.ModuleStore'))
}

Import-Module PSWSMan -ErrorAction Stop

$secure = Read-Host -AsSecureString "WinRM password for $UserName"
$credential = [pscredential]::new($UserName, $secure)

# The default publish: the rebuilt catalogue plus the package version it introduces.
$files = if ($Files) { $Files } else { @(
    'index/v1/index.json',
    'index/v1/index.json.sig',
    'index/v1/packages/dotnetcloud.ai.json',
    'index/v1/packages/dotnetcloud.bookmarks.json',
    'index/v1/packages/dotnetcloud.email.json',
    'index/v1/packages/dotnetcloud.example.json',
    'index/v1/packages/dotnetcloud.photos.json',
    'index/v1/packages/dotnetcloud.tracks.json',
    'publishers.json',
    'packages/dotnetcloud.photos/2.1.0/dotnetcloud.photos-2.1.0.dncpkg',
    'packages/dotnetcloud.photos/2.1.0/dotnetcloud.photos-2.1.0.dncpkg.sig',
    'packages/dotnetcloud.photos/2.1.0/store.json'
) }

function Invoke-Remote {
    param([string]$Command)
    return (Invoke-WinRSCommand -ComputerName $ComputerName -Credential $credential -Authentication NTLM -Command $Command)
}

# The uploader does not create directories itself, so create every package folder up front.
$packageDirectories = $files | Where-Object { $_ -like 'packages/*' } |
    ForEach-Object { Split-Path $_ -Parent } | Sort-Object -Unique

foreach ($packageDirectory in $packageDirectories) {
    $remoteDirectory = $RemoteRoot + '\' + ($packageDirectory -replace '/', '\')
    $null = Invoke-Remote ('if not exist "{0}" mkdir "{0}"' -f $remoteDirectory)
}

$failures = @()

foreach ($file in $files) {
    $localPath = Join-Path $LocalRoot $file
    $remotePath = $RemoteRoot + '\' + ($file -replace '/', '\')
    $sizeMb = [math]::Round((Get-Item -LiteralPath $localPath).Length / 1MB, 1)
    $localHash = (Get-FileHash -LiteralPath $localPath -Algorithm SHA256).Hash

    Write-Host "Uploading $file ($sizeMb MB)..." -ForegroundColor Cyan
    Send-WinRSFile -ComputerName $ComputerName -Credential $credential -Authentication NTLM `
        -Path $localPath -Destination $remotePath

    $remoteHash = (Invoke-Remote ("powershell -NoProfile -Command `"(Get-FileHash -LiteralPath '{0}' -Algorithm SHA256).Hash`"" -f $remotePath) |
        Where-Object { $_ -match '^[0-9A-Fa-f]{64}$' } | Select-Object -Last 1)

    if ($remoteHash -eq $localHash) {
        Write-Host "  OK  $remoteHash" -ForegroundColor Green
    }
    else {
        Write-Host "  MISMATCH local=$localHash remote=$remoteHash" -ForegroundColor Red
        $failures += $file
    }
}

Write-Host ""
if ($failures.Count -gt 0) {
    Write-Host "FAILED: $($failures -join ', ')" -ForegroundColor Red
    exit 1
}

Write-Host "All $($files.Count) files uploaded and hash-verified." -ForegroundColor Green
