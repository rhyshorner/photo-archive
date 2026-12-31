function Test-SetupDraft {
    $workspace = Join-Path $evidence 'setup-draft'
    $feature = 'Search for objects or scenes'
    function Check-Choice($name,$expected) {
        $state = (Find-Control $name 5 CheckBox).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState
        if ([string]$state -ne $expected) { throw "Unexpected selection for $name" }
    }
    Start-Desktop $workspace
    try {
        Invoke-Control 'Continue'
        Invoke-Control 'Continue'
        Invoke-Control 'Select all'
        Check-Choice $feature On
        Check-Choice 'Find recurring faces' On
        Invoke-Control 'Select minimal'
        Check-Choice $feature Off
        Check-Choice 'Find recurring faces' Off
        Check-Control $feature
        Invoke-Control 'Finish later'
        Find-Control 'Add photographs' 10 Button | Out-Null
        $draft = (Get-Content -Raw "$workspace/workspace-settings.json" | ConvertFrom-Json).Draft
        if (@($draft.Capabilities).Count -ne 1 -or $draft.Capabilities -ne $feature) { throw 'Incorrect saved feature selection' }
    } finally { Stop-Desktop }
    Start-Desktop $workspace
    try {
        Invoke-Control 'Add photographs'
        Check-Choice $feature On
        Check-Choice 'Find recurring faces' Off
        Save-Screenshot 'resumed-features'
        Invoke-Control 'Finish later'
        Find-Control 'Add photographs' 10 Button | Out-Null
    } finally { Stop-Desktop }
    Record 'Setup draft and individual selection' 'UI + saved settings' 'passed' 'Minimal, all, a single saved choice, restart and finish later checked.' 'resumed-features.png'
}

function Test-SearchRace($workspace) {
    Start-Desktop $workspace
    try {
        Find-Control 'Next page' 15 Button | Out-Null
        Set-Size 1010 740
        $field = (Find-Control 'Search photographs' 8 Edit).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $submit = (Find-Control 'Search photos' 8 Button).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
        $window = @(Windows | Where-Object { $_.Current.Name -eq 'PhotoArchive' })[0]
        $cards = New-Object Windows.Automation.AndCondition(
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Photograph gallery')),
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::List)))
        $field.SetValue('trial')
        $submit.Invoke()
        Find-Control ('Searching photographs' + [char]0x2026) 3 Text | Out-Null
        Find-Control 'Cancel search' 2 Button | Out-Null
        if ($window.FindFirst('Descendants', $cards) -and $window.FindFirst('Descendants',
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Cancel search')))) {
            throw 'Previous gallery visible during pending search'
        }
        $field.SetValue('reference.png')
        $submit.Invoke()
        Find-Control 'reference.png' 30 ListItem | Out-Null
        Start-Sleep -Seconds 2
        $items = @(Gallery-Items)
        if ($items.Count -ne 1 -or $items[0].Current.Name -ne 'reference.png') { throw 'Obsolete query replaced the result' }
        if (@(Controls | Where-Object { $_.Current.Name -eq 'Cancel search' -and !$_.Current.IsOffscreen }).Count) { throw 'Cancel remained visible' }
        Invoke-Control 'Clear filters'
        Choose-Option 'Sort photographs' 'Filename'
        Choose-Option 'Photographs per page' '60'
        Wait-Ready 'Next page'
        Invoke-Control 'Next page'
        Find-Control ("Showing 61" + [char]0x2013 + "120 of 60,001 photographs") 15 | Out-Null
        Save-Screenshot 'slow-gallery'
    } finally { Stop-Desktop }
    Start-Desktop $workspace
    try {
        Find-Control ("Showing 1" + [char]0x2013 + "60 of 60,001 photographs") 15 | Out-Null
        $selection = (Find-Control 'Sort photographs' 5 ComboBox).GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
        if ($selection.Current.GetSelection()[0].Current.Name -ne 'Filename') { throw 'Sort did not persist' }
    } finally { Stop-Desktop }
    Record 'Slow search, cancellation and saved sort' 'UI' 'passed' 'Obsolete query cancelled with previous gallery hidden. Single result held. Paging and filename order survived restart.' 'slow-gallery.png'
}

function Test-RollbackCopy {
    $oldExe = Join-Path $artifacts 'irc5\PhotoArchive-engineering-rc-5\app\PhotoArchive.Desktop.exe'
    $trial = Join-Path $evidence 'gallery\rollback'
    $snapshot = @(Get-ChildItem -LiteralPath (Join-Path $evidence 'gallery\upgrade\migration-backups') -Filter 'catalogue-schema-28-before-30-*.sqlite')
    if ($snapshot.Count -ne 1) { throw 'Expected one pre-upgrade backup' }
    $hash = (Get-FileHash -LiteralPath $snapshot[0].FullName).Hash
    if ((Get-FileHash -LiteralPath (Join-Path $trial 'catalogue.sqlite')).Hash -ne $hash) { throw 'Rollback copy mismatch' }
    Start-Desktop $trial '' $oldExe
    try {
        Find-Control 'one.png' 15 ListItem | Out-Null
        Save-Screenshot 'rc5-rollback'
    } finally { Stop-Desktop }
    if ((Get-FileHash -LiteralPath $snapshot[0].FullName).Hash -ne $hash) { throw 'Retained backup changed' }
    Record 'RC5 opens rollback copy' 'installed RC5 + SHA256' 'passed' 'Previous installation displayed the restored synthetic gallery. Retained baseline hash unchanged.' 'rc5-rollback.png'
}

function Test-MultipleGroups {
    $workspace = Join-Path $evidence 'collections/catalogue'
    Start-Desktop $workspace
    try {
        Invoke-Control 'People'
        Find-Control 'Review Suggested person 2' 10 Button | Out-Null
        $untouched = @(Controls | Where-Object { $_.Current.Name -like 'Awaiting review * 3 remaining' })
        if ($untouched.Count -ne 2) { throw 'Expected two untouched groups without named people' }
        Invoke-Control 'Review Suggested person 1'
        Wait-Ready 'Select all faces'
        $first = @(Controls | Where-Object { $_.Current.Name -like 'Select face *Awaiting review' } | ForEach-Object { $_.Current.Name })
        if ($first.Count -ne 3) { throw 'Unexpected first group' }
        Invoke-Control 'Show full photograph'
        Invoke-Control 'Show face thumbnails'
        Invoke-Control 'Skip for now'
        Wait-Ready 'Select all faces'
        $second = @(Controls | Where-Object { $_.Current.Name -like 'Select face *Awaiting review' } | ForEach-Object { $_.Current.Name })
        if ($second.Count -ne 3 -or ($first | Where-Object { $_ -in $second })) { throw 'Skip did not open a different group' }
        Invoke-Control 'Select all faces'
        Edit 'Create a new person' 'Casey'
        Invoke-Control 'Confirm and review next'
        Wait-Ready 'Select all faces'
        $next = @(Controls | Where-Object { $_.Current.Name -like 'Select face *Awaiting review' } | ForEach-Object { $_.Current.Name })
        if (Compare-Object $first $next) { throw 'Confirmation did not open the remaining group' }
        Invoke-Control 'Select all faces'
        Choose-Option 'Existing person' 'Casey'
        Invoke-Control 'Confirm and review next'
        Find-Control 'No groups in this view. Choose another review filter.' 10 | Out-Null
        Save-Screenshot 'groups-complete'
        Invoke-Control 'Named people (1)'
        Invoke-Control 'Browse Casey'
        Find-Control 'one.png' 10 ListItem | Out-Null
        if (@(Gallery-Items).Count -ne 6) { throw 'Expected six confirmed photographs' }
    } finally { Stop-Desktop }
    Record 'Two groups assigned through human confirmation' 'UI' 'passed' 'Suggestions opened first. Skip preserved all three faces. Confirm advanced and both groups contributed six photographs to the same name.' 'groups-complete.png'
}
