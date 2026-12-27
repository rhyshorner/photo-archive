function Test-ReviewAndPublication {
    $workspace = Join-Path $fixture 'catalogue'
    $original = Join-Path $fixture 'archive\synthetic.jpg'
    $before = (Get-Content -Raw (Join-Path $fixture 'baseline.json') | ConvertFrom-Json).Original
    $fields = [ordered]@{
        'Reviewed title' = 'Synthetic harbour'
        'Reviewed description' = 'A synthetic scene & a test'
        'Reviewed keywords, separated by commas' = 'harbour, test'
        'Reviewed rights statement' = 'Synthetic rights'
        'Reviewed headline' = 'Harbour headline'
        'Reviewed creators, one per line' = 'Example Author'
        'Reviewed credit' = 'Example Studio'
    }
    Start-Desktop $workspace
    try {
        Open-Review
        foreach ($field in $fields.Keys) { Edit $field $fields[$field] }
        Invoke-Control 'Confirm displayed description fields'
        Find-Control 'Confirmed fields saved privately. Preview publication separately.' | Out-Null
        Save-Screenshot 'private'
        Invoke-Control 'Confirm displayed description fields'
        Find-Control 'Check explicit replacement before changing a saved human decision.' | Out-Null
        Check-Control 'Explicitly replace previous human review'
        Edit 'Reviewed title' 'Revised harbour'
        Invoke-Control 'Confirm displayed description fields'
        Find-Control 'Confirmed fields saved privately. Preview publication separately.' | Out-Null
    } finally { Stop-Desktop }
    if ((Get-FileHash $original).Hash -ne $before -or (Test-Path "$original.xmp")) { throw 'Private review touched archive' }
    Record 'Private review and explicit replacement' 'UI + SHA256' 'passed' 'Seven fields saved, unchecked replacement refused, original unchanged, no sidecar.' 'private.png, fixture/baseline.json'
    Start-Desktop $workspace
    try {
        Open-Review
        if ((Read-Value 'Reviewed title') -ne 'Revised harbour' -or
            (Read-Value 'Choose separate backup folder') -ne (Join-Path $fixture 'backup')) { throw 'Restart mismatch' }
        Record 'Review and backup preference persist' 'UI' 'passed' 'Revised title and independent backup folder reloaded.' 'preview.png'
        Select-Control 'Publish' TabItem
        Invoke-Control 'Preview XMP publication / merge'
        Find-Control '1 saved previews ready. Review every exact destination and backup before approving.' | Out-Null
        Check-Control 'Show exact checksums and XMP packet'
        Start-Sleep -Milliseconds 500
        $preview = Read-Value 'Exact proposed operation'
        if (!$preview.Contains("Original pathname: $original") -or !$preview.Contains("$original.xmp") -or
            !$preview.Contains((Join-Path $fixture 'backup')) -or !$preview.Contains('Exact proposed XMP:') -or
            !$preview.Contains($before)) { throw 'Unsafe preview' }
        $preview | Set-Content -Encoding UTF8 (Join-Path $evidence 'preview.txt')
        Save-Screenshot 'preview'
        Invoke-Control 'Approve and execute / resume'
        Find-Control 'Review and explicitly approve the selected saved plans.' | Out-Null
        if (Test-Path "$original.xmp") { throw 'Unexpected XMP before approval' }
        Record 'XMP preview and approval gate' 'UI + files' 'passed' 'Exact paths, hashes and packet displayed. Unchecked execution refused.' 'preview.png, preview.txt'
        Check-Control 'I approve this exact saved plan, backup and destinations'
        Invoke-Control 'Approve and execute / resume'
        Find-Control 'Operation completed and verified. Originals retained.' 20 | Out-Null
        Save-Screenshot 'publication'
        Record 'Create approved XMP companion' 'UI' 'passed' 'RC3 reported verified completion.' 'publication.png'
    } finally { Stop-Desktop }
    Verify-Publication
}
function Open-Review {
    Invoke-Control 'Photo explorer'
    Select-Control 'synthetic.jpg' ListItem
    Invoke-Control 'Review / publish / organise'
    Find-Control 'Reviewed title' 10 Edit | Out-Null
    Start-Sleep -Milliseconds 650
}
function Test-Recovery {
    $folder = Join-Path $evidence 'recovery'
    $baseline = Get-Content -Raw (Join-Path $folder 'baseline.json') | ConvertFrom-Json
    $image = Join-Path $folder 'archive\interrupted.jpg'
    $backup = Join-Path $folder "backup\$($baseline.Operation.Replace('-',''))\interrupted.jpg"
    Start-Desktop (Join-Path $folder 'catalogue')
    try {
        Invoke-Control 'Review and archive management'
        Find-Control 'Approve and execute / resume' | Out-Null
        Start-Sleep -Milliseconds 600
        $preview = Read-Value 'Exact proposed operation'
        if (!$preview.Contains('Attention') -or !$preview.Contains($image) -or !$preview.Contains($backup) -or
            (Get-FileHash $image).Hash -ne $baseline.Output -or (Get-FileHash $backup).Hash -ne $baseline.Original) {
            throw 'Unexpected recovery state'
        }
        Save-Screenshot 'interrupted'
        Invoke-Control 'Approve and execute / resume'
        Find-Control 'Review and explicitly approve the selected saved plans.' | Out-Null
        Check-Control 'I approve this exact saved plan, backup and destinations'
        Invoke-Control 'Approve and execute / resume'
        Find-Control 'Original-file operation verified. Catalogue reconciled and reindex queued.' 20 | Out-Null
        if ((Get-FileHash $image).Hash -ne $baseline.Output) { throw 'Resume hash mismatch' }
        Save-Screenshot 'resumed'
        Record 'Resume interrupted original update' 'UI + simulated fault' 'passed' 'Attention restored on launch. Approval required. Output hash verified.' 'interrupted.png, resumed.png'
    } finally { Stop-Desktop }
    Start-Desktop (Join-Path $folder 'catalogue')
    try {
        Invoke-Control 'Review and archive management'
        Invoke-Control 'Restore original bytes / pathname'
        Find-Control 'Review the saved backup and explicitly approve restoration.' | Out-Null
        Check-Control 'I approve this exact saved plan, backup and destinations'
        Invoke-Control 'Restore original bytes / pathname'
        Find-Control 'Original verified and restored; prepare a fresh plan if needed.' 20 | Out-Null
        if ((Get-FileHash $image).Hash -ne $baseline.Original -or (Get-FileHash $backup).Hash -ne $baseline.Original) {
            throw 'Restoration hash mismatch'
        }
        Save-Screenshot 'restored'
        Record 'Restore original after restart' 'UI + simulated fault' 'passed' 'Explicit restoration matched the baseline and backup.' 'restored.png, recovery/baseline.json'
    } finally { Stop-Desktop }
}
