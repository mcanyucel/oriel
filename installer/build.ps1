#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the Oriel installer: publishes the app (Native AOT, win-x64) and compiles installer\oriel.iss.
.DESCRIPTION
    Output: artifacts\Oriel-<version>-setup.exe. The version comes from <Version> in src\Oriel.App\Oriel.App.csproj.
    Needs the .NET 10 SDK, Visual Studio's "Desktop development with C++" (for the AOT linker) and Inno Setup 6.6+.
.PARAMETER SkipPublish
    Reuse artifacts\publish from the last run and only recompile the installer.
#>
param([switch]$SkipPublish)
$ErrorActionPreference = 'Stop'

$root    = Split-Path $PSScriptRoot
$project = Join-Path $root 'src\Oriel.App\Oriel.App.csproj'
$publish = Join-Path $root 'artifacts\publish'

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $project" }

if (-not $SkipPublish) {
    # The AOT linker finds MSVC through vswhere.exe, which isn't on PATH outside a Developer prompt.
    $vsInstaller = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if (Test-Path $vsInstaller) { $env:PATH = "$vsInstaller;$env:PATH" }

    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
    dotnet publish $project -c Release -r win-x64 -o $publish
    if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)" }
}

$iscc = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found: winget install JRSoftware.InnoSetup' }

& $iscc /Qp "/DAppVersion=$version" "/DPublishDir=$publish" (Join-Path $PSScriptRoot 'oriel.iss')
if ($LASTEXITCODE) { throw "ISCC failed ($LASTEXITCODE)" }

Get-Item (Join-Path $root "artifacts\Oriel-$version-setup.exe")
