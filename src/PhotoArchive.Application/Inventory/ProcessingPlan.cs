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
    public static IReadOnlyDictionary<JobKind, string> Omissions(IEnumerable<JobKind> selection,
        ProcessingCoverage coverage, IReadOnlyDictionary<JobKind, string> problems)
    {
        var omitted = new Dictionary<JobKind, string>(problems);
        var discovery = selection.Contains(JobKind.Inventory);
        foreach (var kind in selection)
        {
            var steps = Resolve(discovery ? [kind, JobKind.Inventory] : [kind], coverage);
            foreach (var step in steps.Where(s => problems.ContainsKey(s.Kind)))
                omitted.TryAdd(kind, $"Requires {step.Kind switch
                {
                    JobKind.Metadata => "photograph information",
                    JobKind.FaceDetection => "face detection",
                    JobKind.FacialEmbeddings => "face comparison",
                    _ => "a missing tool"
                }}. {problems[step.Kind]}");
        }
        // A prerequisite may only have been added for an operation that cannot run.
        var remaining = Resolve(selection.Except(omitted.Keys), coverage);
        foreach (var step in Resolve(selection, coverage))
            if (!remaining.Any(s => s.Kind == step.Kind))
                omitted.TryAdd(step.Kind, "Only needed for another omitted operation.");
        return omitted;
    }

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

    public const string NoSavedPlaces = "No saved places yet. You can add places later and run matching again.";

    public static IReadOnlyList<ProcessingStep> Resolve(IEnumerable<JobKind> selection, ProcessingCoverage coverage)
    {
        var requested = selection.ToHashSet();
        // An empty place list cannot produce matches or justify prerequisite work.
        if (!coverage.HasSavedPlaces) requested.Remove(JobKind.SavedPlaces);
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
