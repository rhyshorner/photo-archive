using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Desktop;

internal sealed partial class MetadataInspector : Window
{
    public MetadataInspector(InventoryRow row, MetadataRecord? record, PhotoArchive.Application.AiExperiments.DescriptionSuggestion? suggestion = null,
        PhotoArchive.Application.Ocr.OcrRecord? ocr = null, PhotoArchive.Application.Geography.GeographicRecord? geography = null,
        PhotoArchive.Application.Geography.GeographicEnrichmentRecord? enrichment = null,
        PhotoArchive.Application.Geography.TemporalLocationRecord? temporal = null,
        PhotoArchive.Infrastructure.Inventory.SqliteCatalogue? catalogue = null, Func<string?>? activePack = null)
    {
        InitializeComponent();
        RawEvidenceTab.IsVisible = WorkspacePreferences.Active.Mode == ExperienceMode.Developer;
        var view = InspectorView.Build(row, record);
        if (suggestion is not null)
            view = view with
            {
                Sections = [.. view.Sections, new("AI suggested assertions",
                $"{suggestion.Status} · revision {suggestion.Revision} · {(suggestion.Current ? "current" : "stale")}\n" +
                (suggestion.Suspicious ? "Suspicious output held for review.\n" : "") +
                suggestion.ValidatedOutput + "\nProvenance\n" + suggestion.Provenance, true)]
            };
        view = view with
        {
            Sections = [.. view.Sections,
            new("Recognised text (OCR)", ocr is null ? "Choose Read text in photographs in Process photographs to search visible text." :
                $"{ocr.Result.Status} · revision {ocr.Revision} · {(ocr.Current ? "current" : "stale")}\n" +
                (ocr.Result.Status == PhotoArchive.Application.Ocr.OcrStatus.NoText ? "No text was recognised." : ocr.Result.Text) +
                (ocr.Result.Issue is null ? "" : "\n" + PhotoArchive.Application.Inventory.ProcessingFeedback.Explain(ocr.Result.Issue)) +
                "\nSelect text and press Ctrl+C to copy.", true),
            new("OCR technical provenance", ocr is null ? "No OCR provenance." :
                JsonSerializer.Serialize(new { ocr.Profile, ocr.InputIdentity, ocr.Result.Regions },
                    new JsonSerializerOptions { WriteIndented = true }) + "\nRecognition scores are provider scores, not calibrated probabilities.")]
        };
        var geo = geography?.Projection;
        view = view with
        {
            Sections = [..view.Sections,new("Observed geographic evidence", geo is null
            ? "No geographic projection. Extract metadata or use Rebuild cached geography in Geographic search."
            : $"{geo.State} · {(geography!.Current?"current":"stale")} · image revision {geography.Revision} · metadata run {geography.MetadataRun} · projection v{geo.Version}\n" +
                $"Latitude: {geo.Latitude?.ToString("F7",System.Globalization.CultureInfo.InvariantCulture)??"unknown"}\nLongitude: {geo.Longitude?.ToString("F7",System.Globalization.CultureInfo.InvariantCulture)??"unknown"}\n"+
                $"Altitude: {geo.AltitudeMetres?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"unknown"} m; reference: {geo.AltitudeReference??"unknown"}\n"+
                $"GPS time: {geo.Utc??"unknown"}; horizontal accuracy: {geo.AccuracyMetres?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"unknown"} m\n"+
                $"Datum: {geo.Datum??"unspecified"} ({geo.DatumState}); spatially searchable: {geo.Searchable}\n"+
                $"Conflicts: {string.Join(", ",geo.Conflicts)}\nIssues: {string.Join(", ",geo.Issues)}",true),
            new("Geographic provenance and existing place text",geo is null?"No geographic evidence.":
                JsonSerializer.Serialize(new {geo.Kind,geo.Observations,geo.Locations},new JsonSerializerOptions {WriteIndented=true}))]
        };
        view = view with
        {
            Sections = [..view.Sections, new("Derived geography and nearby suggestions", enrichment is null ?
            "Choose Explore locations in Process photographs with an installed offline map pack." :
            $"{enrichment.Status} · {(enrichment.Current ? "current" : "stale / installed pack unavailable")} · revision {enrichment.Revision} · metadata run {enrichment.MetadataRun}\n" +
            (enrichment.Result is not { } result ? "No eligible resolved WGS84 coordinates." :
            $"Worldwide country: {result.Country ?? "unknown"} ({result.CountryCoverage})\nWorldwide state/province: {(result.RegionCoverage == PhotoArchive.Application.Geography.BoundaryCoverage.Covered ? result.Regions.Single().Name : "unknown")} ({result.RegionCoverage})\nEffective state/province: {result.AdministrativeRegion ?? "unknown"}\n" +
            "Worldwide nearby suggestions (not containing city/suburb):\n" + string.Join("\n", result.Settlements.Select(p => $"{p.Name}: {p.DistanceMetres:F0} m; {p.AdministrativeRegion}, {p.CountryName}"))) +
            "\nMachine-derived evidence; no human confirmation. Generalised de facto boundaries; GPS uncertainty can cross borders.", true),
            new("Reverse geocoding technical provenance", enrichment is null ? "No derived provenance." : JsonSerializer.Serialize(enrichment, new JsonSerializerOptions { WriteIndented = true }))]
        };
        var australian = enrichment?.Result?.Australia;
        view = view with
        {
            Sections = [.. view.Sections, new("Australian detailed geographic evidence", australian is null ?
            "No Australian regional result. Worldwide evidence remains separate; install PHOTOARCHIVE_AU_GEO_PACK and enrich cached coordinates for detail." :
            $"Geoscape {australian.Release} · pack {australian.PackIdentity}\nState/territory: {australian.State.Name ?? "unknown/uncertain"} ({australian.State.Coverage})\n" +
            $"Dataset locality: {australian.Locality.Name ?? "unknown/uncertain"} ({australian.Locality.Coverage})\nDistrict: {australian.District?.Name ?? "unknown/uncertain"}\nLGA layer: {australian.LocalGovernmentArea.Name ?? "unknown/uncertain"} ({australian.LocalGovernmentArea.Coverage}); {string.Join(", ", australian.LocalGovernmentArea.Matches.Select(m => m.Classification))}\n" +
            "Nearby town points (not containing localities):\n" + string.Join("\n", australian.Towns.Select(t => $"{t.Name}, {t.AdministrativeRegion}: {t.DistanceMetres:F0} m; {t.Classification}")) +
            $"\nApproximate transformation: {australian.Transformation.Method}; {australian.Transformation.SourceCrs} → {australian.Transformation.TargetCrs}\n" +
            $"Boundary uncertainty guard: {australian.Transformation.BoundaryGuardMetres:F0} m. {australian.Transformation.Assumptions}\n" + string.Join("; ", australian.Issues), true)]
        };
        DataContext = view;
        ConfigureTemporalReview(temporal, catalogue, activePack);
        ConfigureFaces(row,catalogue);
        ConfigureFacial(row,catalogue);
        ConfigurePhotograph(row, record, catalogue);
    }

    internal void ShowConflicts() => ObservedTab.IsSelected = true;

    private void ConfigurePhotograph(InventoryRow row, MetadataRecord? record, SqliteCatalogue? catalogue)
    {
        if (catalogue is null)
        {
            PhotographTab.IsVisible = false;
            ObservedTab.IsSelected = true;
            return;
        }
        PhotographTab.IsSelected = true;
        var tokenSource = new CancellationTokenSource();
        var thumbnails = new MapThumbnails(catalogue);
        Bitmap? image = null;
        PhotoHit? hit = null;
        var date = record?.Projection.CaptureDate;
        var dateLabel = row.MetadataState == MetadataStatus.Pending ? "Date not yet checked" : PhotoGallery.CaptureLabel(date, record);
        var dimensions = PhotoGallery.Dimensions(record);
        PhotographDetails.Text = $"{row.Name}\n{row.Source}\n{dateLabel}\n{record?.Projection.Format ?? row.Format}\n" +
            dimensions +
            "\n" + ProcessingFeedback.MetadataInformation(record?.Status ?? row.MetadataState) +
            "\nA missing camera location is unknown. It does not establish a processing failure.";
        async Task ReadReview()
        {
            var review = await Task.Run(() => catalogue.ReadReviewedDescription(row.Id), tokenSource.Token);
            if (tokenSource.IsCancellationRequested) return;
            PhotographReview.Text = review is null ? "No human review saved." :
                $"{(review.Rejected ? "Rejected review" : review.Revision == hit?.Revision ? "Confirmed review" : "Historical review")}\n" +
                string.Join("\n", new[] { review.Title, review.Description, review.Headline, review.Rights, review.Credit, string.Join(", ", review.Creators ?? []) }.Where(v => !string.IsNullOrWhiteSpace(v)));
        }
        Opened += async (_, _) =>
        {
            try
            {
                var (source, target) = await Task.Run(() => catalogue.OperationTarget(row.Id), tokenSource.Token);
                if (tokenSource.IsCancellationRequested) return;
                var availability = Enum.TryParse<FileAvailability>(row.Availability, out var parsed) ? parsed : FileAvailability.Present;
                hit = new(target.Row, row.Id, source.Id, source.Name, row.Name, target.RelativePath, target.Revision, availability, date, row.MetadataState);
                ReviewFromInspector.IsEnabled = PublishFromInspector.IsEnabled = OrganiseFromInspector.IsEnabled = true;
                await ReadReview();
                var bytes = await thumbnails.Read(new(target.Row, row.Id, source.Id, row.Name, target.RelativePath, ""), tokenSource.Token, 1024);
                if (tokenSource.IsCancellationRequested) return;
                using var stream = new MemoryStream(bytes); image = new Bitmap(stream);
                PhotographPreview.Source = image; PhotographPreviewStatus.Text = "";
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or InventoryPolicyException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            { if (!tokenSource.IsCancellationRequested) PhotographPreviewStatus.Text = "Photograph preview unavailable. Cached metadata remains accessible."; }
        };
        async Task OpenActionAsync(PhotoAction action)
        {
            if (hit is null) return;
            Window window = action == PhotoAction.Edit ? new PrivateReviewWindow(catalogue, hit)
                : new ArchiveManagementWindow(catalogue, action, [hit]);
            await window.ShowDialog(this);
            try { await ReadReview(); } catch (OperationCanceledException) { } catch (Microsoft.Data.Sqlite.SqliteException) { }
        }
        ReviewFromInspector.Click += async (_, _) => await OpenActionAsync(PhotoAction.Edit);
        PublishFromInspector.Click += async (_, _) => await OpenActionAsync(PhotoAction.Publish);
        OrganiseFromInspector.Click += async (_, _) => await OpenActionAsync(PhotoAction.Organise);
        ShowObservedMetadata.Click += (_, _) => ObservedTab.IsSelected = true;
        Closed += (_, _) => { tokenSource.Cancel(); PhotographPreview.Source = null; image?.Dispose(); thumbnails.Clear(); };
    }

    private void CloseInspector(object? sender, RoutedEventArgs args) => Close();
}

internal sealed record InspectorSection(string Heading, string Content, bool Expanded = false);
internal sealed record InspectorEvidence(string Label, string Value);
internal sealed record InspectorView(
    string Name, string Status, IReadOnlyList<InspectorSection> Sections, IReadOnlyList<InspectorEvidence> Raw)
{
    public static InspectorView Build(InventoryRow row, MetadataRecord? record)
    {
        if (record is null)
        {
            return new InspectorView(row.Name, row.MetadataLine,
                [new("Overview", "There is no stored extraction for this occurrence.", true)], []);
        }
        var sections = new List<InspectorSection>
        {
            new("Overview", $"{row.Path}\n{record.Provider.Name} {record.Provider.Version} · revision {record.Revision}\n" +
                $"Observed {PhotoArchive.Application.Inventory.ProcessingFeedback.OperationTime(record.ObservedAt)} · {record.Evidence.Count:N0} evidence items\n" +
                (record.HasEmbeddedMetadata ? "Embedded EXIF, IPTC or XMP found." : "No embedded EXIF, IPTC or XMP reported."), true)
        };
        if (record.Conflicts.Count > 0)
        {
            var disputed = record.Assertions.Where(a => record.Conflicts.Any(key =>
                key == a.Field || key == $"{a.Field}/{a.Qualifier}" || key.StartsWith(a.Field + "/", StringComparison.Ordinal)))
                .Select(a => $"{a.Field} {a.Qualifier} · {Display(a.Value)} (evidence {string.Join(", ", a.EvidenceIds)})");
            sections.Insert(0, new("Conflicting observations", string.Join("\n", disputed), true));
        }
        var groups = new (string Name, string[] Fields)[]
        {
            ("File properties", ["detectedFormat","mimeType","width","height","orientation","bitDepth","colourSpace","colourProfile","compression","thumbnailAvailable"]),
            ("Capture and file dates", ["date"]),
            ("Camera and exposure", ["cameraMake","cameraModel","lensMake","lensModel","exposureSeconds","aperture","iso","focalLengthMm","exposureCompensation","flash","meteringMode","exposureProgram","whiteBalance","software"]),
            ("GPS and location", ["gps","location","country","state","city","sublocation"]),
            ("Descriptions and keywords", ["title","caption","description","headline","keyword","subjectCode","event","activity","rating","label","classification"]),
            ("People and regions", ["person","region"]),
            ("Ownership and rights", ["creator","artist","copyright","rights","attribution","license"])
        };
        foreach (var (name, fields) in groups)
        {
            var assertions = record.Assertions.Where(item => fields.Contains(item.Field))
                .Select(item => $"{item.Qualifier ?? item.Field}{(item.Language is null ? "" : $" [{item.Language}]")}: " +
                    $"{Display(item.Value)}   (evidence {string.Join(", ", item.EvidenceIds)})").ToArray();
            sections.Add(new InspectorSection(name, assertions.Length == 0 ? "No observations." : string.Join("\n", assertions)));
        }
        var conflicts = record.Conflicts.Count == 0 ? "No unresolved field conflicts recorded." :
            "Unresolved conflicts: " + string.Join(", ", record.Conflicts);
        var diagnostics = record.Issue is null ? "" : "\nExtraction issue: " + record.Issue;
        var companions = string.Join("\n", record.Companions.Select(item => $"{item.Binding}: {item.Path}"));
        sections.Add(new InspectorSection("Conflicts and extraction diagnostics", conflicts + diagnostics +
            (companions.Length == 0 ? "" : "\n" + companions), record.Conflicts.Count > 0 || record.Issue is not null));
        var raw = record.Evidence.Select(item => new InspectorEvidence(
            $"#{item.Id} · {item.Origin} · {item.Tag.Group}:{item.Tag.Tag} [{item.Repetition}]" +
            (item.Tag.Language is null ? "" : $" · {item.Tag.Language}") +
            (item.Tag.Namespace is null ? "" : $" · {item.Tag.Namespace}"),
            Display(item.Tag.Raw))).ToArray();
        var status = row.MetadataState == MetadataStatus.Stale
            ? "Stale · displaying a previous extraction" : $"{record.Status} · observed metadata";
        return new InspectorView(row.Name, status, sections, raw);
    }

    private static string Display(JsonElement item) =>
        item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : item.GetRawText();
}
