function Test-ComponentSetup {
    $workspace = Join-Path $evidence 'onboarding'
    $sample = Join-Path $evidence 'sample'
    if ((Test-Path $workspace) -or (Test-Path $sample)) { throw 'Expected a fresh setup run' }
    New-Item -ItemType Directory -Path $sample | Out-Null
    Copy-Item -LiteralPath "$evidence\diagnostics\rendering\gamma.png" -Destination $sample
    $baseline = (Get-FileHash "$sample\gamma.png").Hash
    $exif = ''
    Start-Desktop $workspace '' $exe
    try {
        Find-Control 'Continue' 12 Button | Out-Null
        Capture 'welcome'
        Invoke-Control 'Continue'
        Choose-Source $sample 'Choose photograph folder'
        if ((Read-Value 'Photograph folder') -ne $sample) { throw 'Folder mismatch' }
        Invoke-Control 'Continue'
        Capture 'capabilities'
        Check-Control 'Search for objects or scenes'
        Invoke-Control 'Finish later'
        Find-Control 'Add photographs' 6 Button | Out-Null
        $saved = Get-Content -Raw "$workspace\workspace-settings.json" | ConvertFrom-Json
        if ($saved.Draft.Folders.Count -ne 1) { throw 'Draft missing' }
    } finally { Stop-Desktop }
    Start-Desktop $workspace '' $exe
    try {
        Find-Control 'Add photographs' 10 Button | Out-Null
        Invoke-Control 'Add photographs'
        Find-Control 'Folders to add' 5 List | Out-Null
        Invoke-Control 'Continue'
        Invoke-Control 'Continue'
        $use = 'Use installed ' + [char]0xb7 + ' Visual search'
        Find-Control $use 12 Button | Out-Null
        Invoke-Control $use
        Start-Sleep -Seconds 2
        Invoke-Control 'Continue'
        Capture 'review'
        Invoke-Control 'Open photograph gallery'
        Find-Control 'gamma.png' 15 ListItem | Out-Null
        Capture 'folder'
        if ((Get-FileHash "$sample\gamma.png").Hash -ne $baseline) { throw 'Original changed' }
        Invoke-Control 'Components'
        $import = 'Import English data ' + [char]0xb7 + ' Text recognition'
        Find-Control $import 10 Button | Out-Null
        $check = Find-Control 'Check again' 10 Button
        $deadline = [DateTime]::UtcNow.AddSeconds(45)
        while (!$check.Current.IsEnabled -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
        if (!$check.Current.IsEnabled) { throw 'Discovery timed out' }
        Capture 'components'
        Invoke-Control $import
        Start-Sleep -Milliseconds 1000
        $edit = @(Controls | Where-Object { $_.Current.AutomationId -eq '1148' -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' })
        if ($edit.Count -ne 1) { throw 'Expected a file picker' }
        $edit[0].GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("$root\.artifacts\ocr\tessdata\eng.traineddata")
        $button = Find-Control 'Open' 5 Button
        $button.SetFocus()
        [PhotoArchiveCapture]::PostMessage($button.Current.NativeWindowHandle,0xf5,0,0) | Out-Null
        Start-Sleep -Seconds 2
        Capture 'imported'
        $settings = Get-Content -Raw "$workspace\workspace-settings.json" | ConvertFrom-Json
        if (!$settings.Components.PHOTOARCHIVE_OCR_DATA -or !$settings.Components.PHOTOARCHIVE_CLIP_MODEL) { throw 'Settings missing' }
        Invoke-Control 'Advanced configuration'
        Edit 'Local CLIP model folder' $workspace
        Invoke-Control 'Save workspace settings'
        Start-Sleep -Seconds 1
        if ((Get-Content -Raw "$workspace\workspace-settings.json" | ConvertFrom-Json).Components.PHOTOARCHIVE_CLIP_MODEL -ne $settings.Components.PHOTOARCHIVE_CLIP_MODEL) {
            throw 'Invalid configuration persisted'
        }
        Close-Dialog 'Workspace settings'
    } finally { Stop-Desktop }
    Start-Desktop $workspace '' $exe
    try {
        Find-Control 'gamma.png' 15 ListItem | Out-Null
        Choose-Option 'Search mode' 'Visual meaning'
        if (!(Find-Control 'Search photos' 5 Button).Current.IsEnabled) { throw 'Visual search did not activate' }
        Invoke-Control 'Settings'
        Choose-Option 'Colour theme' 'Dark'
        Invoke-Control 'Save workspace settings'
        Close-Dialog 'Workspace settings'
        Invoke-Control 'Components'
        Find-Control $import 10 Button | Out-Null
        Start-Sleep -Seconds 4
        Capture 'active-dark'
        $states = @(Controls | Where-Object { $_.Current.Name -eq 'Available and working' })
        if ($states.Count -lt 2) { throw 'Expected working OCR and visual search' }
    } finally { Stop-Desktop }
    Write-Output 'Setup, resume, import, failed validation and restart passed.'
}
