#Requires -Version 7
<#
.SYNOPSIS
    Lists apps installed on the phone (display name + package), optionally filtered.
.EXAMPLE
    .\list-apps.ps1 wiki
#>
[CmdletBinding()]
param([Parameter(Position = 0)][string]$Filter)

. "$PSScriptRoot\Common.ps1"

try {
    $config = Get-Config
    Initialize-Tools $config
    $serial = Connect-Phone $config.device

    $ErrorActionPreference = 'Continue'
    $lines = & $script:ScrcpyPath "--serial=$serial" --list-apps 2>&1 | ForEach-Object { "$_" }
    $ErrorActionPreference = 'Stop'

    # App lines look like " * Name   package" (system) or " - Name   package" (user).
    # Long names wrap: the package then sits alone on the next line.
    $apps = [System.Collections.Generic.List[object]]::new()
    $pendingName = $null
    foreach ($l in $lines) {
        if ($l -match '^\s([*-])\s+(.+?)\s{2,}(\S+)\s*$') {
            $apps.Add([pscustomobject]@{ System = ($Matches[1] -eq '*'); Name = $Matches[2]; Package = $Matches[3] }); $pendingName = $null
        }
        elseif ($l -match '^\s([*-])\s+(.+?)\s*$') { $pendingName = @($Matches[1], $Matches[2]) }
        elseif ($pendingName -and $l -match '^\s+(\S+)\s*$') {
            $apps.Add([pscustomobject]@{ System = ($pendingName[0] -eq '*'); Name = $pendingName[1]; Package = $Matches[1] }); $pendingName = $null
        }
    }

    $result = $apps | Where-Object { -not $Filter -or $_.Name -match $Filter -or $_.Package -match $Filter }
    $result | Sort-Object System, Name | Format-Table Name, Package, System -AutoSize
}
catch {
    Write-Error $_.Exception.Message -ErrorAction Continue
    exit 1
}
