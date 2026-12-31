function Test-Previews {
    Start-Desktop $diagnosticWorkspace
    try {
        Find-Control 'gamma.png' 10 ListItem | Out-Null
        Start-Sleep -Milliseconds 600
        Save-Screenshot 'gallery'
        $unavailable = @(Controls | Where-Object { $_.Current.Name -eq 'Preview unavailable' }).Count
        foreach ($name in 'gamma.png','icc.jpg','small.png') { Find-Control $name 5 ListItem | Out-Null }
        $previews = @(Controls | Where-Object { $_.Current.Name -like 'Preview: *' -and !$_.Current.IsOffscreen }).Count
        Select-Control 'small.png' ListItem
        Invoke-Control 'Inspect photograph'
        Start-Sleep -Milliseconds 900
        $missing = @(Controls | Where-Object { $_.Current.Name -eq 'Photograph preview unavailable. Cached metadata remains accessible.' }).Count
        $preview = Find-Control 'Selected photograph preview' 5 Image
        if ($preview.Current.IsOffscreen -or $preview.Current.BoundingRectangle.IsEmpty) { throw 'Inspector preview not visible' }
        Find-Control 'small.png' 5 Text | Out-Null
        Save-Screenshot 'inspector'
        if ($unavailable -or $missing -or $previews -ne 6) {
            Record 'Tagged image previews' 'UI' 'failed' "$unavailable unavailable of six. Inspector unavailable messages for 597 x 440 PNG: $missing." 'gallery.png, inspector.png' 'Rendering metadata'
        } else {
            Record 'Tagged image previews' 'UI' 'passed' "No unavailable previews reported. $previews visible preview controls." 'gallery.png, inspector.png'
        }
    } finally { Stop-Desktop }
}
function Test-NameSearch {
    Start-Desktop $diagnosticWorkspace
    try {
        Find-Control 'gamma.png' 10 ListItem | Out-Null
        Edit 'Search photographs' 'Synthetic Rowan'
        Invoke-Control 'Search photos'
        Start-Sleep -Milliseconds 750
        $results = @(List-Items 'Photograph gallery' | ForEach-Object { $_.Current.Name })
        Save-Screenshot 'name-search'
        Invoke-Control 'Clear filters'
        Find-Control 'gamma.png' 10 ListItem | Out-Null
        Invoke-Control 'People'
        Invoke-Control 'Browse Synthetic Rowan'
        Find-Control ("Showing 1" + [char]0x2013 + "1 of 1 photograph") | Out-Null
        Save-Screenshot 'people-filter'
        Record 'Confirmed person filter and clear filters' 'UI' 'passed' 'Cleared filters restored gallery. Named person returned one photo.' 'people-filter.png'
        $confirmed = @(List-Items 'Photograph gallery' | ForEach-Object { $_.Current.Name })
        if ($results.Count -eq 1 -and $results[0] -eq $confirmed[0]) {
            Record 'Search confirmed name in general text' 'UI' 'passed' 'Both searches returned the same photograph.' 'name-search.png, people-filter.png'
        } else {
            Record 'Search confirmed name in general text' 'UI' 'failed' "General search returned $($results.Count) and dedicated filter returned one." 'name-search.png, people-filter.png' 'Confirmed name search'
        }
    } finally { Stop-Desktop }
}
function Test-VisualEntry([string]$entry, [string]$file) {
    $missing = @(Controls | Where-Object { $_.Current.Name -eq 'Configure components' }).Count
    Save-Screenshot $file
    if ($missing) {
        Record "Visual search from $entry" 'UI' 'failed' 'Direct gallery enabled. Filtered gallery asks for CLIP configuration.' "direct.png, $file.png" 'Visual search configuration'
    } else {
        $field = Find-Control 'Search photographs' 5 Edit
        if (!$field.Current.IsEnabled -or !(Find-Control 'Search photos' 5 Button).Current.IsEnabled -or
            (Find-Control 'Search mode' 5 ComboBox).GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()[0].Current.Name -ne 'Visual meaning') {
            throw 'Visual search disabled or incorrect mode'
        }
        Record "Visual search from $entry" 'UI' 'passed' 'Visual search enabled in both entry points.' "direct.png, $file.png"
    }
}
function Test-Events {
    Start-Desktop $diagnosticWorkspace $clip
    try {
        Find-Control 'gamma.png' 25 ListItem | Out-Null
        Choose-Option 'Search mode' 'Visual meaning'
        if (!(Find-Control 'Search photos' 5 Button).Current.IsEnabled) { throw 'Direct visual search unavailable' }
        Save-Screenshot 'direct'
        Invoke-Control 'People'
        Invoke-Control 'Browse Synthetic Rowan'
        Find-Control 'Back to people' | Out-Null
        Choose-Option 'Search mode' 'Visual meaning'
        Test-VisualEntry 'Named people' 'named-model'
        Invoke-Control 'Events'
        Invoke-Control 'Create or discover events'
        Select-Control 'First outing' ListItem
        Start-Sleep -Milliseconds 550
        $item = @(List-Items 'Event photographs')[0]
        $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 600
        Save-Screenshot 'event-first'
        $first = @(Controls | Where-Object { $_.Current.Name -like 'Event preview: *' -and !$_.Current.IsOffscreen })
        Select-Control 'Second outing' ListItem
        Start-Sleep -Milliseconds 600
        Save-Screenshot 'event-second'
        if (@(List-Items 'Event photographs').Count) { throw 'Second event should be empty' }
        $remaining = @(Controls | Where-Object { $_.Current.Name -like 'Event preview: *' -and !$_.Current.IsOffscreen })
        if ($first.Count -eq 1 -and !$remaining.Count) {
            Record 'Clear preview when switching to empty event' 'UI' 'passed' 'Previous preview cleared with empty membership.' 'event-first.png, event-second.png'
        } elseif ($remaining.Count) {
            Record 'Clear preview when switching to empty event' 'UI' 'failed' 'Stale preview remains.' 'event-first.png, event-second.png' 'Event preview'
        } else {
            Record 'Clear preview when switching to empty event' 'UI + screenshot review' 'deferred' 'Inspect previous and empty-event captures.' 'event-first.png, event-second.png' 'Event preview'
        }
        Select-Control 'Third outing' ListItem
        Start-Sleep -Milliseconds 550
        $other = @(List-Items 'Event photographs')[0]
        $otherName = $other.Current.Name
        $other.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Select-Control 'First outing' ListItem
        Select-Control 'Third outing' ListItem
        Start-Sleep -Milliseconds 600
        $current = @(List-Items 'Event photographs')
        if ($current.Count -ne 1 -or $current[0].Current.Name -ne $otherName) { throw 'Event membership mismatch' }
        $current[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        Save-Screenshot 'event-third'
        Record 'Rapid event switching' 'UI' 'passed' 'Correct membership after rapid switching.' 'event-third.png'
        Select-Control 'First outing' ListItem
        Close-Dialog 'Events'
        Invoke-Control 'Browse First outing'
        Find-Control 'Back to events' | Out-Null
        Choose-Option 'Search mode' 'Visual meaning'
        Test-VisualEntry 'Events' 'event-model'
        Invoke-Control 'Albums'
        Invoke-Control 'Browse Synthetic album'
        Find-Control 'Back to albums' | Out-Null
        Choose-Option 'Search mode' 'Visual meaning'
        Test-VisualEntry 'Albums' 'album-model'
    } finally { Stop-Desktop }
}
function Test-CompletedWorkflow {
    $workspace = Join-Path $evidence 'feedback\catalogue'
    Start-Desktop $workspace
    try {
        Invoke-Control 'Process photographs'
        Choose-Option 'Processing source' 'RC3 synthetic photographs'
        Select-Preset 'Minimal'
        Wait-Ready
        Find-Control 'Start processing' | Out-Null
        (Find-Control 'Choose individual operations' 5 Button).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        $check = Find-Control 'Read photograph information' 5 CheckBox
        if ($check.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'On') { throw 'Metadata selection not enabled' }
        Invoke-Control 'Start processing'
        Start-Sleep -Milliseconds 1800
        $statement = ''
        for ($i = 0; $i -lt 10; $i++) {
            $statement = @(Controls | Where-Object { $_.Current.Name -like '2 of 2 operations complete' } | ForEach-Object { $_.Current.Name })
            if ($statement) { break }
            Start-Sleep -Milliseconds 500
        }
        Save-Screenshot 'workflow-complete'
        $text = @(Controls | ForEach-Object { $_.Current.Name }) -join ' '
        if (!$statement -or $text -match 'remaining' -or $text -notmatch 'Discover photographs' -or $text -notmatch 'Read photograph information' -or
            $statement -notmatch '2 of 2 operations complete' -or $text -notmatch '2 photographs found' -or $text -notmatch '1 photograph examined for information .* 1 reused or unchanged .* 1 failed') {
            throw 'Completed workflow summary missing stages or retained an ETA'
        }
        Record 'Completed workflow counters and ETA' 'UI' 'passed' '2 operations complete, 2 found, 1 examined, 1 reused, 1 failed, no ETA.' 'workflow-complete.png'
    } finally { Stop-Desktop }
}
function Test-Feedback {
    $workspace = Join-Path $evidence 'feedback\catalogue'
    $backup = (New-Item -ItemType Directory -Path (Join-Path $evidence 'feedback\independent')).FullName
    Start-Desktop $workspace
    try {
        Invoke-Control 'Library tools'
        Find-Control 'Recent scans' | Out-Null
        Start-Sleep -Milliseconds 600
        $text = @(Controls | ForEach-Object { $_.Current.Name }) -join ' '
        Save-Screenshot 'feedback'
        if ($text -match 'Completed successfully' -and $text -match 'Completed with errors' -and $text -match 'UnsupportedFormat') {
            Record 'Earlier failure visible after later scan' 'UI' 'passed' 'Successful scan and earlier metadata error both visible.' 'feedback.png'
        } else {
            Record 'Earlier failure visible after later scan' 'UI' 'failed' 'Expected status or error missing.' 'feedback.png' 'Processing summary'
        }
        Invoke-Control 'Settings'
        Select-Control 'Backups and performance' TabItem
        Edit 'Default independent backup folder' $backup
        Invoke-Control 'Save workspace settings'
        Find-Control (([char]0x2713) + ' Settings saved. Restart to apply speed changes.') | Out-Null
        Save-Screenshot 'settings'
    } finally { Stop-Desktop }
    Start-Desktop $workspace
    try {
        Invoke-Control 'Settings'
        Select-Control 'Backups and performance' TabItem
        if ((Read-Value 'Default independent backup folder') -ne $backup) { throw 'Backup setting did not persist' }
        Save-Screenshot 'settings-reopened'
        Record 'Settings persist after restart' 'UI' 'passed' 'Saved default backup path reopened correctly.' 'settings.png, settings-reopened.png'
    } finally { Stop-Desktop }
}
function Open-CandidateGroup {
    Invoke-Control 'People'
    Invoke-Control 'Suggested people (1)'
    Invoke-Control 'Discover recurring people'
    $dialog = Find-Control 'Recurring people' 8 Window
    $filter = $dialog.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition(
        [Windows.Automation.AutomationElement]::NameProperty, 'Review filter')))
    $expand = $filter.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    Select-Control 'All' ListItem
    if ($expand.Current.ExpandCollapseState -eq 'Expanded') { $expand.Collapse() }
    Start-Sleep -Milliseconds 500
    $member = @(List-Items 'People photographs')[0]
    $member.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Open-Faces {
    Invoke-Control 'Review / name selected candidate group or face'
    Find-Control 'Show full photograph' 10 Button | Out-Null
}
function Select-ReviewedFace($state) {
    (Find-Control 'Review history and evidence' 5 Button).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Check-Control 'Explicitly replace existing decisions'
    $choice = @(Controls | Where-Object { $_.Current.Name -like "Select face *$state" })[0]
    $choice.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
}
function Assert-FaceCounts($confirmed,$rejected,$remaining) {
    $limit = [DateTime]::UtcNow.AddSeconds(5)
    do {
        if (@(Controls | Where-Object { $_.Current.Name -like "*$confirmed confirmed * $rejected rejected * $remaining remaining" }).Count) { return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $limit)
    throw "Missing review counts ($confirmed confirmed, $rejected rejected, $remaining remaining)."
}
function Test-Recurring {
    Start-Desktop $diagnosticWorkspace
    try {
        Open-CandidateGroup
        Open-Faces
        Assert-FaceCounts 1 0 2
        Invoke-Control 'Select all faces'
        Choose-Option 'Existing person' 'Synthetic Rowan'
        Invoke-Control 'Confirm and review next'
        $selected = @(List-Items 'People photographs' | Where-Object { $_.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected })
        if ($selected.Count -ne 1) { throw 'Selected member lost after confirmation' }
        Record 'Keep current member after confirmation' 'UI' 'passed' 'All filter retained the selected member after confirmation.' 'confirmed.png'
        Open-Faces
        Assert-FaceCounts 3 0 0
        Save-Screenshot 'confirmed'
        Select-ReviewedFace 'Synthetic Rowan'
        Invoke-Control 'Remove associations'
        Open-Faces
        Assert-FaceCounts 2 0 1
        Invoke-Control 'Select all faces'
        Invoke-Control 'Reject selected faces'
        Open-Faces
        Assert-FaceCounts 2 1 0
        Save-Screenshot 'rejected'
        Record 'Recurring confirmation counters' 'UI' 'passed' 'Three confirmed, then two confirmed and one awaiting review, then two confirmed and one rejected.' 'confirmed.png, rejected.png'
        Invoke-Control 'Back to people'
    } finally { Stop-Desktop }
}
function Test-EventReview {
    Start-Desktop $diagnosticWorkspace
    try {
        Invoke-Control 'Events'
        Invoke-Control 'Create or discover events'
        Select-Control 'First outing' ListItem
        Start-Sleep -Milliseconds 500
        $first = @(List-Items 'Event photographs')[0]
        $firstName = $first.Current.Name
        $first.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Select-Control 'Third outing' ListItem
        Start-Sleep -Milliseconds 450
        if (@(Controls | Where-Object { $_.Current.Name -like 'Event preview: *' }).Count) { throw 'Unselected event has a preview' }
        if ((Find-Control 'Reject selected memberships' 5 Button).Current.IsEnabled) { throw 'Rejection enabled without selection' }
        $other = @(List-Items 'Event photographs')[0]
        $other.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Reject selected memberships'
        Find-Control (([char]0x2713) + ' 1 membership rejected in Third outing. Original files unchanged.') | Out-Null
        $rejected = @(List-Items 'Event photographs')[0]
        if ($rejected.Current.Name -notlike '*Rejected*') { throw 'Missing rejection' }
        Save-Screenshot 'event-rejected'
        Select-Control 'First outing' ListItem
        Start-Sleep -Milliseconds 500
        if (@(List-Items 'Event photographs')[0].Current.Name -ne $firstName) { throw 'Wrong membership changed' }
        Select-Control 'Third outing' ListItem
        Start-Sleep -Milliseconds 500
        $rejected = @(List-Items 'Event photographs')[0]
        $rejected.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Confirm selected memberships'
        Start-Sleep -Milliseconds 700
        if (@(List-Items 'Event photographs')[0].Current.Name -notlike '*Confirmed*') { throw 'Missing confirmation' }
        Save-Screenshot 'event-confirmed'
        Record 'Event review stays with selected membership' 'UI' 'passed' 'No selection refused. Only the third event changed. Reconfirmation succeeded.' 'event-rejected.png, event-confirmed.png'
    } finally { Stop-Desktop }
}
function Test-IndividualReview {
    Start-Desktop $diagnosticWorkspace
    try {
        Open-CandidateGroup
        (Find-Control 'Discover candidate groups' 5 Button).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        Invoke-Control 'Refresh people'
        Start-Sleep -Milliseconds 600
        $selected = @(List-Items 'People photographs' | Where-Object { $_.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected })
        if ($selected.Count -ne 1) { throw 'Refresh lost selected member' }
        Open-Faces
        Select-ReviewedFace 'Rejected'
        Edit 'Create a new person' 'Synthetic second reviewer'
        Invoke-Control 'Confirm and review next'
        Open-Faces
        Assert-FaceCounts 3 0 0
        if (@(Controls | Where-Object { $_.Current.Name -like 'Select face *Synthetic second reviewer' }).Count -ne 1) { throw 'Incorrect individual confirmation' }
        Save-Screenshot 'individual-review'
        Record 'Refresh and individual human confirmation' 'UI' 'passed' 'Refresh retained selection. One explicitly corrected rejection was assigned to the new person.' 'individual-review.png'
        Invoke-Control 'Back to people'
    } finally { Stop-Desktop }
}
