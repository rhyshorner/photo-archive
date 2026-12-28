function Assert-Visible([string]$name, [string]$role) {
    $control = Find-Control $name 8 $role
    if ($control.Current.IsOffscreen -or $control.Current.BoundingRectangle.IsEmpty) {
        throw "$name is outside the visible window"
    }
    return $control
}

function Test-Accessibility {
    $time = [Diagnostics.Stopwatch]::StartNew()
    Start-Desktop $workspace '' $exe
    try {
        $tile = Assert-Visible 'Sunset.jpg' 'ListItem'
        $startup = $time.ElapsedMilliseconds
        $window = @(Windows)[0].Current.NativeWindowHandle
        $dpi = [PhotoArchiveCapture]::GetDpiForWindow($window)
        if (!$dpi) { throw 'Window DPI unavailable' }
        $nav = Assert-Visible 'All photographs' 'Button'
        $nav.SetFocus()
        Send-GalleryKey 9 15
        $next = Assert-Visible 'Folders' 'Button'
        if (!$next.Current.HasKeyboardFocus) { throw 'Tab did not reach Folders' }
        Save-Screenshot 'focus'
        Send-GalleryKey 13 28
        Find-Control 'Registered storage sources' 8 List | Out-Null
        Invoke-Control 'All photographs'
        $tile = Assert-Visible 'Sunset.jpg' 'ListItem'
        $tile.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $tile.SetFocus()
        Send-GalleryKey 13 28
        $back = Assert-Visible 'Back to gallery' 'Button'
        if (!$back.Current.HasKeyboardFocus) { throw 'Inspector did not receive focus' }
        if ((Find-Control 'Previous photograph' 5 Button).Current.IsEnabled) { throw 'First photograph has a previous item' }
        Send-GalleryKey 27 1
        $gallery = Find-Control 'Photograph gallery' 5 List
        $tile = Find-Control 'Sunset.jpg' 5 ListItem
        if (!$gallery.Current.HasKeyboardFocus -and !$tile.Current.HasKeyboardFocus) { throw 'Escape lost gallery focus' }
        $search = Assert-Visible 'Search photographs' 'Edit'
        $search.SetFocus()
        Edit 'Search photographs' 'Sunset'
        $time.Restart()
        Send-GalleryKey 13 28
        Check-Items 1
        $searchTime = $time.ElapsedMilliseconds
        Invoke-Control 'Clear filters'
        Find-Control 'Gum flowers.jpg' 6 ListItem | Out-Null
        Invoke-Control 'Filters'
        (Find-Control 'More filters' 5 Button).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        $filter = Find-Control 'Exact duplicate photographs' 5 CheckBox
        $filter.SetFocus()
        Send-GalleryKey 32 57
        if ($filter.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'On') {
            throw 'Space did not toggle duplicate filter'
        }
        Send-GalleryKey 27 1
        if (!(Find-Control 'Filters' 5 Button).Current.HasKeyboardFocus) { throw 'Filters did not regain focus' }
        $layouts = foreach ($scale in 100,125,150,200) {
            # Keep actual Windows scaling intact and vary only available client space.
            $width = [int](1600 * $dpi / 96 * 100 / $scale)
            $height = [int](1000 * $dpi / 96 * 100 / $scale)
            if (![PhotoArchiveCapture]::SetWindowPos($window,0,0,0,$width,$height,6)) { throw 'Resize failed' }
            Start-Sleep -Milliseconds 500
            Assert-Visible 'Search photographs' 'Edit' | Out-Null
            Assert-Visible 'Search photos' 'Button' | Out-Null
            Assert-Visible 'Filters' 'Button' | Out-Null
            $item = Find-Control 'Sunset.jpg' 6 ListItem
            $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Assert-Visible 'Inspect photograph' 'Button' | Out-Null
            Invoke-Control 'Inspect photograph'
            $preview = Assert-Visible 'Selected photograph preview' 'Image'
            $bounds = $preview.Current.BoundingRectangle
            if ($scale -eq 200) { Save-Screenshot 'reduced-inspector' }
            Invoke-Control 'Back to gallery'
            [pscustomobject]@{EquivalentPercent=$scale; Width=$width; Height=$height
                PreviewWidth=$bounds.Width; PreviewHeight=$bounds.Height}
        }
        $desktop.Refresh()
        $peak = $desktop.PeakWorkingSet64
        $time.Restart()
    } finally { Stop-Desktop }
    [pscustomobject]@{Dpi=$dpi; StartupToTileMs=$startup; SearchWithWaitMs=$searchTime
        PeakWorkingSetBytes=$peak; ShutdownMs=$time.ElapsedMilliseconds; Layouts=$layouts} |
        ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 "$evidence\accessibility.json"
}
