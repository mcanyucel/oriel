<#
.SYNOPSIS
    Opens one phone app in its own PC window (scrcpy virtual display).
.EXAMPLE
    .\launch.ps1 eksicep
.EXAMPLE
    .\launch.ps1 -Package org.wikipedia -Display 1000x1000/240
.PARAMETER App
    The "id" of an app in config\profiles.json.
.PARAMETER Package
    One-off launch of any installed app by package name, without a config entry.
    Uses the config's "defaults"; find packages with list-apps.ps1.
.PARAMETER Name
    Window title for -Package (default: the package name).
.PARAMETER Display
    Virtual display size/DPI for -Package, e.g. 1000x1000/240 (default: the config's defaults).
.PARAMETER Gui
    Show errors in a message box (used by the Start menu shortcuts, which have no console).
.PARAMETER ReconnectMinutes
    After the connection drops mid-session (phone left Wi-Fi range, etc.), keep trying to
    reconnect and reopen the window for this long before giving up.
#>
#Requires -Version 7
# SPDX-License-Identifier: GPL-3.0-or-later
[CmdletBinding(DefaultParameterSetName = 'App')]
param(
    [Parameter(Position = 0, ParameterSetName = 'App')][string]$App,
    [Parameter(Mandatory, ParameterSetName = 'Package')]
    [ValidatePattern('^[A-Za-z][\w]*(\.[A-Za-z_][\w]*)+$')][string]$Package,
    [Parameter(ParameterSetName = 'Package')][string]$Name,
    [Parameter(ParameterSetName = 'Package')][string]$Display,
    [switch]$Gui,
    [int]$ReconnectMinutes = 15
)

. "$PSScriptRoot\Common.ps1"

function Get-ScrcpyArgs {
    param($Config, $AppProfile, [string]$Serial)

    $src = @($AppProfile, (Get-Setting @($Config) 'defaults'))
    $a = [System.Collections.Generic.List[string]]::new()

    $a.Add("--serial=$Serial")

    $display = Get-Setting $src 'display' '720x1000/240'
    $a.Add("--new-display=$display")

    $start = if (Get-Setting $src 'forceRestart' $false) { "+$($AppProfile.package)" } else { $AppProfile.package }
    $a.Add("--start-app=$start")

    if (-not (Get-Setting $src 'audio' $false))              { $a.Add('--no-audio') }
    if (Get-Setting $src 'turnScreenOff' $true)              { $a.Add('--turn-screen-off') }
    if (Get-Setting $src 'keepActive' $true)                 { $a.Add('--keep-active') }
    if (Get-Setting $src 'noSystemDecorations' $false)       { $a.Add('--no-vd-system-decorations') }
    if (Get-Setting $src 'alwaysOnTop' $false)               { $a.Add('--always-on-top') }
    if ($v = Get-Setting $src 'imePolicy')                   { $a.Add("--display-ime-policy=$v") }
    if ($v = Get-Setting $src 'videoCodec')                  { $a.Add("--video-codec=$v") }
    if ($v = Get-Setting $src 'videoBitRate')                { $a.Add("--video-bit-rate=$v") }
    if ($v = Get-Setting $src 'maxFps')                      { $a.Add("--max-fps=$v") }

    $a.Add("--window-title=$(Get-Setting @($AppProfile) 'name' $AppProfile.id)")
    $win = Get-Setting @($AppProfile) 'window'
    if ($win) {
        foreach ($k in 'x', 'y', 'width', 'height') {
            if ($win.PSObject.Properties[$k]) { $a.Add("--window-${k}=$($win.$k)") }
        }
    }

    # extraArgs: defaults first, then the app's own (later flags win in scrcpy).
    foreach ($s in @((Get-Setting @($Config) 'defaults'), $AppProfile)) {
        if ($s -and $s.PSObject.Properties['extraArgs']) { foreach ($x in $s.extraArgs) { $a.Add([string]$x) } }
    }
    $a.ToArray()
}

function Show-Usage {
    Write-Usage 'Opens one phone app in its own PC window.' ([ordered]@{
        'launch.ps1 <app-id>'                                          = 'Open an app from config\profiles.json (list below).'
        'launch.ps1 -Package <pkg> [-Name <title>] [-Display WxH/DPI]' = "Open any installed app once, using the config's defaults."
        'launch.ps1 -?'                                                = 'Full help.'
    })
    $cfg = $null
    try {
        $cfg = Get-Config
        Write-Host 'Configured apps:'
        $cfg.apps | ForEach-Object {
            [pscustomobject]@{ Id = $_.id; Name = (Get-Setting @($_) 'name' $_.id); Package = $_.package }
        } | Format-Table -AutoSize | Out-String | Write-Host
    }
    catch {
        Write-Host "(No apps listed: $($_.Exception.Message))" -ForegroundColor Yellow
        Write-Host ''
    }
    $firstId = if ($cfg -and $cfg.apps) { @($cfg.apps)[0].id } else { 'eksicep' }
    Write-Host 'Examples:'
    Write-Host "  launch.ps1 $firstId"
    Write-Host '  launch.ps1 -Package org.wikipedia'
    Write-Host '  launch.ps1 -Package org.wikipedia -Name Wikipedia -Display 1000x1000/240'
    Write-Host ''
    Write-Host 'Find package names with: list-apps.ps1 <filter>'
}

if ($PSCmdlet.ParameterSetName -eq 'App' -and -not $App) {
    Show-Usage
    exit 0
}

try {
    $config = Get-Config
    if ($PSCmdlet.ParameterSetName -eq 'Package') {
        # Ad-hoc profile; everything else comes from "defaults".
        $appProfile = [pscustomobject]@{ id = $Package; name = $(if ($Name) { $Name } else { $Package }); package = $Package }
        if ($Display) { $appProfile | Add-Member -NotePropertyName display -NotePropertyValue $Display }
    }
    else {
        $appProfile = Find-App $config $App
    }
    Initialize-Tools $config
    $sessionLog = Join-Path $script:LogDir "$($appProfile.id).log"
    # scrcpy prints UTF-8 (app names like "ekşicep"); without this the log gets mojibake.
    try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

    $serial = $null
    $deadline = $null   # set when a running session drops; retry until then
    try {
    while ($true) {
        try {
            $serial = Connect-Phone $config.device
        }
        catch {
            if ($deadline -and (Get-Date) -lt $deadline) {
                Write-Log "Phone not back yet; retrying in 10 s (until $($deadline.ToString('HH:mm')))"
                Start-Sleep -Seconds 10
                continue
            }
            throw
        }
        Invoke-PhoneWake $serial   # virtual displays stay black while the phone sleeps
        $scrcpyArgs = Get-ScrcpyArgs $config $appProfile $serial
        Write-Log "Launching '$($appProfile.id)': scrcpy $($scrcpyArgs -join ' ')"

        $started = Get-Date
        $ErrorActionPreference = 'Continue'
        "`n===== $(Get-Date -Format s) =====" | Add-Content -Path $sessionLog -Encoding utf8
        & $script:ScrcpyPath @scrcpyArgs *>> $sessionLog
        $code = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        $ran = (Get-Date) - $started
        Write-Log "'$($appProfile.id)' exited with code $code after $([int]$ran.TotalSeconds) s"

        # scrcpy exit codes: 0 = closed normally, 1 = failed to start, 2 = device disconnected.
        if ($code -eq 0) { break }
        if ($code -eq 2 -and $ran.TotalSeconds -ge 10) {
            $deadline = (Get-Date).AddMinutes($ReconnectMinutes)
            Write-Log "Connection dropped; will keep reconnecting until $($deadline.ToString('HH:mm'))"
        }
        if ($deadline -and (Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 5
            continue
        }
        $tail = (Get-Content $sessionLog -Tail 8 -ErrorAction SilentlyContinue) -join "`n"
        throw "scrcpy exited with code $code.`n`n$tail`n`nFull log: $sessionLog"
    }
    }
    finally {
        if ($serial) { try { Invoke-PhoneSleepIfIdle $serial } catch { } }
    }
}
catch {
    $msg = $_.Exception.Message
    try { Write-Log "ERROR: $msg" } catch { }
    if ($Gui) { Show-ErrorBox $msg } else { Write-Error $msg -ErrorAction Continue }
    exit 1
}
