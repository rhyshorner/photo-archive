param()
$ErrorActionPreference = 'Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script in an elevated PowerShell window.'
}
$repository = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$runtime = Join-Path $repository '.artifacts/ai-evaluation/runtime'
if (-not (Test-Path -LiteralPath (Join-Path $runtime 'ollama.exe'))) {
    throw 'The approved portable runtime is missing.'
}
# Split the routable address spaces around IPv4 and IPv6 loopback.
$remote = @('0.0.0.0-126.255.255.255', '128.0.0.0-255.255.255.255',
    '::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff')
$executables = @(Get-ChildItem -LiteralPath $runtime -Recurse -File -Filter '*.exe')
foreach ($executable in $executables) {
    if (($executable.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'Runtime executable links are unsupported.'
    }
    $relative = $executable.FullName.Substring($runtime.Length).TrimStart('\')
    $name = 'PhotoArchive-Phase4A-' + ($relative -replace '[^a-zA-Z0-9.-]', '_')
    $existing = Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue
    if ($existing) {
        $filter = $existing | Get-NetFirewallApplicationFilter
        if ($filter.Program -ne $executable.FullName) {
            throw "An existing rule has an unexpected executable path ($name)."
        }
        $existing | Set-NetFirewallRule -Enabled True -Direction Outbound -Action Block -Profile Any
        $existing | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $remote
    }
    else {
        $parameters = @{
            Name = $name
            DisplayName = $name
            Group = 'PhotoArchive Phase4A'
            Direction = 'Outbound'
            Action = 'Block'
            Enabled = 'True'
            Profile = 'Any'
            Program = $executable.FullName
            RemoteAddress = $remote
        }
        New-NetFirewallRule @parameters | Out-Null
    }
}
Get-NetFirewallProfile | Select-Object Name, Enabled, AllowLocalFirewallRules
Get-NetFirewallRule -Group 'PhotoArchive Phase4A' | Select-Object Name, Enabled, Direction, Action
