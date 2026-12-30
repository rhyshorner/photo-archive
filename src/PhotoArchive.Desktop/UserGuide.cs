using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PhotoArchive.Desktop;

internal static class UserGuide
{
    public static Button Link(int chapter = 0, string title = "User guide")
    {
        var button = new Button { Content = title };
        button.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(button) is Window owner) Open(owner, chapter);
        };
        return button;
    }

    public static void Open(Window owner, int chapter)
    {
        var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(picker, "Guide chapter");
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 16, LineHeight = 25 };
        var scroll = new ScrollViewer { Content = text, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var close = new Button { Content = "Close guide" };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(20),
            RowSpacing = 16, Children = { picker, scroll, close } };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(close, 2);
        var window = new Window { Title = "PhotoArchive user guide", Width = 740, Height = 620, Content = layout,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        close.Click += (_, _) => window.Close();
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "..", "user-guide");
            if (!Directory.Exists(folder)) folder = Path.Combine(AppContext.BaseDirectory, "user-guide");
            var files = Directory.GetFiles(folder, "??-*.md").Order(StringComparer.Ordinal).Prepend(Path.Combine(folder, "README.md")).ToArray();
            picker.ItemsSource = files.Select((path, index) => index == 0 ? "Contents and quick start"
                : Path.GetFileNameWithoutExtension(path).Replace('-', ' ')).ToArray();
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedIndex < 0) return;
                try
                {
                    var body = File.ReadAllText(files[picker.SelectedIndex]);
                    var plain = Regex.Replace(body, @"!?\[([^\]]+)\]\([^)]+\)", "$1").Replace("**", "");
                    text.Text = string.Join("\n", plain.Split('\n')
                        .Where(line => !line.StartsWith("| ---", StringComparison.Ordinal))
                        .Select(line => line.StartsWith('|') ? "\n" + line.Trim().Trim('|').Trim().Replace(" | ", "\n")
                            : line.TrimStart('#', ' ')));
                    scroll.ScrollToHome();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { text.Text = "Chapter unavailable. Check the user-guide folder in your installation."; }
            };
            picker.SelectedIndex = chapter < files.Length ? chapter : 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { text.Text = "Guide unavailable. Check the user-guide folder in your installation."; }
        window.Show(owner);
    }
}
