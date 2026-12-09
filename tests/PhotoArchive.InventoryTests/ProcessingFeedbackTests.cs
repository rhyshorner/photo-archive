using PhotoArchive.Application.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ProcessingFeedbackTests
{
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
