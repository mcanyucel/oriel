# SPDX-License-Identifier: GPL-3.0-or-later
# Builds the phone-side media helper (src/oriel/Media.java) into src/Oriel.Core/Phone/oriel-media.dex, which Oriel
# embeds and pushes to the phone. The dex is committed, so building Oriel itself needs no Android SDK; run this
# only after changing the Java code. Oriel compares the phone's copy by hash, so a phone with an older helper gets
# the new one by itself (only where the person installed it).
# Needs a JDK (javac) and the Android SDK's build-tools and a platform (android.jar).
[CmdletBinding()]
param(
    [string]$Sdk = ($env:ANDROID_HOME ?? $env:ANDROID_SDK_ROOT ?? (Join-Path $env:LOCALAPPDATA 'Android\Sdk'))
)
$ErrorActionPreference = 'Stop'

$platform = Get-ChildItem (Join-Path $Sdk 'platforms') -Directory |
    Where-Object { Test-Path (Join-Path $_.FullName 'android.jar') } |
    Sort-Object { [version](($_.Name -replace '^android-', '') -replace '^(\d+)$', '$1.0') } | Select-Object -Last 1
$buildTools = Get-ChildItem (Join-Path $Sdk 'build-tools') -Directory |
    Where-Object { Test-Path (Join-Path $_.FullName 'd8.bat') } |
    Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $platform -or -not $buildTools) { throw "No Android platform or build-tools under $Sdk" }
$androidJar = Join-Path $platform.FullName 'android.jar'
$d8 = Join-Path $buildTools.FullName 'd8.bat'

# d8.bat runs %JAVA_HOME%\bin\java; a JAVA_HOME left behind by an uninstalled JDK breaks it. Use the java on PATH.
if (-not $env:JAVA_HOME -or -not (Test-Path (Join-Path $env:JAVA_HOME 'bin\java.exe'))) {
    $javaHome = (& java -XshowSettings:properties -version 2>&1 | Select-String 'java\.home = (.+)$').Matches[0].Groups[1].Value.Trim()
    $env:JAVA_HOME = $javaHome
}

$out = Join-Path ([IO.Path]::GetTempPath()) "oriel-media-build"
Remove-Item $out -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory -Force "$out\classes", "$out\dex" | Out-Null

$sources = @(Get-ChildItem (Join-Path $PSScriptRoot 'src') -Recurse -Filter *.java | ForEach-Object FullName)
& javac --release 11 -classpath $androidJar -d "$out\classes" $sources
if ($LASTEXITCODE) { throw 'javac failed' }

$classes = @(Get-ChildItem "$out\classes" -Recurse -Filter *.class | ForEach-Object FullName)
& $d8 --release --min-api 30 --lib $androidJar --output "$out\dex" $classes
if ($LASTEXITCODE) { throw 'd8 failed' }

$target = Join-Path $PSScriptRoot '..\src\Oriel.Core\Phone\oriel-media.dex'
Copy-Item "$out\dex\classes.dex" $target -Force
Write-Host "Built $((Resolve-Path $target).Path) ($((Get-Item $target).Length) bytes) with $($platform.Name), build-tools $($buildTools.Name)"
