Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PhotoArchiveCapture {
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
'@
function Start-Desktop([string]$workspace, [string]$clip = '', [string]$executable = '', [string]$mapPack = '') {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = if ($executable) { $executable } else { $exe }
    $info.Arguments = '--workspace "' + $workspace + '"'
    $info.UseShellExecute = $false
    $info.RedirectStandardError = $true
    $info.CreateNoWindow = $true
    foreach ($key in @($info.EnvironmentVariables.Keys)) {
        if ($key -like 'PHOTOARCHIVE_*' -or $key -like 'OLLAMA_*') { $info.EnvironmentVariables.Remove($key) }
    }
    if ($exif) { $info.EnvironmentVariables['PHOTOARCHIVE_EXIFTOOL'] = $exif }
    if ($clip) { $info.EnvironmentVariables['PHOTOARCHIVE_CLIP_MODEL'] = $clip }
    if ($mapPack) { $info.EnvironmentVariables['PHOTOARCHIVE_GEO_PACK'] = $mapPack }
    $script:desktop = [Diagnostics.Process]::Start($info)
    $script:standardError = $desktop.StandardError.ReadToEndAsync()
}
function Close-Dialog([string]$name) {
    $window = Find-Control $name 10 Window
    if (![PhotoArchiveCapture]::PostMessage($window.Current.NativeWindowHandle, 0x10, 0, 0)) { throw "Could not close $name" }
    Start-Sleep -Milliseconds 600
}
function Stop-Desktop {
    if (!$desktop.HasExited) {
        for ($i = 0; $i -lt 4; $i++) {
            $dialog = @(Controls | Where-Object {
                $_.Current.ControlType -eq [Windows.Automation.ControlType]::Window -and
                $_.Current.NativeWindowHandle -and $_.Current.Name -ne 'PhotoArchive'
            }) | Select-Object -Last 1
            if (!$dialog) { break }
            [PhotoArchiveCapture]::PostMessage($dialog.Current.NativeWindowHandle, 0x10, 0, 0) | Out-Null
            Start-Sleep -Milliseconds 600
        }
    }
    if (!$desktop.HasExited) {
        $desktop.CloseMainWindow() | Out-Null
        Confirm-DesktopQuit
        if (!$desktop.WaitForExit(10000)) {
            $desktop.Kill()
            $desktop.WaitForExit()
            throw 'Desktop required termination. Retain workspace.'
        }
    }
    if ($desktop.ExitCode -ne 0) {
        $standardError.GetAwaiter().GetResult() | Set-Content -Encoding UTF8 "$evidence\desktop-$($desktop.Id).log"
        throw "Desktop exit $($desktop.ExitCode). See desktop-$($desktop.Id).log"
    }
}
function Confirm-DesktopQuit {
    $limit = [DateTime]::UtcNow.AddSeconds(10)
    do {
        if ($desktop.HasExited) { return }
        $prompt = @(Windows | Where-Object { $_.Current.Name -eq 'Quit PhotoArchive' })
        if (!$prompt) {
            $prompt = @(Controls | Where-Object { $_.Current.Name -eq 'Quit PhotoArchive' -and
                $_.Current.ControlType -eq [Windows.Automation.ControlType]::Window })
        }
        if ($prompt.Count -eq 1) {
            $button = @($prompt[0].FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) |
                Where-Object { $_.Current.Name -eq 'Quit PhotoArchive' -and
                    $_.Current.ControlType -eq [Windows.Automation.ControlType]::Button })
            if ($button.Count -eq 1) {
                $button[0].GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                return
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $limit)
    throw 'Expected a quit confirmation in the qualification process.'
}
function Windows {
    $condition = New-Object Windows.Automation.PropertyCondition(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, $desktop.Id)
    [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $condition)
}
function Controls {
    foreach ($window in Windows) {
        $window.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)
    }
}
function Find-Control([string]$name, [int]$seconds = 10, [string]$kind = '') {
    $until = [DateTime]::UtcNow.AddSeconds($seconds)
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
    do {
        try {
            $matchesFound = @(foreach ($window in Windows) {
                $window.FindAll('Descendants', $condition) | Where-Object {
                    !$kind -or $_.Current.ControlType.ProgrammaticName -eq "ControlType.$kind"
                }
            })
        } catch [System.Runtime.InteropServices.COMException] {
            $matchesFound = @()
        }
        if ($matchesFound.Count -gt 1) {
            $available = @($matchesFound | Where-Object { $_.Current.IsEnabled -and !$_.Current.IsOffscreen })
            if ($available.Count -eq 1) { return $available[0] }
        }
        if ($matchesFound.Count -eq 1) { return $matchesFound[0] }
        if ($desktop.HasExited) { throw 'Desktop exited' }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $until)
    throw "Expected one control named '$name', found $($matchesFound.Count)"
}
function Invoke-Control([string]$name) {
    $control = Find-Control $name 10 Button
    $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Edit([string]$name, [string]$value) {
    $control = Find-Control $name 10 Edit
    $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Read-Value([string]$name) {
    (Find-Control $name 10 Edit).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Select-Control([string]$name, [string]$kind) {
    (Find-Control $name 10 $kind).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function List-Items([string]$name) {
    $list = Find-Control $name 10 List
    $list.FindAll('Children', (New-Object Windows.Automation.PropertyCondition(
        [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)))
}
function Check-Control([string]$name) {
    $toggle = (Find-Control $name 10 CheckBox).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($toggle.Current.ToggleState -ne 'Off') { throw "Unexpected prior selection of $name" }
    $toggle.Toggle()
}
function Save-Screenshot([string]$name) {
    $window = @(Controls | Where-Object { $_.Current.ControlType -eq [Windows.Automation.ControlType]::Window -and
        $_.Current.NativeWindowHandle -and $_.Current.Name -ne 'PhotoArchive' }) | Select-Object -Last 1
    if (!$window) { $window = @(Windows)[0] }
    $bounds = New-Object PhotoArchiveCapture+Rect
    if (![PhotoArchiveCapture]::GetWindowRect($window.Current.NativeWindowHandle, [ref]$bounds)) { throw 'Cannot measure window' }
    $bitmap = New-Object Drawing.Bitmap(($bounds.Right - $bounds.Left), ($bounds.Bottom - $bounds.Top))
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try {
            if (![PhotoArchiveCapture]::PrintWindow($window.Current.NativeWindowHandle, $dc, 2)) { throw 'PrintWindow failed' }
        } finally { $graphics.ReleaseHdc($dc) }
        $bitmap.Save((Join-Path $evidence "$name.png"), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}
