param([Parameter(Mandatory=$true)][string]$Destination, [switch]$VerifyOnly)
$ErrorActionPreference = 'Stop'
function Confirm-SafeDirectory([string]$Path) {
    $absolute = [IO.Path]::GetFullPath($Path)
    for ($item = [IO.DirectoryInfo]::new($absolute); $null -ne $item; $item = $item.Parent) {
        if ($item.Exists -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Redirected directories are not supported.' }
    }
    return $absolute
}
$package = Confirm-SafeDirectory ((Resolve-Path -LiteralPath $PSScriptRoot).Path)
$manifestPath = Join-Path $package 'manifest.json'
$manifestFile = Get-Item -LiteralPath $manifestPath
if ($manifestFile.PSIsContainer -or ($manifestFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid package manifest path.' }
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.Version -notmatch '^[A-Za-z0-9._-]+$' -or $manifest.Version -in @('.','..')) { throw 'Invalid package version.' }
if ($manifest.Platform -ne 'Windows x64' -or -not $manifest.Files) { throw 'This installer requires a Windows x64 PhotoArchive manifest.' }
foreach ($required in @('app/PhotoArchive.Desktop.exe','app/PhotoArchive.Desktop.dll','app/PhotoArchive.Desktop.runtimeconfig.json','app/PhotoArchive.Desktop.deps.json','Install-Windows.ps1','third-party/packages.json','signatures.json')) {
    if ($manifest.Files.Path -cnotcontains $required) { throw "The package manifest is missing a required file ($required)." }
}
$manifestDigest = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash
function Confirm-Manifest([string]$Root) {
    [void](Confirm-SafeDirectory $Root)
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
    $pending = New-Object 'System.Collections.Generic.Stack[string]'
    $pending.Push($Root)
    while ($pending.Count -gt 0) {
        $currentDirectory = $pending.Pop()
        foreach ($entry in Get-ChildItem -LiteralPath $currentDirectory -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected paths in the package or installation.' }
            if ($entry.PSIsContainer) { $pending.Push($entry.FullName); continue }
            $relative = $entry.FullName.Substring($prefix.Length).Replace('\','/')
            if ($relative -ne 'manifest.json' -and -not $expected.Contains($relative)) { throw 'Unexpected files in the package or installation.' }
        }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $Root 'manifest.json') -Algorithm SHA256).Hash -ne $manifestDigest) { throw 'Installed manifest differs from the package manifest.' }
}
function Test-X64Executable([string]$Path) {
    try {
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
        try {
            if ($reader.ReadUInt16() -ne 0x5a4d -or $reader.BaseStream.Length -lt 64) { return $false }
            $reader.BaseStream.Position = 60
            $offset = $reader.ReadInt32()
            if ($offset -lt 64 -or $offset -gt $reader.BaseStream.Length - 6) { return $false }
            $reader.BaseStream.Position = $offset
            return $reader.ReadUInt32() -eq 0x4550 -and $reader.ReadUInt16() -eq 0x8664
        } finally { $reader.Dispose() }
    } catch [IO.IOException] { return $false } catch [UnauthorizedAccessException] { return $false }
}
$destinationRoot = Confirm-SafeDirectory $Destination
if ($destinationRoot.Equals($package,[StringComparison]::OrdinalIgnoreCase) -or $destinationRoot.StartsWith($package.TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Choose an installation parent outside the package directory.' }
$installed = Join-Path $destinationRoot "PhotoArchive-$($manifest.Version)"
Confirm-Manifest $package
if ($VerifyOnly) { Confirm-Manifest $installed; Write-Output "Verified $installed"; return }
if (Test-Path -LiteralPath $installed) { throw 'This version already exists. Use VerifyOnly or install a different version.' }
if (-not [Environment]::Is64BitOperatingSystem) { throw 'Windows x64 is required.' }
$programFiles64 = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$hosts = @((Get-Command dotnet.exe -CommandType Application -All -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    (Join-Path $programFiles64 'dotnet/dotnet.exe'), (Join-Path $programFiles64 'dotnet/x64/dotnet.exe')) | ForEach-Object { $_ } | Select-Object -Unique
$runtime = $hosts | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) -and (Test-X64Executable $_) -and (& $_ --list-runtimes | Select-String '^Microsoft\.NETCore\.App 10\.') } | Select-Object -First 1
if (-not $runtime) { throw 'Install a trusted .NET 10 x64 runtime before installing this framework-dependent application.' }
foreach ($file in $manifest.Files) {
    if ((Join-Path $installed $file.Path).Length -ge 260) { throw 'Choose a shorter installation parent to keep installed paths under the Windows path limit.' }
}
New-Item -ItemType Directory -Path $destinationRoot -Force | Out-Null
[void](Confirm-SafeDirectory $destinationRoot)
$stage = Join-Path $destinationRoot ('.pa-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    foreach ($file in $manifest.Files) {
        $source = Join-Path $package $file.Path
        $target = Join-Path $stage $file.Path
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        [IO.File]::Copy($source,$target,$false)
    }
    [IO.File]::Copy($manifestPath,(Join-Path $stage 'manifest.json'),$false)
    Confirm-Manifest $stage
    [IO.Directory]::Move($stage,$installed)
    Confirm-Manifest $installed
} catch {
    throw "Installation could not be verified. Preserve the staged or installed directory for inspection ($stage). $($_.Exception.Message)"
}
Write-Output "Installed and verified: $installed\app\PhotoArchive.Desktop.exe"
Write-Output 'Next: open the installed app folder and double-click PhotoArchive.Desktop.exe. Choose a small photograph folder in guided setup.'
Write-Output 'Keep your workspace and photographs outside the application folder. See release.md and the repository beginner tutorial for help.'
