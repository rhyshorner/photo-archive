[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$artifacts = Join-Path $root '.artifacts'
$installation = Join-Path $artifacts 'irc3\PhotoArchive-engineering-rc-3'
$exif = Join-Path $artifacts 'exiftool\exiftool-13.66_64\exiftool.exe'
$clip = Join-Path $artifacts 'semantic-model\clip-vit-base-patch32'
$project = Join-Path $root 'tests\PhotoArchive.InventoryTests\PhotoArchive.InventoryTests.csproj'
$run = [guid]::NewGuid().ToString('N')
$evidence = Join-Path $artifacts "rc3-acceptance\$run"
$fixture = Join-Path $evidence 'fixture'
$diagnosticWorkspace = Join-Path $evidence 'diagnostics\catalogue'
$rows = @()
function Record($scenario,$method,$status,$actual,$reference,$defect='') {
    $expected = $scenario -replace '_',' '
    if ($scenario -like 'Confirmed_name*' -or $scenario -eq 'Search confirmed name in general text') {
        $expected = 'General text returns the same photograph as the dedicated filter.'
    }
    if ($scenario -eq 'Tagged image previews') { $expected = 'All six photos have previews. Inspector displays the small PNG.' }
    $script:rows += [pscustomobject]@{
        Scenario=$scenario; Expected=$expected; Actual=$actual
        Method=$method; Status=$status; Evidence=$reference; Defect=$defect
    }
}
function Add-Outstanding {
    Record 'Capacity-limited volume and cross-volume refusal' 'physical storage' 'blocked' 'Requires two disposable fixed NTFS volumes.' 'docs/release.md section 8'
    Record 'Device interruption and reconnect' 'physical storage' 'blocked' 'Requires spare hardware and controlled interruption.' 'docs/release.md section 8'
    Record 'Usability, accessibility and final product acceptance' 'human' 'deferred' 'Independent participants, assistive technology and owner judgement outstanding.' 'docs/release.md section 8'
    Record 'Atomic replacement, expanded original packet, cross-volume and unequal-binding moves' 'programme' 'deferred' 'Existing owner-approved scope limits.' 'docs/programme.md'
}
function Save-Report {
    $rows | Export-Csv -NoTypeInformation -Encoding UTF8 (Join-Path $evidence 'matrix.csv')
    $rows | Group-Object Status | Select-Object Name,Count
}
function Check-Installation {
    $manifest = Join-Path $installation 'manifest.json'
    $digest = (Get-FileHash -LiteralPath $manifest).Hash
    $package = Join-Path $artifacts 'release\PhotoArchive-win-x64-engineering-rc-3\manifest.json'
    $data = Get-Content -Raw -Encoding UTF8 $manifest | ConvertFrom-Json
    if ($digest -ne (Get-FileHash -LiteralPath $package).Hash -or $data.Version -ne 'engineering-rc-3' -or $data.SourceDirty) { throw 'Wrong RC3 manifest' }
    foreach ($file in $data.Files) {
        $path = Join-Path $installation $file.Path
        if ((Get-FileHash -LiteralPath $path).Hash -ne $file.SHA256) { throw 'Installed payload mismatch' }
    }
    Record 'RC3 installed payload matches manifest' 'SHA256' 'passed' "$($data.Files.Count) files matched" 'manifest.json'
    Copy-Item -LiteralPath $manifest -Destination $evidence
}
function Measure-Repository {
    $target = Join-Path $artifacts 'size-target'
    $output = robocopy $root $target /L /E /XJ /BYTES /R:0 /W:0 /NFL /NDL /NJH /NP /XD $target
    if ($LASTEXITCODE -ge 8) { throw 'Footprint enumeration failed' }
    foreach ($line in $output) {
        if ($line -match '^\s*Bytes\s*:\s*(\d+)') { return [long]$Matches[1] }
    }
    throw 'Cannot read robocopy byte total'
}
function Run-Journey([string]$name, [scriptblock]$action) {
    try { & $action } catch {
        Record $name 'UI' 'blocked' $_.Exception.Message 'Retained isolated workspace'
    }
    Save-Report | Out-Null
}
function Check-DiagnosticHashes {
    $directory = Join-Path $evidence 'diagnostics'
    $baseline = Get-Content -Raw (Join-Path $directory 'baseline.json') | ConvertFrom-Json
    foreach ($file in $baseline.PSObject.Properties) {
        $folder = if ($file.Name -in 'one.png','two.png','three.png') { 'archive' } else { 'rendering' }
        $path = Join-Path (Join-Path $directory $folder) $file.Name
        if ((Get-FileHash -LiteralPath $path).Hash -ne $file.Value) { throw 'Diagnostic source changed' }
    }
    Record 'Diagnostic source integrity' 'SHA256' 'passed' 'Six images matched the pre-launch baseline.' 'diagnostics/baseline.json'
}
foreach ($folder in $root,$artifacts,(Split-Path $evidence)) {
    if ((Test-Path $folder) -and ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Redirected acceptance path' }
}
if (Test-Path -LiteralPath $evidence) { throw 'Expected fresh run directory' }
$before = Measure-Repository
New-Item -ItemType Directory -Path $evidence | Out-Null
$previous = @(Get-ChildItem Env:PHOTOARCHIVE_*)
try {
    foreach ($variable in $previous) { Remove-Item -LiteralPath "Env:$($variable.Name)" }
    $env:PHOTOARCHIVE_EXIFTOOL = $exif
    $env:PHOTOARCHIVE_RC3_RUN = $run
    $env:PHOTOARCHIVE_OCR_DATA = Join-Path $artifacts 'ocr\tessdata'
    $env:PHOTOARCHIVE_OCR_HOST = Join-Path $installation 'app\PhotoArchive.Desktop.exe'
    . "$PSScriptRoot\Service.ps1"
    . "$PSScriptRoot\Verify.ps1"
    . "$PSScriptRoot\Transactions.ps1"
    . "$PSScriptRoot\Diagnostics.ps1"
    . "$PSScriptRoot\Registration.ps1"
    Check-Installation
    $cache = Join-Path $artifacts 'packages'
    dotnet build $project -c Release -p:RestoreLockedMode=true -p:NuGetAudit=false "-p:RestoreSources=$cache" "-p:RestorePackagesPath=$cache" -v:q
    if ($LASTEXITCODE) { throw 'Build failed' }
    Run-Tests $checks 'service'
    Run-Tests @('Prepare_desktop_fixture','Prepare_diagnostic_desktop_fixture','Prepare_interrupted_desktop_fixture','Prepare_mixed_job_feedback') 'setup'
    try { . "$PSScriptRoot\Desktop.ps1" } catch { Record 'Desktop automation' 'UI' 'blocked' $_.Exception.Message 'setup.trx' }
    if (Get-Command Start-Desktop -ErrorAction SilentlyContinue) {
        Run-Journey 'Registration' { Test-Registration }
        Run-Journey 'Registration approval' { Test-RegistrationApproval }
        Run-Journey 'Review and XMP publication' { Test-ReviewAndPublication }
        Run-Journey 'Restart and restore' { Test-Recovery }
        Run-Journey 'Rendering previews' { Test-Previews }
        Run-Journey 'Name search' { Test-NameSearch }
        Run-Journey 'Events and visual search' { Test-Events }
        Run-Journey 'Recurring people' { Test-Recurring }
        Run-Journey 'Event membership review' { Test-EventReview }
        Run-Journey 'Individual identity review' { Test-IndividualReview }
        Run-Journey 'Processing and settings' { Test-Feedback }
        Run-Journey 'Completed processing workflow' { Test-CompletedWorkflow }
    }
    Run-Tests @('Verify_installed_catalogue_after_publication','Verify_installed_registration_and_discovery') 'catalogue'
    Check-DiagnosticHashes
    Add-Outstanding
} finally {
    foreach ($key in 'PHOTOARCHIVE_EXIFTOOL','PHOTOARCHIVE_RC3_RUN','PHOTOARCHIVE_OCR_DATA','PHOTOARCHIVE_OCR_HOST') { Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue }
    foreach ($variable in $previous) { Set-Item -LiteralPath "Env:$($variable.Name)" -Value $variable.Value }
    Save-Report
    $preview = & "$root\tools\Clean-Artifacts.ps1" -AcceptanceRun $run -IncludeSyntheticFixtures
    $preview | Out-File -FilePath (Join-Path $evidence 'cleanup-preview.txt')
    if ($preview[-1].EligibleBytes -gt 0 -and !(Get-Process -Name PhotoArchive.Desktop,dotnet,testhost,MSBuild -ErrorAction SilentlyContinue)) {
        & "$root\tools\Clean-Artifacts.ps1" -AcceptanceRun $run -IncludeSyntheticFixtures -Execute |
            Out-File -FilePath (Join-Path $evidence 'cleanup.txt')
    }
    $after = Measure-Repository
    if ($after -gt 15GB) { Write-Warning 'Repository exceeds the 15 GiB persistent limit.' }
    elseif ($after -ge 14GB) { Write-Warning 'Repository at or above 14 GiB. Prefer below 13 GiB.' }
    [pscustomobject]@{Before=$before;After=$after;Delta=$after-$before} | ConvertTo-Json |
        Set-Content -Encoding UTF8 (Join-Path $evidence 'footprint.json')
    Write-Output $evidence
}
if (@($rows | Where-Object Status -in 'failed','blocked').Count) { exit 1 }
