using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class DescriptionWindow : Window
{
    public DescriptionWindow(SqliteCatalogue store, StorageSource? source, PhotoArchive.Application.Semantics.ISemanticProvider? semantic = null,
        PhotoArchive.Application.Ocr.IOcrProvider? ocrProvider = null,
        string ocrAvailability = "OCR unavailable: configure PHOTOARCHIVE_OCR_DATA and restart.",
        PhotoArchive.Application.Geography.IOfflineReverseGeocoder? geocoder = null,
        PhotoArchive.Application.Faces.IFaceProvider? faceProvider = null,string faceAvailability="Face detection unavailable: configure PHOTOARCHIVE_FACE_MODEL after approval.",PhotoArchive.Application.Faces.IFacialProvider? facialProvider=null,string facialAvailability="Facial embeddings unavailable: configure PHOTOARCHIVE_FACIAL_MODEL after approval.", bool simple = false)
    {
        Title = "Process folder";
        Width = 750;
        Height = 740;
        MinWidth = 540;
        MinHeight = 470;
        var folder = new TextBox { IsReadOnly = true, PlaceholderText = "Select a registered source or browse to a folder" };
        var recursive = new CheckBox { Content = "Include subfolders", IsChecked = false };
        var force = new CheckBox { Content = "Force reprocessing", IsChecked = false };
        var modelTags = new[] { "qwen3-vl:4b-instruct-q4_K_M", "qwen3-vl:2b-instruct-q4_K_M" };
        var models = new ComboBox { ItemsSource = new[] { "Standard: Qwen3-VL 4B", "Lightweight: Qwen3-VL 2B (experimental)" }, SelectedIndex = 0 };
        var status = new TextBlock { Text = "Choose a registered source or browse to a folder. Originals and companion files remain unchanged.", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var dependencies = new TextBlock { Text = "Checking ExifTool and local model availability...", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        async Task ShowDependenciesAsync()
        {
            string exif;
            using var exifTool = new PhotoArchive.Infrastructure.Metadata.ExifToolProvider(
                Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
            try
            {
                var identity = await exifTool.IdentifyAsync(CancellationToken.None);
                exif = $"ExifTool {identity.Version}: available";
            }
            catch (ArchiveReadException)
            {
                exif = "ExifTool unavailable. Set PHOTOARCHIVE_EXIFTOOL to exiftool.exe and restart PhotoArchive.";
            }
            using var local = new OllamaDescriptionProvider();
            var model = await local.InspectAsync(modelTags[models.SelectedIndex], CancellationToken.None);
            dependencies.Text = exif + "\n" + (model.Model is { } available
                ? $"Ollama {available.RuntimeVersion}: available; {available.Model}: {model.Status}"
                : $"Ollama/model: {model.Status}. Start the qualified local Ollama service with cloud disabled.");
        }
        var choose = new Button { Content = "Browse..." };
        var estimate = new Button { Content = "Check selection and estimate" };
        var start = new Button { Content = "Start processing", IsEnabled = false };
        var sources = new ComboBox { ItemsSource = store.Sources().Select(s => s.Name).ToArray(), SelectedIndex = -1 };
        Avalonia.Automation.AutomationProperties.SetName(sources, "Processing source");
        var register = new CheckBox { Content = "Explicitly register this new folder as a storage source", IsVisible = false };
        var discover = new CheckBox { Content = "Discover new and changed images", IsChecked = true };
        var metadata = new CheckBox { Content = "Extract existing metadata", IsChecked = !simple || File.Exists(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")) };
        var binary = new CheckBox { Content = "Identify exact duplicates", IsChecked = !simple };
        var visual = new CheckBox { Content = "Identify visual similarities", IsChecked = !simple };
        var ai = new CheckBox { Content = "Generate AI descriptions", IsChecked = !simple };
        var embeddings = new CheckBox { Content = "Generate semantic embeddings", IsChecked = false };
        var ocr = new CheckBox { Content = "Recognise text (OCR)", IsChecked = false };
        var geography = new CheckBox { Content = "Enrich geography (offline pack)", IsChecked = false };
        var savedPlaces = new CheckBox { Content = "Match saved places (cached GPS; no reference packs)", IsChecked = false };
        var temporal = new CheckBox { Content = "Suggest locations (cached temporal, visual and context evidence)", IsChecked = false };
        var temporalMinutes = new TextBox { Text = "10" }; var temporalMetres = new TextBox { Text = "250" };
        Avalonia.Automation.AutomationProperties.SetName(temporalMinutes, "Temporal window minutes");
        Avalonia.Automation.AutomationProperties.SetName(temporalMetres, "Temporal agreement metres");
        var temporalSettings = new Expander { Header = "Temporal location thresholds", Content = new StackPanel { Spacing = 6, Children = {
            new TextBlock { Text = "Maximum time from each reference (minutes, up to 60)" }, temporalMinutes,
            new TextBlock { Text = "Maximum geographic spread including GPS accuracy (metres)" }, temporalMetres,
            new TextBlock { Text = "References need current observed GPS and stay within the selected scope. Reliable shared capture clocks or qualified cached visual/context evidence can support suggestions. Visual similarity and AI/OCR are not verified geography.", TextWrapping = Avalonia.Media.TextWrapping.Wrap } } } };
        var facial=new CheckBox {Content="Generate facial embeddings (local AI)",IsChecked=false,IsEnabled=facialProvider is not null};
        var faces=new CheckBox {Content="Detect faces (local AI)",IsChecked=false,IsEnabled=faceProvider is not null};
        var people = new CheckBox { Content = "Discover recurring people (local AI; cached embeddings; experimental)", IsChecked = false };
        var operations = new[] { discover, metadata, binary, visual, ai, embeddings, ocr, geography, savedPlaces, temporal, faces, facial, people };
        PhotoArchive.Application.Geography.TemporalLocationPolicy TemporalPolicy()
        {
            var policy = new PhotoArchive.Application.Geography.TemporalLocationPolicy(checked((int)(double.Parse(temporalMinutes.Text ?? "", System.Globalization.CultureInfo.InvariantCulture) * 60)),
                double.Parse(temporalMetres.Text ?? "", System.Globalization.CultureInfo.InvariantCulture)); policy.Validate(); return policy;
        }
        var all = new Button { Content = "Select all" };
        var clear = new Button { Content = "Clear selection" };
        all.Click += (_, _) => { foreach (var operation in operations.Where(o=>o.IsEnabled)) operation.IsChecked = true; };
        clear.Click += (_, _) => { foreach (var operation in operations) operation.IsChecked = false; };
        string? selectedPath = null;
        DescriptionScope? prepared = null;
        long eligible = 0;
        bool requireDiscovery = true;
        long? job = null;
        void Invalidate() { prepared = null; start.IsEnabled = folder.Tag is not null && operations.Any(o => o.IsChecked == true); }
        recursive.IsCheckedChanged += (_, _) => Invalidate();
        register.IsCheckedChanged += (_, _) => Invalidate();
        force.IsCheckedChanged += (_, _) => Invalidate();
        models.SelectionChanged += (_, _) => Invalidate();
        models.SelectionChanged += async (_, _) => await ShowDependenciesAsync();
        choose.Click += async (_, _) =>
        {
            var selected = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose processing scope" })).FirstOrDefault()?.TryGetLocalPath();
            if (selected is null) return;
            selectedPath = selected;
            folder.Text = selected;
            source = store.Sources().Where(s => ArchivePaths.Under(s.BoundPath, selected)).OrderByDescending(s => s.BoundPath.Length).FirstOrDefault();
            register.IsVisible = source is null;
            register.IsChecked = false;
            folder.Tag = true;
            status.Text = source is null ? "Approve registration of the selected new folder before starting." : "Choose operations for the selected folder.";
            Invalidate();
        };
        sources.SelectionChanged += (_, _) =>
        {
            source = store.Sources().ElementAtOrDefault(sources.SelectedIndex);
            selectedPath = source?.BoundPath;
            folder.Text = selectedPath;
            folder.Tag = source is null ? null : true;
            register.IsVisible = false;
            register.IsChecked = false;
            status.Text = source is null ? "Choose a registered source or browse to a folder." : "Choose operations for the selected registered source.";
            Invalidate();
        };
        foreach (var operation in operations) operation.IsCheckedChanged += (_, _) => Invalidate();
        ai.IsCheckedChanged += (_, _) => models.IsVisible = ai.IsChecked == true;
        models.IsVisible = ai.IsChecked == true;
        async Task CheckAsync()
        {
            Invalidate();
            if (folder.Tag is null) { status.Text = "Choose the processing folder explicitly."; return; }
            if (!operations.Any(o => o.IsChecked == true)) { status.Text = "Select at least one operation."; return; }
            if (geography.IsChecked == true && (await Task.Run(() => geocoder?.Availability.Available)) != true)
            { status.Text = "Geographic pack unavailable. Install and configure PHOTOARCHIVE_GEO_PACK, or deselect enrichment."; return; }
            if (embeddings.IsChecked == true && semantic is null)
            {
                status.Text = "Semantic model unavailable. Set PHOTOARCHIVE_CLIP_MODEL to the approved local model folder and restart PhotoArchive.";
                return;
            }
            if (ocr.IsChecked == true && ocrProvider is null)
            {
                status.Text = ocrAvailability;
                return;
            }
            if(facial.IsChecked==true&&facialProvider is null){status.Text=facialAvailability;return;}
            if(faces.IsChecked==true&&faceProvider is null){status.Text=faceAvailability;return;}
            if (metadata.IsChecked == true && !File.Exists(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL")))
            { status.Text = "Open Settings, choose the installed ExifTool file, save and reopen the workspace. You can also untick Extract existing metadata to continue with discovery."; return; }
            LocalModel model = new("unused", "1", "ollama", "unused", "unused:unused", new string('0', 64), null, 0, true);
            if (ai.IsChecked == true)
            {
                using var provider = new OllamaDescriptionProvider();
                var inspection = await provider.InspectAsync(modelTags[models.SelectedIndex], CancellationToken.None);
                if (inspection.Status != InferenceStatus.Success || inspection.Model is null)
                { status.Text = $"Local model unavailable ({inspection.Status}). Start Ollama with cloud disabled, or deselect AI."; return; }
                model = inspection.Model;
            }
            if (source is null && register.IsChecked != true)
            { status.Text = "This folder needs explicit source registration. Select the registration checkbox."; return; }
            var relative = source is null ? "" : Path.GetRelativePath(source.BoundPath, selectedPath!).Replace('\\', '/');
            if (relative == ".") relative = "";
            prepared = new(relative, recursive.IsChecked == true, force.IsChecked == true, model, new());
            var count = await Task.Run(() => source is null ? 0 : store.DescriptionCount(source.Id, prepared));
            eligible = count;
            var readsOriginals = metadata.IsChecked == true || binary.IsChecked == true || visual.IsChecked == true || ai.IsChecked == true || embeddings.IsChecked == true || ocr.IsChecked == true || faces.IsChecked == true || facial.IsChecked == true;
            requireDiscovery = discover.IsChecked == true || count == 0 && readsOriginals;
            status.Text = count == 0 ? "Eligible count is unknown until discovery." : $"{count} known eligible images. Compatible results can be reused.";
            if (ai.IsChecked == true && count > 0) status.Text += $" Estimated AI duration {TimeSpan.FromSeconds(count * (models.SelectedIndex == 0 ? 9 : 6)):g}.";
            status.Text += "\nDiscovery runs first when selected or when no eligible images are known. Originals and companions remain unchanged.\n" + string.Join(", ", operations.Where(o => o.IsChecked == true).Select(o => o.Content)); start.IsEnabled = true;
        }
        estimate.Click += async (_, _) => await CheckAsync();
        start.Click += async (_, _) =>
        {
            if (prepared is null) await CheckAsync();
            if (prepared is null) return;
            try
            {
                source ??= new InventoryService(store, new WindowsArchiveFileSystem(), TimeProvider.System)
                    .Register(selectedPath!, new DirectoryInfo(selectedPath!).Name);
                job = store.EnqueueProcessing(source.Id, prepared, metadata.IsChecked == true,
                    binary.IsChecked == true, visual.IsChecked == true, ai.IsChecked == true, requireDiscovery,
                    embeddings.IsChecked == true, semantic?.Space, ocr.IsChecked == true, ocrProvider?.Profile,
                    geography.IsChecked == true, geography.IsChecked == true || temporal.IsChecked == true ? await Task.Run(() => geocoder?.Availability.Identity) : null, savedPlaces.IsChecked == true,
                    temporal.IsChecked == true, temporal.IsChecked == true ? TemporalPolicy() : null,faces.IsChecked==true,faceProvider?.Profile,facial.IsChecked==true,facialProvider?.Profile,people.IsChecked==true);
                status.Text = $"Folder workflow {job} queued. Review progress in Jobs.";
                start.IsEnabled = false;
            }
            catch (Exception e) when (e is InventoryPolicyException or ArchiveReadException or Microsoft.Data.Sqlite.SqliteException or ArgumentException or FormatException or OverflowException)
            {
                status.Text = "Verify folder access, source binding and numeric thresholds; finish or cancel active jobs for this source before retrying.";
            }
        };
        var controls = new WrapPanel();
        controls.Children.Add(start); controls.Children.Add(estimate);
        var jobButtons = new Dictionary<JobAction, Button>();
        foreach (var action in new[] { JobAction.Pause, JobAction.Resume, JobAction.Cancel })
        {
            var button = new Button { Content = action.ToString(), IsEnabled = false };
            jobButtons[action] = button;
            button.Click += (_, _) => { if (job.HasValue) { store.Control(job.Value, action); status.Text = store.Job(job.Value).State.ToString(); } };
            controls.Children.Add(button);
        }
        foreach (var button in controls.Children.OfType<Button>().Concat(new[] { all, clear })) button.Margin = new Thickness(0, 0, 8, 5);
        var sourceRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { sources, choose } };
        sources.HorizontalAlignment = HorizontalAlignment.Stretch; Grid.SetColumn(choose, 1);
        var optional = new Expander { Header = "Local AI, text and location operations", IsExpanded = !simple, Content = new StackPanel { Spacing = 6, Children = {
            ai, models, embeddings, ocr, geography, savedPlaces, temporal, temporalSettings, faces, facial, people,
            new TextBlock { Text = "People discovery uses the selected folder scope and cached embeddings. Select detection and embeddings separately if needed. Suggestions require review.", TextWrapping = Avalonia.Media.TextWrapping.Wrap }
        } } };
        all.Click += (_, _) => optional.IsExpanded = true;
        var capabilities = new Expander { Header = "Installed capabilities", IsExpanded = false, Content = new StackPanel { Spacing = 6, Children = {
            dependencies, new TextBlock { Text = semantic is null ? "Semantic model unavailable: configure PHOTOARCHIVE_CLIP_MODEL." : "Semantic model available: CLIP ViT-B/32, local CPU.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new TextBlock { Text = ocrAvailability, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new TextBlock { Text = faceAvailability, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new TextBlock { Text = facialAvailability, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
        } } };
        var configuration = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(0, 0, 10, 0), Spacing = 8,
                Children = { new TextBlock { Text = "Processing scope", FontWeight = Avalonia.Media.FontWeight.SemiBold }, sourceRow, folder, register, recursive,
                    new Separator(), new TextBlock { Text = "Discovery and photo indexing", FontWeight = Avalonia.Media.FontWeight.SemiBold }, discover, metadata, binary, visual,
                    optional, new WrapPanel { Children = { all, clear } }, force, capabilities }
            }
        };
        var footer = new StackPanel { Spacing = 6, Children = { new Separator(), new ScrollViewer { MaxHeight = 112, Content = status }, controls } };
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8, Children = { configuration, footer } };
        Grid.SetRow(footer, 1); Content = layout;
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (!job.HasValue) return;
            var stages = store.ProcessingJobs(job.Value);
            var current = stages.FirstOrDefault(s => s.State != JobState.Completed) ?? stages.Last();
            var active = stages.Where(s => s.State < JobState.Completed).ToArray();
            jobButtons[JobAction.Pause].IsEnabled = active.Any(s => s.State is JobState.Queued or JobState.Running or JobState.Waiting);
            jobButtons[JobAction.Resume].IsEnabled = active.Any(s => s.State is JobState.Paused or JobState.Waiting);
            jobButtons[JobAction.Cancel].IsEnabled = active.Length > 0;
            var processed = current.Candidates + current.Skipped + current.Errors;
            var rate = current.Candidates / Math.Max(1, current.Elapsed.TotalSeconds);
            var overall = current with { Errors = stages.Sum(s => s.Errors), Partial = stages.Any(s => s.Partial || s.Unsupported > 0) };
            var unit = current.Kind == JobKind.RecurringPeople ? "face instances" : "images";
            status.Text = $"{ProcessingFeedback.Outcome(overall)} · {current.Candidates} successful · {current.Skipped} reused · {current.Errors} failed in {current.Kind}\n" +
                $"{rate * 60:F1} successful {unit}/min · " +
                (rate > 0 ? $"approximately {TimeSpan.FromSeconds(Math.Max(0, eligible - processed) / rate):g} remaining · " : "") +
                current.LastError + "\n" + string.Join("\n", stages.Select(ProcessingFeedback.Stage)) + "\n" + store.ProcessingIssues(job.Value);
        };
        Opened += (_, _) => timer.Start();
        Opened += async (_, _) => await ShowDependenciesAsync();
        Closed += (_, _) => timer.Stop();
    }
}
