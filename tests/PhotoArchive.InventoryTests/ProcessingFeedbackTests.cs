using PhotoArchive.Application.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ProcessingFeedbackTests
{
    [Fact]
    public void Presets_and_dependencies_respect_configuration_and_existing_inventory()
    {
        var empty = new ProcessingCoverage(0, 0, 0, 0, false);
        var known = new ProcessingCoverage(5, 5, 3, 2, false);
        Assert.Equal([JobKind.Inventory, JobKind.Metadata], ProcessingPlan.Select(ProcessingPreset.QuickScan, _ => false));
        Assert.Equal([JobKind.Inventory, JobKind.Metadata, JobKind.Binary, JobKind.Visual, JobKind.Ocr],
            ProcessingPlan.Select(ProcessingPreset.Recommended, kind => kind == JobKind.Ocr));
        Assert.Equal(Enum.GetValues<JobKind>(), ProcessingPlan.Select(ProcessingPreset.Comprehensive, _ => false));
        Assert.Empty(ProcessingPlan.Select(ProcessingPreset.Custom, _ => true));
        var people = ProcessingPlan.Resolve([JobKind.RecurringPeople], empty);
        Assert.Equal([JobKind.Inventory, JobKind.FaceDetection, JobKind.FacialEmbeddings, JobKind.RecurringPeople], people.Select(s => s.Kind));
        Assert.All(people.Take(3), step => Assert.NotNull(step.RequiredFor));
        Assert.Null(people[^1].RequiredFor);
        Assert.Single(ProcessingPlan.Resolve([JobKind.EventDiscovery], known));
        Assert.Single(ProcessingPlan.Resolve([JobKind.RecurringPeople], known with { Faces = 5, Comparisons = 5 }));
        Assert.Equal([JobKind.FacialEmbeddings, JobKind.RecurringPeople],
            ProcessingPlan.Resolve([JobKind.RecurringPeople], known with { Faces = 5 }).Select(s => s.Kind));
        Assert.Equal([JobKind.Inventory, JobKind.Metadata, JobKind.EventDiscovery],
            ProcessingPlan.Resolve([JobKind.Inventory, JobKind.EventDiscovery], known).Select(s => s.Kind));
        Assert.Empty(ProcessingPlan.Resolve([], empty));
    }

    [Fact]
    public void Face_instances_and_photograph_counts_have_distinct_units()
    {
        var job = new ScanJob(1, Guid.Empty, "Synthetic", 1, JobState.Completed,
            DateTimeOffset.UtcNow, null, null, 3, 0, 1, 0, 0, false, null, JobKind.FaceDetection);
        Assert.Contains("3 photographs", ProcessingFeedback.Results(job));
        Assert.Contains("3 face instances", ProcessingFeedback.Results(job with { Kind = JobKind.RecurringPeople }));
        Assert.Contains("3 suggested events", ProcessingFeedback.Results(job with { Kind = JobKind.EventDiscovery }));
    }

    [Theory]
    [InlineData(JobState.Completed)]
    [InlineData(JobState.Cancelled)]
    [InlineData(JobState.Failed)]
    [InlineData(JobState.Paused)]
    public void Workflow_preserves_earlier_warnings_and_stops_eta_outside_running(JobState state)
    {
        var now = DateTimeOffset.UtcNow;
        var first = new ScanJob(1, Guid.Empty, "synthetic", 1, JobState.Completed,
            now.AddMinutes(-2), now.AddMinutes(-2), now.AddMinutes(-1), 4, 0, 2, 1, 0, true, "ProviderWarning", JobKind.Metadata);
        var last = first with { Id = 2, State = state, Kind = JobKind.Ocr, Candidates = 3, Skipped = 1, Errors = 0,
            LastError = null, Partial = false, Unsupported = 1, EndedAt = state >= JobState.Completed ? now : null };
        var summary = ProcessingFeedback.Summary([first, last]);
        Assert.Equal(state, summary.State);
        Assert.Equal("ProviderWarning", summary.LastError);
        Assert.Equal(7, summary.Candidates);
        Assert.Equal(3, summary.Skipped);
        var text = ProcessingFeedback.Workflow([first, last], 100);
        Assert.DoesNotContain("remaining", text);
        Assert.Contains("1 failed", text);
        Assert.Contains("1 unsupported", text);
        Assert.Contains("ExifTool", text);
        if (state == JobState.Completed) Assert.Contains("Completed with errors", text);
        Assert.Contains("remaining", ProcessingFeedback.Workflow([first, last with { State = JobState.Running }], 100));
    }

    [Theory]
    [InlineData(PhotoArchive.Application.Metadata.MetadataStatus.Pending, "not yet processed")]
    [InlineData(PhotoArchive.Application.Metadata.MetadataStatus.Complete, "completed")]
    [InlineData(PhotoArchive.Application.Metadata.MetadataStatus.Partial, "limited information")]
    [InlineData(PhotoArchive.Application.Metadata.MetadataStatus.Failed, "failed")]
    [InlineData(PhotoArchive.Application.Metadata.MetadataStatus.Stale, "updating")]
    public void Metadata_feedback_distinguishes_missing_information_from_failed_processing(PhotoArchive.Application.Metadata.MetadataStatus state, string expected)
    {
        var text = ProcessingFeedback.MetadataInformation(state);
        Assert.Contains(expected, text);
        if (state != PhotoArchive.Application.Metadata.MetadataStatus.Failed)
            Assert.DoesNotContain("failed", text);
    }
    [Fact]
    public void Completion_with_failures_is_explicit()
    {
        var job = new ScanJob(1, Guid.Empty, "synthetic", 1, JobState.Completed,
            DateTimeOffset.UtcNow, null, null, 0, 0, 0, 5, 0, false, "MalformedImage", JobKind.Description);
        Assert.Equal("Completed with errors", ProcessingFeedback.Outcome(job));
        Assert.Contains("5 failed", ProcessingFeedback.Stage(job));
        Assert.Contains("Retry visual and AI", ProcessingFeedback.Stage(job));
        Assert.Equal("Completed successfully", ProcessingFeedback.Outcome(job with { Errors = 0 }));
        Assert.Equal("Completed with warnings", ProcessingFeedback.Outcome(job with { Errors = 0, Partial = true }));
    }
}
