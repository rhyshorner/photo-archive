[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}$')][string]$Run,
    [switch]$Components,
    [switch]$Collections,
    [switch]$Transactions,
    [switch]$Processing
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$evidence = Join-Path $root ".artifacts\rc3-acceptance\$Run"
$exe = Join-Path $root 'src\PhotoArchive.Desktop\bin\Release\net10.0\PhotoArchive.Desktop.exe'
$exif = Join-Path $root '.artifacts\exiftool\exiftool-13.66_64\exiftool.exe'
$clip = Join-Path $root '.artifacts\semantic-model\clip-vit-base-patch32'
$workspace = Join-Path $evidence 'gallery\catalogue'
$diagnosticWorkspace = Join-Path $evidence 'diagnostics\catalogue'
$folders = @($evidence)
if ($Transactions) {
    $fixture = Join-Path $evidence 'fixture'
    $folders += $diagnosticWorkspace, (Join-Path $fixture 'catalogue'), (Join-Path $evidence 'recovery\catalogue')
}
if ($Collections -or $Transactions) { $folders += Join-Path $evidence 'collections\catalogue' }
elseif (!$Transactions -and !$Processing) { $folders += $diagnosticWorkspace }
if (!$Components -and !$Transactions) { $folders += $workspace }
foreach ($folder in $folders) {
    if (!(Test-Path -LiteralPath $folder) -or ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Expected a fresh, local synthetic acceptance run.'
    }
}
if (!(Test-Path "$evidence\setup.trx") -or (Test-Path "$evidence\empty")) {
    throw 'Prepare the requested fixtures in a new run.'
}
. "$PSScriptRoot\Desktop.ps1"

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

if ($Processing) {
    . "$PSScriptRoot\Processing.ps1"
    return
}

if ($Transactions) {
    . "$PSScriptRoot\Transactions.ps1"
    . "$PSScriptRoot\Verify.ps1"
    function Record($scenario, $method, $status, $actual, $reference) { Write-Output "$status $scenario" }
    Test-PrivateDetails
    Test-ReviewConflict
    Test-OrganisationPreview
    Test-ReviewAndPublication
    Test-Recovery
    return
}

if ($Collections) {
    . "$PSScriptRoot\Collections.ps1"
    Test-Collections
    Check-Hashes 'collections'
    Check-Hashes 'gallery'
    return
}

if ($Components) {
    . "$PSScriptRoot\Registration.ps1"
    . "$PSScriptRoot\Components.ps1"
    Test-ComponentSetup
    Check-Hashes 'diagnostics'
    return
}

Start-Desktop (Join-Path $evidence 'empty') '' $exe
try {
    Find-Control 'Skip setup' 10 Button | Out-Null
    Invoke-Control 'Skip setup'
    Find-Control 'Add photographs' 10 Button | Out-Null
    Capture 'empty'
    Invoke-Control 'Add photographs'
    Find-Control 'Choose photograph folder' 5 Button | Out-Null
    Close-Dialog 'Get started with PhotoArchive'
} finally { Stop-Desktop }

Start-Desktop $workspace '' $exe
try {
    Find-Control 'Sunset.jpg' 10 ListItem | Out-Null
    Check-Items 12
    Capture 'dark'
    Verify-Previews
    Invoke-Control 'Larger thumbnails'
    Invoke-Control 'Larger thumbnails'
    Invoke-Control 'Larger thumbnails'
    Capture 'enlarged'
    Invoke-Control 'Select displayed photos'
    Find-Control '12 selected' 4 | Out-Null
    Select-Control 'Sunset.jpg' ListItem
    (Find-Control 'Sunset.jpg' 4 ListItem).SetFocus()
    Send-GalleryKey 13 28
    Find-Control 'Sunset.jpg' 4 Text | Out-Null
    Capture 'inspector'
    Find-Control 'Selected photograph preview' 3 Image | Out-Null
    Invoke-Control 'Next photograph'
    Invoke-Control 'Next photograph'
    Invoke-Control 'Previous photograph'
    Find-Control 'Gum flowers.jpg' 4 Text | Out-Null
    Send-GalleryKey 27 1
    Invoke-Control 'Filters'
    Edit 'Folder or filename' 'Sunset'
    Invoke-Control 'Apply filters'
    Start-Sleep -Milliseconds 400
    Check-Items 1
    Invoke-Control 'Clear filters'
    Find-Control 'Sailboat.jpg' 5 ListItem | Out-Null
    Edit 'Search photographs' 'Coast'
    Invoke-Control 'Search photos'
    Start-Sleep -Milliseconds 500
    Check-Items 1
    Capture 'search'
    Invoke-Control 'Clear filters'
    Find-Control 'Sailboat.jpg' 5 ListItem | Out-Null
    Choose-Option 'Search mode' 'Visual meaning'
    Find-Control 'Configure components' 4 Button | Out-Null
    Invoke-Control 'Configure components'
    Find-Control 'Advanced configuration' 5 Button | Out-Null
    Invoke-Control 'Advanced configuration'
    Find-Control 'Local CLIP model folder' 5 Edit | Out-Null
    Close-Dialog 'Workspace settings'
    Invoke-Control 'All photographs'
    Choose-Option 'Search mode' 'Text'
    Invoke-Control 'Settings'
    Choose-Option 'Colour theme' 'Light'
    Invoke-Control 'Save workspace settings'
    Close-Dialog 'Workspace settings'
    Capture 'light'
    if ((Get-Content -Raw "$workspace\workspace-settings.json" | ConvertFrom-Json).Theme -ne 'Light') { throw 'Theme not persisted' }
} finally { Stop-Desktop }
Check-Hashes 'gallery'

Start-Desktop $diagnosticWorkspace $clip $exe
try {
    Find-Control 'gamma.png' 20 ListItem | Out-Null
    Check-Items 6
    Verify-Previews
    Capture 'tagged'
    Edit 'Search photographs' 'Synthetic Rowan'
    Invoke-Control 'Search photos'
    Start-Sleep -Milliseconds 500
    Check-Items 1
    $name = @(Gallery-Items)[0].Current.Name
    Invoke-Control 'Clear filters'
    Find-Control 'gamma.png' 4 ListItem | Out-Null
    Choose-Option 'Search mode' 'Visual meaning'
    if (!(Find-Control 'Search photos' 4 Button).Current.IsEnabled) { throw 'Visual search unavailable' }
    Choose-Option 'Search mode' 'Text'
    Invoke-Control 'People'
    Invoke-Control 'Manage identities'
    Select-Control 'Synthetic Rowan' ListItem
    Invoke-Control 'Browse confirmed photographs'
    Find-Control $name 5 ListItem | Out-Null
    Choose-Option 'Search mode' 'Visual meaning'
    if (!(Find-Control 'Search photos' 4 Button).Current.IsEnabled) { throw 'Context lost model' }
    Capture 'person'
    Close-Dialog 'Photo explorer'
    Close-Dialog 'Named people'
    Invoke-Control 'All photographs'
    foreach ($collection in @(@('Events','First outing'),@('Albums','Synthetic album'))) {
        Invoke-Control $collection[0]
        Invoke-Control ("Browse " + $collection[1])
        Start-Sleep -Milliseconds 600
        Check-Items 1
        Choose-Option 'Search mode' 'Visual meaning'
        if (!(Find-Control 'Search photos' 4 Button).Current.IsEnabled) { throw 'Context lost model' }
        Invoke-Control ("Back to " + $collection[0].ToLowerInvariant())
    }
    Invoke-Control 'Places'
    Invoke-Control 'Offline map'
    Close-Dialog 'Offline geographic map'
    foreach ($section in 'Folders','Jobs','Duplicates','Help','Library tools','All photographs') {
        Invoke-Control $section
        Start-Sleep -Milliseconds 350
    }
    Find-Control 'gamma.png' 5 ListItem | Out-Null
    $dialogs = [ordered]@{
        'Process photographs' = 'Process folder'
    }
    foreach ($route in $dialogs.Keys) {
        Invoke-Control $route
        Close-Dialog $dialogs[$route]
    }
    Invoke-Control 'Review and recovery'
    Find-Control 'Refresh saved plans' 6 Button | Out-Null
    Invoke-Control 'All photographs'
} finally { Stop-Desktop }
Check-Hashes 'diagnostics'
Write-Output 'Gallery checks passed and synthetic originals verified.'
