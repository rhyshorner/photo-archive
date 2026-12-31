using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class DescriptionJobTests
{
    [Fact]
    public async Task Rejection_requires_the_displayed_current_suggestion_and_explicit_correction()
    {
        using var f = new Fixture();
        foreach (var name in new[] { "first", "second" })
            File.WriteAllBytes(Path.Combine(f.Archive, name + ".png"), VisualFixtures.Encode(40, 30, (_, _) => SKColors.Blue));
        File.WriteAllText(Path.Combine(f.Archive, "first.png.xmp"), MetadataFixtures.Xmp);
        var before = DiscoveryTests.Snapshot(f.Archive);
        var files = new WindowsArchiveFileSystem();
        var source = f.Service(files).Register(f.Archive, "Review");
        f.Store.Enqueue(source.Id);
        await f.Worker(files).RunNextAsync();
        var photos = f.Store.SearchPhotos(new()).Items;
        Assert.Equal(2, photos.Count);
        foreach (var hit in photos)
        {
            Assert.Throws<InventoryPolicyException>(() => f.Store.SaveReviewedDescription(
                new(hit.Id, hit.Revision, 0, null, null, [], "manual", f.Clock.GetUtcNow(), Rejected: true)));
            Assert.Throws<InventoryPolicyException>(() => f.Store.RejectDescription(hit.Id, hit.Revision, 0,
                new(1, true, "Success", "", null, false)));
            Assert.Empty(f.Store.ReviewHistory(hit.Id));
        }
        var worker = new ScanWorker(f.Store, files, f.Clock,
            description: new DescriptionWorker(f.Store, files, new WindowsBinaryFiles(files), new LocalDouble()));
        async Task<DescriptionSuggestion> Generate()
        {
            f.Store.EnqueueDescription(source.Id, Scope() with { Folder = "", Force = true });
            await worker.RunNextAsync();
            return Assert.IsType<DescriptionSuggestion>(f.Store.ReadDescription(photos[0].Id));
        }
        var first = photos[0].Id;
        var old = await Generate();
        var current = await Generate();
        Assert.Throws<InventoryPolicyException>(() => f.Store.RejectDescription(first, 1, 0, old));
        Assert.Throws<InventoryPolicyException>(() => f.Store.RejectDescription(photos[1].Id, 1, 0, current));
        Assert.Empty(f.Store.ReviewHistory(photos[1].Id));
        var rejection = f.Store.RejectDescription(first, 1, 0, current);
        Assert.True(rejection.Rejected);
        Assert.Equal("Cup", rejection.Title);
        Assert.Throws<InventoryPolicyException>(() => f.Store.RejectDescription(first, 1, rejection.Version, current));
        var edit = rejection with { Rejected = false, Title = "Corrected", Provenance = "manual correction" };
        Assert.Throws<InventoryPolicyException>(() => f.Store.SaveReviewedDescription(edit with { Version = 0 }));
        f.Store.SaveReviewedDescription(edit);
        Assert.Equal([false, true], f.Store.ReviewHistory(first).Select(r => r.Rejected));
        Assert.Equal(before, DiscoveryTests.Snapshot(f.Archive));
    }

    [Fact]
    public async Task Current_description_reuse_respects_preprocessing_settings_and_force()
    {
        using var fixture = new Fixture();
        File.WriteAllBytes(Path.Combine(fixture.Archive,"one.png"),VisualFixtures.Encode(40,30,(_,_)=>SKColors.Blue));
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive,"Reuse settings");
        fixture.Store.Enqueue(source.Id);await fixture.Worker(files).RunNextAsync();
        var provider = new LocalDouble();
        var worker = new ScanWorker(fixture.Store,files,fixture.Clock,
            description:new DescriptionWorker(fixture.Store,files,new WindowsBinaryFiles(files),provider));
        var scope = Scope() with { Folder="" };
        async Task Run(DescriptionScope selected,int calls)
        {fixture.Store.EnqueueDescription(source.Id,selected);await worker.RunNextAsync();Assert.Equal(calls,provider.Calls);}
        await Run(scope,1);await Run(scope,1);
        await Run(scope with { Edge=512 },2);
        await Run(scope with { Settings=scope.Settings with { Context=8192 } },3);
        await Run(scope with { Force=true },4);
    }

    [ApprovedLocalRuntimeFact]
    public async Task Actual_local_model_runs_through_durable_worker()
    {
        using var fixture = new Fixture(preserve: true);
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected"));
        var bytes = VisualFixtures.Encode(192, 128, (x, y) => x > 50 && x < 140 && y > 30 && y < 100 ? SKColors.Orange : SKColors.LightBlue);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/circle.png"), bytes);
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var archives = new WindowsArchiveFileSystem();
        var source = fixture.Service(archives).Register(fixture.Archive, "Synthetic model pipeline");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(archives).RunNextAsync();
        using var provider = AiRuntimeIntegrationTests.OpenApprovedProvider();
        var model = await provider.InspectAsync("qwen3-vl:4b-instruct-q4_K_M", default);
        Assert.Equal(InferenceStatus.Success, model.Status);
        var job = fixture.Store.EnqueueDescription(source.Id, Scope() with { Model = model.Model! });
        var worker = new ScanWorker(fixture.Store, archives, TimeProvider.System,
            description: new DescriptionWorker(fixture.Store, archives, new WindowsBinaryFiles(archives), provider));
        await worker.RunNextAsync();
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        var item = Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items);
        Assert.NotNull(fixture.Store.ReadDescription(item.Id)?.ValidatedOutput);
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
    }

    [Fact]
    public async Task Replaced_scope_junction_is_rejected_before_inference()
    {
        using var fixture = new Fixture(preserve: true);
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected"));
        var image = VisualFixtures.Encode(16, 16, (_, _) => SKColors.Red);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/one.png"), image);
        var archives = new WindowsArchiveFileSystem();
        var source = fixture.Service(archives).Register(fixture.Archive, "Scope fixture");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(archives).RunNextAsync();
        Directory.Move(Path.Combine(fixture.Archive, "selected"), Path.Combine(fixture.Base, "outside"));
        using var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{Path.Combine(fixture.Archive, "selected")}\" \"{Path.Combine(fixture.Base, "outside")}\"")
            { UseShellExecute = false, CreateNoWindow = true });
        await junction!.WaitForExitAsync();
        Assert.Equal(0, junction.ExitCode);
        fixture.Store.EnqueueDescription(source.Id, Scope(true));
        var provider = new LocalDouble();
        var worker = new ScanWorker(fixture.Store, archives, fixture.Clock,
            description: new DescriptionWorker(fixture.Store, archives, new WindowsBinaryFiles(archives), provider));
        await worker.RunNextAsync();
        Assert.Equal(0, provider.Calls);
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(fixture.Base, "outside/one.png")));
    }

    internal static DescriptionScope Scope(bool recursive = false) => new("selected", recursive, false,
        new("test", "1", "ollama", "0.40.21", "fixture:vision", new string('a', 64), "Q4_K_M", 1, true), new());

    [Theory]
    [InlineData("selected/photo.png", false, true)]
    [InlineData("selected/deep/photo.png", false, false)]
    [InlineData("selected/deep/photo.png", true, true)]
    [InlineData("selected-other/photo.png", true, false)]
    [InlineData("outside/photo.png", true, false)]
    public void Scope_checks_folder_boundaries(string path, bool recursive, bool expected) =>
        Assert.Equal(expected, SqliteCatalogue.WithinDescriptionScope(path, Scope(recursive)));

    [Fact]
    public async Task Pipeline_persists_suggestions_reuses_and_preserves_files()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected/deep"));
        var image = VisualFixtures.Encode(48, 32, (_, _) => SKColors.Orange);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/one.png"), image);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/deep/two.png"), image);
        File.WriteAllBytes(Path.Combine(fixture.Archive, "outside.png"), image);
        File.WriteAllText(Path.Combine(fixture.Archive, "selected/one.png.xmp"), "synthetic companion");
        var before = DiscoveryTests.Snapshot(fixture.Archive);
        var archives = new WindowsArchiveFileSystem();
        var source = fixture.Service(archives).Register(fixture.Archive, "Synthetic descriptions");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(archives).RunNextAsync();
        Assert.Equal(1, fixture.Store.DescriptionCount(source.Id, Scope()));
        Assert.Equal(2, fixture.Store.DescriptionCount(source.Id, Scope(true)));
        var provider = new LocalDouble();
        var description = new DescriptionWorker(fixture.Store, archives, new WindowsBinaryFiles(archives), provider);
        var worker = new ScanWorker(fixture.Store, archives, fixture.Clock, description: description);
        var job = fixture.Store.EnqueueDescription(source.Id, Scope());
        Assert.True(fixture.Store.Control(job, JobAction.Pause));
        Assert.False(await worker.RunNextAsync());
        Assert.True(fixture.Store.Control(job, JobAction.Resume));
        await worker.RunNextAsync();
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        Assert.Equal(1, provider.Calls);
        job = fixture.Store.EnqueueDescription(source.Id, Scope(true));
        await worker.RunNextAsync();
        Assert.Equal(1, provider.Calls);
        Assert.Equal(2, fixture.Store.Job(job).Skipped);
        var first = fixture.Store.GetInventory(new InventoryFilter()).Items.Single(i => i.RelativePath == "selected/one.png");
        var prior = fixture.Store.ReadDescription(first.Id)!.Id;
        fixture.Store.EnqueueDescription(source.Id, Scope());
        await worker.RunNextAsync();
        Assert.Equal(prior, fixture.Store.ReadDescription(first.Id)!.Id);
        var item = fixture.Store.GetInventory(new InventoryFilter()).Items.Single(i => i.RelativePath == "selected/one.png");
        var suggestion = fixture.Store.ReadDescription(item.Id);
        Assert.NotNull(suggestion);
        Assert.True(suggestion.Current);
        Assert.Contains("Cup", suggestion.ValidatedOutput);
        Assert.Equal(before, DiscoveryTests.Snapshot(fixture.Archive));
        job = fixture.Store.EnqueueDescription(source.Id, Scope());
        Assert.True(fixture.Store.Control(job, JobAction.Cancel));
        Assert.False(await worker.RunNextAsync());
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/one.png"),
            VisualFixtures.Encode(49, 33, (_, _) => SKColors.Purple));
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(archives).RunNextAsync();
        Assert.False(fixture.Store.ReadDescription(item.Id)!.Current);
        job = fixture.Store.EnqueueDescription(source.Id, Scope() with { Force = true });
        await worker.RunNextAsync();
        Assert.Equal(2, provider.Calls);
        Assert.True(fixture.Store.ReadDescription(item.Id)!.Current);
    }

    [Fact]
    public void Suspicious_instruction_output_is_held()
    {
        Assert.True(DescriptionWorker.IsSuspicious(new(InferenceStatus.Success,
            new("Purple Banana", null, null, null, null, null, null, null, null, null, null, null, null, null, null))));
    }

    [Fact]
    public async Task Expired_leases_recover_and_cannot_checkpoint()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "selected"));
        File.WriteAllBytes(Path.Combine(fixture.Archive, "selected/one.png"),
            VisualFixtures.Encode(16, 16, (_, _) => SKColors.Blue));
        var archives = new WindowsArchiveFileSystem();
        var source = fixture.Service(archives).Register(fixture.Archive, "Recovery fixture");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(archives).RunNextAsync();
        var job = fixture.Store.EnqueueDescription(source.Id, Scope());
        var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var target = fixture.Store.NextDescription(lease).Target!;
        fixture.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1));
        Assert.False(fixture.Store.SaveDescription(lease, target, "", "", new(InferenceStatus.InvalidOutput), false, false));
        using var reopened = new SqliteCatalogue(fixture.Catalogue, fixture.Clock);
        var recovered = reopened.Claim(ScanWorker.LeaseDuration)!;
        Assert.True(recovered.Recovered);
        Assert.Equal(job, recovered.JobId);
        var provider = new LocalDouble();
        await new DescriptionWorker(reopened, archives, new WindowsBinaryFiles(archives), provider).ProcessAsync(recovered, default);
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
    }

    internal sealed class LocalDouble : ILocalDescriptionProvider
    {
        public int Calls { get; private set; }
        public Task<ModelInspection> InspectAsync(string model, CancellationToken cancellation) =>
            Task.FromResult(new ModelInspection(InferenceStatus.Success));
        public Task<DescriptionResult> DescribeAsync(DescriptionRequest request, CancellationToken cancellation)
        {
            Calls++;
            var fields = DescriptionContract.Schema()["properties"]!.AsObject()
                .ToDictionary(p => p.Key, _ => (object?)null);
            fields["schemaVersion"] = 1;
            fields["title"] = "Cup";
            fields["shortDescription"] = "A synthetic scene";
            fields["keywords"] = new[] { "suggested" };
            return Task.FromResult(DescriptionContract.Validate(System.Text.Json.JsonSerializer.Serialize(fields)));
        }
    }
}
