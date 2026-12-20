param([Parameter(Mandatory=$true)][string]$Destination, [switch]$VerifyOnly)
$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$manifest = Get-Content -LiteralPath (Join-Path $package 'manifest.json') -Raw | ConvertFrom-Json
if ($manifest.Version -notmatch '^[A-Za-z0-9._-]+$' -or $manifest.Version -in @('.','..')) { throw 'Invalid package version.' }
function Confirm-SafeDirectory([string]$Path) {
    $absolute = [IO.Path]::GetFullPath($Path)
    for ($item = [IO.DirectoryInfo]::new($absolute); $null -ne $item; $item = $item.Parent) {
        if ($item.Exists -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Redirected directories are not supported.' }
    }
    return $absolute
}
function Confirm-Manifest([string]$Root) {
    $prefix = $Root.TrimEnd('\') + '\'
    $expected = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $manifest.Files) {
        if ($file.Path -match '(^/|:|\\|(^|/)\.\.?(/|$))') { throw 'Unsafe package path.' }
        if (-not $expected.Add($file.Path) -or $file.Path -eq 'manifest.json') { throw 'Duplicate or reserved package path.' }
        $path = [IO.Path]::GetFullPath((Join-Path $Root $file.Path))
        if (-not $path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw 'Package path escapes its directory.' }
        [void](Confirm-SafeDirectory (Split-Path -Parent $path))
        $item = Get-Item -LiteralPath $path
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -ne $file.Bytes -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.SHA256) { throw 'Package file verification failed.' }
    }
    $extra = Get-ChildItem -LiteralPath $Root -Recurse -Force | Where-Object {
        if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $true }
        if ($_.PSIsContainer) { return $false }
        $relative = $_.FullName.Substring($prefix.Length).Replace('\','/')
        return $relative -ne 'manifest.json' -and -not $expected.Contains($relative)
    }
    if ($extra) { throw 'Unexpected files or redirected paths in the package or installation.' }
}
if (-not [Environment]::Is64BitOperatingSystem) { throw 'Windows x64 is required.' }
$runtime = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $runtime) { $standardRuntime = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'; if (Test-Path -LiteralPath $standardRuntime) { $runtime = Get-Command $standardRuntime } }
if (-not $runtime -or -not (& $runtime.Source --list-runtimes | Select-String '^Microsoft\.NETCore\.App 10\.')) { throw 'Install a trusted .NET 10 x64 runtime before launching this framework-dependent application.' }
$destinationRoot = Confirm-SafeDirectory $Destination
$installed = Join-Path $destinationRoot "PhotoArchive-$($manifest.Version)"
Confirm-Manifest $package
if ($VerifyOnly) { Confirm-Manifest $installed; Write-Output "Verified $installed"; return }
if (Test-Path -LiteralPath $installed) { throw 'This version already exists. Use VerifyOnly or install a different version.' }
New-Item -ItemType Directory -Path $installed | Out-Null
foreach ($file in $manifest.Files) {
    $source = Join-Path $package $file.Path
    $target = Join-Path $installed $file.Path
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    [IO.File]::Copy($source,$target,$false)
}
Confirm-Manifest $installed
[IO.File]::Copy((Join-Path $package 'manifest.json'),(Join-Path $installed 'manifest.json'),$false)
Write-Output "Installed and verified: $installed\app\PhotoArchive.Desktop.exe"
