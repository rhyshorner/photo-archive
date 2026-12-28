function Choose-Option($label,$value) {
    $box = Find-Control $label 4 ComboBox
    $expand = $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    Start-Sleep -Milliseconds 300
    $choice = Find-Control $value 4 ListItem
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if ($expand.Current.ExpandCollapseState -eq 'Expanded') { $expand.Collapse() }
}
function Check-Items($count) {
    $items = @(Gallery-Items)
    if ($items.Count -ne $count) { throw "Expected $count photographs, found $($items.Count)" }
}
function Gallery-Items {
    List-Items 'Photograph gallery' | Where-Object { $_.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem }
}
function Capture($name) {
    Start-Sleep -Milliseconds 500
    Save-Screenshot $name
    Write-Output $name
}

function Verify-Previews {
    if (@(Controls | Where-Object { $_.Current.Name -eq 'Preview unavailable' }).Count) { throw 'Unavailable thumbnail' }
}
function Send-GalleryKey([int]$key, [int]$scan) {
    $handle = @(Windows)[0].Current.NativeWindowHandle
    $data = 1 + ($scan -shl 16)
    [PhotoArchiveCapture]::PostMessage($handle,0x100,$key,$data) | Out-Null
    [PhotoArchiveCapture]::PostMessage($handle,0x101,$key,($data - 1073741824)) | Out-Null
    Start-Sleep -Milliseconds 450
}
function Check-Hashes($scenario) {
    $folder = Join-Path $evidence $scenario
    $baseline = Get-Content -Raw (Join-Path $folder 'baseline.json') | ConvertFrom-Json
    foreach ($file in $baseline.PSObject.Properties) {
        $image = Join-Path $folder "archive\$($file.Name)"
        if (!(Test-Path -LiteralPath $image)) { $image = Join-Path $folder "rendering\$($file.Name)" }
        if ((Get-FileHash -LiteralPath $image).Hash -ne $file.Value) { throw 'Synthetic file changed' }
    }
}
