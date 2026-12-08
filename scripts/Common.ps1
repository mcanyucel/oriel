#Requires -Version 7
# SPDX-License-Identifier: GPL-3.0-or-later
# Shared helpers for the Phase 0 scripts. Dot-source it: . "$PSScriptRoot\Common.ps1"

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:Root       = Split-Path $PSScriptRoot -Parent
# The app (src/Oriel.App) keeps the config in %APPDATA%\Oriel and copies this repo's config there on its
# first run. Once that copy exists, the scripts use it too, so the app and the shortcuts never disagree.
$script:AppConfig  = Join-Path $env:APPDATA 'Oriel\profiles.json'
$script:ConfigPath = if (Test-Path $script:AppConfig) { $script:AppConfig } else { Join-Path $script:Root 'config\profiles.json' }
$script:LogDir     = Join-Path $script:Root 'logs'
$script:LogFile    = Join-Path $script:LogDir 'launcher.log'
$script:AdbPath    = $null
$script:ScrcpyPath = $null

# ---------------------------------------------------------------- logging / UI

function Write-Log {
    param([Parameter(Mandatory)][string]$Message)
    if (-not (Test-Path $script:LogDir)) { New-Item -ItemType Directory -Path $script:LogDir | Out-Null }
    $line = '{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}' -f (Get-Date), $PID, $Message
    Add-Content -Path $script:LogFile -Value $line -Encoding utf8
    Write-Host $Message
}

# Prints a short usage screen. $Commands: ordered hashtable of 'command line' = 'what it does'.
function Write-Usage {
    param([Parameter(Mandatory)][string]$Summary, [Parameter(Mandatory)][System.Collections.Specialized.OrderedDictionary]$Commands)
    Write-Host $Summary -ForegroundColor Cyan
    Write-Host ''
    Write-Host 'Usage:'
    foreach ($k in $Commands.Keys) {
        Write-Host "  $k"
        Write-Host "      $($Commands[$k])" -ForegroundColor DarkGray
    }
    Write-Host ''
}

function Show-ErrorBox {
    param([Parameter(Mandatory)][string]$Message)
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show($Message, 'Oriel',
        [System.Windows.Forms.MessageBoxButtons]::OK,
        [System.Windows.Forms.MessageBoxIcon]::Error) | Out-Null
}

# ---------------------------------------------------------------- config

function Get-Config {
    if (-not (Test-Path $script:ConfigPath)) {
        throw "Config not found: $script:ConfigPath`nCopy config\profiles.example.json to config\profiles.json and edit it."
    }
    Get-Content -Path $script:ConfigPath -Raw -Encoding utf8 | ConvertFrom-Json
}

# Returns a property value from the first object that has it (app profile first, then defaults).
function Get-Setting {
    param([object[]]$Sources, [Parameter(Mandatory)][string]$Name, $Default = $null)
    foreach ($s in $Sources) {
        if ($null -ne $s -and $s.PSObject.Properties[$Name]) { return $s.$Name }
    }
    return $Default
}

function Find-App {
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Id)
    $app = $Config.apps | Where-Object { $_.id -eq $Id } | Select-Object -First 1
    if (-not $app) {
        $known = ($Config.apps | ForEach-Object id) -join ', '
        throw "Unknown app '$Id'. Known: $known"
    }
    $app
}

# ---------------------------------------------------------------- tools

# Resolves adb and scrcpy. Prefers the Android SDK's adb so that Android Studio and scrcpy
# share one adb server (different adb versions kill each other's server).
function Initialize-Tools {
    param($Config)

    $adbCandidates = @(
        (Get-Setting @($Config) 'adbPath'),
        $(if ($env:ANDROID_HOME)     { Join-Path $env:ANDROID_HOME 'platform-tools\adb.exe' }),
        $(if ($env:ANDROID_SDK_ROOT) { Join-Path $env:ANDROID_SDK_ROOT 'platform-tools\adb.exe' }),
        (Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'),
        (Get-Command adb.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
    ) | Where-Object { $_ -and (Test-Path $_) }
    $script:AdbPath = $adbCandidates | Select-Object -First 1
    if (-not $script:AdbPath) { throw 'adb.exe not found. Install Android platform-tools or set "adbPath" in the config.' }

    $scrcpyCandidates = @(
        (Get-Setting @($Config) 'scrcpyPath'),
        (Get-Command scrcpy.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
    ) | Where-Object { $_ -and (Test-Path $_) }
    $script:ScrcpyPath = $scrcpyCandidates | Select-Object -First 1
    if (-not $script:ScrcpyPath) { throw 'scrcpy.exe not found. Install it (winget install Genymobile.scrcpy) or set "scrcpyPath" in the config.' }

    # scrcpy honours this and will not use its bundled adb.
    $env:ADB = $script:AdbPath
}

# Runs adb with a hard timeout and returns { ExitCode, Output } (stdout+stderr, trimmed).
function Invoke-Adb {
    param([Parameter(Mandatory)][string[]]$Arguments, [int]$TimeoutSec = 15)

    $psi = [System.Diagnostics.ProcessStartInfo]::new($script:AdbPath)
    foreach ($a in $Arguments) { $psi.ArgumentList.Add($a) }
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError  = $true
    $psi.UseShellExecute        = $false
    $psi.CreateNoWindow         = $true

    $p = [System.Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEndAsync()
    $err = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($TimeoutSec * 1000)) {
        try { $p.Kill($true) } catch { }
        throw "adb $($Arguments -join ' ') timed out after $TimeoutSec s"
    }
    [void][System.Threading.Tasks.Task]::WaitAll(@($out, $err), 2000)
    [pscustomobject]@{
        ExitCode = $p.ExitCode
        Output   = ("$($out.Result)`n$($err.Result)").Trim()
    }
}

# ---------------------------------------------------------------- device discovery

function Get-AdbDevices {
    $list = foreach ($line in ((Invoke-Adb @('devices')).Output -split "`r?`n")) {
        if ($line -match '^(\S+)\s+(device|offline|unauthorized|authorizing|connecting|recovery|sideload)\s*$') {
            [pscustomobject]@{ Serial = $Matches[1]; State = $Matches[2] }
        }
    }
    @($list)
}

function Get-MdnsServices {
    $list = foreach ($line in ((Invoke-Adb @('mdns', 'services')).Output -split "`r?`n")) {
        if ($line -match '^(\S+)\s+(_adb[\w-]*\._tcp)\.?\s+(\S+:\d+)\s*$') {
            [pscustomobject]@{ Name = $Matches[1]; Type = $Matches[2]; Address = $Matches[3] }
        }
    }
    @($list)
}

function Connect-AdbAddress {
    param([Parameter(Mandatory)][string]$Address)
    try {
        $r = Invoke-Adb @('connect', $Address) -TimeoutSec 10
        if ($r.Output -notmatch 'connected to') { return $false }   # also matches "already connected to"
        $s = Invoke-Adb @('-s', $Address, 'get-state') -TimeoutSec 5
        return ($s.Output -eq 'device')
    } catch {
        return $false
    }
}

function Test-AdbAlive {
    param([Parameter(Mandatory)][string]$Serial)
    try { (Invoke-Adb @('-s', $Serial, 'shell', 'echo ok') -TimeoutSec 4).Output -eq 'ok' } catch { $false }
}

function Get-PhoneIp {
    param([Parameter(Mandatory)][string]$Serial)
    $r = Invoke-Adb @('-s', $Serial, 'shell', 'ip -4 -o addr show wlan0') -TimeoutSec 5
    if ($r.Output -match 'inet (\d+\.\d+\.\d+\.\d+)') { return $Matches[1] }
    $null
}

# ---------------------------------------------------------------- phone screen
# Virtual displays only render while the phone is awake (locked is fine, asleep is not).
# With --new-display scrcpy does not wake the phone, so launch.ps1 wakes it; scrcpy's
# --keep-active then stops it from timing out (including the lock screen's own few-second
# timeout, which ignores the normal screen timeout setting) and --turn-screen-off darkens the panel.
# Note: pressing the phone's power button during a session really puts it to sleep -> black window.

function Invoke-PhoneWake {
    param([Parameter(Mandatory)][string]$Serial)
    Invoke-Adb @('-s', $Serial, 'shell', 'input keyevent KEYCODE_WAKEUP') | Out-Null
}

function Test-OtherSessions {
    $me = $PID
    # Windows opened by the app (or anything else) count too; our own scrcpy has already exited here.
    if (Get-Process scrcpy -ErrorAction SilentlyContinue) { return $true }
    @(Get-CimInstance Win32_Process -Filter "Name = 'pwsh.exe'" |
        Where-Object { $_.ProcessId -ne $me -and $_.CommandLine -like '*launch.ps1*' }).Count -gt 0
}

# After the last session closes: scrcpy turns the phone screen back on as it exits. If nobody
# unlocked the phone meanwhile, put it back to sleep.
function Invoke-PhoneSleepIfIdle {
    param([Parameter(Mandatory)][string]$Serial)
    if (Test-OtherSessions) { return }
    Start-Sleep -Milliseconds 1500   # let scrcpy's own cleanup finish first
    $kg = (Invoke-Adb @('-s', $Serial, 'shell', 'dumpsys window | grep -m1 isKeyguardShowing') -TimeoutSec 5).Output
    if ($kg -match 'isKeyguardShowing=true') {
        Invoke-Adb @('-s', $Serial, 'shell', 'input keyevent KEYCODE_SLEEP') -TimeoutSec 5 | Out-Null
        Write-Log 'Last session closed and phone is locked: put it back to sleep'
    }
}

# Makes sure the phone is reachable and returns the adb serial to use (prefers ip:port).
# Order: fixed port -> mDNS fixed port (IP changed) -> wireless-debugging (TLS) connection,
# which is switched to the fixed port when device.autoTcpip is true (needed after every reboot).
function Connect-Phone {
    param([Parameter(Mandatory)]$Device)

    $hwSerial  = $Device.serial
    $port      = [int](Get-Setting @($Device) 'port' 5555)
    $autoTcpip = [bool](Get-Setting @($Device) 'autoTcpip' $true)
    $ip        = Get-Setting @($Device) 'ip'
    $target    = if ($ip) { "${ip}:$port" } else { $null }

    # 1. Fixed port, already connected or reconnectable.
    if ($target) {
        $hit = Get-AdbDevices | Where-Object Serial -eq $target
        # adb keeps listing a vanished phone as "device" for a while, so check it actually answers.
        if ($hit -and $hit.State -eq 'device' -and (Test-AdbAlive $target)) { return $target }
        if ($hit) {
            Write-Log "Dropping stale '$($hit.State)' entry for $target"
            Invoke-Adb @('disconnect', $target) | Out-Null
        }
        if (Connect-AdbAddress $target) { Write-Log "Connected to $target"; return $target }
    }

    $services = Get-MdnsServices | Where-Object { $_.Name -like "adb-$hwSerial-*" }

    # 2. Fixed port at a different IP (DHCP gave the phone a new address).
    $plain = $services | Where-Object Type -eq '_adb._tcp' | Select-Object -First 1
    if ($plain -and $plain.Address -ne $target -and (Connect-AdbAddress $plain.Address)) {
        Write-Log "Phone found at $($plain.Address) via mDNS. Update device.ip in $script:ConfigPath (or add a DHCP reservation)."
        return $plain.Address
    }

    # 3. Wireless debugging (TLS) connection.
    $tls = Get-AdbDevices | Where-Object { $_.Serial -like "adb-$hwSerial-*" -and $_.State -eq 'device' } |
        Select-Object -First 1 -ExpandProperty Serial
    if (-not $tls) {
        $tlsSvc = $services | Where-Object Type -eq '_adb-tls-connect._tcp' | Select-Object -First 1
        if ($tlsSvc -and (Connect-AdbAddress $tlsSvc.Address)) { $tls = $tlsSvc.Address }
    }
    if (-not $tls) {
        throw ("Phone not reachable.`n`n" +
               "- Is the phone on the same Wi-Fi?`n" +
               "- Is 'Wireless debugging' on? (Settings > Developer options)`n" +
               "- After a reboot it may be off; turn it on and try again.`n`n" +
               "Log: $script:LogFile")
    }
    if (-not $autoTcpip) { Write-Log "Using wireless debugging connection $tls"; return $tls }

    $phoneIp = Get-PhoneIp $tls
    if (-not $phoneIp) { Write-Log "Could not read phone IP; staying on $tls"; return $tls }

    Write-Log "Switching phone to fixed port $port (via $tls)"
    Invoke-Adb @('-s', $tls, 'tcpip', "$port") | Out-Null
    $newTarget = "${phoneIp}:$port"
    foreach ($i in 1..10) {
        Start-Sleep -Seconds 1
        if (Connect-AdbAddress $newTarget) {
            if ($phoneIp -ne $ip) { Write-Log "Note: phone IP is $phoneIp, config says '$ip'." }
            Write-Log "Connected to $newTarget"
            return $newTarget
        }
    }
    Write-Log "Fixed port did not come up; falling back to $tls"
    $tls
}
