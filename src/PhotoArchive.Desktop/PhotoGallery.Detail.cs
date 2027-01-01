using System.Globalization;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Desktop;

internal sealed partial class PhotoGallery
{
    private static string AvailabilityLabel(FileAvailability value) => value switch
    {
        FileAvailability.Missing => "File missing",
        FileAvailability.PreviousBinding => "Previous folder binding",
        FileAvailability.SourceUnavailable => "Folder unavailable",
        _ => "Available"
    };

    internal static string DateLabel(string? value)
    {
        if (value is null) return "Date unknown";
        if (value.Length >= 10 && DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date)) return date.ToString("d MMM yyyy");
        if (value.Length == 7 && DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var month)) return month.ToString("MMMM yyyy");
        return value.Length == 4 ? value : "Date unknown";
    }

    private static string DateFor(PhotoHit hit) => hit.Metadata == MetadataStatus.Pending
        ? "Date not yet checked" : DateLabel(hit.CaptureDate);

    internal static string Dimensions(MetadataRecord? record)
    {
        if (record?.Projection.Width is not int width || record.Projection.Height is not int height)
            return "Dimensions unknown";
        var encoded = $"{width:N0} × {height:N0} encoded pixels";
        var orientations = record.Assertions.Where(a => a.Field == "orientation")
            .Select(a => a.Value.GetInt32()).Distinct().ToArray();
        if (orientations.Length > 1) return encoded + " · Orientation disputed";
        if (orientations.Length == 0) return encoded + " · Orientation unknown";
        return encoded + (orientations[0] >= 5 ? $"\n{height:N0} × {width:N0} oriented pixels" : " · Same when oriented");
    }

    internal static string CaptureLabel(string? value, MetadataRecord? record)
    {
        var label = DateLabel(value);
        if (record?.Conflicts.Contains("date/capture") == true) return label + " · Capture details differ";
        if (value is not { Length: > 10 } || value[10] != 'T') return label;
        var zones = record?.Assertions.Where(a => a.Field == "date" && a.Qualifier == "capture")
            .Select(a => a.Value.TryGetProperty("offset", out var offset) ? offset.GetString() : null).Distinct().ToArray();
        var zone = zones is [string known] ? known : "Time zone unknown";
        return $"{label} at {value[11..]} · {zone}";
    }

    private async Task ShowDetailAsync(int index)
    {
        if (index < 0 || index >= visible.Length || searching) return;
        await ShowDetailAsync(visible[index].Photo);
    }

    private async Task ShowDetailAsync(PhotoHit hit)
    {
        if (!Detail.IsVisible) galleryOffset = (Cards.Scroll as Avalonia.Controls.ScrollViewer)?.Offset;
        ClearPreview();
        previewRequest = new();
        var token = previewRequest.Token;
        detailPhoto = hit;
        detailIndex = Array.FindIndex(visible, card => card.Photo.Id == hit.Id);
        if (detailIndex >= 0) Cards.SelectedItem = visible[detailIndex];
        Review.IsEnabled = PublishDetail.IsEnabled = OrganiseDetail.IsEnabled = Identity.IsEnabled =
            hit.Availability == FileAvailability.Present;
        Browse.IsVisible = false;
        Detail.IsVisible = true;
        Back.Focus();
        PriorPhoto.IsEnabled = detailIndex > 0;
        NextPhoto.IsEnabled = detailIndex >= 0 && detailIndex + 1 < visible.Length;
        DetailsScroll.Offset = default;
        FileName.Text = hit.Name;
        Information.Text = DateFor(hit);
        MatchReason.Text = hit.Match is null ? "" : "Matched · " + hit.Match +
            (last is { Text.Length: > 0 } query ? $"\nSearch · {query.Text.Trim()}" : "");
        MatchReason.IsVisible = hit.Match is not null;
        FolderInfo.Text = $"{hit.Source} / {hit.Path}";
        Conflicts.IsVisible = false;
        Warnings.Text = "";
        AvailabilityInfo.Text = hit.Availability == FileAvailability.Present ? "" : AvailabilityLabel(hit.Availability);
        Reviewed.Text = "Loading details…";
        Associations.Text = "";
        LocationReview.IsVisible = false;
        Evidence.Text = ProcessingFeedback.MetadataInformation(hit.Metadata);
        PreviewMessage.Text = hit.Availability == FileAvailability.Present ? "Loading preview…" : AvailabilityInfo.Text;
        await Task.WhenAll(ReadDetailsAsync(hit, token), ShowPreviewAsync(hit, token));
    }

    internal static (string Title, string Advice, bool Retry, bool Source) PreviewIssue(Exception error) => error switch
    {
        ArchiveReadException { Category: "SourceUnavailable" or "StorageUnavailable" } =>
            ("Folder unavailable", "Reconnect the source folder and retry.", true, true),
        ArchiveReadException { Category: "IdentityMismatch" } =>
            ("Check folder identity", "Verify the registered location in Folders.", false, true),
        FileNotFoundException or ArchiveReadException { Category: "EntryUnavailable" or "FileNotFound" } =>
            ("File missing or unavailable", "Check the file in the registered folder, then retry.", true, true),
        ArchiveReadException { Category: "PreviewChanged" } or InventoryPolicyException =>
            ("Index needs checking", "Run discovery to check for changes or a missing file.", false, true),
        DecodeException { Status: VisualStatus.Deferred } =>
            ("Preview safety limit", "This image exceeds the safe decoding budget. Check dimensions in details.", false, false),
        DecodeException { Status: VisualStatus.Unsupported } =>
            ("Unsupported preview", "The format or rendering profile is outside the supported preview range.", false, false),
        DecodeException { Status: VisualStatus.Malformed } =>
            ("Invalid image data", "The decoder could not read the image structure. Check the original and any backup.", false, false),
        ArchiveReadException { Transient: true } or DecodeException { Status: VisualStatus.Failed } =>
            ("Preview interrupted", "Retry after other processing finishes.", true, false),
        _ => ("Preview unavailable", "Cause unknown. Retry or check details.", true, false)
    };

    private async Task ShowPreviewAsync(PhotoHit hit, CancellationToken token)
    {
        PreviewActions.IsVisible = hit.Availability != FileAvailability.Present;
        SourceInfo.IsVisible = true;
        RetryPreview.IsVisible = hit.Availability == FileAvailability.SourceUnavailable;
        if (hit.Availability != FileAvailability.Present)
        {
            PreviewMessage.Text += hit.Availability == FileAvailability.SourceUnavailable
                ? " · Reconnect the folder, then retry." : " · Check the source and run discovery.";
            return;
        }
        try
        {
            var image = await DecodeAsync(hit, 1024, token);
            if (token.IsCancellationRequested || detailPhoto != hit) { image.Dispose(); return; }
            Preview.Source = image;
            PreviewMessage.Text = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsReadError(e))
        {
            if (token.IsCancellationRequested || detailPhoto != hit) return;
            var issue = PreviewIssue(e);
            PreviewMessage.Text = $"{issue.Title} · {issue.Advice} Saved details remain available.";
            PreviewActions.IsVisible = true;
            RetryPreview.IsVisible = issue.Retry;
            SourceInfo.IsVisible = issue.Source;
        }
    }

    private async Task ReadDetailsAsync(PhotoHit hit, CancellationToken token)
    {
        try
        {
            var geocoder = main.Model.Geocoder;
            var details = await Task.Run(() =>
            {
                var metadata = store.ReadMetadata(hit.Id);
                var review = store.ReadReviewedDescription(hit.Id);
                var people = store.ConfirmedPeople(hit.Id).Select(p => p.Name).ToArray();
                var faces = store.HasUnreviewedFaces(hit.Id);
                var events = store.ConfirmedEventNames(hit.Id);
                var collections = store.PhotoCollections(hit.Id);
                var gps = store.ReadGeography(hit.Id);
                var activePack = geocoder?.Availability.Identity;
                var place = store.ReadEnrichment(hit.Id, activePack);
                var suggested = store.ReadTemporalLocation(hit.Id, activePack);
                return (metadata, review, people, faces, events, collections, gps, place, suggested);
            }, token);
            token.ThrowIfCancellationRequested();
            Evidence.Text = ProcessingFeedback.MetadataInformation(hit.Metadata);
            Warnings.Text = "";
            AvailabilityInfo.Text = hit.Availability == FileAvailability.Present ? "" : AvailabilityLabel(hit.Availability);
            LocationReview.IsVisible = false;
            var record = details.metadata;
            if (record?.Revision != hit.Revision || hit.Metadata is not (MetadataStatus.Complete or MetadataStatus.Partial))
                record = null;
            var projection = record?.Projection;
            var dimensions = Dimensions(record);
            var date = hit.Metadata == MetadataStatus.Pending ? DateFor(hit) : CaptureLabel(hit.CaptureDate, record);
            Information.Text = Lines("Capture · " + date, $"{projection?.Format ?? Path.GetExtension(hit.Name).TrimStart('.').ToUpperInvariant()} · {dimensions}",
                projection?.Camera, Exposure(record));
            Conflicts.IsVisible = record?.Conflicts.Count > 0;
            if (Conflicts.IsVisible)
                Warnings.Text = "⚠ Conflicting observations. Compare the recorded values before choosing one.";
            if (hit.Metadata is MetadataStatus.Partial or MetadataStatus.Failed || record?.Issue == "ProviderWarning")
                Warnings.Text = Lines(Warnings.Text, hit.Metadata == MetadataStatus.Failed
                    ? "⚠ Metadata extraction failed. Check Jobs for details."
                    : "⚠ Extraction warning. Some details may be missing. See Advanced details.");
            Avalonia.Automation.AutomationProperties.SetName(Warnings, Warnings.Text?.Replace("⚠", "Warning"));
            var review = details.review;
            Reviewed.Text = review is null ? "No private review yet" : review.Rejected ? "Private review rejected"
                : review.Revision != hit.Revision || hit.Availability == FileAvailability.PreviousBinding ? "Historical private review"
                : Lines(review.Title, review.Description, string.Join(", ", review.Keywords));
            if (Reviewed.Text.Length == 0) Reviewed.Text = "No reviewed description";
            var locationText = details.gps?.Projection switch
            {
                { Searchable: true } => "GPS recorded in the photograph",
                { State: Application.Geography.GeographicState.Valid } => "Coordinates recorded · reference system unknown or unsupported. No map pin.",
                { State: Application.Geography.GeographicState.Missing } when record is not null => "No GPS recorded",
                { State: Application.Geography.GeographicState.Conflicting } => "Conflicting GPS observations",
                { State: Application.Geography.GeographicState.Stale } or null => "Location information needs processing",
                _ => "Location uncertain · see advanced details"
            };
            if (details.place is { Current: true, Result: { } result } && details.gps?.Projection.Searchable == true)
            {
                var names = string.Join(", ", new[] { result.Locality, result.AdministrativeRegion, result.Country }.Where(n => n is not null));
                if (names.Length > 0) locationText += "\nApproximate area · " + names;
            }
            if (details.suggested is { Current: true, Result.ProposedLocation: { } proposal } suggestion)
            {
                var decision = suggestion.DecisionCurrent ? suggestion.Decision.ToString() : "Suggested";
                locationText += $"\n{decision} location · {proposal}";
                LocationReview.IsVisible = true;
            }
            Associations.Text = Lines(locationText, Names("Confirmed people", details.people),
                details.faces ? "Unreviewed faces · Review people to identify them" : null, Names("Confirmed places", details.collections.Places),
                Names("Events", details.events), Names("Albums", details.collections.Albums));
            if (record?.Issue is { } issue) Evidence.Text += "\n" + ProcessingFeedback.Explain(issue);
            if (review is not null) Evidence.Text += $"\nPrivate review evidence · {review.Provenance}";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsReadError(e))
        {
            if (!token.IsCancellationRequested) Reviewed.Text = "Details unavailable. Try again.";
        }
    }

    private static string Lines(params string?[] values) => string.Join("\n", values.Where(v => !string.IsNullOrWhiteSpace(v)));
    private static string? Names(string label, IReadOnlyList<string> names) =>
        names.Count == 0 ? null : $"{label} · {string.Join(", ", names)}";

    internal static string Exposure(MetadataRecord? record)
    {
        string? Value(string field, string prefix, string suffix)
        {
            var values = record?.Assertions.Where(a => a.Field == field)
                .Select(a => field == "exposureSeconds" ? MetadataDisplay.Exposure(a.Value) : a.Value.ToString())
                .Distinct().ToArray();
            return values is { Length: 1 } && values[0] is { } value ? prefix + value + suffix : null;
        }
        return string.Join(" · ", new[] { Value("focalLengthMm", "", " mm"), Value("aperture", "f/", ""),
            Value("exposureSeconds", "", ""), Value("iso", "ISO ", "") }.Where(v => v is not null));
    }
}
