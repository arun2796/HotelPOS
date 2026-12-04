<#
.SYNOPSIS
    Builds the release: tests, self-contained win-x64 publish of the API and the desktop client, the scripts, and
    (when Inno Setup is installed) the two installers.

.DESCRIPTION
    Output (artifacts\ is gitignored):
        artifacts\publish\<version>\server   API + scripts + appsettings.Production.template.json
        artifacts\publish\<version>\client   desktop app
        artifacts\installers\                HotelPOS-Server-Setup-<version>.exe, HotelPOS-Client-Setup-<version>.exe

    Self-contained means the venue PCs need no .NET install, but the build carries the runtime of THIS machine's
    .NET SDK. The script refuses to produce a release whose ASP.NET Core runtime is older than $minimumAspNetCore
    (.NET 10 LTS; .NET 8 left support on 2026-11-10, and 8.0.32 had closed CVE-2026-70159): update the .NET 10 SDK
    on the build PC first.

.EXAMPLE
    .\build\publish.ps1
.EXAMPLE
    # A local trial build on a PC with an older SDK; never give this output to a venue.
    .\build\publish.ps1 -SkipTests -AllowOutdatedRuntime
#>
param(
    [switch] $SkipTests,
    [switch] $AllowOutdatedRuntime,
    [string] $InnoCompiler,
    # The vendor's licence private key (PEM) also signs updates\latest.json; terminals refuse an unsigned manifest.
    [string] $VendorKey = (Join-Path $env:USERPROFILE '.hotelpos-vendor\license-private.pem'),
    # PostgreSQL to bundle into the server package (Phase 26): a folder with bin, lib and share of a Windows x64 build.
    # Default: artifacts\pg-binaries\pgsql (an EDB "binaries" zip extracted there), else the newest PostgreSQL installed here.
    [string] $PgSource
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$minimumAspNetCore = [Version]'10.0.8'

# Inno Setup installs per machine (Program Files (x86)) or per user (LocalAppData, the winget default); accept either.
if (-not $InnoCompiler) {
    $candidates = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
    $InnoCompiler = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $InnoCompiler) { $InnoCompiler = $candidates[0] }
}

[xml] $props = Get-Content (Join-Path $PSScriptRoot 'version.props')
$version = $props.Project.PropertyGroup.Version
$out = Join-Path $root "artifacts\publish\$version"
Write-Host "HotelPOS $version -> $out"

# Checked before the long build: without the key the client installer could not be signed into latest.json and no
# terminal would accept the self-update.
if ((Test-Path $InnoCompiler) -and -not (Test-Path $VendorKey)) {
    throw "Vendor private key not found at $VendorKey (needed to sign updates\latest.json). Pass -VendorKey <file> or restore the key from its backup (docs/ops/08)."
}

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'HotelPOS.sln') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; nothing was published.' }
}

if (Test-Path $out) { Remove-Item -Recurse -Force $out }

$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:DebugType=None', '-p:DebugSymbols=false')
dotnet publish (Join-Path $root 'src\HotelPOS.Api') @common -o (Join-Path $out 'server')
if ($LASTEXITCODE -ne 0) { throw 'Publishing the API failed.' }
dotnet publish (Join-Path $root 'src\HotelPOS.Desktop') @common -o (Join-Path $out 'client')
if ($LASTEXITCODE -ne 0) { throw 'Publishing the desktop client failed.' }

# The runtime that actually ships, read from the published server rather than assumed from the SDK.
$signalR = Get-Item (Join-Path $out 'server\Microsoft.AspNetCore.SignalR.Core.dll')
$shipped = [Version]($signalR.VersionInfo.ProductVersion -split '[+-]')[0]
Write-Host "Bundled ASP.NET Core runtime: $shipped"
if ($shipped -lt $minimumAspNetCore) {
    $message = "The bundled ASP.NET Core runtime $shipped is older than $minimumAspNetCore (.NET 10 LTS is required). Install the latest .NET 10 SDK and publish again."
    if (-not $AllowOutdatedRuntime) { Remove-Item -Recurse -Force $out; throw $message }
    Write-Warning "$message This output is for local trials only."
    Set-Content (Join-Path $out 'NOT-FOR-RELEASE.txt') $message
}

if (Test-Path (Join-Path $out 'server\appsettings.Development.json')) {
    throw 'appsettings.Development.json must not be published.'
}

Copy-Item -Recurse (Join-Path $root 'scripts') (Join-Path $out 'server\scripts')
Set-Content (Join-Path $out 'version.txt') "HotelPOS $version, ASP.NET Core $shipped, built $(Get-Date -Format s)"

# Phase 26: PostgreSQL inside the server package (server\pgsql: bin, lib, share; pgAdmin, Stack Builder, docs and
# headers are left out). configure-server.ps1 creates the cluster and the HotelPOSDb service from it at install time.
if (-not $PgSource) {
    $candidate = Join-Path $root 'artifacts\pg-binaries\pgsql'
    if (Test-Path (Join-Path $candidate 'bin\postgres.exe')) {
        $PgSource = $candidate
    } else {
        $PgSource = Get-ChildItem "$env:ProgramFiles\PostgreSQL" -Directory -ErrorAction SilentlyContinue |
            Sort-Object { [int]($_.Name -replace '\D', '0') } -Descending |
            Where-Object { Test-Path (Join-Path $_.FullName 'bin\postgres.exe') } |
            Select-Object -First 1 -ExpandProperty FullName
    }
}
if (-not $PgSource) { throw 'No PostgreSQL to bundle: pass -PgSource <folder with bin, lib, share> or install PostgreSQL on the build PC.' }
$pgOut = Join-Path $out 'server\pgsql'
foreach ($part in 'bin', 'lib', 'share') {
    if (-not (Test-Path (Join-Path $PgSource $part))) { throw "PostgreSQL source $PgSource has no '$part' folder." }
    Copy-Item -Recurse (Join-Path $PgSource $part) (Join-Path $pgOut $part)
}
Get-ChildItem (Join-Path $pgOut 'bin') -Include 'pgAdmin*', 'stackbuilder*' -Recurse -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
foreach ($notice in 'server_license.txt', 'COPYRIGHT', 'COPYRIGHT.txt') {
    if (Test-Path (Join-Path $PgSource $notice)) { Copy-Item (Join-Path $PgSource $notice) $pgOut }
}
# The PostgreSQL binaries need the Visual C++ runtime, which the EDB installer would have installed: ship it app-local
# next to the binaries (Microsoft allows redistributing these DLLs that way), so a clean PC needs nothing else.
foreach ($dll in 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll', 'msvcp140_1.dll', 'msvcp140_2.dll') {
    $src = Join-Path $env:SystemRoot "System32\$dll"
    if (-not (Test-Path $src)) { throw "Visual C++ runtime file $dll not found in System32; install the VC++ 2015-2022 x64 redistributable on the build PC." }
    Copy-Item $src (Join-Path $pgOut "bin\$dll") -Force
}
$pgVersion = ((& (Join-Path $pgOut 'bin\postgres.exe') --version) -replace '^postgres \(PostgreSQL\) ', '').Trim()
Write-Host "Bundled PostgreSQL $pgVersion from $PgSource"
Add-Content (Join-Path $out 'version.txt') "PostgreSQL $pgVersion bundled (server\pgsql)"

# Microsoft's Visual C++ 2015-2022 x64 Redistributable, run silently by the server installer when the PC lacks a current
# one (initdb exits without a word otherwise). Downloaded here into the gitignored artifacts\cache (never committed),
# refused unless Authenticode says it is validly signed by Microsoft Corporation and its version is 14.38 or later.
$vcCache = Join-Path $root 'artifacts\cache\vc_redist.x64.exe'
New-Item -ItemType Directory -Force (Split-Path $vcCache) | Out-Null
try {
    Invoke-WebRequest 'https://aka.ms/vs/17/release/vc_redist.x64.exe' -OutFile "$vcCache.download" -UseBasicParsing
    Move-Item "$vcCache.download" $vcCache -Force
} catch {
    if (-not (Test-Path $vcCache)) { throw "Could not download vc_redist.x64.exe and there is no cached copy: $($_.Exception.Message)" }
    Write-Warning "Download of vc_redist.x64.exe failed ($($_.Exception.Message)); using the cached copy."
}
$vcSignature = Get-AuthenticodeSignature $vcCache
if ($vcSignature.Status -ne 'Valid' -or $vcSignature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
    Remove-Item $vcCache -Force
    throw "vc_redist.x64.exe is not validly signed by Microsoft Corporation (status $($vcSignature.Status)); refusing to bundle it."
}
$vcVersion = (Get-Item $vcCache).VersionInfo.ProductVersion
if ([Version]($vcVersion -replace '[^\d.]', '') -lt [Version]'14.38') { throw "vc_redist.x64.exe $vcVersion is older than 14.38." }
$vcHash = (Get-FileHash $vcCache -Algorithm SHA256).Hash
New-Item -ItemType Directory -Force (Join-Path $out 'prereq') | Out-Null
Copy-Item $vcCache (Join-Path $out 'prereq\vc_redist.x64.exe') -Force
Write-Host "Bundled vc_redist.x64.exe $vcVersion, signed by Microsoft Corporation, SHA-256 $vcHash"
Add-Content (Join-Path $out 'version.txt') "vc_redist.x64.exe $vcVersion SHA-256 $vcHash (prereq, run by the server installer when missing)"

if (Test-Path $InnoCompiler) {
    # The client installer first: the server hosts it under /updates/ (server\updates, which the server installer then
    # carries), and terminals older than latest.json's version download it from the server over the LAN.
    $installers = Join-Path $root 'artifacts\installers'
    & $InnoCompiler "/DAppVersion=$version" "/DPublishDir=$out" "/O$installers" (Join-Path $root 'installer\client.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed on client.iss.' }

    $clientSetup = Join-Path $installers "HotelPOS-Client-Setup-$version.exe"
    $updates = Join-Path $out 'server\updates'
    New-Item -ItemType Directory -Force $updates | Out-Null
    Copy-Item $clientSetup $updates
    [ordered] @{
        version = $version
        file    = Split-Path -Leaf $clientSetup
        sha256  = (Get-FileHash $clientSetup -Algorithm SHA256).Hash
        size    = (Get-Item $clientSetup).Length
    } | ConvertTo-Json | Set-Content (Join-Path $updates 'latest.json') -Encoding utf8

    # The vendor's signature over the manifest: the server advertises, and terminals install, only a signed latest.json.
    dotnet run --project (Join-Path $root 'tools\HotelPOS.LicenseGenerator') -c Release -- sign-update --private-key $VendorKey --manifest (Join-Path $updates 'latest.json')
    if ($LASTEXITCODE -ne 0) { throw 'Signing updates\latest.json failed; the installers were not built.' }

    & $InnoCompiler "/DAppVersion=$version" "/DPublishDir=$out" "/O$installers" (Join-Path $root 'installer\server.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed on server.iss.' }
} else {
    Write-Warning "Inno Setup not found at $InnoCompiler; the publish folders are ready but no installers were built."
}

Write-Host 'Done.'
