using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class ComparisonWindow : Window
{
    private sealed class Side : StackPanel
    {
        private readonly TextBlock name = Label();
        private readonly Image image = new() { Height = 260, Stretch = Stretch.Uniform };
        private readonly TextBlock info = Label();
        private readonly TextBlock warning = Label();
        public PhotoHit? Photo { get; private set; }
        public ComparisonPhoto? Evidence { get; private set; }
        public string[] Fields { get; private set; } = [];
        public bool Checked { get; private set; }

        private readonly string subject;

        public Side(string title)
        {
            subject = title;
            Spacing = 6;
            name.FontWeight = FontWeight.SemiBold;
            AutomationProperties.SetName(image, title + " preview");
            Children.AddRange([name, image, warning, info]);
        }

        public void Reset(PhotoHit? photo)
        {
            Photo = photo;
            Checked = false;
            Evidence = null;
            Fields = [];
            image.IsVisible = photo is not null;
            var old = image.Source as Bitmap;
            image.Source = null;
            old?.Dispose();
            name.Text = photo is null ? "Choose another photograph" : $"{subject} · {photo.Name} · {photo.Source}";
            AutomationProperties.SetName(image, name.Text + " preview");
            info.Text = photo?.Path;
            warning.Text = photo is null ? "" : "Checking source…";
        }

        public async Task Load(SqliteCatalogue store, MapThumbnails previews, CancellationToken token)
        {
            if (Photo is not { } hit) return;
            try
            {
                var (item, record) = await Task.Run(() => (store.Comparison(hit.Id), store.ReadMetadata(hit.Id)), token);
                token.ThrowIfCancellationRequested();
                if (hit.Revision != item.Photo.Revision || hit.Path != item.Photo.Path || hit.SourceId != item.Photo.SourceId)
                {
                    warning.Text = "Photograph changed. Run discovery and choose it again.";
                    return;
                }
                Evidence = item;
                if (item.Photo.Metadata is not (MetadataStatus.Complete or MetadataStatus.Partial) || record?.Revision != hit.Revision)
                    record = null;
                var data = record?.Projection;
                var dimensions = (item.Width ?? data?.Width, item.Height ?? data?.Height) is (int w, int h)
                    ? $"{w:N0} × {h:N0} pixels" : "Unknown";
                var date = data?.CaptureDate ?? "Unknown";
                if (record?.Conflicts.Contains("date/capture") == true) date += " (conflicting dates)";
                else if (date.Length > 10 && !date.EndsWith('Z') && date.AsSpan(10).IndexOfAny('+', '-') < 0)
                    date += " (time zone unknown)";
                var exposure = PhotoGallery.Exposure(record);
                Fields = [$"{item.Size:N0} bytes", dimensions, date, data?.Format ?? Path.GetExtension(hit.Name).TrimStart('.').ToUpperInvariant(),
                    data?.Camera ?? "Unknown", exposure.Length == 0 ? "Unknown" : exposure];
                var path = item.Folder is null ? "Previous folder · " + hit.Path : Path.Combine(item.Folder, hit.Path.Replace('/', Path.DirectorySeparatorChar));
                info.Text = path + "\n" + string.Join("\n", FieldNames.Zip(Fields, (key, value) => $"{key} · {value}")) +
                    (record?.Conflicts.Count > 0 ? "\nConflicting observations. Inspect metadata for details." : "");
                if (item.Photo.Availability != FileAvailability.Present)
                {
                    warning.Text = "Preview unavailable · " + item.Photo.Availability + ". Check the folder and run discovery.";
                    return;
                }
                var bytes = await previews.Read(new(hit.Row, hit.Id, hit.SourceId, hit.Name, hit.Path, ""),
                    token, 1024, hit.Revision, item.PhysicalIdentity);
                token.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(bytes);
                image.Source = new Bitmap(stream);
                Checked = true;
                warning.Text = "";
            }
            catch (Exception e) when (PhotoGallery.IsReadError(e))
            {
                token.ThrowIfCancellationRequested();
                var issue = PhotoGallery.PreviewIssue(e);
                image.IsVisible = false;
                warning.Text = $"{issue.Title} · {issue.Advice}";
            }
        }
    }

    private sealed record Match(VisualMember Member)
    {
        public override string ToString() => $"{Member.Name} · {Member.Source} · {Member.Path}";
    }

    private static readonly string[] FieldNames = ["Size", "Dimensions", "Recorded capture", "Format", "Camera", "Exposure"];
    private static TextBlock Label() => new() { TextWrapping = TextWrapping.Wrap };
    private readonly Side left = new("Reference");
    private readonly Side right = new("Comparison");
    private readonly TextBlock result = Label();
    private readonly TextBlock hint = Label();
    private readonly ComboBox matches = new() { Width = 260, PlaceholderText = "Similar photographs" };
    private readonly Button previous = new() { Content = "Previous matches" };
    private readonly Button next = new() { Content = "Next matches" };
    private readonly Button process = new() { Content = "Review processing" };
    private readonly SqliteCatalogue store;
    private readonly MapThumbnails previews;
    private readonly CancellationTokenSource lifetime = new();
    private int page;
    private bool busy;
    private readonly WrapPanel actions = new() { ItemSpacing = 6, LineSpacing = 6 };

    public ComparisonWindow(SqliteCatalogue store, PhotoHit reference, PhotoHit? other = null)
    {
        this.store = store;
        previews = new(store);
        Title = "Compare photographs";
        Width = 1060;
        Height = 760;
        MinWidth = 450;
        MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var change = new Button { Content = "Change reference" };
        var choose = new Button { Content = "Change second photo" };
        var refresh = new Button { Content = "Recheck sources" };
        var close = new Button { Content = "Close comparison", IsCancel = true };
        actions.Children.AddRange([change, choose, refresh, process]);
        var candidates = new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { matches, previous, next } };
        var pair = new Grid { ColumnSpacing = 18, RowSpacing = 16, Children = { left, right } };
        void ArrangePair(bool stack)
        {
            pair.ColumnDefinitions = new(stack ? "*" : "*,*");
            pair.RowDefinitions = new(stack ? "Auto,Auto" : "Auto");
            Grid.SetColumn(right, stack ? 0 : 1);
            Grid.SetRow(right, stack ? 1 : 0);
        }
        ArrangePair(false);
        SizeChanged += (_, e) => ArrangePair(e.NewSize.Width < 700);
        AutomationProperties.SetName(matches, "Choose a similar photograph");
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
        result.FontWeight = FontWeight.SemiBold;
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 12, 0),
            Children = { actions, hint, candidates, result, pair } };
        DockPanel.SetDock(close, Dock.Bottom);
        var scroll = new ScrollViewer { Content = body };
        Content = new DockPanel { Margin = new Thickness(16), Children = { close, scroll } };
        KeyDown += (_, e) =>
        {
            if (matches.IsDropDownOpen || e.Key is not (Key.PageUp or Key.PageDown)) return;
            scroll.Offset = new Vector(0, scroll.Offset.Y + (e.Key == Key.PageDown ? 1 : -1) * scroll.Viewport.Height);
            e.Handled = true;
        };
        left.Reset(reference);
        right.Reset(other);
        async Task Pick(Side side, Side keep, Button button)
        {
            if (busy) return;
            if (await new PhotoPicker(store, keep.Photo?.Id).ShowDialog<PhotoHit?>(this) is { } photo)
            {
                side.Reset(photo);
                await LoadAsync(0, right.Photo is null);
            }
            button.Focus();
        }
        change.Click += async (_, _) => await Pick(left, right, change);
        choose.Click += async (_, _) => await Pick(right, left, choose);
        refresh.Click += async (_, _) => await LoadAsync(page, right.Photo is null);
        previous.Click += async (_, _) => await LoadAsync(page - 1, true);
        next.Click += async (_, _) => await LoadAsync(page + 1, true);
        matches.SelectionChanged += async (_, _) =>
        {
            if (!busy && matches.SelectedItem is Match match) await LoadAsync(page, false, match.Member);
        };
        process.Click += (_, _) => { if (!busy && left.Photo is { } photo) Close(photo); };
        close.Click += (_, _) => Close();
        Opened += async (_, _) => { await LoadAsync(0, other is null); change.Focus(); };
        Closed += (_, _) => { lifetime.Cancel(); left.Reset(null); right.Reset(null); previews.Clear(); lifetime.Dispose(); };
    }

    private async Task LoadAsync(int index, bool first, VisualMember? selected = null)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        busy = true;
        matches.IsEnabled = actions.IsEnabled = false;
        var token = lifetime.Token;
        try
        {
            result.Text = "Checking photographs…";
            matches.ItemsSource = null;
            matches.IsVisible = previous.IsVisible = next.IsVisible = process.IsVisible = false;
            hint.Text = "";
            previews.Clear();
            left.Reset(left.Photo);
            right.Reset(first || selected is not null ? null : right.Photo);
            await left.Load(store, previews, token);
            token.ThrowIfCancellationRequested();
            if (left.Checked && left.Evidence is { Perceptual: not null } reference)
            {
                page = index;
                var candidates = await Task.Run(() => store.Similar(reference.Photo.Id, CanonicalPixels.DefaultRadius, page: page), token);
                token.ThrowIfCancellationRequested();
                var rows = candidates.Items.Select(item => new Match(item)).ToArray();
                matches.ItemsSource = rows;
                matches.IsVisible = rows.Length > 0;
                previous.IsVisible = page > 0;
                next.IsVisible = candidates.HasNext;
                hint.Text = rows.Length == 0 ? "No matches on this page among processed photographs. Choose a second photo to compare."
                    : $"Similar photographs · page {page + 1}. Only available photos with current visual fingerprints are included.";
                var candidate = first ? rows.FirstOrDefault()?.Member : selected;
                if (candidate is not null)
                {
                    var evidence = await Task.Run(() => store.Comparison(candidate.Id), token);
                    token.ThrowIfCancellationRequested();
                    if (evidence.Perceptual != candidate.Perceptual || evidence.Photo.Path != candidate.Path ||
                        !rows.Any(row => row.Member == candidate)) throw new InventoryPolicyException("Candidate changed.");
                    right.Reset(evidence.Photo);
                }
                matches.SelectedItem = rows.FirstOrDefault(row => row.Member.Id == right.Photo?.Id);
            }
            else
            {
                hint.Text = !left.Checked ? "Check the reference preview and source before searching."
                    : left.Evidence?.Status switch
                    {
                        VisualStatus.Unsupported => "This format is unsupported for visual fingerprinting.",
                        VisualStatus.Malformed => "Image data could not be read. Check the original and its backup.",
                        VisualStatus.Deferred => "Visual processing reached a safety limit. Review the job details.",
                        VisualStatus.Stale => "The fingerprint is out of date. Review Find similar photographs for this folder.",
                        VisualStatus.Failed => "Fingerprinting failed. Check Jobs before reviewing processing.",
                        _ => "No usable visual fingerprint yet. Review Find similar photographs for this folder."
                    };
                process.IsVisible = left.Photo?.Availability == FileAvailability.Present;
            }
            await right.Load(store, previews, token);
            token.ThrowIfCancellationRequested();
            result.Text = Verdict();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (PhotoGallery.IsReadError(e))
        {
            if (!token.IsCancellationRequested) result.Text = "Comparison unavailable or changed. Recheck sources or choose again.";
        }
        finally
        {
            busy = false;
            matches.IsEnabled = actions.IsEnabled = true;
        }
    }

    private string Verdict()
    {
        if (right.Photo is null) return "Visual resemblance alone cannot prove files are interchangeable.";
        if (!left.Checked || !right.Checked || left.Evidence is not { } a || right.Evidence is not { } b)
            return "Visual resemblance alone cannot prove files are interchangeable. Check both previews.";
        var fields = FieldNames.Where((_, index) => left.Fields[index] != right.Fields[index]).ToArray();
        var binary = a.Binary is not null && b.Binary is not null;
        var exact = binary && a.Binary == b.Binary && a.Size == b.Size;
        var verdict = exact ? "Exact duplicate · matching recorded SHA-256 and file size."
            : binary || a.Size != b.Size ? "Different file bytes · recorded sizes or SHA-256 differ."
            : "Byte identity unknown. Process identical photographs to check.";
        if (a.Perceptual is ulong x && b.Perceptual is ulong y)
        {
            var distance = CanonicalPixels.Distance(x, y);
            verdict += distance <= CanonicalPixels.DefaultRadius ? " Visually similar." : " Outside the default similarity range.";
            verdict += $" Fingerprint Hamming distance {distance} (lower is closer).";
        }
        else verdict += " Visual fingerprint unavailable for one or both photos.";
        if (!exact) verdict += " Resemblance alone cannot prove files are interchangeable.";
        return verdict + (fields.Length > 0 ? "\nDifferent or missing details · " + string.Join(", ", fields) : "");
    }
}
