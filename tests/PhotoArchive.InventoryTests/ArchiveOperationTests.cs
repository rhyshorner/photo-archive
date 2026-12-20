using System.Security.Cryptography;
using System.Xml.Linq;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Discovery;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class ArchiveOperationTests
{
    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static async Task<(Guid Photo, string Original, string Backup, string Destination)> Seed(Fixture f, bool companion = false)
    {
        var original = Path.Combine(f.Archive, "fixture.jpg"); File.WriteAllBytes(original, MetadataFixtures.RichJpeg());
        if (companion) File.WriteAllText(original + ".xmp", MetadataFixtures.Xmp);
        var backup = Path.Combine(f.Base, "backup"); var destination = Path.Combine(f.Base, "destination"); Directory.CreateDirectory(backup); Directory.CreateDirectory(destination);
        var files = new WindowsArchiveFileSystem(); var source = f.Service(files).Register(f.Archive, "Synthetic archive operation fixture");
        f.Store.Enqueue(source.Id); while (await f.Worker(files).RunNextAsync()) { }
        var photo = Assert.Single(f.Store.GetInventory(new()).Items); f.Store.EnqueueMetadata(source.Id, true);
        var metadata = new MetadataWorker(f.Store, f.Store, files, new WindowsMetadataFiles(files), new MetadataTests.ProviderDouble(), f.Clock);
        var worker = new ScanWorker(f.Store, files, f.Clock, metadata: metadata); while (await worker.RunNextAsync()) { }
        return (photo.Id, original, backup, destination);
    }

    [Fact]
    public async Task Explicit_sidecar_publication_verifies_backup_original_and_round_trip_and_refuses_existing_companion()
    {
        using var f = new Fixture(); var (photo, original, backup, _) = await Seed(f); var hash = Digest(original);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Reviewed fixture", "Owner-confirmed & preserved <text>", ["fixture", "local"], "manual review", f.Clock.GetUtcNow()));
        Assert.Throws<InventoryPolicyException>(() => f.Store.SaveReviewedDescription(review with { Version = 0 }));
        var service = new ArchiveOperationService(f.Store, f.Clock); var plan = service.Preview(photo, ArchiveOperationKind.Sidecar, backup);
        Assert.Single(f.Store.SearchPhotos(new(Review: DescriptionReviewState.Confirmed, Text: "Owner-confirmed")).Items);
        Assert.False(File.Exists(original + ".xmp")); Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        f.Store.ApproveOperation(plan.Id); service.Execute(plan.Id); service.Execute(plan.Id);
        Assert.Equal(ArchiveOperationState.Complete, f.Store.ReadOperation(plan.Id).State); Assert.Equal(hash, Digest(original));
        Assert.Single(f.Store.SearchPhotos(new(Review: DescriptionReviewState.Published)).Items);
        Assert.Single(f.Store.Jobs(), j=>j.Kind==JobKind.Metadata && j.State==JobState.Queued);
        Assert.Equal(hash, Digest(Path.Combine(backup, plan.Id.ToString("N"), "fixture.jpg"))); Assert.All(f.Store.OperationSteps(plan.Id), s => Assert.True(s.Complete));
        using var stream = File.OpenRead(original + ".xmp"); var result = XmpReader.Read(stream);
        Assert.Contains(result.Tags, t => t.Tag.Equals("description", StringComparison.OrdinalIgnoreCase) && t.Raw.GetString() == review.Description);
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.Sidecar, backup));
    }

    [Fact]
    public async Task Copy_only_coordinates_companions_and_recovers_after_completed_backup_and_destination_collision()
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f, true); var hash = Digest(original); var xmpHash = Digest(original + ".xmp");
        var service = new ArchiveOperationService(f.Store, f.Clock); var plan = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination, new("{year}", "renamed-{name}{ext}"));
        f.Store.ApproveOperation(plan.Id); using var cancelled = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => service.Execute(plan.Id, cancelled.Token, progress: n => { if (n == 1) cancelled.Cancel(); }));
        Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(plan.Id).State); Assert.True(f.Store.OperationSteps(plan.Id)[0].Complete);
        var copy = Path.Combine(destination, plan.Files[0].Destination!); Directory.CreateDirectory(Path.GetDirectoryName(copy)!); File.WriteAllText(copy, "external collision");
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id)); Assert.Equal("external collision", File.ReadAllText(copy));
        // Test owner resolves the collision by moving the synthetic external file out of the approved destination.
        File.Move(copy, Path.Combine(f.Base, "collision-evidence.txt"));
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock); var recovery = new ArchiveOperationService(reopened, f.Clock); recovery.Execute(plan.Id); recovery.Execute(plan.Id);
        Assert.Equal(hash, Digest(copy)); Assert.Equal(xmpHash, Digest(copy + ".xmp")); Assert.Equal(hash, Digest(original)); Assert.Equal(xmpHash, Digest(original + ".xmp"));
        Assert.Equal(ArchiveOperationState.Complete, reopened.ReadOperation(plan.Id).State);
    }

    [Fact]
    public async Task Changed_original_missing_companion_and_failed_backup_preserve_sources_and_block_publication()
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f, true); var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination); f.Store.ApproveOperation(plan.Id);
        using var cancel = new CancellationTokenSource(); Assert.ThrowsAny<OperationCanceledException>(() => service.Execute(plan.Id, cancel.Token, n => { if (n == 2) cancel.Cancel(); }));
        var backupFile = Path.Combine(backup, plan.Id.ToString("N"), Path.GetFileName(original)); File.WriteAllText(backupFile, "tampered");
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id)); Assert.False(File.Exists(Path.Combine(destination, "fixture.jpg")));
        var second = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination); f.Store.ApproveOperation(second.Id);
        File.Move(original + ".xmp", Path.Combine(f.Base, "missing-companion.xmp"));
        Assert.Throws<InventoryPolicyException>(() => service.Execute(second.Id)); Assert.False(File.Exists(Path.Combine(destination, "fixture.jpg")));
        File.AppendAllText(original, "changed"); Assert.Throws<InventoryPolicyException>(() => service.Execute(second.Id));
        Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(second.Id).State);
    }

    [Fact]
    public void Organisation_template_preserves_extension_and_rejects_unsafe_names()
    {
        Assert.Equal("2026/01/2026-01-02-fixture.jpg", new OrganisationRule("{year}/{month}", "{date}-{name}{ext}").Destination("fixture.jpg", "2026-01-02T12:00:00"));
        Assert.Throws<InventoryPolicyException>(() => new OrganisationRule("../other", "{name}{ext}").Destination("fixture.jpg", null));
        Assert.Throws<InventoryPolicyException>(() => new OrganisationRule("", "CON{ext}").Destination("fixture.jpg", null));
        Assert.Throws<InventoryPolicyException>(() => new OrganisationRule("", "{name}.png").Destination("fixture.jpg", null));
    }

    [Fact]
    public async Task Interrupted_stage_and_rename_before_journal_reconcile_without_replacing_files()
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f);
        var hash = Digest(original); File.SetAttributes(original, File.GetAttributes(original) | FileAttributes.ReadOnly);
        // Refresh the inventory after the explicitly simulated attribute change.
        var source = f.Store.Sources()[0]; f.Store.Enqueue(source.Id); while (await f.Worker(new WindowsArchiveFileSystem()).RunNextAsync()) { }
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination); f.Store.ApproveOperation(plan.Id);
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, _) => { if (boundary == ArchiveOperationBoundary.StageWritten) throw new IOException("simulated write/disk failure"); }));
        Assert.False(File.Exists(Path.Combine(destination, "fixture.jpg"))); Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(plan.Id).State);
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, index) => { if (boundary == ArchiveOperationBoundary.FileRenamed && index == 1) throw new IOException("simulated process interruption after rename"); }));
        var output = Path.Combine(destination, "fixture.jpg"); Assert.Equal(hash, Digest(output)); Assert.False(f.Store.OperationSteps(plan.Id)[1].Complete);
        using (var reopened = new SqliteCatalogue(f.Catalogue, f.Clock)) new ArchiveOperationService(reopened, f.Clock).Execute(plan.Id);
        Assert.All(f.Store.OperationSteps(plan.Id), step => Assert.True(step.Complete)); Assert.Equal(hash, Digest(original)); Assert.True(File.GetAttributes(original).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(original, File.GetAttributes(original) & ~FileAttributes.ReadOnly);
    }

    [Fact]
    public async Task Existing_companion_merge_preserves_unrelated_fields_languages_backup_and_restart_recovery()
    {
        using var f = new Fixture(); var (photo, original, backup, _) = await Seed(f, true);
        var originalHash = Digest(original); var oldHash = Digest(original + ".xmp");
        f.Store.SaveReviewedDescription(new(photo, 1, 0, "New title", "Reviewed description", ["reviewed", "fixture"], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock); var plan = service.Preview(photo, ArchiveOperationKind.Sidecar, backup);
        Assert.NotNull(plan.RetainedSidecarPath); f.Store.ApproveOperation(plan.Id);
        var retain = Assert.Single(f.Store.OperationSteps(plan.Id), s => s.Role == "retain");
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (phase, step) => { if (phase == ArchiveOperationBoundary.FileRenamed && step == retain.Index) throw new IOException("simulated interruption after retaining companion"); }));
        Assert.False(File.Exists(original + ".xmp")); Assert.Equal(oldHash, Digest(Path.Combine(f.Archive, plan.RetainedSidecarPath!)));
        using (var reopened = new SqliteCatalogue(f.Catalogue, f.Clock)) new ArchiveOperationService(reopened, f.Clock).Execute(plan.Id);
        Assert.Equal(ArchiveOperationState.Complete, f.Store.ReadOperation(plan.Id).State);
        Assert.Equal(originalHash, Digest(original)); Assert.Equal(oldHash, Digest(Path.Combine(backup, plan.Id.ToString("N"), "fixture.jpg.xmp")));
        var merged = System.Xml.Linq.XDocument.Load(original + ".xmp"); var old = System.Xml.Linq.XDocument.Parse(MetadataFixtures.Xmp);
        System.Xml.Linq.XNamespace dc = "http://purl.org/dc/elements/1.1/"; System.Xml.Linq.XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        Assert.Contains(merged.Descendants(dc + "description").Elements(rdf + "Alt").Elements(rdf + "li"), e => (string?)e.Attribute(System.Xml.Linq.XNamespace.Xml + "lang") == "fr" && e.Value == "Château de test");
        Assert.Contains(merged.Descendants(dc + "description").Elements(rdf + "Alt").Elements(rdf + "li"), e => e.Value == "Reviewed description");
        foreach (var name in new[] { "rights", "Unfamiliar", "Regions", "PersonInImage", "LocationCreated" })
            Assert.True(System.Xml.Linq.XNode.DeepEquals(old.Descendants().Single(e => e.Name.LocalName == name), merged.Descendants().Single(e => e.Name.LocalName == name)), name);
        var keywords = merged.Descendants(dc + "subject").Elements(rdf + "Bag").Elements(rdf + "li").Select(e => e.Value).ToArray(); Assert.Contains("portrait", keywords); Assert.Contains("reviewed", keywords);
    }

    [Fact]
    public async Task Existing_companion_interrupted_merge_can_restore_exact_original_without_overwriting_collision()
    {
        using var f = new Fixture(); var (photo, original, backup, _) = await Seed(f, true); var initial = Digest(original + ".xmp");
        f.Store.SaveReviewedDescription(new(photo, 1, 0, "New title", "Reviewed description", [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock); var plan = service.Preview(photo, ArchiveOperationKind.Sidecar, backup); f.Store.ApproveOperation(plan.Id);
        var retain = Assert.Single(f.Store.OperationSteps(plan.Id), s => s.Role == "retain");
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (phase, step) => { if (phase == ArchiveOperationBoundary.FileRenamed && step == retain.Index) throw new IOException("interrupted retain"); }));
        File.WriteAllText(original + ".xmp", "external file"); Assert.Throws<InventoryPolicyException>(() => service.RestoreRetainedCompanion(plan.Id)); Assert.Equal("external file", File.ReadAllText(original + ".xmp"));
        File.Move(original + ".xmp", Path.Combine(f.Base, "external-companion.txt"));
        service.RestoreRetainedCompanion(plan.Id); service.RestoreRetainedCompanion(plan.Id); Assert.Equal(initial, Digest(original + ".xmp")); Assert.Equal(ArchiveOperationState.RolledBack, f.Store.ReadOperation(plan.Id).State);
    }

    [Fact]
    public async Task Batch_preview_refuses_duplicate_proposed_destinations_before_second_plan()
    {
        using var f=new Fixture();var(photo,original,backup,destination)=await Seed(f);File.Copy(original,Path.Combine(f.Archive,"second.jpg"));
        var source=f.Store.Sources()[0];f.Store.Enqueue(source.Id);while(await f.Worker(new WindowsArchiveFileSystem()).RunNextAsync()) { }
        var second=Assert.Single(f.Store.GetInventory(new(FileName:"second.jpg")).Items);var service=new ArchiveOperationService(f.Store,f.Clock);var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rule=new OrganisationRule("","same.jpg");service.Preview(photo,ArchiveOperationKind.Copy,backup,destination,rule,reservedTargets:reserved);
        Assert.Throws<InventoryPolicyException>(()=>service.Preview(second.Id,ArchiveOperationKind.Copy,backup,destination,rule,reservedTargets:reserved));
        Assert.Single(f.Store.ArchiveOperations());Assert.Empty(Directory.GetFileSystemEntries(destination));
    }

    [Fact]
    public async Task Opt_in_prepare_isolated_native_management_workspace()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_MANAGEMENT_NATIVE") != "1") return;
        using var f = new Fixture(preserve: true); var (photo, original, backup, destination) = await Seed(f, true);
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination, new("", "native-{name}{ext}"));
        var output = Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion"); Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "management-native-workspace.txt"), f.Catalogue);
        File.WriteAllText(Path.Combine(output, "management-native-plan.json"), System.Text.Json.JsonSerializer.Serialize(new { plan.Id, Original = original, Hash = Digest(original), Destination = Path.Combine(destination, "native-fixture.jpg"), Companion = Digest(original + ".xmp") }));
    }

    [Fact]
    public async Task Opt_in_prepare_native_sidecar_merge_workspace()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_MERGE_NATIVE") != "1") return;
        using var f=new Fixture(preserve:true); var(photo,original,backup,_)=await Seed(f,true);
        f.Store.SaveReviewedDescription(new(photo,1,0,"Native reviewed title","Native reviewed description",["native fixture"],"human",f.Clock.GetUtcNow()));
        var service=new ArchiveOperationService(f.Store,f.Clock);var plan=service.Preview(photo,ArchiveOperationKind.Sidecar,backup);
        var output=Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!,"completion");Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output,"merge-native-workspace.txt"),f.Catalogue);
        File.WriteAllText(Path.Combine(output,"merge-native-plan.json"),System.Text.Json.JsonSerializer.Serialize(new{plan.Id,Original=original,Hash=Digest(original),Sidecar=original+".xmp",OldHash=Digest(original+".xmp"),Retained=Path.Combine(f.Archive,plan.RetainedSidecarPath!),plan.SidecarDigest}));
    }
}
