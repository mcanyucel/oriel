#Requires -Version 7
<#
.SYNOPSIS
    Connects to the phone (fixed port first, then mDNS, then wireless debugging -> switch to fixed port)
    and prints which connection is used. Run it after a phone reboot or when things look stuck.
.PARAMETER Reset
    Disconnect every wireless adb connection first. Does not restart the adb server
    (that would also drop Android Studio's devices); use 'adb kill-server' yourself if needed.
#>
[CmdletBinding()]
param([switch]$Reset, [switch]$Gui)

. "$PSScriptRoot\Common.ps1"

try {
    $config = Get-Config
    Initialize-Tools $config
    Write-Host "adb:    $script:AdbPath"
    Write-Host "scrcpy: $script:ScrcpyPath"

    if ($Reset) {
        Write-Log 'Disconnecting all wireless adb connections'
        Invoke-Adb @('disconnect') | Out-Null
    }

    $serial = Connect-Phone $config.device
    $model = (Invoke-Adb @('-s', $serial, 'shell', 'getprop ro.product.model')).Output
    Write-Host ''
    Write-Host "Connected: $serial ($model)" -ForegroundColor Green
    Write-Host ''
    Write-Host 'adb devices:'
    Get-AdbDevices | Format-Table -AutoSize | Out-String | Write-Host
}
catch {
    $msg = $_.Exception.Message
    try { Write-Log "ERROR: $msg" } catch { }
    if ($Gui) { Show-ErrorBox $msg } else { Write-Error $msg -ErrorAction Continue }
    exit 1
}
