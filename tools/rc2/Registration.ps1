function Choose-Source([string]$path, [string]$buttonName) {
    Invoke-Control $buttonName
    Start-Sleep -Milliseconds 1200
    if (@(Controls | Where-Object { $_.Current.Name -eq 'Location is not available' }).Count) {
        Close-Dialog 'Location is not available'
        Start-Sleep -Milliseconds 700
    }
    $edit = @(Controls | Where-Object { $_.Current.AutomationId -eq '1152' -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' })
    if ($edit.Count -ne 1) { throw 'Picker edit unavailable' }
    $value = $edit[0].GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $value.SetValue($path)
    if ($value.Current.Value -ne $path) { throw 'Picker entry mismatch' }
    $button = Find-Control 'Select Folder' 5 Button
    $button.SetFocus()
    [PhotoArchiveCapture]::PostMessage($button.Current.NativeWindowHandle,0xf5,0,0) | Out-Null
    Start-Sleep -Milliseconds 1200
}
function Test-Registration {
    $setup = Join-Path $evidence 'onboarding'
    $source = New-Item -ItemType Directory -Path (Join-Path $setup 'source')
    $photo = Join-Path $source.FullName 'synthetic.jpg'
    Copy-Item -LiteralPath (Join-Path $fixture 'archive\synthetic.jpg') -Destination $photo
    $before = (Get-FileHash -LiteralPath $photo).Hash
    Start-Desktop (Join-Path $setup 'catalogue')
    try {
        Choose-Source $source.FullName 'Choose photograph folder'
        if ((Read-Value 'Photograph folder') -ne $source.FullName) { throw 'Folder mismatch' }
        Edit 'Source name' ('a'*121)
        Invoke-Control 'Add folder and continue'
        $errorText = 'Enter a source name of 1 to 120 characters.'
        Find-Control $errorText | Out-Null
        Save-Screenshot 'registration-error'
        Edit 'Source name' 'Synthetic collection'
        Start-Sleep -Milliseconds 300
        $stale = @(Controls | Where-Object { $_.Current.Name -eq $errorText }).Count
        Save-Screenshot 'registration-corrected'
        if ($stale) {
            Record 'Clear registration error after valid edit' 'UI' 'failed' 'Length error still displayed after correcting source name.' 'registration-error.png, registration-corrected.png' 'Stale registration validation'
        } else {
            Record 'Clear registration error after valid edit' 'UI' 'passed' 'Message cleared.' 'registration-corrected.png'
        }
        Invoke-Control 'Add folder and continue'
        Find-Control 'Photo explorer' 10 Button | Out-Null
        Invoke-Control 'Photo explorer'
        Find-Control 'synthetic.jpg' 15 ListItem | Out-Null
        Save-Screenshot 'registered'
    } finally { Stop-Desktop }
    if ((Get-FileHash -LiteralPath $photo).Hash -ne $before) { throw 'Discovery changed photograph' }
    Record 'Register and discover source' 'UI + SHA256' 'passed' 'One synthetic photo displayed after valid entry. Hash unchanged.' 'registered.png'
}
function Test-RegistrationApproval {
    $setup = Join-Path $evidence 'onboarding'
    $other = New-Item -ItemType Directory -Path (Join-Path $setup 'new-source')
    Start-Desktop (Join-Path $setup 'catalogue')
    try {
        Invoke-Control 'Process folder'
        Choose-Source $other.FullName 'Browse...'
        $approval = 'Explicitly register this new folder as a storage source'
        Find-Control $approval 5 CheckBox | Out-Null
        Invoke-Control 'Check selection and estimate'
        Find-Control 'This folder needs explicit source registration. Select the registration checkbox.' | Out-Null
        Check-Control $approval
        Find-Control 'Registration approved. Choose operations for this folder.' | Out-Null
        Save-Screenshot 'registration-approval'
        Choose-Source (Join-Path $setup 'source') 'Browse...'
        Find-Control 'Choose operations for the selected folder.' | Out-Null
        Record 'Registration approval and folder change' 'UI' 'passed' 'Explicit approval cleared the prompt. Existing source selection cleared approval.' 'registration-approval.png'
    } finally { Stop-Desktop }
}
