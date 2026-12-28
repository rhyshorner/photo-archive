using System.Net;
using System.Security.Cryptography;
using PhotoArchive.Infrastructure.AiExperiments;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ComponentTests
{
    private sealed class Response(HttpStatusCode status, byte[] data) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(EnglishData.Url, request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(data) });
        }
    }

    private sealed class CancelAfterFirstBlock(CancellationTokenSource source) : IProgress<int>
    {
        public void Report(int value) => source.Cancel();
    }

    private static string Data => Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "ocr", "tessdata", "eng.traineddata");

    [Fact]
    public async Task Refusal_and_failure_never_publish_data_or_change_existing_settings()
    {
        using var fixture = new Fixture();
        var settings = Path.Combine(fixture.Catalogue, "workspace-settings.json");
        File.WriteAllText(settings, "{\"Theme\":\"Dark\"}");
        var refused = new Response(HttpStatusCode.OK, []);
        await Assert.ThrowsAsync<InvalidOperationException>(() => EnglishData.DownloadAsync(fixture.Catalogue, false, refused, null, default));
        Assert.Equal(0, refused.Calls);
        var failed = new Response(HttpStatusCode.ServiceUnavailable, []);
        await Assert.ThrowsAsync<HttpRequestException>(() => EnglishData.DownloadAsync(fixture.Catalogue, true, failed, null, default));
        var invalid = new Response(HttpStatusCode.OK, new byte[EnglishData.Bytes]);
        await Assert.ThrowsAsync<InvalidDataException>(() => EnglishData.DownloadAsync(fixture.Catalogue, true, invalid, null, default));
        Assert.Empty(Directory.GetFiles(EnglishData.Folder(fixture.Catalogue)));
        Assert.Equal("{\"Theme\":\"Dark\"}", File.ReadAllText(settings));
        Assert.Empty(fixture.Store.Jobs());
    }

    [Fact]
    public async Task Cancelled_import_and_download_leave_no_part_and_allow_retry()
    {
        using var fixture = new Fixture();
        var folder = EnglishData.Folder(fixture.Catalogue);
        using var first = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EnglishData.ImportAsync(fixture.Catalogue, Data, new CancelAfterFirstBlock(first), first.Token));
        Assert.Empty(Directory.GetFiles(folder));
        using var second = new CancellationTokenSource();
        var response = new Response(HttpStatusCode.OK, File.ReadAllBytes(Data));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EnglishData.DownloadAsync(fixture.Catalogue, true, response, new CancelAfterFirstBlock(second), second.Token));
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Equal(folder, await EnglishData.ImportAsync(fixture.Catalogue, Data, null, default));
        var installed = Assert.Single(Directory.GetFiles(folder));
        Assert.Equal(TesseractOcrProvider.EnglishDigest, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(installed))));
        var unnecessary = new Response(HttpStatusCode.OK, []);
        Assert.Equal(folder, await EnglishData.DownloadAsync(fixture.Catalogue, true, unnecessary, null, default));
        Assert.Equal(0, unnecessary.Calls);
        Assert.Empty(fixture.Store.Jobs());
    }

    [Fact]
    public async Task Approved_transfer_verifies_content_and_never_overwrites_a_conflicting_copy()
    {
        using var fixture = new Fixture();
        var response = new Response(HttpStatusCode.OK, File.ReadAllBytes(Data));
        var folder = await EnglishData.DownloadAsync(fixture.Catalogue, true, response, null, default);
        Assert.Equal(1, response.Calls);
        var installed = Assert.Single(Directory.GetFiles(folder));
        File.WriteAllText(installed, "incompatible");
        await Assert.ThrowsAsync<InvalidDataException>(() => EnglishData.ImportAsync(fixture.Catalogue, Data, null, default));
        Assert.Equal("incompatible", File.ReadAllText(installed));
    }

    [Fact]
    public async Task Invalid_files_cannot_pass_as_available_or_run_an_executable_during_discovery()
    {
        using var fixture = new Fixture();
        var executable = Path.Combine(fixture.Base, "exiftool.exe");
        File.WriteAllText(executable, "not executable");
        var discovered = await LocalComponents.InspectAsync(LocalComponents.Exif, executable, "", false, default);
        Assert.Equal(ComponentState.NeedsApproval, discovered.State);
        var verified = await LocalComponents.InspectAsync(LocalComponents.Exif, executable, "", true, default);
        Assert.Equal(ComponentState.Invalid, verified.State);
        var missing = await LocalComponents.InspectAsync(LocalComponents.Clip, null, "", false, default);
        Assert.Equal(ComponentState.Missing, missing.State);
        var invalid = await LocalComponents.InspectAsync(LocalComponents.Clip, fixture.Base, "", false, default);
        Assert.Equal(ComponentState.Invalid, invalid.State);
        Assert.Empty(fixture.Store.Jobs());
    }

    [Fact]
    public void Recommendations_explain_missing_data_insufficient_memory_and_unsupported_platform()
    {
        Assert.Contains("unavailable", new ComputerResources(true, 4, null, 1000).Recommendation(100));
        Assert.Contains("below", new ComputerResources(true, 4, 50, 1000).Recommendation(100));
        Assert.Contains("Windows x64", new ComputerResources(false, 4, 50, 1000).Recommendation(100));
        Assert.Contains("too little space", new ComputerResources(true, 4, 1000, 1000).Recommendation(100));
        Assert.Contains("small folder", new ComputerResources(true, 4, 1000, EnglishData.Bytes).Recommendation(100));
    }
}
