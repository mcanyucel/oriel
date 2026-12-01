<#
.SYNOPSIS
    Shows phone temperatures (thermal HAL), throttling status and battery.
    Without arguments it only prints usage.
.EXAMPLE
    .\status.ps1 -Once       # one reading
    .\status.ps1 -Watch      # one line every 10 s until Ctrl+C
#>
#Requires -Version 7
# SPDX-License-Identifier: GPL-3.0-or-later
[CmdletBinding()]
param([switch]$Once, [switch]$Watch, [int]$Interval = 10)

. "$PSScriptRoot\Common.ps1"

if (-not ($Once -or $Watch)) {
    Write-Usage 'Shows phone throttling status, temperatures and battery.' ([ordered]@{
        'status.ps1 -Once'                      = 'One detailed reading.'
        'status.ps1 -Watch [-Interval <sec>]'   = 'One line every 10 s (or <sec>) until Ctrl+C.'
        'status.ps1 -?'                         = 'Full help.'
    })
    exit 0
}

$statusNames = 'none', 'light', 'moderate', 'severe', 'critical', 'emergency', 'shutdown'

function Get-PhoneHealth {
    param([string]$Serial)

    $thermal = (Invoke-Adb @('-s', $Serial, 'shell', 'dumpsys thermalservice')).Output
    $battery = (Invoke-Adb @('-s', $Serial, 'shell', 'dumpsys battery')).Output

    $status = if ($thermal -match 'Thermal Status: (\d+)') { [int]$Matches[1] } else { -1 }

    # Only the live HAL section, not the cached one.
    $hal = $thermal
    if ($thermal -match '(?s)Current temperatures from HAL:(.*?)(Current cooling devices|$)') { $hal = $Matches[1] }
    $temps = foreach ($m in [regex]::Matches($hal, 'Temperature\{mValue=(-?[\d.]+), mType=(-?\d+), mName=([^,]+), mStatus=(\d+)\}')) {
        $v = [double]$m.Groups[1].Value
        if ($v -eq 0) { continue }   # unused sensors (e.g. SUBBAT on single-battery phones)
        [pscustomobject]@{ Name = $m.Groups[3].Value; Celsius = $v; Status = [int]$m.Groups[4].Value }
    }

    $bat = @{}
    foreach ($k in 'level', 'temperature', 'current now', 'status') {
        if ($battery -match "(?m)^\s*$([regex]::Escape($k)): (-?\d+)") { $bat[$k] = [int]$Matches[1] }
    }
    $powered = @(foreach ($src in 'AC', 'USB', 'Wireless') { if ($battery -match "(?m)^\s*$src powered: true") { $src } })

    [pscustomobject]@{
        Time      = Get-Date
        Status    = $status
        Temps     = @($temps)
        Level     = $bat['level']
        BatteryC  = if ($bat.ContainsKey('temperature')) { $bat['temperature'] / 10 } else { $null }
        CurrentMa = $bat['current now']
        Charging  = if ($powered) { $powered -join '+' } else { 'no' }
    }
}

function Get-StatusColor([int]$s) { if ($s -ge 3) { 'Red' } elseif ($s -ge 2) { 'Yellow' } elseif ($s -ge 1) { 'DarkYellow' } else { 'Green' } }
function Get-StatusName([int]$s) { if ($s -ge 0 -and $s -lt $statusNames.Count) { $statusNames[$s] } else { 'unknown' } }

try {
    $config = Get-Config
    Initialize-Tools $config
    $serial = Connect-Phone $config.device

    if (-not $Watch) {
        $h = Get-PhoneHealth $serial
        Write-Host "Throttling: $($h.Status) ($(Get-StatusName $h.Status))" -ForegroundColor (Get-StatusColor $h.Status)
        $h.Temps | Sort-Object Celsius -Descending | Format-Table Name, Celsius, Status -AutoSize | Out-String | Write-Host
        Write-Host "Battery: $($h.Level)%  $($h.BatteryC) C  $($h.CurrentMa) mA  charging: $($h.Charging)"
        return
    }

    Write-Host "Polling every $Interval s, Ctrl+C to stop."
    while ($true) {
        try {
            $h = Get-PhoneHealth $serial
            $t = ($h.Temps | ForEach-Object { '{0} {1:0.0}' -f $_.Name, $_.Celsius }) -join '  '
            $line = '{0:HH:mm:ss}  throttle={1}  {2}  |  bat {3}% {4} C {5} mA ({6})' -f `
                $h.Time, (Get-StatusName $h.Status), $t, $h.Level, $h.BatteryC, $h.CurrentMa, $h.Charging
            Write-Host $line -ForegroundColor (Get-StatusColor $h.Status)
        }
        catch {
            Write-Host "$(Get-Date -Format HH:mm:ss)  lost connection: $($_.Exception.Message); reconnecting..." -ForegroundColor Red
            try { $serial = Connect-Phone $config.device } catch { }
        }
        Start-Sleep -Seconds $Interval
    }
}
catch {
    Write-Error $_.Exception.Message -ErrorAction Continue
    exit 1
}
