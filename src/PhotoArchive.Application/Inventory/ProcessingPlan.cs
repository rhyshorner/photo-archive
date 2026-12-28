namespace PhotoArchive.Application.Inventory;

public enum ProcessingPreset { QuickScan, Recommended, Comprehensive, Custom }

public sealed record ProcessingCoverage(long Known, long Metadata, long Binary, long Visual, bool Busy,
    long Faces = 0, long Comparisons = 0, long Text = 0, long Search = 0, bool HasSavedPlaces = true)
{
    public long Reusable(JobKind kind) => kind switch
    {
        JobKind.Metadata => Metadata,
        JobKind.Binary => Binary,
        JobKind.Visual => Visual,
        JobKind.FaceDetection => Faces,
        JobKind.FacialEmbeddings => Comparisons,
        JobKind.Ocr => Text,
        JobKind.Semantic => Search,
        _ => 0
    };
}

public sealed record ProcessingStep(JobKind Kind, string? RequiredFor);

public static class ProcessingPlan
{
    public static IReadOnlyList<JobKind> Select(ProcessingPreset preset, Func<JobKind, bool> configured)
    {
        var basic = new[] { JobKind.Inventory, JobKind.Metadata };
        return preset switch
        {
            ProcessingPreset.QuickScan => basic,
            ProcessingPreset.Recommended => [.. basic, JobKind.Binary, JobKind.Visual,
                .. new[] { JobKind.Semantic, JobKind.Ocr, JobKind.GeographicEnrichment }.Where(configured)],
            ProcessingPreset.Comprehensive => Enum.GetValues<JobKind>(),
            _ => []
        };
    }

    public static IReadOnlyList<ProcessingStep> Resolve(IEnumerable<JobKind> selection, ProcessingCoverage coverage)
    {
        var requested = selection.ToHashSet();
        var required = new Dictionary<JobKind, string>();
        void Require(JobKind kind, string reason)
        {
            if (!requested.Contains(kind)) required.TryAdd(kind, reason);
        }

        var newInputs = requested.Contains(JobKind.Inventory) || coverage.Known == 0;
        if (requested.Contains(JobKind.RecurringPeople) &&
            (newInputs || requested.Contains(JobKind.FaceDetection) || coverage.Comparisons < coverage.Known))
            Require(JobKind.FacialEmbeddings, "Comparing recurring faces");
        if ((requested.Contains(JobKind.FacialEmbeddings) || required.ContainsKey(JobKind.FacialEmbeddings)) &&
            (newInputs || coverage.Faces < coverage.Known))
            Require(JobKind.FaceDetection, "Finding faces to compare");
        if (requested.Overlaps([JobKind.GeographicEnrichment, JobKind.SavedPlaces, JobKind.TemporalLocation, JobKind.EventDiscovery])
            && (newInputs || coverage.Metadata < coverage.Known))
            Require(JobKind.Metadata, "Reading dates and recorded locations for places or events");
        if (coverage.Known == 0 && requested.Count > 0)
            Require(JobKind.Inventory, "Finding photographs in this folder");

        return Enum.GetValues<JobKind>()
            .Where(kind => requested.Contains(kind) || required.ContainsKey(kind))
            .Select(kind => new ProcessingStep(kind, required.GetValueOrDefault(kind))).ToArray();
    }
}
