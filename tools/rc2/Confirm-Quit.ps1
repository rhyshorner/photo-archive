param([Parameter(Mandatory)][int]$DesktopId)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Desktop.ps1"
$desktop = Get-Process -Id $DesktopId
Confirm-DesktopQuit
