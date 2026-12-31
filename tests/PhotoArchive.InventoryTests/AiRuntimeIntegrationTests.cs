using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class AiRuntimeIntegrationTests
{
    // Allow a separately isolated, digest-pinned service to coexist with the desktop user's runtime.
    internal static OllamaDescriptionProvider OpenApprovedProvider()
    {
        var port = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_TEST_PORT");
        return port is null ? new() : new(new UriBuilder("http", "127.0.0.1", int.Parse(port)).Uri);
    }

    [ApprovedLocalRuntimeFact]
    public async Task Approved_portable_runtime_starts_and_reconnects_after_explicit_opt_in()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_OFFLINE_SERVICE_VERIFIED"));
        var root = Path.GetFullPath(Path.Combine(Fixture.FixtureRoot, "..", "ai-evaluation"));
        var executable = Path.Combine(root, "runtime", "ollama.exe");
        var approval = LocalAiRuntime.InspectFiles(executable, Path.Combine(root, "models"));
        var settings = new LocalAiSettings(Approval: approval, AutoStart: true);
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri($"http://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/");
        listener.Stop();
        var runtime = new LocalAiRuntime();
        System.Diagnostics.Process? owned = null;
        var progress = 0;
        System.Diagnostics.Process Launch(System.Diagnostics.ProcessStartInfo info)
        {
            Assert.Equal("1", info.Environment["OLLAMA_NO_CLOUD"]);
            Assert.Equal(approval.Models, info.Environment["OLLAMA_MODELS"]);
            Assert.Null(owned);
            info.Environment["OLLAMA_HOST"] = endpoint.Authority;
            var process = System.Diagnostics.Process.Start(info)!;
            owned = System.Diagnostics.Process.GetProcessById(process.Id);
            return process;
        }
        try
        {
            Assert.Equal(RuntimeState.Stopped, (await runtime.CheckAsync(settings, executable, false, null, default, endpoint, Launch)).State);
            var ready = await runtime.CheckAsync(settings, executable, settings.AutoStart, () => progress++, default, endpoint, Launch);
            Assert.Equal(RuntimeState.Running, ready.State);
            Assert.Equal(Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_TEST_DIGEST"), ready.Model?.Revision);
            var missing = await runtime.CheckAsync(settings with { Model = "absent:synthetic" }, executable, true, null, default, endpoint, Launch);
            Assert.Equal(RuntimeState.Running, missing.State);
            Assert.Null(missing.Model);
            Assert.Equal(ready.Model, (await runtime.CheckAsync(settings, executable, false, null, default, endpoint, Launch)).Model);
            Assert.Equal(1, progress);
        }
        finally
        {
            if (owned is not null)
            {
                using (owned)
                {
                    if (!owned.HasExited) owned.Kill(entireProcessTree: true);
                    await owned.WaitForExitAsync();
                }
            }
        }
    }

    [ApprovedLocalRuntimeFact]
    public async Task Approved_runtime_describes_synthetic_image_with_a_valid_contract()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_OFFLINE_SERVICE_VERIFIED"));
        var tag = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_TEST_MODEL");
        var digest = Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_TEST_DIGEST");
        Assert.False(string.IsNullOrWhiteSpace(tag));
        Assert.True(digest is { Length: 64 } && digest.All(Uri.IsHexDigit));
        using var provider = OpenApprovedProvider();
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
