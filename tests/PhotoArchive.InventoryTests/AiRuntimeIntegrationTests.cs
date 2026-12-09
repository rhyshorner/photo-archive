using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class AiRuntimeIntegrationTests
{
    [ApprovedLocalRuntimeFact]
    public async Task Approved_runtime_describes_synthetic_image_with_a_valid_contract()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_OFFLINE_SERVICE_VERIFIED"));
        var tag = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_TEST_MODEL");
        var digest = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_TEST_DIGEST");
        Assert.False(string.IsNullOrWhiteSpace(tag));
        Assert.True(digest is { Length: 64 } && digest.All(Uri.IsHexDigit));
        using var provider = new OllamaDescriptionProvider();
        var inspection = await provider.InspectAsync(tag!, CancellationToken.None);
        Assert.Equal(InferenceStatus.Success, inspection.Status);
        Assert.Equal(digest!.ToLowerInvariant(), inspection.Model!.Revision);

        var image = VisualFixtures.Encode(384, 256, (x, y) =>
            (x - 192) * (x - 192) + (y - 128) * (y - 128) < 80 * 80 ? SKColors.OrangeRed : SKColors.LightBlue);
        using var stream = new MemoryStream(image, writable: false);
        var input = new ModelPreprocessor(new SkiaImageDecoder(VisualFixtures.Policy)).Prepare(stream, 384, CancellationToken.None);
        var response = await provider.DescribeAsync(new(inspection.Model, input, new()), CancellationToken.None);
        Assert.True(response.Status is InferenceStatus.Success or InferenceStatus.Partial, response.Status.ToString());
        Assert.NotNull(response.Description);
    }
}

internal sealed class ApprovedLocalRuntimeFactAttribute : FactAttribute
{
    public ApprovedLocalRuntimeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_RUNTIME_TEST") != "1")
            Skip = "Requires a separately approved, digest-pinned, offline local runtime and model.";
    }
}
