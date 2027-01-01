param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')][string]$Version,
    [string]$BuildArtifacts = '.artifacts/completion/build',
    [string]$PackageCache = '.artifacts/packages',
    [string]$Dotnet = 'dotnet',
    [switch]$UseReleaseBuild,
    [string]$GuideImages,
    [string]$ApprovedSigningCertificateThumbprint,
    [string]$TimestampServer
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$releaseRoot = Join-Path $repo '.artifacts/release'
$signingCertificate = $null
if ([bool]$ApprovedSigningCertificateThumbprint -ne [bool]$TimestampServer) { throw 'Supply both the approved certificate thumbprint and approved timestamp server, or neither.' }
if ($ApprovedSigningCertificateThumbprint) {
    if (& git -C $repo status --porcelain) { throw "Signing requires a clean source commit." }
    if ($ApprovedSigningCertificateThumbprint -notmatch '^[0-9A-Fa-f]{40,64}$' -or $TimestampServer -notmatch '^https?://') { throw 'Invalid signing identity or timestamp URL.' }
    $signingCertificate = Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.Thumbprint -eq $ApprovedSigningCertificateThumbprint -and $_.HasPrivateKey }
    if (@($signingCertificate).Count -ne 1) { throw 'The approved code-signing certificate with private key was not found in CurrentUser\My.' }
}
$package = Join-Path $releaseRoot "PhotoArchive-win-x64-$Version"
if (Test-Path -LiteralPath $package) { throw 'Choose a fresh package version to preserve existing artifacts.' }
New-Item -ItemType Directory -Path $package | Out-Null
$app = Join-Path $package 'app'
$publish = Join-Path $releaseRoot ('publish-' + [Guid]::NewGuid().ToString('N'))
$cache = (Resolve-Path -LiteralPath (Join-Path $repo $PackageCache)).Path
$env:NUGET_PACKAGES = $cache
if ($UseReleaseBuild) {
    if ($signingCertificate) { throw 'Use the standard publish workflow for signing.' }
    $publish = (Resolve-Path -LiteralPath (Join-Path $repo 'src/PhotoArchive.Desktop/bin/Release/net10.0')).Path
    if (!(Test-Path -LiteralPath (Join-Path $publish 'PhotoArchive.Desktop.exe') -PathType Leaf)) { throw 'Missing desktop release build.' }
} else {
    $build = (Resolve-Path -LiteralPath (Join-Path $repo $BuildArtifacts)).Path
    Push-Location $repo
    try {
        & $Dotnet publish src/PhotoArchive.Desktop/PhotoArchive.Desktop.csproj -c Release --no-restore --no-self-contained --artifacts-path $build -o $publish -p:UseSharedCompilation=false
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed; retain the output directory for inspection.' }
    } finally { Pop-Location }
}

# Reject any unexpected model/data/private catalogue assets. The local qualification build never bundles weights.
$forbidden = Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object { $_.Extension -in @('.onnx','.traineddata','.sqlite','.db','.gguf','.safetensors') }
if ($forbidden) { throw 'Unexpected private data or model file in publish output. Inspect the artifact before use.' }
# Framework-dependent publish contains native assets for multiple OSes. Retain the Windows x64
# runtime targets and all managed assemblies, using a fresh directory rather than deleting files.
New-Item -ItemType Directory -Path $app | Out-Null
Get-ChildItem -LiteralPath $publish -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $app }
Get-ChildItem -LiteralPath $publish -Directory | Where-Object Name -notin 'runtimes','user-guide' | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $app -Recurse }
$runtimeTargets = Join-Path $publish 'runtimes'
if (Test-Path -LiteralPath $runtimeTargets) {
    $targetRoot = Join-Path $app 'runtimes'
    New-Item -ItemType Directory -Path $targetRoot | Out-Null
    Get-ChildItem -LiteralPath $runtimeTargets -Directory | Where-Object { $_.Name -in @('win-x64','win','any','win10-x64','win7-x64') } | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $targetRoot -Recurse }
}
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $package
$notes = if ($Version -in 'engineering-rc-7','phase16a-validation') { 'docs/phase-16a-notes.md' } else { 'docs/release.md' }
Copy-Item -LiteralPath (Join-Path $repo $notes) -Destination (Join-Path $package 'release.md')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-Windows.ps1') -Destination $package
if ($Version -in 'engineering-rc-4','engineering-rc-5','engineering-rc-6','engineering-rc-7','phase16a-validation') {
    if ($Version -eq 'engineering-rc-4') {
        Copy-Item -LiteralPath (Join-Path $repo 'docs/rc4-notes.md') -Destination $package
    }
    $guide = New-Item -ItemType Directory -Path (Join-Path $package 'user-guide')
    Get-ChildItem -LiteralPath (Join-Path $repo 'docs/user-guide') -Filter '*.md' -File |
        Where-Object Name -ne 'usability-observations.md' | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $guide }
    if ($GuideImages) {
        $images = (Resolve-Path -LiteralPath $GuideImages).Path
        $target = New-Item -ItemType Directory -Path (Join-Path $guide 'images')
        foreach ($chapter in Get-ChildItem -LiteralPath $guide -Filter '*.md' -File) {
            $image = Join-Path $images "$($chapter.BaseName).png"
            if (!(Test-Path -LiteralPath $image -PathType Leaf)) { continue }
            Copy-Item -LiteralPath $image -Destination $target
            $lines = [IO.File]::ReadAllLines($chapter.FullName)
            $caption = $lines[0].TrimStart('#',' ')
            $illustration = "![$caption](images/$($chapter.BaseName).png)"
            [IO.File]::WriteAllLines($chapter.FullName, @($lines[0],'',$illustration) + $lines[1..($lines.Length-1)])
        }
    }
}

$signatures = foreach ($relative in @('app/PhotoArchive.Desktop.exe','app/PhotoArchive.Desktop.dll','app/PhotoArchive.Application.dll','app/PhotoArchive.Infrastructure.dll','Install-Windows.ps1')) {
    $file = Join-Path $package $relative
    if ($signingCertificate) {
        $signed = Set-AuthenticodeSignature -LiteralPath $file -Certificate $signingCertificate -HashAlgorithm SHA256 -TimestampServer $TimestampServer
        if ($signed.Status -ne 'Valid' -or $signed.SignerCertificate.Thumbprint -ne $signingCertificate.Thumbprint -or -not $signed.TimeStamperCertificate) {
            throw "Signature or trusted timestamp verification failed for $relative."
        }
    }
    $verifiedSignature = Get-AuthenticodeSignature -LiteralPath $file
    [pscustomobject]@{ Path=$relative; Status=[string]$verifiedSignature.Status;
        SignerThumbprint=$verifiedSignature.SignerCertificate.Thumbprint; TimestampThumbprint=$verifiedSignature.TimeStamperCertificate.Thumbprint }
}
$signatures | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $package 'signatures.json') -Encoding UTF8

$notices = Join-Path $package 'third-party'
New-Item -ItemType Directory -Path $notices | Out-Null
$lock = Get-Content -Raw -LiteralPath (Join-Path $repo 'src/PhotoArchive.Desktop/packages.lock.json') | ConvertFrom-Json
$dependencies = $lock.dependencies.'net10.0'.PSObject.Properties
$appFiles = @(Get-ChildItem -LiteralPath $app -Recurse -File)
$appByName = $appFiles | Group-Object Name -AsHashTable -AsString
$appHashes = @{}
$matchedPayload = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
# Retain standard declared terms from existing repository evidence while recording that
# the exact upstream notice files and redistribution completeness still need review.
$terms = @{}
$mitFile = Join-Path $repo 'LICENSE'
$mit = Get-Content -Raw -LiteralPath $mitFile
$mitStart = $mit.IndexOf('Permission is hereby granted', [StringComparison]::Ordinal)
if ($mitStart -ge 0) { $terms['MIT'] = @{ Text=$mit.Substring($mitStart); Source='LICENSE'; Hash=(Get-FileHash -LiteralPath $mitFile).Hash } }
$apacheFile = Join-Path $repo '.artifacts/ocr/licenses/tesseract.txt'
if (Test-Path -LiteralPath $apacheFile) {
    $apache = Get-Content -Raw -LiteralPath $apacheFile
    if ($apache -match 'Apache License' -and $apache -match 'END OF TERMS AND CONDITIONS') {
        $terms['Apache-2.0'] = @{ Text=$apache; Source='.artifacts/ocr/licenses/tesseract.txt'; Hash=(Get-FileHash -LiteralPath $apacheFile).Hash }
    }
}
$bsdFile = Join-Path (Join-Path $cache 'microsoft.ml.onnxruntime/1.32.0') 'ThirdPartyNotices.txt'
if (Test-Path -LiteralPath $bsdFile) {
    $bsdSource = Get-Content -Raw -LiteralPath $bsdFile
    $match = [regex]::Match($bsdSource, '(?s)pybind/pybind11\s+Copyright[^\r\n]*\s+(Redistribution and use in source and binary forms.*?EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE\.)')
    if ($match.Success -and $match.Groups[1].Value -match 'Neither the name of the copyright holder nor the names of its contributors') {
        $terms['BSD-3-Clause'] = @{ Text=$match.Groups[1].Value; Source='packages/microsoft.ml.onnxruntime/1.32.0/ThirdPartyNotices.txt (standard BSD-3-Clause terms only)'; Hash=(Get-FileHash -LiteralPath $bsdFile).Hash }
    }
}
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
    $declaredTermsFile = $null
    $additionalEvidence = @()
    if ($licenseFiles.Count -eq 0 -and $terms.ContainsKey([string]$license)) {
        $evidence = $terms[[string]$license]
        $declaredTermsFile = 'declared-terms-for-review.txt'
        @("Package $id $versionNumber", "Declared license: $license", "Declared copyright: $($meta.copyright)",
          "Nuspec SHA-256: $((Get-FileHash -LiteralPath $spec.FullName).Hash)",
          "Reference terms: $($evidence.Source)", "Reference source SHA-256: $($evidence.Hash)",
          'Standard terms reproduced from retained local evidence. Exact upstream notice and native dependency completeness remain subject to review.', '', $evidence.Text) |
            Set-Content -LiteralPath (Join-Path $target $declaredTermsFile) -Encoding UTF8
    }
    if ($id -eq 'TesseractOCR' -and $versionNumber -eq '5.5.6') {
        $ocrEvidence = Join-Path $repo '.artifacts/ocr/acquisition.json'
        if (Test-Path -LiteralPath $ocrEvidence) {
            $acquisition = Get-Content -Raw -LiteralPath $ocrEvidence | ConvertFrom-Json
            $nativeEvidence = @($acquisition.Files | Where-Object { $_.File -match 'native/(tesseract55\.dll|leptonica-1\.87\.0\.dll)$' })
            $verifiedNative = $nativeEvidence.Count -eq 2
            foreach ($entry in $nativeEvidence) {
                $name = Split-Path -Leaf $entry.File
                $nativeFile = Join-Path $app "runtimes/win-x64/native/$name"
                if (!(Test-Path -LiteralPath $nativeFile) -or (Get-FileHash -LiteralPath $nativeFile).Hash -ne $entry.SHA256) { $verifiedNative = $false }
            }
            if ($verifiedNative) {
                foreach ($name in @('tesseract.txt','leptonica.txt','wrapper-README.md')) {
                    $file = Join-Path $repo ".artifacts/ocr/licenses/$name"
                    if (Test-Path -LiteralPath $file) {
                        Copy-Item -LiteralPath $file -Destination (Join-Path $target "acquisition-$name")
                        $additionalEvidence += "acquisition-$name"
                    }
                }
                [pscustomobject]@{ PackageSource=$acquisition.PackageSource; VerifiedNativeDLLs=$nativeEvidence | Select-Object @{N='Name';E={Split-Path -Leaf $_.File}},Bytes,SHA256;
                    Review='Existing owner-authorised wrapper and engine evidence retained. Verify notices of linked native dependencies and final redistribution rights before external release.' } |
                    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $target 'native-acquisition-evidence.json') -Encoding UTF8
                $additionalEvidence += 'native-acquisition-evidence.json'
            }
        }
    }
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
        RetainedNoticeFiles=$licenseFiles.Count; DeclaredTermsFile=$declaredTermsFile; AdditionalEvidenceFiles=@($additionalEvidence); FurtherNoticeReview=($licenseFiles.Count -eq 0);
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
[pscustomobject]@{ Version=$Version; Platform='Windows x64'; Runtime='Framework-dependent .NET 10 x64'; SourceCommit=$sourceCommit; SourceDirty=$sourceDirty; SigningRequested=[bool]$signingCertificate; Files=@($manifest) } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $package 'manifest.json') -Encoding UTF8
Write-Output "Local package prepared at $package"
