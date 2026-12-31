# Dry run unless -Execute is supplied. Run from any directory with Windows PowerShell 5.1+.
[CmdletBinding()]
param(
    [switch]$Execute,
    [switch]$DevelopmentBuilds,
    [switch]$KeepDesktop,
    [switch]$GalleryFixtures,
    [switch]$IncludeSyntheticFixtures,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$AcceptanceRun,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$SupersededRun,
    [string[]]$WorkspacePath = @(),
    [string[]]$ProtectedPath = @(),
    [string]$CurrentRelease = 'engineering-rc-6',
    [string]$PreviousRelease = 'engineering-rc-5',
    [string[]]$RollbackRelease = @('completion-preview-11','engineering-rc-1','engineering-rc-2','engineering-rc-3','engineering-rc-4')
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd('\')
$artifacts = Join-Path $root '.artifacts'
if ($KeepDesktop -and !$DevelopmentBuilds) { throw '-KeepDesktop requires -DevelopmentBuilds.' }
if ($GalleryFixtures -and (!$AcceptanceRun -or !$IncludeSyntheticFixtures)) {
    throw 'Gallery cleanup requires a specific acceptance run and -IncludeSyntheticFixtures.'
}
if ($DevelopmentBuilds -and ($AcceptanceRun -or $IncludeSyntheticFixtures)) {
    throw 'Select a single cleanup scope.'
}
if ($SupersededRun -and ($AcceptanceRun -or $IncludeSyntheticFixtures -or $GalleryFixtures -or
    $DevelopmentBuilds -or $CurrentRelease -notmatch '^engineering-rc-[0-9]+$')) {
    throw 'Select only the superseded engineering package cleanup scope.'
}
function Within([string]$parent, [string]$child) {
    return $child.Equals($parent, [StringComparison]::OrdinalIgnoreCase) -or
        $child.StartsWith($parent.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}
function Assert-PlainPath([string]$path) {
    for ($part = $path; $part; $part = [IO.Path]::GetDirectoryName($part)) {
        if ((Test-Path -LiteralPath $part) -and ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Refusing a redirected path.'
        }
    }
}
Assert-PlainPath $root
if (-not (Test-Path -LiteralPath (Join-Path $root 'PhotoArchive.slnx'))) { throw 'Repository root not found.' }
# Enumeration inspects names/attributes only, never photograph or sidecar contents.
if (-not ('PhotoArchiveCleanupTree' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Collections.Generic;
public static class PhotoArchiveCleanupTree {
    public static long Footprint(string root) {
        long bytes = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(@"\\?\" + root));
        while (pending.Count > 0) {
            foreach (var entry in pending.Pop().EnumerateFileSystemInfos()) {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var child = entry as DirectoryInfo;
                if (child != null) pending.Push(child);
                else bytes += ((FileInfo)entry).Length;
            }
        }
        return bytes;
    }
    public static List<FileInfo> Files(string root) {
        var result = new List<FileInfo>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0) {
            var directory = pending.Pop();
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Redirected directory; retain for manual review.");
            foreach (var entry in directory.EnumerateFileSystemInfos()) {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Redirected entry; retain for manual review.");
                var child = entry as DirectoryInfo;
                if (child != null) pending.Push(child);
                else result.Add((FileInfo)entry);
            }
        }
        return result;
    }
}
'@
}
function Measure-Repository {
    $bytes = [PhotoArchiveCleanupTree]::Footprint($root)
    if ($bytes -gt 20GB) { Write-Warning 'Repository exceeds the 20 GiB persistent limit.' }
    elseif ($bytes -ge 18GB) { Write-Warning 'Repository at or above 18 GiB. Prefer at or below 16 GiB.' }
    return $bytes
}
$before = Measure-Repository
if ($Execute) {
    foreach ($process in Get-Process -Name PhotoArchive.Desktop,dotnet,testhost,MSBuild -ErrorAction SilentlyContinue) {
        if (($DevelopmentBuilds -or $GalleryFixtures) -and $process.Name -eq 'PhotoArchive.Desktop' -and $process.Path -and
            ((Within (Join-Path $artifacts 'irc2') $process.Path) -or (Within (Join-Path $artifacts 'irc3') $process.Path) -or
            ($DevelopmentBuilds -and (Within (Join-Path $artifacts 'irc4') $process.Path)))) { continue }
        throw 'Close PhotoArchive and stop builds/tests before cleanup. Ollama may remain running.'
    }
}
$protected = New-Object 'System.Collections.Generic.List[string]'
function Protect([string]$path) {
    if (-not [string]::IsNullOrWhiteSpace($path)) {
        $protected.Add([IO.Path]::GetFullPath($path).TrimEnd('\'))
    }
}
foreach ($relative in @('irc2','irc3','irc4','irc5','irc6','rc2-acceptance','owner-acceptance','user-tutorial','manual-review-catalogue',
    'exiftool','semantic-model','ocr','geography','phase6a/models','phase6a/photos','phase6b/models',
    'ai-evaluation/models','ai-evaluation/runtime','packages','maintenance')) {
    Protect (Join-Path $artifacts $relative)
}
foreach ($version in @($CurrentRelease,$PreviousRelease) + $RollbackRelease) {
    if ($version -notmatch '^[a-z0-9-]+$') { throw 'Invalid release name.' }
    Protect (Join-Path $artifacts "release/PhotoArchive-win-x64-$version")
}
foreach ($path in $ProtectedPath) { Protect $path }
$localProtection = Join-Path $artifacts 'maintenance/protected-paths.txt'
if (Test-Path -LiteralPath $localProtection) {
    foreach ($path in Get-Content -LiteralPath $localProtection) { Protect $path }
}
foreach ($scope in @('Process','User','Machine')) {
    foreach ($entry in [Environment]::GetEnvironmentVariables($scope).GetEnumerator()) {
        if ($entry.Key -match '^(PHOTOARCHIVE_(EXIFTOOL|CLIP_MODEL|OCR_DATA|FACE_MODEL|FACIAL_MODEL|GEO_PACK|AU_GEO_PACK)|OLLAMA_MODELS)$') {
            Protect $entry.Value
        }
    }
}
$workspaces = @($WorkspacePath)
if ($env:LOCALAPPDATA) {
    $default = Join-Path $env:LOCALAPPDATA 'PhotoArchive'
    Protect $default
    if (!$AcceptanceRun -and !$DevelopmentBuilds -and !$SupersededRun) { $workspaces += $default }
}
foreach ($workspace in $workspaces) {
    Protect $workspace
    $settings = Join-Path $workspace 'workspace-settings.json'
    if (Test-Path -LiteralPath $settings) {
        $preferences = Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json
        if ($preferences.Components) {
            foreach ($component in $preferences.Components.PSObject.Properties) { Protect $component.Value }
        }
        Protect $preferences.DefaultBackup
    }
}
# Protect every tracked file and non-ignored uncommitted file, including user additions.
$gitFiles = @(& git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard)
if ($LASTEXITCODE -ne 0) { throw 'Cannot establish Git file protection.' }
foreach ($file in $gitFiles) { Protect (Join-Path $root $file) }
# Native smoke pointers identify retained fixtures, even when the application is closed.
foreach ($parent in @('inventory-tests','phase6a','phase6b','phase6c')) {
    $directory = Join-Path $artifacts $parent
    if (Test-Path -LiteralPath $directory) {
        foreach ($pointer in Get-ChildItem -LiteralPath $directory -File -Filter '*workspace.txt') {
            $value = (Get-Content -LiteralPath $pointer.FullName -Raw).Trim()
            if ([IO.Path]::IsPathRooted($value)) { Protect $value }
        }
    }
}
$candidates = New-Object 'System.Collections.Generic.List[object]'
function Candidate([string]$relative, [string]$kind) {
    $path = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (-not (Within $root $path) -or $path -eq $root -or $path -eq $artifacts) { throw 'Unsafe cleanup root.' }
    if (Test-Path -LiteralPath $path) { $candidates.Add([pscustomobject]@{Path=$path;Kind=$kind}) }
}
if ($DevelopmentBuilds) {
    foreach ($parent in @('src','tests','tools')) {
        if ($KeepDesktop -and $parent -eq 'src') { continue }
        foreach ($project in Get-ChildItem -LiteralPath (Join-Path $root $parent) -Directory) {
            if (Test-Path -LiteralPath (Join-Path $project.FullName "$($project.Name).csproj")) {
                Candidate "$parent/$($project.Name)/bin/Release" 'Build'
            }
        }
    }
} elseif ($SupersededRun) {
    $scratch = '.artifacts/superseded'
    Assert-PlainPath (Join-Path $root $scratch)
    if (!(Test-Path -LiteralPath (Join-Path $root "$scratch/.cleanup-disposable") -PathType Leaf)) {
        throw 'Expected a marked superseded package staging directory.'
    }
    $trial = Join-Path $root $scratch
    $oldPackage = Join-Path $trial "PhotoArchive-win-x64-$CurrentRelease"
    $oldInstall = Join-Path $trial "PhotoArchive-$CurrentRelease"
    $reference = Join-Path $artifacts "rc3-acceptance/$SupersededRun/manifest.json"
    $active = Join-Path $artifacts "release/PhotoArchive-win-x64-$CurrentRelease/manifest.json"
    foreach ($item in $reference,$active,$oldPackage,$oldInstall) { Assert-PlainPath $item }
    $digest = (Get-FileHash -LiteralPath $reference).Hash
    if ((Get-Content -LiteralPath $reference -Raw | ConvertFrom-Json).Version -ne $CurrentRelease -or
        $digest -eq (Get-FileHash -LiteralPath $active).Hash -or
        $digest -ne (Get-FileHash -LiteralPath "$oldPackage/manifest.json").Hash -or
        $digest -ne (Get-FileHash -LiteralPath "$oldInstall/manifest.json").Hash -or
        (Get-FileHash -LiteralPath "$oldPackage/Install-Windows.ps1").Hash -ne (Get-FileHash -LiteralPath "$PSScriptRoot/Install-Windows.ps1").Hash) {
        throw 'Superseded package, installer or retained manifest mismatch.'
    }
    & "$oldPackage/Install-Windows.ps1" -Destination $trial -VerifyOnly
    Candidate "$scratch/PhotoArchive-win-x64-$CurrentRelease" 'SupersededPackage'
    Candidate "$scratch/PhotoArchive-$CurrentRelease" 'SupersededPackage'
} elseif ($AcceptanceRun) {
    # An isolated run never selects other builds, releases, fixtures or evidence.
    if ($GalleryFixtures) {
        foreach ($name in @('gallery','diagnostics','empty','setup','onboarding','sample','collections','feedback')) {
            $fixture = ".artifacts/rc3-acceptance/$AcceptanceRun/$name"
            Assert-PlainPath (Join-Path $root $fixture)
            if (Test-Path -LiteralPath (Join-Path $root "$fixture/.cleanup-disposable") -PathType Leaf) {
                Candidate $fixture 'Gallery'
            }
        }
    }
    $scratch = ".artifacts/rc3-acceptance/$AcceptanceRun/scratch"
    Assert-PlainPath (Join-Path $root $scratch)
    if (Test-Path -LiteralPath (Join-Path $root "$scratch/.cleanup-disposable") -PathType Leaf) {
        Candidate $scratch 'Synthetic'
    }
} else {
foreach ($parent in @('src','tools','tests')) {
    foreach ($project in Get-ChildItem -LiteralPath (Join-Path $root $parent) -Directory) {
        foreach ($output in @('bin','obj')) { Candidate "$parent/$($project.Name)/$output" 'Build' }
    }
}
foreach ($relative in @('completion/build','manual-diagnosis/bin','manual-diagnosis/obj',
    'phase1-ui-seed/bin','phase1-ui-seed/obj','phase2-check/bin','phase2-check/obj',
    'phase2-validator/bin','phase3-check/bin','phase3-check/obj','phase3b-profile/bin','phase3b-profile/obj',
    'phase5c/corrections-bin','phase5c/diagnosis/bin','phase5c/diagnosis/obj',
    'phase5d1/bin','phase5d1/desktop-bin','phase5d2/desktop-bin','phase5d34/desktop-bin',
    'phase5e/desktop-bin','phase6a/desktop-bin','phase6b/desktop-bin','phase6c/build',
    'ai-evaluation/release-verification')) { Candidate ".artifacts/$relative" 'Build' }
foreach ($project in @('PhotoArchive.Application','PhotoArchive.Desktop')) {
    foreach ($output in @('bin','obj')) { Candidate ".artifacts/phase0-checkpoint/src/$project/$output" 'Build' }
}
foreach ($output in @('bin','obj')) { Candidate ".artifacts/phase0-checkpoint/tests/PhotoArchive.ArchitectureTests/$output" 'Build' }
$release = Join-Path $artifacts 'release'
if (Test-Path -LiteralPath $release) {
    foreach ($directory in Get-ChildItem -LiteralPath $release -Directory) {
        if ($directory.Name -match '^publish-[a-f0-9]{32}$') { Candidate ".artifacts/release/$($directory.Name)" 'Build' }
        elseif ($directory.Name -match '^PhotoArchive-win-x64-(completion-preview-\d+|engineering-rc-\d+)$') {
            $version = $directory.Name.Substring('PhotoArchive-win-x64-'.Length)
            # Unknown/newer releases are retained until the operator updates the retention pair.
            $superseded = $false
            if ($version -match '^engineering-rc-(\d+)$' -and $CurrentRelease -match '^engineering-rc-(\d+)$') {
                $superseded = [int]($version -replace '^engineering-rc-','') -le [int]($CurrentRelease -replace '^engineering-rc-','')
            } elseif ($version -match '^completion-preview-(\d+)$') {
                $superseded = [int]$Matches[1] -le 11
            }
            if ($superseded) { Candidate ".artifacts/release/$($directory.Name)" 'Package' }
        }
    }
}
foreach ($relative in @('i9','i10','i11','irc1','rc2/initial-installation','rc2/initial-package')) {
    Candidate ".artifacts/$relative" 'Package'
}
$installTests = Join-Path $artifacts 'completion/install-test'
if (Test-Path -LiteralPath $installTests) {
    foreach ($directory in Get-ChildItem -LiteralPath $installTests -Directory) {
        if ($directory.Name -match '^PhotoArchive-completion-preview-\d+$') { Candidate ".artifacts/completion/install-test/$($directory.Name)" 'Package' }
    }
}
Candidate '.artifacts/http-cache' 'Cache'
Candidate '.artifacts/nuget-scratch' 'Cache'
# Exact duplicate acquisition archive; retain the extracted runtime, models and acquisition record.
$runtime = Join-Path $artifacts 'ai-evaluation/runtime/ollama.exe'
if (Test-Path -LiteralPath $runtime) { Candidate '.artifacts/ai-evaluation/acquisition/ollama-windows-amd64.zip' 'Archive' }
if ($IncludeSyntheticFixtures) {
    $fixtures = Join-Path $artifacts 'inventory-tests'
    if (Test-Path -LiteralPath $fixtures) {
        foreach ($directory in Get-ChildItem -LiteralPath $fixtures -Directory) {
            if ($directory.Name -match '^[a-f0-9]{32}$' -and
                (Test-Path -LiteralPath (Join-Path $directory.FullName '.cleanup-disposable'))) {
                Candidate ".artifacts/inventory-tests/$($directory.Name)" 'Synthetic'
            }
        }
        foreach ($benchmark in @('performance','binary-performance','metadata-performance')) {
            $benchmarkRoot = Join-Path $fixtures $benchmark
            if (Test-Path -LiteralPath $benchmarkRoot) {
                foreach ($directory in Get-ChildItem -LiteralPath $benchmarkRoot -Directory) {
                    if ($directory.Name -match '^[a-f0-9]{32}$' -and
                        (Test-Path -LiteralPath (Join-Path $directory.FullName '.cleanup-disposable'))) {
                        Candidate ".artifacts/inventory-tests/$benchmark/$($directory.Name)" 'Synthetic'
                    }
                }
            }
        }
    }
    if (Test-Path -LiteralPath (Join-Path $artifacts 'phase6c/scale-desktop/.cleanup-disposable')) {
        Candidate '.artifacts/phase6c/scale-desktop' 'Synthetic'
    }
}
}
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$evidenceRoot = Join-Path $artifacts "maintenance/evidence/$stamp"
$removed = [long]0
$eligible = [long]0
$removedCount = 0
$archiveNumber = 0
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
foreach ($candidate in $candidates) {
    $path = $candidate.Path
    $relative = $path.Substring($root.Length + 1)
    if ($protected | Where-Object { (Within $path $_) -or (Within $_ $path) } | Select-Object -First 1) {
        Write-Output "RETAIN protected: $relative"; continue
    }
    try {
        try {
            Assert-PlainPath $path
            $item = Get-Item -LiteralPath $path -Force
            if ($item.PSIsContainer) { $files = [PhotoArchiveCleanupTree]::Files($path) }
            else { $files = @($item) }
        } catch {
            Write-Output "RETAIN inaccessible/redirected: $relative"; continue
        }
        # Never infer that a workspace or recovery environment is disposable from its age.
        $unsafe = $false
        $size = [long]0
        $gallery = $candidate.Kind -eq 'Gallery'
        $baseline = $null
        $fixtureName = Split-Path $path -Leaf
        if ($gallery -and $fixtureName -in @('gallery','diagnostics','sample','collections','feedback')) {
            $baselinePath = Join-Path $path 'baseline.json'
            if (!(Test-Path -LiteralPath $baselinePath -PathType Leaf)) { throw 'Missing gallery baseline.' }
            $baseline = Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json
        }
        foreach ($file in $files) {
            $size += $file.Length
            $local = $file.FullName.Substring($path.Length)
            # These two exact payloads have passed the installer's full file and manifest check.
            if ($candidate.Kind -eq 'SupersededPackage') { continue }
            if ($gallery) {
                if ($local -match '^\\(archive|rendering)\\[^\\]+\.(jpg|png)$' -or ($fixtureName -eq 'sample' -and $local -eq '\gamma.png') -or
                    ($fixtureName -eq 'gallery' -and $local -eq '\archive\sample-0000.png.xmp' -and $baseline.PSObject.Properties['sample-0000.png.xmp']) -or
                    ($fixtureName -eq 'diagnostics' -and $local -eq '\archive\review.jpg.xmp' -and $baseline.PSObject.Properties['review.jpg'])) {
                    $entry = $baseline.PSObject.Properties[$file.Name]
                    if (!$entry -or (Get-FileHash -LiteralPath $file.FullName).Hash -ne $entry.Value) { $unsafe = $true }
                } elseif ($local -eq '\catalogue\workspace-settings.json' -or ($fixtureName -in @('setup','onboarding') -and $local -eq '\workspace-settings.json')) {
                    $settings = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
                    $exif = Join-Path $artifacts 'exiftool\exiftool-13.66_64\exiftool.exe'
                    $clip = Join-Path $artifacts 'semantic-model\clip-vit-base-patch32'
                    $english = Join-Path $path 'components\english-87416418657359cb625c412a48b6e1d6d41c29bd'
                    if ($settings.DefaultBackup -or $settings.Draft -or @($settings.Components.PSObject.Properties | Where-Object {
                        $_.Value -and !(($_.Name -eq 'PHOTOARCHIVE_EXIFTOOL' -and $_.Value -eq $exif) -or
                            ($_.Name -eq 'PHOTOARCHIVE_CLIP_MODEL' -and $_.Value.Replace('/','\') -eq $clip) -or
                            ($_.Name -eq 'PHOTOARCHIVE_OCR_DATA' -and $_.Value -eq $english))
                    }).Count) { $unsafe = $true }
                } elseif ($fixtureName -eq 'gallery' -and $local -eq '\catalogue\operations.jsonl' -and $baseline.PSObject.Properties['sample-0000.png.xmp']) {
                    # Processing fixtures can contain resumed jobs and expected malformed-image warnings.
                    $outcomes = @{}
                    foreach ($line in Get-Content -LiteralPath $file.FullName) {
                        $entry = (ConvertFrom-Json $line).Event
                        if (!$entry.JobId -or $entry.Outcome -notin @('Claimed','Completed')) { $unsafe = $true }
                        $outcomes[$entry.JobId] = $entry.Outcome
                    }
                    if (!$outcomes.Count -or @($outcomes.Values | Where-Object { $_ -ne 'Completed' }).Count) { $unsafe = $true }
                } elseif ($fixtureName -in @('setup','onboarding') -and $local -eq '\operations.jsonl') {
                    $events = @(Get-Content -LiteralPath $file.FullName | ForEach-Object { (ConvertFrom-Json $_).Event })
                    if ($events.Count -ne 2 -or $events[0].Outcome -ne 'Claimed' -or $events[1].Outcome -ne 'Completed' -or $events[1].Errors) { $unsafe = $true }
                } elseif ($fixtureName -eq 'onboarding' -and $local -eq '\components\english-87416418657359cb625c412a48b6e1d6d41c29bd\eng.traineddata') {
                    if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne '7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2') { $unsafe = $true }
                } elseif ($local -notmatch '^\\(\.cleanup-disposable|baseline\.json|catalogue\\catalogue\.sqlite|catalogue\.sqlite)$') {
                    $unsafe = $true
                }
                continue
            }
            if ($AcceptanceRun -and $local -notmatch '^\\(\.cleanup-disposable|catalogue\.sqlite|operations\.jsonl)$') { $unsafe = $true }
            if ($file.Name -eq 'workspace-settings.json' -or $local -match '(?i)[\\/][^\\/]*(backup|recovery|journal)[^\\/]*([\\/]|$)') { $unsafe = $true }
            if ($candidate.Kind -ne 'Synthetic' -and ($file.Name -match '(?i)\.(sqlite|db)(-wal|-shm|-journal)?$|\.(onnx|gguf|safetensors|traineddata|jpe?g|png|tiff?|webp|dng|xmp)$')) { $unsafe = $true }
        }
        if ($unsafe) { Write-Output "RETAIN workspace/data/recovery: $relative"; continue }
        $eligible += $size
        if (-not $Execute) { Write-Output ("WOULD REMOVE {0:N3} GiB: {1}" -f ($size / 1GB),$relative); continue }
        # Keep compact reports and release/licence identities before removing their historical payload.
        if ($candidate.Kind -in @('Package','Synthetic','Gallery','SupersededPackage')) {
            New-Item -ItemType Directory -Path $evidenceRoot -Force | Out-Null
            $archiveNumber++
            $evidenceFile = Join-Path $evidenceRoot ("{0:D5}.zip" -f $archiveNumber)
            $zip = [IO.Compression.ZipFile]::Open($evidenceFile, [IO.Compression.ZipArchiveMode]::Create)
            try {
              $origin = $zip.CreateEntry('cleanup-origin.txt')
              $writer = New-Object IO.StreamWriter($origin.Open())
              try { $writer.Write($relative) } finally { $writer.Dispose() }
              foreach ($file in $files) {
                $local = $file.FullName.Substring($path.Length).TrimStart('\')
                $retain = if ($candidate.Kind -in @('Package','SupersededPackage')) {
                    $local -match '(?i)(^|\\)(manifest\.json|signatures\.json|release\.md|third-party\\.*)$'
                } else { $file.DirectoryName -eq $path -and $file.Extension -in @('.json','.trx','.csv','.txt') }
                if ($retain) {
                    if ($file.Length -gt 16MB) { throw 'Oversized evidence; retain for manual review.' }
                    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $local.Replace('\','/')) | Out-Null
                }
              }
            } finally { $zip.Dispose() }
            # ZIP entries preserve long licence filenames without extending Windows filesystem paths.
            $zip = [IO.Compression.ZipFile]::OpenRead($evidenceFile)
            try {
                foreach ($entry in $zip.Entries) {
                    if ($entry.FullName -eq 'cleanup-origin.txt') { continue }
                    $original = Join-Path $path $entry.FullName
                    $stream = $entry.Open(); $sha = [Security.Cryptography.SHA256]::Create()
                    try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
                    finally { $stream.Dispose(); $sha.Dispose() }
                    if ((Get-FileHash -LiteralPath $original).Hash -ne $hash) { throw 'Evidence copy verification failed.' }
                }
            } finally { $zip.Dispose() }
        }
        # Recheck resolved absolute boundaries immediately before a native PowerShell deletion.
        Assert-PlainPath $path
        if (-not (Within $root $path) -or $path -eq $root -or $path -eq $artifacts) { throw 'Unsafe deletion target.' }
        Remove-Item -LiteralPath $path -Recurse -Force
        $removed += $size; $removedCount++
        Write-Output ("REMOVED {0:N3} GiB: {1}" -f ($size / 1GB),$relative)
    } catch {
        throw "Cleanup stopped at $relative. $($_.Exception.Message)"
    }
}
$after = if ($Execute) { Measure-Repository } else { $before }
[pscustomobject]@{Execute=[bool]$Execute;BeforeBytes=$before;AfterBytes=$after;EligibleBytes=$eligible;RemovedBytes=$removed;RemovedDirectories=$removedCount;Evidence=if($Execute){$evidenceRoot}else{$null}}
