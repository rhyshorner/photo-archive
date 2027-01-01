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
        Find-Control 'Continue' 15 Button | Out-Null
        Save-Screenshot 'welcome'
        Invoke-Control 'Continue'
        Choose-Source $source.FullName 'Choose photograph folder'
        if ((Read-Value 'Photograph folder') -ne $source.FullName) { throw 'Folder mismatch' }
        Edit 'Source name' ('a'*121)
        Invoke-Control 'Continue'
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
        Invoke-Control 'Continue'
        Find-Control 'What would you like to do?' | Out-Null
        Invoke-Control 'Continue'
        Find-Control 'Check optional tools' | Out-Null
        Wait-Ready 'Continue'
        Invoke-Control 'Continue'
        if (@(Controls | Where-Object { $_.Current.Name -eq 'Continue anyway' }).Count) {
            Invoke-Control 'Continue anyway'
        }
        Find-Control 'Review setup' | Out-Null
        Invoke-Control 'Finish setup'
        Invoke-Control 'Discover and browse'
        Find-Control 'synthetic.jpg' 15 ListItem | Out-Null
        Save-Screenshot 'registered'
    } finally { Stop-Desktop }
    if ((Get-FileHash -LiteralPath $photo).Hash -ne $before) { throw 'Discovery changed photograph' }
    Record 'Register and discover source' 'UI + SHA256' 'passed' 'One synthetic photo displayed after valid entry. Hash unchanged.' 'registered.png'
}
function Test-RegistrationApproval {
    $setup = Join-Path $evidence 'onboarding'
    $other = New-Item -ItemType Directory -Path (Join-Path $setup 'new-source') -Force
    Start-Desktop (Join-Path $setup 'catalogue')
    try {
        Invoke-Control 'Process photographs'
        Choose-Option 'Processing source' 'Synthetic collection'
        Choose-Source $other.FullName 'Choose subfolder'
        Find-Control 'Choose a folder inside this registered source, or register a different folder.' | Out-Null
        Save-Screenshot 'registration-approval'
        Invoke-Control 'Add another photo folder'
        Choose-Source $other.FullName 'Choose photograph folder'
        Invoke-Control 'Add folder to list'
        Find-Control 'Remove new-source' 5 Button | Out-Null
        Close-Dialog 'Get started with PhotoArchive'
        Invoke-Control 'Process photographs'
        Choose-Option 'Processing source' 'Synthetic collection'
        Choose-Source (Join-Path $setup 'source') 'Choose subfolder'
        Select-Preset 'Minimal'
        Wait-Ready
        if ((Controls | Where-Object { $_.Current.Name -eq 'new-source' }).Count) { throw 'Unapproved folder retained' }
        Invoke-Control 'Folders'
        if (@(List-Items 'Registered storage sources').Count -ne 1) { throw 'Unapproved folder registered' }
        Record 'Registration approval and folder change' 'UI' 'passed' 'An outside folder was refused. Closing setup left it unregistered. The registered folder was ready for processing.' 'registration-approval.png'
    } finally { Stop-Desktop }
}
