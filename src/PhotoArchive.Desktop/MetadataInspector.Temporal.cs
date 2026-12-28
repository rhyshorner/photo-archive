using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed partial class MetadataInspector
{
    internal void ShowLocationReview()
    {
        if (TemporalTab.IsVisible) TemporalTab.IsSelected = true;
    }

    private void ConfigureTemporalReview(TemporalLocationRecord? inference, SqliteCatalogue? store, Func<string?>? activePack)
    {
        if (inference is null) return;
        TemporalTab.IsVisible = true; TemporalReview.IsVisible = true;
        TemporalSummary.Text = $"Location suggestion: {inference.Result.Outcome} / {inference.Result.Strength} · {(inference.Current ? "current" : "stale; recalculate")}\n" +
            $"{inference.Result.ProposedLocation ?? "No location proposed"}\nManual decision: {inference.Decision}{(inference.Decision != PlaceDecision.None && !inference.DecisionCurrent ? " (previous evidence; review required)" : "")}\n" +
            "Observed GPS remains separate. No target coordinates were assigned.\n" + string.Join("; ", inference.Result.Reasons);
        if (inference.Result.SavedPlaces is { Count: > 0 } places)
            TemporalSummary.Text += "\nSaved-place resolution: " + inference.Result.PlaceResolution + "\n" + string.Join("\n", places.Select(p =>
                $"{p.Place.Name}: target date {p.TargetValidity}; confirmed on {p.ConfirmedReferences.Count} supporting photograph(s){(p.SharedByAll ? "; shared by all" : "")} · definition {p.Place.DefinitionRevision}"));
        var evidence = JsonSerializer.Serialize(inference, new JsonSerializerOptions { WriteIndented = true });
        if (DataContext is InspectorView view) DataContext = view with { Sections = [.. view.Sections, new("Location inference provenance", evidence)] };
        TemporalReferences.ItemsSource = inference.Result.References;
        TemporalReferences.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TemporalLocationReference>((reference, _) => new TextBlock
        { Text = reference is null ? "" : $"{reference.Name} · {reference.Path} · {(reference.SecondsFromTarget is double seconds ? $"{seconds:+0;-0;0} seconds" : "Capture clocks not comparable")} · revision {reference.Revision} · GPS accuracy {reference.AccuracyMetres:F0} m" +
            (reference.Correspondence is { } match ? $"\nExact pixels: {match.ExactPixels}; perceptual distance: {match.PerceptualDistance?.ToString() ?? "unavailable"}; compatible semantic cosine: {match.SemanticCosine?.ToString("F3") ?? "unavailable"}; untrusted place-name mentions: {string.Join(", ", match.TextAnchors)}" : ""), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        Avalonia.Media.Imaging.Bitmap? bitmap = null; var sequence = 0;
        TemporalReferences.SelectionChanged += async (_, _) =>
        {
            var current = ++sequence; TemporalReferencePreview.Source = null; bitmap?.Dispose(); bitmap = null;
            if (store is null || TemporalReferences.SelectedItem is not TemporalLocationReference reference || reference.Source == Guid.Empty) return;
            try
            {
                var bytes = await Task.Run(() =>
                {
                    var source = store.Source(reference.Source); var files = new PhotoArchive.Infrastructure.Inventory.WindowsArchiveFileSystem();
                    var probe = InventoryService.Assess(source, files.Probe(source.BoundPath));
                    if (probe.Availability != SourceAvailability.Available || probe.Evidence is null) throw new ArchiveReadException("PreviewUnavailable");
                    using var handle = new PhotoArchive.Infrastructure.BinaryIdentity.WindowsBinaryFiles(files).OpenVisual(probe.Evidence, reference.Path);
                    var decoder = new PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder(store.VisualPolicy);
                    return new PhotoArchive.Infrastructure.AiExperiments.ModelPreprocessor(decoder).Prepare(handle.Decode(decoder, default), 512, default).Png.ToArray();
                });
                if (sequence != current) return;
                using var stream = new MemoryStream(bytes); bitmap = new(stream); TemporalReferencePreview.Source = bitmap;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { TemporalSummary.Text += "\nReference preview unavailable; cached evidence remains inspectable."; }
        };
        Closed += (_, _) => { sequence++; bitmap?.Dispose(); };
        InspectTemporalReference.IsEnabled = store is not null && inference.Result.References.Count > 0;
        InspectTemporalReference.Click += async (_, _) =>
        {
            if (store is null || TemporalReferences.SelectedItem is not TemporalLocationReference reference) return;
            var metadata = store.ReadMetadata(reference.Occurrence);
            var row = new InventoryRow(reference.Occurrence, reference.Name, reference.Path, "Supporting photograph", "", "", "", "", metadata?.Status ?? MetadataStatus.Pending, "Observed reference evidence");
            await new MetadataInspector(row, metadata, store.ReadDescription(reference.Occurrence), store.ReadOcr(reference.Occurrence), store.ReadGeography(reference.Occurrence)).ShowDialog(this);
        };
        ConfirmTemporalLocation.IsEnabled = RejectTemporalLocation.IsEnabled = store is not null && inference.Current && inference.Result.Outcome == TemporalLocationOutcome.Suggested;
        async Task Decide(PlaceDecision decision)
        {
            if (store is null) return;
            var prompt = new Window { Title = "Review location suggestion", Width = 500, Height = 210 };
            var apply = new Button { Content = "Apply to this photograph" }; var cancel = new Button { Content = "Cancel" };
            prompt.Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = { new TextBlock { Text = $"{decision}: record a private decision for this one photograph and this evidence? Original GPS and files remain unchanged.", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { apply, cancel } } } };
            apply.Click += (_, _) => prompt.Close(true); cancel.Click += (_, _) => prompt.Close(false);
            if (!await prompt.ShowDialog<bool>(this)) return;
            try { var pack = await Task.Run(() => activePack?.Invoke()); store.DecideTemporalLocation(inference.Occurrence, inference.EvidenceKey, decision, pack); TemporalSummary.Text += $"\nRecorded private human decision: {decision}."; }
            catch (InventoryPolicyException) { TemporalSummary.Text += "\nEvidence changed. Recalculate and inspect the new suggestion before deciding."; }
            ConfirmTemporalLocation.IsEnabled = RejectTemporalLocation.IsEnabled = false;
        }
        ConfirmTemporalLocation.Click += async (_, _) => await Decide(PlaceDecision.Confirmed);
        RejectTemporalLocation.Click += async (_, _) => await Decide(PlaceDecision.Rejected);
    }
}
