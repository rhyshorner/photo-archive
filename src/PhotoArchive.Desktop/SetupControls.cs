using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PhotoArchive.Desktop;

internal static class SetupHelp
{
    public const string Library = "Discovery looks for photographs in the folders you choose. It records what it finds in a catalogue, a private list on this computer. Your workspace is the local folder containing that list, your settings and your decisions.";
    public const string Publication = "The original is your existing photograph. Metadata describes it, for example a date or caption. Publishing metadata writes selected details to a separate XMP sidecar beside the photo or inside an eligible photograph (embedded metadata). It never uploads or shares photos online.";
    public const string Recovery = "A backup is an independent copy kept before a change. Restoration uses a verified backup to put the earlier file back.";
    public const string Choices = "A component is a local tool or data file. Checking verifies the files. Configuring saves your choice. Activating makes it available. Processing is a separate decision to use it on selected photographs.";
    public const string Intelligence = "Local AI runs on this computer. Visual or semantic search finds pictures by meaning. Face detection locates faces. Recognition compares private number patterns (face embeddings) to suggest possible matches. Only you can confirm a person.";
    public const string Review = "Suggested details are guesses. Confirmed details are decisions you’ve reviewed. Provenance tells you where each detail came from. A virtual album groups photos in the catalogue without moving the files.";

    public static Button Back(Window window, string title = "Back")
    {
        var button = new Button { Content = title, IsCancel = true };
        button.Click += (_, _) => window.Close();
        return button;
    }

    public static Control WithBack(Window window, Control content)
    {
        var back = Back(window);
        back.Margin = new Thickness(12, 10, 12, 4);
        DockPanel.SetDock(back, Dock.Top);
        return new DockPanel { Children = { back, content } };
    }

    public static void Completed(TextBlock status, string message)
    {
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.Text = "✓ " + message;
    }

    public static Button Explain(string title, string text)
    {
        var button = new Button { Content = "?  " + title, Padding = new Thickness(9, 4) };
        AutomationProperties.SetName(button, "Help with " + title);
        AutomationProperties.SetHelpText(button, text);
        TextBlock Body() => new() { Text = text, MaxWidth = 340, TextWrapping = TextWrapping.Wrap };
        ToolTip.SetTip(button, Body());
        button.Flyout = new Flyout { Content = Body() };
        return button;
    }
}

internal sealed class SetupActivity : StackPanel
{
    private readonly ProgressBar bar = new() { Height = 6, IsVisible = false };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };

    internal static bool MotionEnabled => !OperatingSystem.IsWindows() ||
        SystemParametersInfo(0x1042, 0, out var enabled, 0) && enabled;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out bool enabled, uint flags);

    public SetupActivity()
    {
        Spacing = 5;
        Children.Add(message);
        Children.Add(bar);
        AutomationProperties.SetName(bar, "Activity progress");
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        announce.Tick += (_, _) =>
        {
            if (message.Text == pending) announce.Stop();
            else message.Text = pending;
        };
        IsVisible = false;
    }

    private readonly Avalonia.Threading.DispatcherTimer announce = new() { Interval = TimeSpan.FromMilliseconds(600) };

    private string pending = "";

    public string Text
    {
        get => pending;
        set
        {
            IsVisible = !string.IsNullOrEmpty(value);
            pending = value;
            if (!announce.IsEnabled || value.Length == 0)
            {
                message.Text = value;
                if (value.Length > 0) announce.Start();
            }
        }
    }

    public void Start(string text, long completed = 0, long total = 0)
    {
        Text = total == 0 ? text : $"{text}  ·  {completed} of {total} complete";
        bar.IsVisible = total > 0 || MotionEnabled;
        bar.IsIndeterminate = total == 0 && bar.IsVisible;
        bar.Maximum = Math.Max(1, total);
        bar.Value = completed;
    }

    public void Stop() => bar.IsVisible = false;
}
