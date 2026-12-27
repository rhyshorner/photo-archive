using PhotoArchive.Application.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ProcessingFeedbackTests
{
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
