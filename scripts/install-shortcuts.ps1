<#
.SYNOPSIS
    Creates Start menu shortcuts (folder "Phone Apps") for every app in config\profiles.json,
    plus "Phone - Connect" and "Phone - Status". Re-run after editing the config.
    App shortcuts run hidden (conhost --headless) and show errors in a message box.
    Without arguments it only prints usage.
.PARAMETER Install
    Create (or recreate) the shortcuts.
.PARAMETER Desktop
    With -Install: also put the app shortcuts on the desktop.
.PARAMETER Remove
    Remove the shortcuts.
#>
#Requires -Version 7
[CmdletBinding()]
param([switch]$Install, [switch]$Desktop, [switch]$Remove)

. "$PSScriptRoot\Common.ps1"

if (-not ($Install -xor $Remove)) {
    Write-Usage 'Manages the Start menu shortcuts (folder "Phone Apps") for the apps in config\profiles.json.' ([ordered]@{
        'install-shortcuts.ps1 -Install [-Desktop]' = 'Create or recreate them (re-run after editing the config). -Desktop also puts app shortcuts on the desktop.'
        'install-shortcuts.ps1 -Remove'             = 'Remove them.'
        'install-shortcuts.ps1 -?'                  = 'Full help.'
    })
    exit 0
}

$folder = Join-Path ([Environment]::GetFolderPath('Programs')) 'Phone Apps'
$desktopDir = [Environment]::GetFolderPath('Desktop')
$marker = 'scrcpy-launcher phase 0'

# Remove shortcuts created earlier by this script (identified by their description).
$shell = New-Object -ComObject WScript.Shell
$old = @(Get-ChildItem $folder -Filter *.lnk -ErrorAction SilentlyContinue) +
       @(Get-ChildItem $desktopDir -Filter *.lnk -ErrorAction SilentlyContinue)
foreach ($f in $old) {
    if ($shell.CreateShortcut($f.FullName).Description -like "*$marker*") { Remove-Item $f.FullName }
}
if ($Remove) {
    if ((Test-Path $folder) -and -not (Get-ChildItem $folder)) { Remove-Item $folder }
    Write-Host 'Shortcuts removed.'
    return
}

$config = Get-Config
Initialize-Tools $config
New-Item -ItemType Directory -Force -Path $folder | Out-Null

$pwsh = (Get-Command pwsh.exe).Source
$conhost = Join-Path $env:WINDIR 'System32\conhost.exe'
$icon = "$script:ScrcpyPath,0"

function New-Shortcut {
    param([string]$Path, [string]$Target, [string]$Arguments, [string]$Description)
    $l = $shell.CreateShortcut($Path)
    $l.TargetPath = $Target
    $l.Arguments = $Arguments
    $l.WorkingDirectory = $script:Root
    $l.IconLocation = $icon
    $l.Description = "$Description ($marker)"
    $l.Save()
    Write-Host "  $Path"
}

Write-Host 'Created:'
foreach ($app in $config.apps) {
    $name = Get-Setting @($app) 'name' $app.id
    $safe = ($name -replace '[\\/:*?"<>|]', '_')
    $launchArgs = "--headless `"$pwsh`" -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\launch.ps1`" -App $($app.id) -Gui"
    New-Shortcut (Join-Path $folder "$safe.lnk") $conhost $launchArgs "Open $name from the phone"
    if ($Desktop) { New-Shortcut (Join-Path $desktopDir "$safe.lnk") $conhost $launchArgs "Open $name from the phone" }
}

New-Shortcut (Join-Path $folder 'Phone - Connect.lnk') $pwsh `
    "-NoProfile -ExecutionPolicy Bypass -NoExit -File `"$PSScriptRoot\connect.ps1`" -Connect" 'Connect to the phone'
New-Shortcut (Join-Path $folder 'Phone - Status.lnk') $pwsh `
    "-NoProfile -ExecutionPolicy Bypass -NoExit -File `"$PSScriptRoot\status.ps1`" -Watch" 'Phone temperatures and battery'
