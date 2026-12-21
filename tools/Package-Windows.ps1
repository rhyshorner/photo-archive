param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')][string]$Version,
    [string]$BuildArtifacts = '.artifacts/completion/build',
    [string]$PackageCache = '.artifacts/packages',
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$releaseRoot = Join-Path $repo '.artifacts/release'
$package = Join-Path $releaseRoot "PhotoArchive-win-x64-$Version"
if (Test-Path -LiteralPath $package) { throw 'Choose a fresh package version to preserve existing artifacts.' }
New-Item -ItemType Directory -Path $package | Out-Null
$app = Join-Path $package 'app'
$publish = Join-Path $releaseRoot ('publish-' + [Guid]::NewGuid().ToString('N'))
$cache = (Resolve-Path -LiteralPath (Join-Path $repo $PackageCache)).Path
$build = (Resolve-Path -LiteralPath (Join-Path $repo $BuildArtifacts)).Path
$env:NUGET_PACKAGES = $cache
Push-Location $repo
try {
    & $Dotnet publish src/PhotoArchive.Desktop/PhotoArchive.Desktop.csproj -c Release --no-restore --no-self-contained --artifacts-path $build -o $publish -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed; retain the output directory for inspection.' }
} finally { Pop-Location }

# Reject any unexpected model/data/private catalogue assets. The local qualification build never bundles weights.
$forbidden = Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object { $_.Extension -in @('.onnx','.traineddata','.sqlite','.db','.gguf','.safetensors') }
if ($forbidden) { throw 'Unexpected private data or model file in publish output. Inspect the artifact before use.' }
# Framework-dependent publish contains native assets for multiple OSes. Retain the Windows x64
# runtime targets and all managed assemblies, using a fresh directory rather than deleting files.
New-Item -ItemType Directory -Path $app | Out-Null
Get-ChildItem -LiteralPath $publish -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $app }
Get-ChildItem -LiteralPath $publish -Directory | Where-Object Name -ne 'runtimes' | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $app -Recurse }
$runtimeTargets = Join-Path $publish 'runtimes'
if (Test-Path -LiteralPath $runtimeTargets) {
    $targetRoot = Join-Path $app 'runtimes'
    New-Item -ItemType Directory -Path $targetRoot | Out-Null
    Get-ChildItem -LiteralPath $runtimeTargets -Directory | Where-Object { $_.Name -in @('win-x64','win','any','win10-x64','win7-x64') } | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $targetRoot -Recurse }
}
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $package
Copy-Item -LiteralPath (Join-Path $repo 'docs/release.md') -Destination $package
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-Windows.ps1') -Destination $package

$notices = Join-Path $package 'third-party'
New-Item -ItemType Directory -Path $notices | Out-Null
$lock = Get-Content -Raw -LiteralPath (Join-Path $repo 'src/PhotoArchive.Desktop/packages.lock.json') | ConvertFrom-Json
$dependencies = $lock.dependencies.'net10.0'.PSObject.Properties
$appFiles = @(Get-ChildItem -LiteralPath $app -Recurse -File)
$appByName = $appFiles | Group-Object Name -AsHashTable -AsString
$appHashes = @{}
$matchedPayload = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$inventory = foreach ($item in $dependencies) {
    if (-not $item.Value.resolved) { continue }
    $id = $item.Name; $versionNumber = $item.Value.resolved
    $dir = Join-Path (Join-Path $cache $id.ToLowerInvariant()) $versionNumber
    $spec = Get-ChildItem -LiteralPath $dir -Filter '*.nuspec' -File | Select-Object -First 1
    [xml]$xml = Get-Content -LiteralPath $spec.FullName -Raw
    $meta = $xml.package.metadata
    $target = Join-Path $notices "$id-$versionNumber"
    New-Item -ItemType Directory -Path $target | Out-Null
    Copy-Item -LiteralPath $spec.FullName -Destination $target
    $licenseFiles = @(Get-ChildItem -LiteralPath $dir -Recurse -File | Where-Object { $_.Name -match '(?i)^(license|licence|copying|copyright|third.?party.?notices?|notice)' -and $_.Extension -notin @('.dll','.exe','.so','.a','.lib') })
    foreach ($file in $licenseFiles) {
        $relativePath = $file.FullName.Substring($dir.Length+1)
        $dest = Join-Path $target $relativePath
        New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $dest
    }
    $license = if ($meta.license -is [string]) { $meta.license } elseif ($meta.license) { $meta.license.InnerText } else { $meta.licenseUrl }
    $payload = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($cached in (Get-ChildItem -LiteralPath $dir -Recurse -File | Where-Object { $appByName.ContainsKey($_.Name) })) {
        foreach ($candidate in $appByName[$cached.Name]) {
            if ($candidate.Length -ne $cached.Length) { continue }
            if (-not $appHashes.ContainsKey($candidate.FullName)) {
                $appHashes[$candidate.FullName] = (Get-FileHash -LiteralPath $candidate.FullName -Algorithm SHA256).Hash
            }
            if ((Get-FileHash -LiteralPath $cached.FullName -Algorithm SHA256).Hash -eq $appHashes[$candidate.FullName]) {
                $relativePath = $candidate.FullName.Substring($app.Length+1).Replace('\','/')
                [void]$payload.Add($relativePath)
                [void]$matchedPayload.Add($relativePath)
            }
        }
    }
    [pscustomobject]@{ Package=$id; Version=$versionNumber; DeclaredLicense=$license; Copyright=[string]$meta.copyright;
        RetainedNoticeFiles=$licenseFiles.Count; FurtherNoticeReview=($licenseFiles.Count -eq 0);
        MatchedPackagedFiles=@($payload | Sort-Object) }
}
$inventory | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $notices 'packages.json') -Encoding UTF8
$unmatchedPayload = foreach ($file in $appFiles) {
    $name = $file.FullName.Substring($app.Length+1).Replace('\','/')
    if (-not $matchedPayload.Contains($name)) { $name }
}
@($unmatchedPayload) | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $notices 'unmatched-app-files.json') -Encoding UTF8
'Local qualification artifact. Packages without full notice text in the cache require redistribution review. External publication has not been authorised.' | Set-Content -LiteralPath (Join-Path $package 'LOCAL-QUALIFICATION.txt') -Encoding UTF8

$manifest = Get-ChildItem -LiteralPath $package -Recurse -File | Sort-Object FullName | ForEach-Object {
    [pscustomobject]@{ Path=$_.FullName.Substring($package.Length+1).Replace('\','/'); SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash; Bytes=$_.Length }
}
$sourceCommit = (& git -C $repo rev-parse HEAD).Trim()
$sourceDirty = [bool](& git -C $repo status --porcelain)
[pscustomobject]@{ Version=$Version; Platform='Windows x64'; Runtime='Framework-dependent .NET 10 x64'; SourceCommit=$sourceCommit; SourceDirty=$sourceDirty; Files=@($manifest) } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $package 'manifest.json') -Encoding UTF8
Write-Output "Local package prepared at $package"
