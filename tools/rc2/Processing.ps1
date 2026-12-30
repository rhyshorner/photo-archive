function Wait-Ready([string]$button = 'Start processing') {
    $limit = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if ((Find-Control $button 4 Button).Current.IsEnabled) { return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $limit)
    throw 'Plan not ready'
}

function Select-Preset($name) {
    $choice = Find-Control $name 5 RadioButton
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 350
}

function Set-Size($width,$height) {
    $handle = @(Windows)[0].Current.NativeWindowHandle
    [PhotoArchiveCapture]::SetWindowPos($handle,0,0,0,$width,$height,6) | Out-Null
    Start-Sleep -Milliseconds 450
}

function Wait-Outcome($name) {
    $limit = [DateTime]::UtcNow.AddSeconds(45)
    do {
        try {
            if (@(Controls | Where-Object { $_.Current.Name -eq $name }).Count) { return }
        } catch [Runtime.InteropServices.COMException] {
            if ($desktop.HasExited) { throw }
        }
        Start-Sleep -Milliseconds 450
    } while ([DateTime]::UtcNow -lt $limit)
    throw "Expected $name"
}

function Test-Processing {
Check-Hashes 'gallery'
Start-Desktop $workspace '' $exe
try {
    Invoke-Control 'Process photographs'
    Set-Size 1150 850
    Choose-Option 'Processing source' ('Holiday photographs ' + [char]0xb7 + ' ' + (Join-Path $evidence 'gallery\archive'))
    Wait-Ready
    Capture 'scope-and-presets'
    if ((Find-Control 'Include subfolders' 4 CheckBox).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off') {
        throw 'Unexpected recursion'
    }
    Select-Preset 'Custom'
    Check-Control 'Find suggested people'
    Find-Control 'Open Components' 5 Button | Out-Null
    Capture 'custom-prerequisites'
    if ((Find-Control 'Start processing' 4 Button).Current.IsEnabled) { throw 'Unavailable plan enabled' }
    Invoke-Control 'Open Components'
    Invoke-Control 'Return to processing plan'
    Find-Control 'Open Components' 10 Button | Out-Null
    Capture 'missing-component'
    Select-Preset 'Comprehensive'
    Find-Control 'Use available operations' 15 Button | Out-Null
    Capture 'comprehensive'
    Invoke-Control 'Use available operations'
    Wait-Ready 'Accept and start reduced plan'
    Capture 'reduced'
    Invoke-Control 'Cancel'
    Invoke-Control 'Jobs'
    Find-Control 'No jobs yet' 5 Text | Out-Null
    Invoke-Control 'New processing plan'
    Choose-Option 'Processing source' ('Holiday photographs ' + [char]0xb7 + ' ' + (Join-Path $evidence 'gallery\archive'))
    Select-Preset 'Quick scan'
    Wait-Ready
    Set-Size 920 680
    if ((Find-Control 'Start processing' 4 Button).Current.IsOffscreen) { throw 'Start hidden' }
    Capture 'quick-scan'
    Invoke-Control 'Start processing'
    Find-Control 'Pause' 10 Button | Out-Null
    Wait-Outcome 'Processing'
    Capture 'active'
    Invoke-Control 'All photographs'
    Find-Control 'Search photographs' 5 Edit | Out-Null
    Invoke-Control 'Jobs'
    Invoke-Control 'Pause'
    Find-Control 'Resume' 10 Button | Out-Null
    Capture 'paused'
} finally { Stop-Desktop }

Start-Desktop $workspace '' $exe
try {
    Invoke-Control 'Jobs'
    if (@(Controls | Where-Object { $_.Current.Name -eq 'Resume' }).Count) { Invoke-Control 'Resume' }
    Wait-Outcome 'Completed successfully'
    Capture 'completed'
    Invoke-Control 'Settings'
    Choose-Option 'Colour theme' 'Dark'
    Invoke-Control 'Save workspace settings'
    Close-Dialog 'Workspace settings'
    Invoke-Control 'New processing plan'
    # Let the reopened plan settle before expanding the source picker after a theme change.
    Start-Sleep -Milliseconds 800
    Choose-Option 'Processing source' ('Mixed photographs ' + [char]0xb7 + ' ' + (Join-Path $evidence 'gallery\rendering'))
    Wait-Ready
    Capture 'recommended'
    Invoke-Control 'Start processing'
    Wait-Outcome 'Completed with errors'
    Capture 'warnings'
    Invoke-Control 'Investigate warnings'
    Start-Sleep -Milliseconds 400
    Send-GalleryKey 35 79
    Capture 'advanced'
    Invoke-Control 'Review retry plan'
    Wait-Ready
    Capture 'retry'
    Invoke-Control 'Cancel'
} finally { Stop-Desktop }
Check-Hashes 'gallery'
Write-Output 'Verified SHA-256 for all synthetic photographs and the sidecar.'
}
