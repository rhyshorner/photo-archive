function Test-Collections {
    $exif = ''
    Start-Desktop (Join-Path $evidence 'collections\catalogue') $clip $exe
    try {
        Start-Sleep -Seconds 2
        Find-Control 'one.png' 10 ListItem | Out-Null
        Invoke-Control 'People'
        Find-Control 'Browse Rowan' 8 Button | Out-Null
        Capture 'people'
        Invoke-Control 'Browse Rowan'
        Find-Control 'one.png' 8 ListItem | Out-Null
        Choose-Option 'Search mode' 'Visual meaning'
        if (!(Find-Control 'Search photos' 4 Button).Current.IsEnabled) { throw 'Visual search unavailable' }
        Choose-Option 'Search mode' 'Text'
        Edit 'Search photographs' 'Rowan'
        Invoke-Control 'Search photos'
        Start-Sleep -Milliseconds 600
        Check-Items 1
        Select-Control 'one.png' ListItem
        (Find-Control 'one.png' 3 ListItem).SetFocus()
        Send-GalleryKey 13 28
        Find-Control 'Back to gallery' 4 Button | Out-Null
        Send-GalleryKey 27 1
        if ((Read-Value 'Search photographs') -ne 'Rowan') { throw 'Search state lost' }
        Find-Control '1 selected' 4 | Out-Null
        Capture 'person'
        Invoke-Control 'Clear filters'
        Start-Sleep -Milliseconds 500
        Check-Items 1
        Invoke-Control 'Back to people'
        Invoke-Control 'Suggested people'
        Find-Control 'Review Suggested person 1' 8 Button | Out-Null
        Capture 'suggestions'
        Invoke-Control 'Review Suggested person 1'
        Find-Control 'Select all displayed' 5 Button | Out-Null
        Invoke-Control 'Select all displayed'
        Start-Sleep -Milliseconds 500
        Capture 'review'
        Invoke-Control 'Clear selection'
        $faces = @(List-Items 'Faces to review' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'})
        if ($faces.Count -ne 3) { throw 'Wrong number of faces' }
        $faces[1].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Edit 'Person name' 'Casey'
        Invoke-Control 'Create person'
        Start-Sleep -Milliseconds 700
        if (!$faces[1].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) { throw 'Selection lost' }
        Invoke-Control 'Confirm selected faces'
        Start-Sleep -Milliseconds 800
        Select-Control 'Rowan' ListItem
        $faces = @(List-Items 'Faces to review' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'})
        $faces[2].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Confirm selected faces'
        Start-Sleep -Milliseconds 800
        Close-Dialog 'Named people'
        Invoke-Control 'Named people'
        Find-Control 'Browse Casey' 8 Button | Out-Null
        Invoke-Control 'Browse Casey'
        Start-Sleep -Milliseconds 800
        Check-Items 1
        Invoke-Control 'Back to people'
        Invoke-Control 'Browse Rowan'
        Start-Sleep -Milliseconds 600
        Check-Items 2
        'Face review passed'
        Invoke-Control 'Places'
        Start-Sleep -Milliseconds 800
        Save-Screenshot 'places'
        Invoke-Control 'Suggested locations'
        Start-Sleep -Seconds 1
        $item = @(List-Items 'Photograph gallery' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'})
        if ($item.Count -ne 1) { throw "Expected one suggestion, got $($item.Count)" }
        $item[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Inspect photograph'
        Start-Sleep -Milliseconds 800
        Find-Control 'Review location suggestion' 4 Button | Out-Null
        Save-Screenshot 'location'
        Invoke-Control 'Review location suggestion'
        Find-Control 'Confirm location suggestion' 5 Button | Out-Null
        Save-Screenshot 'location-review'
        Close-Dialog 'Metadata inspector'
        Invoke-Control 'Back to gallery'
        Invoke-Control 'Back to places'
        Invoke-Control 'Offline map'
        Start-Sleep -Seconds 1
        Invoke-Control 'Fit results'
        Start-Sleep -Milliseconds 600
        Save-Screenshot 'map-without-pack'
        Close-Dialog 'Offline geographic map'

        Invoke-Control 'Events'
        Start-Sleep -Seconds 1
        Save-Screenshot 'events'
        Invoke-Control 'Review Suggested occasion 2026-12-18'
        Find-Control 'Select all displayed' 8 Button | Out-Null
        Start-Sleep -Milliseconds 500
        Invoke-Control 'Select all displayed'
        Start-Sleep -Milliseconds 500
        Save-Screenshot 'event-detail'
        Edit 'Event name' 'Garden afternoon'
        Edit 'Event type, e.g. holiday' 'Walk'
        Check-Control "Confirm this event's name and type"
        Invoke-Control 'Save event'
        Start-Sleep -Milliseconds 900
        $members = @(List-Items 'Event photographs' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'})
        if ($members.Count -ne 3) { throw 'Unexpected proposed membership' }
        $members[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Confirm selected memberships'
        Start-Sleep -Milliseconds 600
        $members = @(List-Items 'Event photographs' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'})
        $members[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Reject selected memberships'
        Start-Sleep -Milliseconds 700
        $members = @(List-Items 'Event photographs' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'})
        $members[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-Control 'Confirm selected memberships'
        Start-Sleep -Milliseconds 600
        Select-Control 'Afternoon walk' ListItem
        Select-Control 'Empty event' ListItem
        Select-Control 'Afternoon walk' ListItem
        Start-Sleep -Milliseconds 800
        $members = @(List-Items 'Event photographs' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'})
        if ($members.Count -ne 2) { throw 'Stale event populated' }
        $members[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800
        Select-Control 'Empty event' ListItem
        Start-Sleep -Milliseconds 500
        if (@(List-Items 'Event photographs' | Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'}).Count) { throw 'Stale event' }
        if (@(Controls | Where-Object {$_.Current.Name -like 'Event preview: *' -and !$_.Current.IsOffscreen}).Count) { throw 'Stale preview' }
        Close-Dialog 'Events'
        Find-Control 'Browse Garden afternoon' 6 Button | Out-Null
        Invoke-Control 'Browse Garden afternoon'
        Start-Sleep -Milliseconds 800
        Check-Items 1
        Invoke-Control 'Back to events'
        'Events passed'
    } finally { Stop-Desktop }
    Start-Desktop $workspace '' $exe
    try {
        Find-Control 'Sunset.jpg' 15 ListItem | Out-Null
        Invoke-Control 'Albums'
        Find-Control 'Browse By the sea' 10 Button | Out-Null
        Capture 'albums'
        Invoke-Control 'Browse By the sea'
        Find-Control 'Sunset.jpg' 6 ListItem | Out-Null
        Check-Items 1
        Invoke-Control 'Back to albums'
        Invoke-Control 'Create or manage albums'
        Edit 'Album name' 'A day outdoors'
        Edit 'Album description' 'My favourite views'
        Invoke-Control 'Create album'
        Start-Sleep -Milliseconds 800
        Close-Dialog 'Albums'
        Invoke-Control 'All photographs'
        Select-Control 'Sunset.jpg' ListItem
        Invoke-Control 'Select displayed photos'
        Invoke-Control 'More actions'
        Invoke-Control 'Add to album'
        Select-Control 'A day outdoors' ListItem
        Invoke-Control 'Add 12 selected photographs'
        Start-Sleep -Milliseconds 900
        Close-Dialog 'Albums'
        Invoke-Control 'Albums'
        Find-Control 'Browse A day outdoors' 8 Button | Out-Null
        Capture 'albums'
        Invoke-Control 'Browse A day outdoors'
        Find-Control 'Sunset.jpg' 8 ListItem | Out-Null
        Check-Items 12
        Capture 'album'
        Select-Control 'Sunset.jpg' ListItem
        Invoke-Control 'More actions'
        Invoke-Control 'Remove from album'
        Start-Sleep -Milliseconds 700
        Check-Items 11
        Invoke-Control 'Edit album'
        Edit 'Album name' 'Outdoors'
        Edit 'Album description' 'Day trip'
        Invoke-Control 'Save album changes'
        Start-Sleep -Milliseconds 800
        Close-Dialog 'Albums'
        Invoke-Control 'Back to albums'
        Find-Control 'Browse Outdoors' 6 Button | Out-Null
        'Album changes passed'
    } finally { Stop-Desktop }
    Start-Desktop $workspace '' $exe
    try {
        Find-Control 'Sunset.jpg' 10 ListItem | Out-Null
        Invoke-Control 'Albums'
        Invoke-Control 'Browse Outdoors'
        Find-Control 'Bay.jpg' 5 ListItem | Out-Null
        Check-Items 11
    } finally { Stop-Desktop }
    Start-Desktop (Join-Path $evidence 'collections\catalogue') $clip $exe
    try {
        Find-Control 'one.png' 15 ListItem | Out-Null
        Invoke-Control 'People'
        Invoke-Control 'Browse Casey'
        Start-Sleep -Milliseconds 600
        Check-Items 1
        Invoke-Control 'Events'
        Invoke-Control 'Browse Garden afternoon'
        Start-Sleep -Milliseconds 600
        Check-Items 1
    } finally { Stop-Desktop }
    Write-Output 'Collection decisions and membership survived restart.'
    Start-Desktop (Join-Path $evidence 'collections\catalogue') '' $exe (Join-Path $root '.artifacts\geography\world-pack')
    try {
        Find-Control 'one.png' 15 ListItem | Out-Null
        Invoke-Control 'Places'
        Invoke-Control 'Offline map'
        Find-Control 'Fit results' 8 Button | Out-Null
        Start-Sleep -Seconds 2
        $rows = @(List-Items 'Map photographs' | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem' })
        if ($rows.Count -ne 2) { throw 'Only the two photographs with valid GPS should be mapped' }
        Capture 'map'
        Invoke-Control 'Zoom in'
        Invoke-Control 'Reset world'
        Start-Sleep -Seconds 1
        Invoke-Control 'Fit results'
        Capture 'map-close'
    } finally { Stop-Desktop }
}
