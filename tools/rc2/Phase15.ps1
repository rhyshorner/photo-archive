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
        Check-Choice $feature On
        Check-Choice 'Find recurring faces' On
        foreach ($name in @('Read camera information','Read text inside photographs','Generate private descriptions',
            'Find recurring faces','Explore locations and maps','Suggest events')) {
            Check-Choice $name On
            (Find-Control $name 5 CheckBox).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        }
        Check-Choice $feature On
        Check-Choice 'Find recurring faces' Off
        Close-Dialog 'Get started with PhotoArchive'
        Find-Control 'Add photographs' 10 Button | Out-Null
        $draft = (Get-Content -Raw "$workspace/workspace-settings.json" | ConvertFrom-Json).Draft
        if (@($draft.Capabilities).Count -ne 1 -or $draft.Capabilities -ne $feature) { throw 'Incorrect saved feature selection' }
    } finally { Stop-Desktop }
    Start-Desktop $workspace
    try {
        Invoke-Control 'Resume setup'
        Check-Choice $feature On
        Check-Choice 'Find recurring faces' Off
        Save-Screenshot 'resumed-features'
        Close-Dialog 'Get started with PhotoArchive'
        Find-Control 'Add photographs' 10 Button | Out-Null
    } finally { Stop-Desktop }
    Record 'Setup draft and individual selection' 'UI + saved settings' 'passed' 'All selected initially, individual opt-outs and draft restart checked.' 'resumed-features.png'
}

function Test-SearchRace($workspace) {
    Start-Desktop $workspace
    try {
        Find-Control 'Next page' 60 Button | Out-Null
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
        Wait-Ready 'Next page'
        Choose-Option 'Sort photographs' 'Filename'
        Wait-Ready 'Next page'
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

function Test-InspectorEvidence($workspace) {
    Start-Desktop $workspace
    try {
        foreach ($name in 'pending.jpg','unknown.jpg','no-offset.jpg','with-offset.jpg') {
            Find-Control $name 25 ListItem | Out-Null
            Select-Control $name ListItem
            Invoke-Control 'Inspect photograph'
            Find-Control 'Close preview and return to gallery' 8 Button | Out-Null
            if ($name -eq 'unknown.jpg') {
                $details = (Find-Control 'Advanced details' 5 Button).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
                if ($details.Current.ToggleState -eq 'Off') { $details.Toggle() }
            }
            $expected = switch ($name) {
                'pending.jpg' { @('Date not yet checked','Choose Read photograph information') }
                'unknown.jpg' { @('Date unknown','Dates and locations may be absent') }
                'no-offset.jpg' { @('14:23:10.123','Time zone unknown','2 . 3 encoded pixels','3 . 2 oriented pixels') }
                'with-offset.jpg' { @('14:23:10.123','\+10:00','Recorded values disagree') }
            }
            $deadline = [DateTime]::UtcNow.AddSeconds(10)
            do {
                $description = @(Controls | ForEach-Object { $_.Current.Name }) -join ' '
                $missing = @($expected | Where-Object { $description -notmatch $_ })
                if (!$missing) { break }
                Start-Sleep -Milliseconds 200
            } while ([DateTime]::UtcNow -lt $deadline)
            if ($missing) {
                $observed = @(Controls | ForEach-Object { $_.Current.Name } | Where-Object {
                    $_ -match 'Capture|pixels|Date unknown|processing completed|Time zone|recorded values'
                })
                throw "Inspector for $name lacked $missing. Observed $observed"
            }
            Save-Screenshot ("inspector-" + $name.Replace('.jpg',''))
            Record "Inspector $name" 'installed UI' 'passed' ($expected -join ', ') ("inspector-" + $name.Replace('.jpg','.png'))
            if ($name -eq 'with-offset.jpg') {
                Invoke-Control 'Compare conflicting observations'
                Find-Control 'Observed metadata' 10 TabItem | Out-Null
                $values = @(Controls | ForEach-Object { $_.Current.Name }) -join ' '
                if ($values -notmatch 'Sidecar description' -or $values -notmatch 'Embedded description') {
                    throw 'Conflict detail did not disclose both observations'
                }
                Save-Screenshot 'conflict-observations'
                Invoke-Control 'Back to photograph'
            }
            Invoke-Control 'Close preview and return to gallery'
        }
        Invoke-Control 'Help'
        Find-Control 'Help with publishing metadata' 8 Button | Out-Null
        if (!(@(Controls | Where-Object { $_.Current.Name -like '*All text also matches folders*' }).Count)) {
            throw 'Expected RC6 contextual search guidance'
        }
        Record 'Contextual search and publication help' 'installed UI' 'passed' 'Help exposed the updated search guidance and publication control.' ''
    } finally { Stop-Desktop }
}

function Test-PagedPerson($workspace) {
    $person = 'Synthetic Alexandra of the long display name'
    Start-Desktop $workspace
    try {
        Find-Control 'Next page' 35 Button | Out-Null
        Set-Size 970 730
        Invoke-Control 'People'
        Invoke-Control "Browse $person"
        Find-Control ('Showing 1' + [char]0x2013 + '60 of 71 photographs') 25 | Out-Null
        $next = Find-Control 'Next page' 5 Button
        if ($next.Current.IsOffscreen) { throw 'Person pager is offscreen' }
        Invoke-Control 'Next page'
        Find-Control ('Showing 61' + [char]0x2013 + '71 of 71 photographs') 12 | Out-Null
        $items = @(Gallery-Items)
        if ($items.Count -ne 11) { throw 'Wrong final person page' }
        Save-Screenshot 'person-page'
        $items[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Inspect photograph'
        Find-Control 'Close preview and return to gallery' 10 Button | Out-Null
        $limit = [DateTime]::UtcNow.AddSeconds(8)
        do {
            $labels = @(Controls | ForEach-Object { $_.Current.Name }) -join ' '
            if ($labels.Contains("Confirmed people") -and $labels.Contains($person) -and $labels.Contains("Unreviewed faces")) { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $limit)
        if (!$labels.Contains('Unreviewed faces') -or !$labels.Contains('Confirmed people') -or !$labels.Contains($person)) {
            throw 'Missing mixed face labels'
        }
        Save-Screenshot 'mixed-inspector'
        Invoke-Control 'Review people'
        Find-Control 'Person aliases' 10 Edit | Out-Null
        Close-Dialog 'Named people'
        Invoke-Control 'Close preview and return to gallery'
        Find-Control ('Showing 61' + [char]0x2013 + '71 of 71 photographs') 10 | Out-Null
        Record 'Person paging, mixed identities and review' 'UI' 'passed' 'Shared 60-photo page size, final 11 photos, separate unreviewed and confirmed labels, named-person dialog and gallery return.' 'person-page.png, mixed-inspector.png'
    } finally { Stop-Desktop }
}

function Test-RollbackCopy {
    $oldExe = Join-Path $artifacts 'irc5\PhotoArchive-engineering-rc-5\app\PhotoArchive.Desktop.exe'
    $trial = Join-Path $evidence 'gallery\rollback'
    $snapshot = @(Get-ChildItem -LiteralPath (Join-Path $evidence 'gallery\upgrade\migration-backups') -Filter 'catalogue-schema-28-before-31-*.sqlite')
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
