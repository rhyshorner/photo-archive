function Open-Review {
    Find-Control 'synthetic.jpg' 12 ListItem | Out-Null
    Select-Control 'synthetic.jpg' ListItem
    Invoke-Control 'Edit photograph details'
    Find-Control 'Reviewed title' 10 Edit | Out-Null
    Start-Sleep -Milliseconds 650
}
function Toggle-ReviewSection([string]$name) {
    (Find-Control $name 5 Button).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 350
}
function Test-ReviewAndPublication {
    $workspace = Join-Path $fixture 'catalogue'
    $original = Join-Path $fixture 'archive\synthetic.jpg'
    $before = (Get-Content -Raw (Join-Path $fixture 'baseline.json') | ConvertFrom-Json).Original
    $initial = Get-Item -LiteralPath $original
    $fields = [ordered]@{
        'Reviewed title' = 'Synthetic harbour'
        'Reviewed description' = 'A synthetic scene & a test'
        'Reviewed keywords, separated by commas' = 'harbour, test'
        'Reviewed rights statement' = 'Synthetic rights'
        'Reviewed headline' = 'Harbour headline'
        'Reviewed creators, one per line' = 'Example Author'
        'Reviewed credit' = 'Example Studio'
    }
    Start-Desktop $workspace '' $exe
    try {
        Open-Review
        Toggle-ReviewSection 'Attribution and rights'
        foreach ($field in $fields.Keys) { Edit $field $fields[$field] }
        Invoke-Control 'Save private changes'
        Find-Control (([char]0x2713) + ' Private review saved. Your photograph and XMP are unchanged.') | Out-Null
        Start-Sleep -Milliseconds 500
        Save-Screenshot 'private'
        Invoke-Control 'Save private changes'
        Find-Control 'Check explicit replacement before changing a saved human decision.' | Out-Null
        Check-Control 'Explicitly replace previous human review'
        Edit 'Reviewed title' 'Revised harbour'
        Invoke-Control 'Save private changes'
        Find-Control (([char]0x2713) + ' Private review saved. Your photograph and XMP are unchanged.') | Out-Null
    } finally { Stop-Desktop }
    if ((Get-FileHash $original).Hash -ne $before -or (Test-Path "$original.xmp")) { throw 'Private review touched archive' }
    Record 'Private review and explicit replacement' 'UI + SHA256' 'passed' 'Seven fields saved, unchecked replacement refused, original unchanged, no sidecar.' 'private.png, fixture/baseline.json'
    Start-Desktop $workspace '' $exe
    try {
        Open-Review
        Toggle-ReviewSection 'Attribution and rights'
        $fields['Reviewed title'] = 'Revised harbour'
        foreach ($field in $fields.Keys) {
            if ((Read-Value $field) -cne $fields[$field]) { throw "Restart mismatch in $field" }
        }
        Close-Dialog 'Edit photograph details'
        Invoke-Control 'Inspect photograph'
        Invoke-Control 'Publish metadata'
        Start-Sleep -Milliseconds 800
        if ((Read-Value 'Separate backup folder') -ne (Join-Path $fixture 'backup')) { throw 'Backup preference mismatch' }
        Record 'Review and backup preference persist' 'UI' 'passed' 'Revised title and separate backup folder reloaded.' 'preview.png'
        Save-Screenshot 'fields'
        Invoke-Control 'Preview changes'
        Find-Control '1 saved plan. Review every destination, backup and proposed value.' | Out-Null
        Start-Sleep -Milliseconds 450
        Save-Screenshot 'preview'
        Check-Control 'Show exact checksums and XMP packet'
        Start-Sleep -Milliseconds 500
        $preview = Read-Value 'Exact proposed operation'
        if (!$preview.Contains("Original pathname: $original") -or !$preview.Contains("$original.xmp") -or
            !$preview.Contains((Join-Path $fixture 'backup')) -or !$preview.Contains('Exact proposed XMP:') -or
            !$preview.Contains($before)) { throw 'Unsafe preview' }
        $preview | Set-Content -Encoding UTF8 (Join-Path $evidence 'preview.txt')
        if ((Find-Control 'Execute approved plan' 5 Button).Current.IsEnabled) { throw 'Execution enabled without approval' }
        if (Test-Path "$original.xmp") { throw 'Unexpected XMP before approval' }
        Record 'XMP preview and approval gate' 'UI + files' 'passed' 'Exact paths, hashes and packet displayed. Unchecked execution disabled.' 'preview.png, preview.txt'
        Check-Control 'I approve this exact plan, backup and destinations'
        Invoke-Control 'Execute approved plan'
        Find-Control (([char]0x2713) + ' Operation completed and verified. Original photograph retained.') 20 | Out-Null
        Start-Sleep -Milliseconds 350
        Save-Screenshot 'publication'
        Record 'Create approved XMP companion' 'UI' 'passed' 'Verified completion.' 'publication.png'
    } finally { Stop-Desktop }
    Verify-Publication
    $final = Get-Item -LiteralPath $original
    if ($initial.LastWriteTimeUtc -ne $final.LastWriteTimeUtc -or $initial.Attributes -ne $final.Attributes) { throw 'Original file properties changed' }
    [pscustomobject]@{ Before=$initial.LastWriteTimeUtc.Ticks; After=$final.LastWriteTimeUtc.Ticks; BeforeAttributes=[string]$initial.Attributes; AfterAttributes=[string]$final.Attributes } |
        ConvertTo-Json | Set-Content (Join-Path $evidence 'original-properties.json')
}
function Test-Recovery {
    $folder = Join-Path $evidence 'recovery'
    $baseline = Get-Content -Raw (Join-Path $folder 'baseline.json') | ConvertFrom-Json
    $image = Join-Path $folder 'archive\interrupted.jpg'
    $backup = Join-Path $folder "backup\$($baseline.Operation.Replace('-',''))\interrupted.jpg"
    Start-Desktop (Join-Path $folder 'catalogue') '' $exe
    try {
        Invoke-Control 'Review and recovery'
        Find-Control 'Resume approved operation' | Out-Null
        Check-Control 'Show exact checksums and XMP packet'
        Start-Sleep -Milliseconds 600
        $preview = Read-Value 'Exact proposed operation'
        if (!$preview.Contains('Failed or interrupted') -or !$preview.Contains('Backup verified') -or
            !$preview.Contains($image) -or !$preview.Contains($backup) -or
            (Get-FileHash $image).Hash -ne $baseline.Output -or (Get-FileHash $backup).Hash -ne $baseline.Original) {
            throw 'Unexpected recovery state'
        }
        Save-Screenshot 'interrupted'
        if ((Find-Control 'Resume approved operation' 5 Button).Current.IsEnabled) { throw 'Resume enabled without approval' }
        Check-Control 'I approve this exact plan, backup and destinations'
        Invoke-Control 'Resume approved operation'
        Find-Control (([char]0x2713) + ' Original-file operation verified. Catalogue reconciled and reindex queued.') 20 | Out-Null
        if ((Get-FileHash $image).Hash -ne $baseline.Output) { throw 'Resume hash mismatch' }
        Save-Screenshot 'resumed'
        Record 'Resume interrupted original update' 'UI + simulated fault' 'passed' 'Attention restored on launch. Approval required. Output hash verified.' 'interrupted.png, resumed.png'
    } finally { Stop-Desktop }
    Start-Desktop (Join-Path $folder 'catalogue') '' $exe
    try {
        Invoke-Control 'Review and recovery'
        if ((Find-Control 'Restore from verified backup' 10 Button).Current.IsEnabled) { throw 'Restore enabled without approval' }
        Check-Control 'I approve restoration of this exact plan'
        Invoke-Control 'Restore from verified backup'
        Find-Control (([char]0x2713) + ' Original verified and restored.') 20 | Out-Null
        if ((Get-FileHash $image).Hash -ne $baseline.Original -or (Get-FileHash $backup).Hash -ne $baseline.Original) {
            throw 'Restoration hash mismatch'
        }
        Save-Screenshot 'restored'
        Record 'Restore original after restart' 'UI + simulated fault' 'passed' 'Explicit restoration matched the baseline and backup.' 'restored.png, recovery/baseline.json'
    } finally { Stop-Desktop }
}
function Test-PrivateDetails {
    $folder = Join-Path $evidence 'collections'
    Start-Desktop (Join-Path $folder 'catalogue') '' $exe
    try {
        Find-Control 'one.png' 12 ListItem | Out-Null
        Invoke-Control 'Albums'
        Invoke-Control 'Browse Park portraits'
        Find-Control 'one.png' 8 ListItem | Out-Null
        Select-Control 'one.png' ListItem
        Invoke-Control 'Inspect photograph'
        Invoke-Control 'Next photograph'
        Invoke-Control 'Previous photograph'
        Start-Sleep -Milliseconds 800
        Invoke-Control 'Edit photograph details'
        Start-Sleep -Milliseconds 900
        if ((Read-Value 'Reviewed title') -ne 'Rowan at the park') { throw 'Stale selection' }
        Save-Screenshot 'edit'
        Toggle-ReviewSection 'AI and context suggestions'
        Invoke-Control 'Use AI description'
        if ((Read-Value 'Reviewed description') -ne 'A synthetic scene') { throw 'AI description missing' }
        Invoke-Control 'Use context-enriched description'
        if (!(Read-Value 'Reviewed description').Contains('Park visit') -or (Read-Value 'Reviewed title') -ne 'Rowan at the park' -or
            (Read-Value 'Reviewed keywords, separated by commas') -ne 'portrait' -or (Read-Value 'Reviewed headline') -ne 'Outside') {
            throw 'Suggestion changed unrelated fields'
        }
        Save-Screenshot 'suggestions'
        Close-Dialog 'Edit photograph details'
        Invoke-Control 'Keep editing'
        Start-Sleep -Milliseconds 350
        Close-Dialog 'Edit photograph details'
        Invoke-Control 'Discard changes'
        Start-Sleep -Milliseconds 550
        Invoke-Control 'Publish metadata'
        Start-Sleep -Milliseconds 800
        $form = Read-Value 'Selected reviewed values'
        if (!$form.Contains('Park visit') -or $form.Contains('A synthetic scene')) { throw 'Unconfirmed text escaped the draft' }
        if (!@(Controls | Where-Object { $_.Current.Name -like '*Check names in reviewed text*Rowan*Park visit*' }).Count) { throw 'Missing privacy guidance' }
        Save-Screenshot 'names'
        Choose-Option 'Publication action' 'New JPEG copy with embedded metadata'
        Start-Sleep -Milliseconds 500
        Save-Screenshot 'choices'
        Choose-Option 'Publication action' 'Update original JPEG metadata'
        Invoke-Control 'Preview changes'
        Start-Sleep -Milliseconds 900
        if ((Find-Control 'Execute approved plan' 4 Button).Current.IsEnabled -or !(Read-Value 'Exact proposed operation')) {
            throw 'An unsupported original update must show a refusal and disable execution'
        }
        Choose-Option 'Publication action' 'Separate metadata file (XMP)'
        Start-Sleep -Milliseconds 300
        $window = Find-Control 'Publish metadata' 5 Window
        if (![PhotoArchiveCapture]::SetWindowPos($window.Current.NativeWindowHandle, [IntPtr]::Zero, 0, 0, 1150, 850, 6)) { throw 'Resize failed' }
        Start-Sleep -Milliseconds 550
        $previewButton = Find-Control 'Preview changes' 4 Button
        if ($previewButton.Current.IsOffscreen) { throw 'Preview is hidden at reduced size' }
        Save-Screenshot 'reduced'
        Close-Dialog 'Publish metadata'
        Invoke-Control 'Back to gallery'
        Find-Control 'Back to albums' 6 Button | Out-Null
        Find-Control '1 selected' 6 | Out-Null
    } finally { Stop-Desktop }
    Check-Hashes 'collections'
    Write-Output 'Private draft, rapid switching, privacy and reduced screen passed'
}
function Test-ReviewConflict {
    $folder = Join-Path $evidence 'diagnostics'
    Start-Desktop (Join-Path $folder 'catalogue') '' $exe
    try {
        Find-Control 'review.jpg' 10 ListItem | Out-Null
        Select-Control 'review.jpg' ListItem
        Invoke-Control 'Edit photograph details'
        Start-Sleep -Milliseconds 700
        Toggle-ReviewSection 'Observed metadata, conflicts and history'
        $observed = Read-Value 'Current observed metadata values'
        if (!$observed.Contains('Embedded description') -or !$observed.Contains('Sidecar description') -or !$observed.Contains('Conflicts')) { throw 'Missing observed conflict' }
        Save-Screenshot 'conflicts'
        Invoke-Control 'Load unambiguous observed values'
        if (Read-Value 'Reviewed description') { throw 'Conflict silently resolved' }
        Close-Dialog 'Edit photograph details'
        Invoke-Control 'Discard changes'
        Start-Sleep -Milliseconds 550
    } finally { Stop-Desktop }
    Check-Hashes 'diagnostics'
    Write-Output 'Conflicting observations and companion preserved'
}
function Test-OrganisationPreview {
    $folder = Join-Path $evidence 'collections'
    Start-Desktop (Join-Path $folder 'catalogue') '' $exe
    try {
        Find-Control 'one.png' 12 ListItem | Out-Null
        Invoke-Control 'Albums'
        Invoke-Control 'Browse Park portraits'
        Find-Control 'one.png' 8 ListItem | Out-Null
        Select-Control 'one.png' ListItem
        Invoke-Control 'More actions'
        Invoke-Control 'Organise files'
        Start-Sleep -Milliseconds 700
        Choose-Option 'Organisation action' 'Rename or move within this archive'
        Edit 'Filename template' 'renamed{ext}'
        Invoke-Control 'Preview changes'
        Start-Sleep -Milliseconds 1000
        $summary = Read-Value 'Exact proposed operation'
        if (!$summary.Contains('renamed.png') -or !$summary.Contains('one.png') -or !$summary.Contains('backup')) { throw "Wrong organisation preview $summary" }
        Save-Screenshot 'organisation'
        Check-Control 'I approve this exact plan, backup and destinations'
        Edit 'Filename template' 'changed{ext}'
        Start-Sleep -Milliseconds 400
        if ((Read-Value 'Exact proposed operation') -or (Find-Control 'Execute approved plan' 3 Button).Current.IsEnabled) { throw 'Stale plan' }
        Close-Dialog 'Organise files'
        Find-Control 'Back to albums' 8 Button | Out-Null
        Find-Control '1 selected' 8 | Out-Null
        if (Test-Path (Join-Path $folder 'archive\renamed.png')) { throw 'Unexpected rename' }
    } finally { Stop-Desktop }
    Check-Hashes 'collections'
    Write-Output 'Organisation preview and invalidation passed'
}
