using PhotoArchive.Application.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ProcessingFeedbackTests
{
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
