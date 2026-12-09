param()
$ErrorActionPreference = 'Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script in an elevated PowerShell window.'
}
Get-NetFirewallRule -Group 'PhotoArchive Phase4A' -ErrorAction SilentlyContinue |
    Where-Object Name -Like 'PhotoArchive-Phase4A-*' |
    Remove-NetFirewallRule
