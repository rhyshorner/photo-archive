using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class PersonCoverEditor : UserControl
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly Image image = new() { Height = 220, Stretch = Stretch.Uniform };
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox faces = new() { PlaceholderText = "Choose a confirmed face" };
    private readonly Button save = new() { Content = "Save cover", IsEnabled = false };
    private readonly Slider horizontal = new() { Minimum = -1, Maximum = 1, SmallChange = .05 };
    private readonly Slider vertical = new() { Minimum = -1, Maximum = 1, SmallChange = .05 };
    private readonly Slider zoom = new() { Minimum = 1, Maximum = 4, Value = 1, SmallChange = .1 };
    private sealed record Option(IdentityFace Face, int Number)
    {
        public override string ToString() => $"{Face.Source} / {Face.Path} · face {Number}";
    }

    public PersonCoverEditor(SqliteCatalogue store, NamedPerson person, Func<Task> back)
    {
        var thumbs = new MapThumbnails(store);
        var token = lifetime.Token;
        var preview = 0;
        PersonCover? selected = null;
        var restore = new Button { Content = "Restore automatic cover" };
        var close = new Button { Content = "Back to people" };
        close.Click += async (_, _) => await back();
        save.Classes.Add("accent");
        AutomationProperties.SetName(faces, "Confirmed photograph and face");
        AutomationProperties.SetName(image, "Cover preview");
        var body = new StackPanel { Spacing = 8, Children = {
            new TextBlock { Text = "Change cover photograph · " + person.Name, Classes = { "section" } },
            faces, image, feedback } };
        foreach (var (label, slider) in new[] { ("Horizontal position", horizontal), ("Vertical position", vertical), ("Zoom", zoom) })
        {
            AutomationProperties.SetName(slider, label);
            body.Children.Add(new TextBlock { Text = label });
            body.Children.Add(slider);
            slider.ValueChanged += async (_, _) => await Preview();
        }
        var footer = new WrapPanel { ItemSpacing = 8, Children = { close, save, restore } };
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 10,
            Children = { new ScrollViewer { Content = body }, footer } };
        Grid.SetRow(footer, 1);
        Content = layout;
        async Task Preview()
        {
            var request = ++preview;
            save.IsEnabled = false;
            selected = null;
            if (faces.SelectedItem is not Option option) return;
            var crop = new PersonCover(option.Face.Photograph, option.Face.Face, horizontal.Value, vertical.Value, zoom.Value);
            try
            {
                var bytes = await thumbs.ReadFace(crop.Face, token, person.Id, crop);
                if (request != preview || token.IsCancellationRequested) return;
                using var stream = new MemoryStream(bytes);
                (image.Source as Bitmap)?.Dispose();
                image.Source = new Bitmap(stream);
                selected = crop;
                feedback.Text = "";
                save.IsEnabled = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
            {
                if (request != preview) return;
                (image.Source as Bitmap)?.Dispose();
                image.Source = null;
                feedback.Text = "Preview unavailable. Choose another face or retain the saved preference.";
            }
        }
        async Task Commit(PersonCover? cover)
        {
            footer.IsEnabled = false;
            try
            {
                await Task.Run(() => store.SavePersonCover(person, cover), token);
                if (!token.IsCancellationRequested) await back();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
            { feedback.Text = e is InventoryPolicyException ? e.Message : "Could not save the cover."; }
            finally { footer.IsEnabled = true; }
        }
        save.Click += async (_, _) => { if (selected is not null) await Commit(selected); };
        restore.Click += async (_, _) => await Commit(null);
        faces.SelectionChanged += async (_, _) => await Preview();
        AttachedToVisualTree += async (_, _) =>
        {
            try
            {
                var data = await Task.Run(() =>
                {
                    var list = new List<IdentityFace>();
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        var page = store.IdentityFaces(person: person.Id, offset: list.Count, currentOnly: true);
                        list.AddRange(page);
                        if (page.Count < 100) break;
                    }
                    return (store.ReadPersonCover(person.Id), list);
                }, token);
                if (token.IsCancellationRequested) return;
                var options = data.list.Where(f => !f.Rejected).GroupBy(f => f.Photograph)
                    .SelectMany(g => g.Select((f, i) => new Option(f, i + 1))).ToArray();
                var saved = data.Item1;
                if (saved is not null) { horizontal.Value = saved.Horizontal; vertical.Value = saved.Vertical; zoom.Value = saved.Zoom; }
                faces.ItemsSource = options;
                faces.SelectedItem = options.FirstOrDefault(f => f.Face.Face == saved?.Face) ??
                    options.FirstOrDefault(f => f.Face.Photograph == person.Representative) ?? options.FirstOrDefault();
                if (options.Length == 0) feedback.Text = "Confirm a face before choosing a cover.";
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or InventoryPolicyException or Microsoft.Data.Sqlite.SqliteException)
            { feedback.Text = "Cannot load confirmed photographs."; }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            lifetime.Cancel();
            (image.Source as Bitmap)?.Dispose();
            thumbs.Clear();
        };
    }
}
