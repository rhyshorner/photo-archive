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
    private static async Task<(Guid Photo, string Original, string Backup, string Destination)> Seed(Fixture f, bool companion = false, byte[]? jpeg = null)
    {
        var original = Path.Combine(f.Archive, "fixture.jpg"); File.WriteAllBytes(original, jpeg ?? MetadataFixtures.RichJpeg());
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
    public async Task Draft_comparison_checks_physical_values_and_dismissal_preserves_evidence()
    {
        using var f = new Fixture();
        var (photo, original, backup, _) = await Seed(f, jpeg: MetadataFixtures.PaddedJpeg());
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Evening", null, [], "human", f.Clock.GetUtcNow()));
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup);
        var draft = f.Store.ReadOperation(plan.Id);
        var existing = service.Revalidate(draft);
        Assert.Contains(existing.Tags, tag => tag.Tag == "title" && tag.Raw.GetString() == "Fixture title");
        Assert.Contains("Evening", plan.EmbeddedJpeg!.Packet);
        Assert.Single(f.Store.ArchiveOperations());
        Assert.Throws<InventoryPolicyException>(() => service.Revalidate(draft with { Plan = plan with { Fields = PortableFields.None } }));
        f.Store.SaveReviewedDescription(review with { Title = "Night" });
        Assert.Throws<InventoryPolicyException>(() => service.Revalidate(draft));
        var steps = f.Store.OperationSteps(plan.Id);
        f.Store.DismissDraft(plan.Id);
        Assert.Equal(ArchiveOperationState.Dismissed, f.Store.ReadOperation(plan.Id).State);
        Assert.Equal(steps, f.Store.OperationSteps(plan.Id));
        Assert.Throws<InventoryPolicyException>(() => f.Store.ApproveOperation(plan.Id));
        Assert.Equal(plan.Files[0].Digest, Digest(original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_packet_update_recovers_and_restores_same_occurrence(bool extended)
    {
        using var f = new Fixture(); var originalBytes = MetadataFixtures.PaddedJpeg(extended);
        var (photo, original, backup, _) = await Seed(f, jpeg: originalBytes);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Reviewed original title", "Updated caption", ["keyword"], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup);
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        f.Store.ApproveOperation(plan.Id);
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, _) =>
        {
            if (boundary == ArchiveOperationBoundary.OriginalWritten) throw new IOException("interrupted after original write");
        }));
        Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(plan.Id).State);
        Assert.Throws<InventoryPolicyException>(() => f.Store.DismissDraft(plan.Id));
        Assert.Equal(plan.EmbeddedJpeg!.OutputDigest, Digest(original));
        Assert.Equal(originalBytes, File.ReadAllBytes(Path.Combine(backup, plan.Id.ToString("N"), "fixture.jpg")));
        f.Store.Enqueue(plan.Source);
        Assert.Null(f.Store.Claim(TimeSpan.FromMinutes(1)));
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock);
        var recovery = new ArchiveOperationService(reopened, f.Clock);
        Assert.True(recovery.HasVerifiedBackups(plan.Id));
        Assert.Equal(plan.Id, reopened.ArchiveOperations().First().Plan.Id);
        recovery.Execute(plan.Id); recovery.Execute(plan.Id);
        Assert.Equal(ArchiveOperationState.Complete, reopened.ReadOperation(plan.Id).State);
        Assert.Equal(review.Version, reopened.ReadReviewedDescription(photo)!.Version);
        Assert.Equal(1, reopened.OperationTarget(photo).Target.Revision);
        Assert.Single(reopened.SearchPhotos(new(Review: DescriptionReviewState.Published)).Items);
        Assert.Contains(reopened.Jobs(), j => j.Kind == JobKind.Metadata && j.State == JobState.Queued);
        recovery.RestoreOriginal(plan.Id); recovery.RestoreOriginal(plan.Id);
        Assert.Equal(ArchiveOperationState.RolledBack, reopened.ReadOperation(plan.Id).State);
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.Equal(review.Version, reopened.ReadReviewedDescription(photo)!.Version);
        Assert.Empty(reopened.SearchPhotos(new(Review: DescriptionReviewState.Published)).Items);
        var files = new WindowsArchiveFileSystem();
        var worker = new ScanWorker(reopened, files, f.Clock, metadata: new MetadataWorker(reopened, reopened, files, new WindowsMetadataFiles(files), new MetadataTests.ProviderDouble(), f.Clock));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(photo, Assert.Single(reopened.GetInventory(new()).Items).Id);
        Assert.Equal(1, reopened.OperationTarget(photo).Target.Revision);
    }

    [Fact]
    public async Task Original_packet_refuses_external_changes_and_recovers_a_simulated_torn_packet_after_write_intent()
    {
        using var f = new Fixture(); var bytes = MetadataFixtures.PaddedJpeg(true);
        var (photo, original, backup, _) = await Seed(f, jpeg: bytes);
        f.Store.SaveReviewedDescription(new(photo, 1, 0, "Journalled original title", null, [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup);
        f.Store.ApproveOperation(plan.Id);
        using (var locked = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<System.ComponentModel.Win32Exception>(() => service.Execute(plan.Id));
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, _) =>
        {
            if (boundary == ArchiveOperationBoundary.OriginalWriteIntent) throw new IOException("interrupted after write intent");
        }));
        var stage = f.Store.OperationSteps(plan.Id).Single(s => s.Role == "replace-image");
        var output = File.ReadAllBytes(ArchivePaths.Resolve(plan.Original.Path, stage.StagingPath!));
        var torn = (byte[])bytes.Clone();
        var changed = Enumerable.Range(0, bytes.Length).Where(i => bytes[i] != output[i]).ToArray();
        foreach (var i in changed.Take(changed.Length / 2)) torn[i] = output[i];
        File.WriteAllBytes(original, torn);
        var foreign = (byte[])torn.Clone(); foreign[^1] ^= 1; File.WriteAllBytes(original, foreign);
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        Assert.Equal(foreign, File.ReadAllBytes(original));
        File.WriteAllBytes(original, torn);
        service.Execute(plan.Id);
        Assert.Equal(output, File.ReadAllBytes(original));
        var publishedStamp = File.GetLastWriteTimeUtc(original);
        File.WriteAllBytes(original, torn);
        Assert.Throws<InventoryPolicyException>(() => service.RestoreOriginal(plan.Id));
        Assert.Equal(torn, File.ReadAllBytes(original));
        File.WriteAllBytes(original, output); File.SetLastWriteTimeUtc(original, publishedStamp);
        Assert.Throws<IOException>(() => service.RestoreOriginal(plan.Id, checkpoint: (boundary, _) =>
        {
            if (boundary == ArchiveOperationBoundary.OriginalWritten) throw new IOException("interrupted after restoration write");
        }));
        Assert.Equal(ArchiveOperationState.Restoring, f.Store.ReadOperation(plan.Id).State);
        service.RestoreOriginal(plan.Id); Assert.Equal(bytes, File.ReadAllBytes(original));
    }

    [Fact]
    public async Task Original_operations_reject_alternate_streams_hard_links_stale_review_and_destination_collision()
    {
        using var f = new Fixture(); var bytes = MetadataFixtures.PaddedJpeg();
        var (photo, original, backup, _) = await Seed(f, jpeg: bytes);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Original title", null, [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var stale = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup);
        f.Store.ApproveOperation(stale.Id); f.Store.SaveReviewedDescription(review with { Title = "Newer decision" });
        Assert.Throws<InventoryPolicyException>(() => service.Execute(stale.Id)); Assert.Equal(bytes, File.ReadAllBytes(original));
        var move = service.Preview(photo, ArchiveOperationKind.Relocate, backup, rule: new("", "relocated.jpg"));
        f.Store.ApproveOperation(move.Id); var collision = Path.Combine(f.Archive, "relocated.jpg"); File.WriteAllText(collision, "external collision");
        Assert.Throws<InventoryPolicyException>(() => service.Execute(move.Id)); Assert.Equal("external collision", File.ReadAllText(collision)); Assert.Equal(bytes, File.ReadAllBytes(original));
        File.Move(collision, Path.Combine(f.Base, "collision-evidence.txt"));
        var alias = Path.Combine(f.Archive, "linked.jpg");
        Assert.True(CreateHardLink(alias, original, 0));
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup));
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.Relocate, backup, rule: new("", "relocated.jpg")));
        File.Delete(alias); // Synthetic alias only; the original remains present.
        // An alternate NTFS data stream is a file property that the ordinary-file profile excludes.
        File.WriteAllText(original + ":qualification", "fixture stream");
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup));
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.Relocate, backup, rule: new("", "relocated.jpg")));
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.Equal("fixture stream", File.ReadAllText(original + ":qualification"));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, nint security);

    [Fact]
    public async Task Original_packet_stage_capacity_failure_keeps_the_verified_backup_and_original()
    {
        using var f = new Fixture(); var bytes = MetadataFixtures.PaddedJpeg();
        var (photo, original, backup, _) = await Seed(f, jpeg: bytes);
        f.Store.SaveReviewedDescription(new(photo, 1, 0, "Capacity fixture", null, [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock, path => path == f.Archive ? 0 : long.MaxValue);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup); f.Store.ApproveOperation(plan.Id);
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(backup, plan.Id.ToString("N"), "fixture.jpg")));
        Assert.True(f.Store.OperationSteps(plan.Id)[0].Complete);
        Assert.False(f.Store.OperationSteps(plan.Id).Single(s => s.Role == "write-intent").Complete);
        var recovered = new ArchiveOperationService(f.Store, f.Clock); recovered.Execute(plan.Id);
        Assert.Equal(plan.EmbeddedJpeg!.OutputDigest, Digest(original));
    }

    [ExifToolFact]
    public async Task Original_extended_packet_reindexes_real_metadata_and_retains_pixels_and_identity()
    {
        using var f = new Fixture(); var bytes = MetadataFixtures.PaddedJpeg(true);
        var (photo, original, backup, _) = await Seed(f, jpeg: bytes);
        var files = new WindowsArchiveFileSystem();
        using var provider = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var metadata = new MetadataWorker(f.Store, f.Store, files, new WindowsMetadataFiles(files), provider, f.Clock);
        var binary = new PhotoArchive.Application.BinaryIdentity.BinaryWorker(f.Store, f.Store, files, new PhotoArchive.Infrastructure.BinaryIdentity.WindowsBinaryFiles(files));
        var worker = new ScanWorker(f.Store, files, f.Clock, metadata: metadata, binary: binary);
        var source = f.Store.Sources()[0];
        f.Store.EnqueueMetadata(source.Id, true); f.Store.EnqueueBinary(source.Id, true); while (await worker.RunNextAsync()) { }
        var before = await provider.ReadAsync(original, default); Assert.False(before.Failed);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Original reviewed title", null, [], "human", f.Clock.GetUtcNow(), Creators: ["Synthetic author"], Credit: "Synthetic credit"));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup);
        f.Store.ApproveOperation(plan.Id); service.Execute(plan.Id);
        Assert.Equal(MetadataStatus.Stale, f.Store.ReadMetadata(photo)!.Status);
        while (await worker.RunNextAsync()) { }
        var after = await provider.ReadAsync(original, default); Assert.False(after.Failed);
        Assert.Contains(f.Store.ReadMetadata(photo)!.Assertions, a => a.Field == "title" && a.Value.GetString() == review.Title);
        Assert.Contains(f.Store.ReadMetadata(photo)!.Assertions, a => a.Field == "attribution" && a.Value.GetString() == review.Credit);
        foreach (var tag in before.Tags.Where(t => t.Tag is "RegionInfo" or "LocationCreated" or "Orientation" or "ImageWidth" or "ImageHeight"))
            Assert.Contains(after.Tags, candidate => candidate.Tag == tag.Tag && candidate.Group == tag.Group && candidate.Raw.GetRawText() == tag.Raw.GetRawText());
        var decoder = new PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder(f.Store.VisualPolicy);
        using (var oldStream = new MemoryStream(bytes)) using (var newStream = File.OpenRead(original))
        {
            var oldPixels = decoder.Decode(oldStream, default); var newPixels = decoder.Decode(newStream, default);
            Assert.Equal(oldPixels.Orientation, newPixels.Orientation); Assert.Equal(oldPixels.Rgba, newPixels.Rgba);
        }
        Assert.Equal(photo, Assert.Single(f.Store.SearchPhotos(new()).Items).Id);
        Assert.Equal(1, f.Store.OperationTarget(photo).Target.Revision);
        Assert.Equal(PhotoArchive.Application.BinaryIdentity.BinaryStatus.Verified, Assert.Single(f.Store.GetInventory(new()).Items).FingerprintStatus);
        service.RestoreOriginal(plan.Id); while (await worker.RunNextAsync()) { }
        Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.Equal(review.Version, f.Store.ReadReviewedDescription(photo)!.Version);
        Assert.DoesNotContain(f.Store.ReadMetadata(photo)!.Assertions, a => a.Field == "title" && a.Value.GetString() == review.Title);
        var stamp = File.GetLastWriteTimeUtc(original);
        var foreign = (byte[])bytes.Clone(); foreign[^1] ^= 1;
        File.WriteAllBytes(original, foreign); File.SetLastWriteTimeUtc(original, stamp);
        f.Store.EnqueueBinary(source.Id, true); while (await worker.RunNextAsync()) { }
        Assert.Equal(2, f.Store.OperationTarget(photo).Target.Revision);
    }

    [Theory]
    [InlineData("renamed.jpg", "sub")]
    [InlineData("FIXTURE.JPG", "")]
    public async Task Relocation_recovers_companions_and_preserves_catalogue_occurrence(string name, string folder)
    {
        using var f = new Fixture(); var (photo, original, backup, _) = await Seed(f, companion: true);
        if (folder.Length > 0) Directory.CreateDirectory(Path.Combine(f.Archive, folder));
        var originalBytes = File.ReadAllBytes(original); var companionBytes = File.ReadAllBytes(original + ".xmp");
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Keep private review", null, [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.Relocate, backup, rule: new(folder, name));
        f.Store.ApproveOperation(plan.Id);
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, index) =>
        {
            if (boundary == ArchiveOperationBoundary.FileRenamed && index == 2) throw new IOException("interrupted relocation");
        }));
        Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(plan.Id).State);
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock);
        var recovery = new ArchiveOperationService(reopened, f.Clock);
        recovery.Execute(plan.Id); recovery.Execute(plan.Id);
        var moved = Path.Combine(f.Archive, folder, name);
        Assert.Equal(originalBytes, File.ReadAllBytes(moved)); Assert.Equal(companionBytes, File.ReadAllBytes(moved + ".xmp"));
        Assert.Equal(ArchivePaths.Append(folder, name), reopened.OperationTarget(photo).Target.RelativePath);
        Assert.Equal(review.Version, reopened.ReadReviewedDescription(photo)!.Version);
        var files = new WindowsArchiveFileSystem(); reopened.Enqueue(plan.Source);
        var worker = new ScanWorker(reopened, files, f.Clock, metadata: new MetadataWorker(reopened, reopened, files, new WindowsMetadataFiles(files), new MetadataTests.ProviderDouble(), f.Clock));
        while (await worker.RunNextAsync()) { }
        Assert.Equal(photo, Assert.Single(reopened.GetInventory(new()).Items).Id);
        Assert.Equal(1, reopened.OperationTarget(photo).Target.Revision);
        recovery.RestoreOriginal(plan.Id); recovery.RestoreOriginal(plan.Id);
        Assert.Equal(originalBytes, File.ReadAllBytes(original)); Assert.Equal(companionBytes, File.ReadAllBytes(original + ".xmp"));
        Assert.Equal("fixture.jpg", reopened.OperationTarget(photo).Target.RelativePath);
        Assert.Equal(review.Version, reopened.ReadReviewedDescription(photo)!.Version);
        Assert.Equal(ArchiveOperationState.RolledBack, reopened.ReadOperation(plan.Id).State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Same_volume_cross_source_relocation_fences_both_archives_and_recovers_companions(bool restoreInterrupted)
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f, companion: true);
        var files = new WindowsArchiveFileSystem(); var originalSource = f.Store.Sources().Single();
        var other = f.Service(files).Register(destination, "Second registered archive");
        var service = new ArchiveOperationService(f.Store, f.Clock);
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.Relocate, backup, destination));
        f.Store.Enqueue(other.Id); while (await f.Worker(files).RunNextAsync()) { }
        var bytes = File.ReadAllBytes(original); var companion = File.ReadAllBytes(original + ".xmp");
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Preserved review", null, [], "human", f.Clock.GetUtcNow()));
        var plan = service.Preview(photo, ArchiveOperationKind.Relocate, backup, destination);
        Assert.Equal(other.Id, plan.Relocation!.DestinationSource); f.Store.ApproveOperation(plan.Id);
        var moved = Path.Combine(destination, "fixture.jpg");
        File.WriteAllText(moved, "external collision");
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.Equal("external collision", File.ReadAllText(moved));
        File.Move(moved, Path.Combine(f.Base, "collision-evidence.txt"));
        Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, index) =>
        {
            if (boundary == ArchiveOperationBoundary.FileRenamed && index == 2) throw new IOException("interrupted between image and companion relocation");
        }));
        Assert.Equal(bytes, File.ReadAllBytes(moved)); Assert.Equal(companion, File.ReadAllBytes(original + ".xmp"));
        using (var handle = WindowsDirectoryHandles.OpenRead(moved))
        {
            var info = WindowsDirectoryHandles.Information(handle);
            Assert.Equal(plan.Files[0].Source.Identity, WindowsDirectoryHandles.Identity(handle, info));
            Assert.Equal(plan.Files[0].Source.CreatedTicks, DateTime.FromFileTimeUtc(info.Created).Ticks);
            Assert.Equal(plan.Files[0].Source.ModifiedTicks, DateTime.FromFileTimeUtc(info.Modified).Ticks);
            Assert.Equal(plan.Files[0].Source.Attributes, (FileAttributes)info.Attributes);
        }
        f.Store.Enqueue(originalSource.Id); f.Store.Enqueue(other.Id);
        Assert.Null(f.Store.Claim(TimeSpan.FromMinutes(1)));
        Assert.Throws<InventoryPolicyException>(() => f.Store.Rebind(other, other.Evidence, other.BoundPath));
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock);
        var recovery = new ArchiveOperationService(reopened, f.Clock);
        if (!restoreInterrupted)
        {
            recovery.Execute(plan.Id); recovery.Execute(plan.Id);
            Assert.Equal(other.Id, reopened.OperationTarget(photo).Source.Id);
            Assert.Equal(bytes, File.ReadAllBytes(moved)); Assert.Equal(companion, File.ReadAllBytes(moved + ".xmp"));
            var worker = new ScanWorker(reopened, files, f.Clock, metadata: new MetadataWorker(reopened, reopened, files, new WindowsMetadataFiles(files), new MetadataTests.ProviderDouble(), f.Clock));
            while (await worker.RunNextAsync()) { }
            Assert.Equal(photo, Assert.Single(reopened.GetInventory(new()).Items).Id);
        }
        recovery.RestoreOriginal(plan.Id); recovery.RestoreOriginal(plan.Id);
        Assert.Equal(originalSource.Id, reopened.OperationTarget(photo).Source.Id);
        Assert.Equal(1, reopened.OperationTarget(photo).Target.Revision);
        Assert.Equal(review.Version, reopened.ReadReviewedDescription(photo)!.Version);
        Assert.Equal(bytes, File.ReadAllBytes(original)); Assert.Equal(companion, File.ReadAllBytes(original + ".xmp"));
        Assert.False(File.Exists(moved)); Assert.False(File.Exists(moved + ".xmp"));
    }

    [Fact]
    public async Task Cross_archive_relocation_refuses_different_current_binding_generations()
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f);
        var files = new WindowsArchiveFileSystem(); var other = f.Service(files).Register(destination, "Destination");
        var replacement = Path.Combine(f.Base, "replacement-root"); Directory.CreateDirectory(replacement);
        f.Store.Rebind(other, files.Probe(replacement).Evidence!, replacement);
        f.Store.Enqueue(other.Id); while (await f.Worker(files).RunNextAsync()) { }
        Assert.Throws<InventoryPolicyException>(() => new ArchiveOperationService(f.Store, f.Clock).Preview(photo, ArchiveOperationKind.Relocate, backup, replacement));
        Assert.True(File.Exists(original)); Assert.Empty(Directory.EnumerateFiles(replacement));
    }

    [Fact]
    public void Atomic_path_replacement_requires_releasing_the_protective_rename_fence()
    {
        using var f = new Fixture(); var original = Path.Combine(f.Archive, "atomic.jpg");
        var stage = Path.Combine(f.Archive, "replacement.stage"); var retained = Path.Combine(f.Archive, "retained.jpg");
        File.WriteAllBytes(original, MetadataFixtures.PlainJpeg); File.WriteAllBytes(stage, MetadataFixtures.RichJpeg());
        using (var pin = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Record.Exception(() => File.Replace(stage, original, retained));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Equal(MetadataFixtures.PlainJpeg, File.ReadAllBytes(original));
            Assert.Equal(MetadataFixtures.RichJpeg(), File.ReadAllBytes(stage));
        }
        using (var deleteShared = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            // The source handle still refers to the old file, while an external operation can substitute the pathname.
            var displaced = Path.Combine(f.Archive, "displaced.jpg"); File.Move(original, displaced);
            File.WriteAllText(original, "external replacement");
            using var observed = new MemoryStream(); deleteShared.CopyTo(observed);
            Assert.Equal(MetadataFixtures.PlainJpeg, observed.ToArray());
            Assert.Equal("external replacement", File.ReadAllText(original));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Embedded_copy_is_journalled_and_preserves_all_bytes_outside_the_standard_packet(bool extended)
    {
        using var f = new Fixture();
        var originalBytes = MetadataFixtures.PaddedJpeg(extended);
        var (photo, original, backup, destination) = await Seed(f, jpeg: originalBytes);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Reviewed embedded title", "Updated caption", ["new keyword"], "human review", f.Clock.GetUtcNow(), Rights: "Reviewed rights", Headline: "Reviewed headline"));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, destination);
        Assert.NotNull(plan.EmbeddedJpeg); Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        f.Store.ApproveOperation(plan.Id);
        var canceled = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => service.Execute(plan.Id, canceled.Token, n => { if (n == 1) canceled.Cancel(); }));
        Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(plan.Id).State);
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        var output = Path.Combine(destination, "fixture.jpg");
        Assert.False(File.Exists(output));
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock);
        var recovery = new ArchiveOperationService(reopened, f.Clock);
        Assert.Throws<IOException>(() => recovery.Execute(plan.Id, checkpoint: (boundary, index) =>
        {
            if (boundary == ArchiveOperationBoundary.FileRenamed && index == 1) throw new IOException("simulated interruption after embedded copy publication");
        }));
        Assert.Equal(ArchiveOperationState.Attention, reopened.ReadOperation(plan.Id).State);
        Assert.Equal(plan.EmbeddedJpeg!.OutputDigest, Digest(output));
        Assert.False(reopened.OperationSteps(plan.Id)[1].Complete);
        recovery.Execute(plan.Id); recovery.Execute(plan.Id);
        Assert.Equal(ArchiveOperationState.Complete, reopened.ReadOperation(plan.Id).State);
        Assert.All(reopened.OperationSteps(plan.Id), s => Assert.True(s.Complete));
        var bytes = File.ReadAllBytes(output);
        Assert.Equal(originalBytes.Length, bytes.Length);
        Assert.Equal(plan.EmbeddedJpeg!.OutputDigest, Digest(output));
        var prefix = "http://ns.adobe.com/xap/1.0/\0"u8;
        var offset = originalBytes.AsSpan().IndexOf(prefix);
        var packetStart = offset + prefix.Length;
        var packetEnd = offset + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(originalBytes.AsSpan(offset - 2, 2)) - 2;
        Assert.Equal(originalBytes[..packetStart], bytes[..packetStart]);
        Assert.Equal(originalBytes[packetEnd..], bytes[packetEnd..]);
        var before = XDocument.Parse(System.Text.Encoding.UTF8.GetString(originalBytes[packetStart..packetEnd]));
        var after = XDocument.Parse(System.Text.Encoding.UTF8.GetString(bytes[packetStart..packetEnd]));
        foreach (var name in new[] { "Regions", "LocationCreated", "Unfamiliar", "HasExtendedXMP" })
            Assert.True(XNode.DeepEquals(before.Descendants().SingleOrDefault(e => e.Name.LocalName == name), after.Descendants().SingleOrDefault(e => e.Name.LocalName == name)));
        Assert.Contains(after.Descendants(), e => e.Name.LocalName == "li" && e.Value == "Château de test");
        Assert.Contains(after.Descendants(), e => e.Name.LocalName == "li" && e.Value == review.Title);
        Assert.Contains(after.Descendants(), e => e.Name.LocalName == "Headline" && e.Value == review.Headline);
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.Equal(originalBytes, File.ReadAllBytes(Path.Combine(backup, plan.Id.ToString("N"), "fixture.jpg")));
        Assert.DoesNotContain(reopened.Jobs(), j => j.State == JobState.Queued);
    }

    [Fact]
    public async Task Embedded_copy_rejects_changed_review_and_existing_companion()
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f, jpeg: MetadataFixtures.PaddedJpeg());
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Title", null, [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, destination);
        f.Store.ApproveOperation(plan.Id); f.Store.SaveReviewedDescription(review with { Title = "Later decision" });
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        Assert.Empty(Directory.EnumerateFiles(destination));
        File.WriteAllText(original + ".xmp", MetadataFixtures.Xmp);
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, destination));
    }

    [Fact]
    public void Embedded_profile_refuses_corrupt_missing_conflicting_and_unpadded_packets()
    {
        var review = new ReviewedDescription(Guid.NewGuid(), 1, 1, "Reviewed title", new string('a', 2000), [], "human", DateTimeOffset.UtcNow);
        foreach (var bytes in new[] { MetadataFixtures.PaddedJpeg(true, corruptExtension: true), MetadataFixtures.PaddedJpeg(true, conflict: true),
            MetadataFixtures.PaddedJpeg(true, missingChunk: true), MetadataFixtures.RichJpeg(), MetadataFixtures.PlainJpeg,
            MetadataFixtures.PaddedJpeg()[..^1], [.. MetadataFixtures.PaddedJpeg(), (byte)0] })
            Assert.Throws<InventoryPolicyException>(() => JpegEmbeddedXmp.Preview(bytes, review, [], [], [], default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Embedded_copy_grows_a_qualified_unpadded_packet_with_exact_jpeg_segments(bool extended)
    {
        using var f = new Fixture(); var bytes = MetadataFixtures.PaddedJpeg(extended, padding: 0, ordinaryOnly: true);
        var (photo, original, backup, destination) = await Seed(f, jpeg: bytes);
        var reviewed = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Longer title", new string('q', 7000), [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup));
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, destination);
        Assert.True(plan.EmbeddedJpeg!.Resized); Assert.True(plan.EmbeddedJpeg.OutputSize > bytes.Length);
        f.Store.ApproveOperation(plan.Id);
        var limited = new ArchiveOperationService(f.Store, f.Clock, path => path == destination ? bytes.Length : long.MaxValue);
        Assert.Throws<InventoryPolicyException>(() => limited.Execute(plan.Id));
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.False(File.Exists(Path.Combine(destination, "fixture.jpg")));
        service.Execute(plan.Id); service.Execute(plan.Id);
        var output = File.ReadAllBytes(Path.Combine(destination, "fixture.jpg"));
        Assert.Equal(plan.EmbeddedJpeg.OutputSize, output.LongLength);
        var prefix = "http://ns.adobe.com/xap/1.0/\0"u8;
        var offset = bytes.AsSpan().IndexOf(prefix);
        var oldEnd = offset + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset - 2, 2)) - 2;
        var newEnd = offset + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(output.AsSpan(offset - 2, 2)) - 2;
        Assert.Equal(bytes[..(offset - 2)], output[..(offset - 2)]);
        Assert.Equal(bytes[oldEnd..], output[newEnd..]);
        var before = XDocument.Parse(System.Text.Encoding.UTF8.GetString(bytes[(offset + prefix.Length)..oldEnd]));
        var after = XDocument.Parse(System.Text.Encoding.UTF8.GetString(output[(offset + prefix.Length)..newEnd]));
        foreach (var name in new[] { "Regions", "LocationCreated", "Unfamiliar", "HasExtendedXMP" })
            Assert.True(XNode.DeepEquals(before.Descendants().SingleOrDefault(e => e.Name.LocalName == name), after.Descendants().SingleOrDefault(e => e.Name.LocalName == name)));
        Assert.Contains(after.Descendants(), e => e.Name.LocalName == "li" && e.Value == reviewed.Description);
        var decoder = new PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder(f.Store.VisualPolicy);
        using var oldStream = new MemoryStream(bytes); using var newStream = new MemoryStream(output);
        Assert.Equal(decoder.Decode(oldStream, default).Rgba, decoder.Decode(newStream, default).Rgba);
        Assert.Equal(bytes, File.ReadAllBytes(original));
        Assert.Throws<InventoryPolicyException>(() => JpegEmbeddedXmp.Preview(MetadataFixtures.RichJpeg(), reviewed, [], [], [], default, allowResize: true));
    }

    [ExifToolFact]
    public async Task Resized_embedded_copy_roundtrips_real_provider_and_preserves_extended_graph()
    {
        using var f = new Fixture(); var bytes = MetadataFixtures.PaddedJpeg(true, padding: 0, ordinaryOnly: true);
        var (photo, original, backup, destination) = await Seed(f, jpeg: bytes);
        var files = new WindowsArchiveFileSystem(); using var provider = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var worker = new ScanWorker(f.Store, files, f.Clock, metadata: new MetadataWorker(f.Store, f.Store, files, new WindowsMetadataFiles(files), provider, f.Clock));
        f.Store.EnqueueMetadata(f.Store.Sources()[0].Id, true); while (await worker.RunNextAsync()) { }
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Expanded packet", new string('q', 7000), [], "human", f.Clock.GetUtcNow()));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, destination); f.Store.ApproveOperation(plan.Id); service.Execute(plan.Id);
        var result = Path.Combine(destination, "fixture.jpg");
        var before = await provider.ReadAsync(original, default); var after = await provider.ReadAsync(result, default);
        Assert.False(before.Failed); Assert.False(after.Failed);
        Assert.Contains(after.Tags, t => t.Tag.Equals("Title", StringComparison.OrdinalIgnoreCase) && t.Raw.ToString() == review.Title);
        Assert.Contains(after.Tags, t => t.Tag.Equals("Description", StringComparison.OrdinalIgnoreCase) && t.Raw.ToString() == review.Description);
        foreach (var tag in before.Tags.Where(t => t.Tag is "RegionInfo" or "LocationCreated" or "Large" or "ImageWidth" or "ImageHeight"))
            Assert.Contains(after.Tags, candidate => candidate.Tag == tag.Tag && candidate.Group == tag.Group && candidate.Raw.GetRawText() == tag.Raw.GetRawText());
        Assert.Equal(bytes, File.ReadAllBytes(original));
    }
    [Fact]
    public async Task Explicit_sidecar_publication_verifies_backup_original_and_round_trip_and_refuses_existing_companion()
    {
        using var f = new Fixture(); var (photo, original, backup, _) = await Seed(f); var hash = Digest(original);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Reviewed fixture", "Owner-confirmed & preserved <text>", ["fixture", "local"], "manual review", f.Clock.GetUtcNow(), Rights: "Fixture reviewed rights", Headline: "Fixture headline"));
        Assert.Throws<InventoryPolicyException>(() => f.Store.SaveReviewedDescription(review with { Version = 0 }));
        Assert.Equal(review.Rights, f.Store.ReadReviewedDescription(photo)!.Rights);
        Assert.Equal(review.Headline, f.Store.ReadReviewedDescription(photo)!.Headline);
        Assert.Single(f.Store.SearchPhotos(new(Text: "Fixture headline")).Items);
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
        Assert.Contains(result.Tags, t => t.Tag.Equals("rights", StringComparison.OrdinalIgnoreCase) && t.Raw.GetString() == review.Rights);
        Assert.Contains(result.Tags, t => t.Tag.Equals("headline", StringComparison.OrdinalIgnoreCase) && t.Raw.GetString() == review.Headline);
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
        Assert.False(service.HasVerifiedBackups(plan.Id));
        File.Move(backupFile, backupFile + ".missing");
        Assert.False(service.HasVerifiedBackups(plan.Id));
        File.Move(backupFile + ".missing", backupFile);
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id)); Assert.False(File.Exists(Path.Combine(destination, "fixture.jpg")));
        var second = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination); f.Store.ApproveOperation(second.Id);
        File.Move(original + ".xmp", Path.Combine(f.Base, "missing-companion.xmp"));
        Assert.Throws<InventoryPolicyException>(() => service.Execute(second.Id)); Assert.False(File.Exists(Path.Combine(destination, "fixture.jpg")));
        File.AppendAllText(original, "changed"); Assert.Throws<InventoryPolicyException>(() => service.Execute(second.Id));
        Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(second.Id).State);
    }

    [ExifToolFact]
    public async Task Detected_png_tiff_webp_and_dng_sidecar_publication_preserves_original_and_merges_companion()
    {
        using var f = new Fixture();
        var png = Path.Combine(f.Archive, "fixture.png");
        var tiff = Path.Combine(f.Archive, "fixture.tif");
        File.WriteAllBytes(png, MetadataFixtures.Png());
        File.WriteAllBytes(tiff, MetadataFixtures.Tiff());
        File.WriteAllBytes(Path.Combine(f.Archive, "fixture.webp"), MetadataFixtures.WebP());
        File.WriteAllBytes(Path.Combine(f.Archive, "fixture.dng"), MetadataFixtures.Dng());
        File.WriteAllText(Path.Combine(f.Archive, "fixture.dng.xmp"), MetadataFixtures.Xmp);
        File.WriteAllText(tiff + ".xmp", MetadataFixtures.Xmp);
        File.Copy(png, Path.Combine(f.Archive, "mislabeled.jpg"));
        var backup = Path.Combine(f.Base, "backup"); Directory.CreateDirectory(backup);
        var files = new WindowsArchiveFileSystem(); var source = f.Service(files).Register(f.Archive, "Synthetic format publication");
        f.Store.Enqueue(source.Id); while (await f.Worker(files).RunNextAsync()) { }
        using var provider = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var metadata = new MetadataWorker(f.Store, f.Store, files, new WindowsMetadataFiles(files), provider, f.Clock);
        var worker = new ScanWorker(f.Store, files, f.Clock, metadata: metadata);
        f.Store.EnqueueMetadata(source.Id, true); while (await worker.RunNextAsync()) { }
        var service = new ArchiveOperationService(f.Store, f.Clock);
        foreach (var hit in f.Store.SearchPhotos(new()).Items)
        {
            f.Store.SaveReviewedDescription(new(hit.Id, hit.Revision, 0, "Reviewed fixture", null, [], "human", f.Clock.GetUtcNow()));
            if (hit.Name == "mislabeled.jpg") { Assert.Throws<InventoryPolicyException>(() => service.Preview(hit.Id, ArchiveOperationKind.Sidecar, backup)); continue; }
            var plan = service.Preview(hit.Id, ArchiveOperationKind.Sidecar, backup);
            f.Store.ApproveOperation(plan.Id); service.Execute(plan.Id);
            while (await worker.RunNextAsync()) { }
            Assert.Equal(ArchiveOperationState.Complete, f.Store.ReadOperation(plan.Id).State);
            Assert.Equal(plan.Files[0].Digest, Digest(Path.Combine(f.Archive, hit.Name)));
            Assert.Equal(plan.SidecarDigest, Digest(Path.Combine(f.Archive, plan.SidecarPath!)));
            var reindexed = f.Store.ReadMetadata(hit.Id)!;
            Assert.Contains(reindexed.Assertions, a => a.Field == "title" && a.Value.GetString() == "Reviewed fixture");
            if (hit.Name is "fixture.tif" or "fixture.dng")
            {
                Assert.Equal(plan.Files[1].Digest, Digest(Path.Combine(f.Archive, plan.RetainedSidecarPath!)));
                var old = XDocument.Parse(MetadataFixtures.Xmp);
                var merged = XDocument.Load(Path.Combine(f.Archive, hit.Name + ".xmp"));
                Assert.True(XNode.DeepEquals(old.Descendants().Single(e => e.Name.LocalName == "Regions"), merged.Descendants().Single(e => e.Name.LocalName == "Regions")));
            }
        }
    }
    [ExifToolFact]
    public async Task Embedded_extended_copy_is_readable_by_the_real_provider_and_reindexes_as_new_occurrence()
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f, jpeg: MetadataFixtures.PaddedJpeg(true));
        var files = new WindowsArchiveFileSystem();
        using var provider = new ExifToolProvider(Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL"));
        var metadata = new MetadataWorker(f.Store, f.Store, files, new WindowsMetadataFiles(files), provider, f.Clock);
        var worker = new ScanWorker(f.Store, files, f.Clock, metadata: metadata);
        f.Store.EnqueueMetadata(f.Store.Sources()[0].Id, true); while (await worker.RunNextAsync()) { }
        var before = await provider.ReadAsync(original, default); Assert.False(before.Failed);
        var hash = Digest(original);
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Embedded reviewed title", null, [], "human", f.Clock.GetUtcNow(),
            Creators: ["Synthetic Author One", "Synthetic Author Two"], Credit: "Synthetic archive credit"));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, destination);
        f.Store.ApproveOperation(plan.Id); service.Execute(plan.Id);
        var output = Path.Combine(destination, "fixture.jpg");
        var after = await provider.ReadAsync(output, default);
        Assert.False(after.Failed);
        Assert.Contains(after.Tags, t => t.Tag.Equals("Title", StringComparison.OrdinalIgnoreCase) && t.Raw.ToString() == review.Title);
        Assert.Contains(after.Tags, t => t.Tag.Equals("Credit", StringComparison.OrdinalIgnoreCase) && t.Raw.ToString() == review.Credit);
        foreach (var tag in before.Tags.Where(t => t.Tag is "RegionInfo" or "LocationCreated" or "Orientation" or "ImageWidth" or "ImageHeight"))
            Assert.Contains(after.Tags, candidate => candidate.Tag == tag.Tag && candidate.Group == tag.Group && candidate.Raw.GetRawText() == tag.Raw.GetRawText());
        var decoder = new PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder(f.Store.VisualPolicy);
        using var oldStream = File.OpenRead(original); using var newStream = File.OpenRead(output);
        var oldPixels = decoder.Decode(oldStream, default); var newPixels = decoder.Decode(newStream, default);
        Assert.Equal(oldPixels.Orientation, newPixels.Orientation); Assert.Equal(oldPixels.Rgba, newPixels.Rgba);
        var copiedSource = f.Service(files).Register(destination, "Synthetic reviewed copy");
        f.Store.Enqueue(copiedSource.Id); while (await worker.RunNextAsync()) { }
        f.Store.EnqueueMetadata(copiedSource.Id, true); while (await worker.RunNextAsync()) { }
        var copied = Assert.Single(f.Store.SearchPhotos(new(Source: copiedSource.Id)).Items);
        Assert.Contains(f.Store.ReadMetadata(copied.Id)!.Assertions, a => a.Field == "title" && a.Value.GetString() == review.Title);
        var copiedMetadata = f.Store.ReadMetadata(copied.Id)!;
        Assert.True(copiedMetadata.Assertions.Any(a => a.Field == "attribution" && a.Value.GetString() == review.Credit), string.Join("\n", copiedMetadata.Evidence.Where(e => e.Tag.Tag.Equals("Credit", StringComparison.OrdinalIgnoreCase)).Select(e => $"{e.Tag.Container} {e.Tag.Group}: {e.Tag.Raw}")));
        Assert.Equal(hash, Digest(original));
    }

    [Fact]
    public async Task Field_selection_and_explicit_conflict_replacements_protect_unselected_metadata()
    {
        using var f = new Fixture(); var (photo, original, backup, _) = await Seed(f, true);
        var companion = XDocument.Parse(MetadataFixtures.Xmp);
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#"; XNamespace dc = "http://purl.org/dc/elements/1.1/"; XNamespace ps = "http://ns.adobe.com/photoshop/1.0/";
        var desc = companion.Descendants(rdf + "Description").Single();
        desc.SetAttributeValue(ps + "Headline", "Prior headline");
        desc.Add(new XElement(ps + "Credit", "Prior credit"), new XElement(dc + "creator", new XElement(rdf + "Seq", new XElement(rdf + "li", "Prior creator"))));
        companion.Save(original + ".xmp");
        var files = new WindowsArchiveFileSystem(); var source = f.Store.Sources()[0];
        f.Store.EnqueueMetadata(source.Id, true);
        var metadata = new MetadataWorker(f.Store, f.Store, files, new WindowsMetadataFiles(files), new MetadataTests.ProviderDouble(), f.Clock);
        var worker = new ScanWorker(f.Store, files, f.Clock, metadata: metadata); while (await worker.RunNextAsync()) { }
        var review = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Do not publish this title", null, [], "human", f.Clock.GetUtcNow(),
            Headline: "New headline", Creators: ["New creator", "Additional creator"], Credit: "New credit"));
        Assert.Single(f.Store.SearchPhotos(new(Text: "Additional creator")).Items);
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var fields = PortableFields.Headline | PortableFields.Creators | PortableFields.Credit;
        Assert.Throws<InventoryPolicyException>(() => service.Preview(photo, ArchiveOperationKind.Sidecar, backup, fields: fields));
        var plan = service.Preview(photo, ArchiveOperationKind.Sidecar, backup, fields: fields, replaceFields: fields);
        Assert.Equal(fields, plan.Fields); Assert.Equal(fields, plan.ReplaceFields);
        Assert.Contains(service.Revalidate(f.Store.ReadOperation(plan.Id)).Tags, t => t.Tag == "Credit" && t.Raw.GetString() == "Prior credit");
        f.Store.ApproveOperation(plan.Id); service.Execute(plan.Id);
        var merged = XDocument.Load(original + ".xmp"); var final = merged.Descendants(rdf + "Description").Single();
        Assert.Equal(review.Headline, final.Attribute(ps + "Headline")!.Value);
        Assert.Equal(review.Credit, final.Element(ps + "Credit")!.Value);
        Assert.Equal(review.Creators, final.Element(dc + "creator")!.Descendants(rdf + "li").Select(e => e.Value));
        Assert.True(XNode.DeepEquals(desc.Element(dc + "title"), final.Element(dc + "title")));
        Assert.True(XNode.DeepEquals(desc.Element(dc + "description"), final.Element(dc + "description")));
    }

    [Fact]
    public async Task Shared_attribution_fills_unset_fields_preserving_existing_reviews_and_rolls_back_conflicts()
    {
        using var f = new Fixture(); var (photo, original, _, _) = await Seed(f);
        File.Copy(original, Path.Combine(f.Archive, "second.jpg"));
        var source = f.Store.Sources()[0]; var files = new WindowsArchiveFileSystem();
        f.Store.Enqueue(source.Id); while (await f.Worker(files).RunNextAsync()) { }
        var second = Assert.Single(f.Store.SearchPhotos(new(Path: "second.jpg")).Items);
        var first = f.Store.SaveReviewedDescription(new(photo, 1, 0, "Title retained", "Caption retained", ["keyword"], "human", f.Clock.GetUtcNow(), Rights: "Prior rights"));
        var choices = new[] { (second.Id, second.Revision, 0L), (photo, 1L, first.Version) };
        Assert.Throws<InventoryPolicyException>(() => f.Store.ConfirmSharedAttributionReviews(choices, "Different rights", ["New creator"], "New credit"));
        Assert.Null(f.Store.ReadReviewedDescription(second.Id));
        var updated = f.Store.ConfirmSharedAttributionReviews(choices, "Prior rights", ["New creator"], "New credit");
        Assert.Equal(2, updated.Count);
        var preserved = f.Store.ReadReviewedDescription(photo)!;
        Assert.Equal(first.Title, preserved.Title); Assert.Equal(first.Description, preserved.Description); Assert.Equal(first.Keywords, preserved.Keywords);
        Assert.Equal("New credit", preserved.Credit); Assert.Equal("New creator", Assert.Single(preserved.Creators!));
        Assert.Throws<InventoryPolicyException>(() => f.Store.ConfirmSharedAttributionReviews(choices, "Prior rights", ["New creator"], "New credit"));
    }
    [Fact]
    public async Task Bulk_rights_review_is_atomic_and_ten_independent_publications_reindex()
    {
        using var f = new Fixture();
        var (_, original, backup, _) = await Seed(f);
        for (var i = 0; i < 9; i++) File.Copy(original, Path.Combine(f.Archive, $"fixture-{i}.jpg"));
        var files = new WindowsArchiveFileSystem(); var source = f.Store.Sources()[0];
        f.Store.Enqueue(source.Id); while (await f.Worker(files).RunNextAsync()) { }
        f.Store.EnqueueMetadata(source.Id, true);
        var metadata = new MetadataWorker(f.Store, f.Store, files, new WindowsMetadataFiles(files), new MetadataTests.ProviderDouble(), f.Clock);
        var worker = new ScanWorker(f.Store, files, f.Clock, metadata: metadata); while (await worker.RunNextAsync()) { }
        var photos = f.Store.SearchPhotos(new(Size: 100)).Items;
        Assert.Equal(10, photos.Count);
        var choices = photos.Select(p => (p.Id, p.Revision)).ToArray();
        Assert.Throws<InventoryPolicyException>(() => f.Store.ConfirmNewRightsReviews([choices[0], (choices[1].Id, -1)], "Rights"));
        Assert.Null(f.Store.ReadReviewedDescription(choices[0].Id));
        Assert.Equal(10, f.Store.ConfirmNewRightsReviews(choices, "Synthetic reviewed rights").Count);
        Assert.Throws<InventoryPolicyException>(() => f.Store.ConfirmNewRightsReviews(choices, "Changed"));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plans = photos.Select(photo => service.Preview(photo.Id, ArchiveOperationKind.Sidecar, backup)).ToArray();
        foreach (var plan in plans)
        {
            f.Store.ApproveOperation(plan.Id);
            service.Execute(plan.Id);
            while (await worker.RunNextAsync()) { }
            Assert.Equal(ArchiveOperationState.Complete, f.Store.ReadOperation(plan.Id).State);
            Assert.Equal(plan.Files[0].Digest, Digest(Path.Combine(f.Archive, plan.Files[0].Source.Path)));
            Assert.Equal(plan.SidecarDigest, Digest(Path.Combine(f.Archive, plan.SidecarPath!)));
        }
    }

    [Fact]
    public async Task Simulated_capacity_exhaustion_stops_before_new_stage_and_resumes_after_space_returns()
    {
        using var f = new Fixture(); var (photo, original, backup, destination) = await Seed(f, true);
        var service = new ArchiveOperationService(f.Store, f.Clock, path => path.Equals(destination, StringComparison.OrdinalIgnoreCase) ? 0L : long.MaxValue);
        var plan = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination);
        f.Store.ApproveOperation(plan.Id);
        var error = Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        Assert.Contains("Insufficient available space", error.Message);
        Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(plan.Id).State);
        Assert.All(f.Store.OperationSteps(plan.Id).Where(s => s.Role == "backup"), s => Assert.True(s.Complete));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        new ArchiveOperationService(f.Store, f.Clock).Execute(plan.Id);
        Assert.Equal(Digest(original), Digest(Path.Combine(destination, "fixture.jpg")));
        Assert.Equal(Digest(original + ".xmp"), Digest(Path.Combine(destination, "fixture.jpg.xmp")));
    }
    [Fact]
    public async Task Simulated_destination_removal_reconnection_and_partial_copy_recovery()
    {
        using var f = new Fixture();
        var (photo, original, backup, destination) = await Seed(f, true);
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.Copy, backup, destination);
        f.Store.ApproveOperation(plan.Id);
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => service.Execute(plan.Id, cancel.Token, n => { if (n == 3) cancel.Cancel(); }));
        var moved = Path.Combine(f.Base, "disconnected-destination");
        Directory.Move(destination, moved);
        Directory.CreateDirectory(destination);
        Assert.Throws<InventoryPolicyException>(() => service.Execute(plan.Id));
        Assert.Empty(Directory.EnumerateFiles(destination));
        Directory.Move(destination, Path.Combine(f.Base, "replacement-destination"));
        Directory.Move(moved, destination);
        using var reopened = new SqliteCatalogue(f.Catalogue, f.Clock);
        var recovered = new ArchiveOperationService(reopened, f.Clock);
        recovered.Execute(plan.Id); recovered.Execute(plan.Id);
        Assert.Equal(ArchiveOperationState.Complete, reopened.ReadOperation(plan.Id).State);
        Assert.Equal(Digest(original), Digest(Path.Combine(destination, "fixture.jpg")));
        Assert.Equal(Digest(original + ".xmp"), Digest(Path.Combine(destination, "fixture.jpg.xmp")));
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
    public async Task Opt_in_prepare_selection_and_decision_workspace()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("PHOTOARCHIVE_14A_RUN"), "N", out var run)) return;
        using var f = new Fixture(preserve: true, acceptanceRun: run, scenario: "gallery");
        var (photo, _, backup, _) = await Seed(f, jpeg: MetadataFixtures.PaddedJpeg(ordinaryOnly: true));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        foreach (var name in new[] { "morning-walk.jpg", "evening-walk.jpg" })
            service.Preview(photo, ArchiveOperationKind.Relocate, backup, rule: new("", name));
        for (var i = 1; i <= 34; i++)
            File.WriteAllBytes(Path.Combine(f.Archive, $"photo-{i:00}.png"), VisualFixtures.Encode(96, 72,
                (x, y) => new SkiaSharp.SKColor((byte)(x + 4 * i), (byte)(y * 3), 145)));
        File.WriteAllText(Path.Combine(f.Archive, "photo-34.png.xmp"), MetadataFixtures.Xmp);
        f.Store.Enqueue(f.Store.Sources().Single().Id);
        while (await f.Worker(new WindowsArchiveFileSystem()).RunNextAsync()) { }
        Assert.Equal(35, f.Store.SearchPhotos(new()).Items.Count);
        File.WriteAllText(Path.Combine(f.Catalogue, "workspace-settings.json"), System.Text.Json.JsonSerializer.Serialize(new
        { WelcomeCompleted = true, Theme = "Light", DefaultBackup = backup }));
        File.WriteAllText(Path.Combine(f.Base, "baseline.json"), System.Text.Json.JsonSerializer.Serialize(
            Directory.GetFiles(f.Archive).ToDictionary(path => Path.GetFileName(path), Digest)));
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
    public async Task Opt_in_prepare_native_embedded_copy_workspace()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_EMBEDDED_NATIVE") != "1") return;
        using var f = new Fixture(preserve: true);
        var (photo, original, backup, destination) = await Seed(f, jpeg: MetadataFixtures.PaddedJpeg(true));
        f.Store.SaveReviewedDescription(new(photo, 1, 0, "Installed embedded reviewed title", null, [], "human", f.Clock.GetUtcNow(),
            Creators: ["Synthetic installed creator"], Credit: "Synthetic installed credit"));
        var service = new ArchiveOperationService(f.Store, f.Clock);
        var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, destination);
        var output = Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion"); Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "embedded-native-workspace.txt"), f.Catalogue);
        File.WriteAllText(Path.Combine(output, "embedded-native-plan.json"), System.Text.Json.JsonSerializer.Serialize(new
        { plan.Id, Original = original, Hash = Digest(original), Destination = Path.Combine(destination, "fixture.jpg"), plan.EmbeddedJpeg!.OutputDigest }));
    }
    [Fact]
    public async Task Opt_in_prepare_native_original_operation_workspace()
    {
        var mode = Environment.GetEnvironmentVariable("PHOTOARCHIVE_ORIGINAL_NATIVE");
        if (mode is not ("1" or "interrupted")) return;
        using var f = new Fixture(preserve: true);
        var (photo, original, backup, _) = await Seed(f, jpeg: MetadataFixtures.PaddedJpeg(true));
        f.Store.SaveReviewedDescription(new(photo, 1, 0, "Installed original reviewed title", null, [], "human", f.Clock.GetUtcNow(), Credit: "Synthetic original credit"));
        File.WriteAllText(Path.Combine(f.Catalogue, "workspace-settings.json"), System.Text.Json.JsonSerializer.Serialize(new
        { WelcomeCompleted = true, Theme = "Light", DefaultBackup = backup }));
        var output = Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion"); Directory.CreateDirectory(output);
        var hash = Digest(original);
        if (mode == "interrupted")
        {
            var service = new ArchiveOperationService(f.Store, f.Clock);
            var plan = service.Preview(photo, ArchiveOperationKind.EmbeddedJpegReplace, backup);
            f.Store.ApproveOperation(plan.Id);
            Assert.Throws<IOException>(() => service.Execute(plan.Id, checkpoint: (boundary, _) =>
            {
                if (boundary == ArchiveOperationBoundary.OriginalWritten) throw new IOException("Interrupted after writing original, before verification");
            }));
            Assert.Equal(ArchiveOperationState.Attention, f.Store.ReadOperation(plan.Id).State);
            File.WriteAllText(Path.Combine(output, "original-interrupted-native-workspace.json"), System.Text.Json.JsonSerializer.Serialize(new
            { Workspace = f.Catalogue, Photograph = photo, Original = original, Hash = hash, Backup = backup, Operation = plan.Id, plan.EmbeddedJpeg!.OutputDigest }));
        }
        else File.WriteAllText(Path.Combine(output, "original-native-workspace.json"), System.Text.Json.JsonSerializer.Serialize(new
        { Workspace = f.Catalogue, Photograph = photo, Original = original, Hash = hash, Backup = backup, Relocated = Path.Combine(f.Archive, "renamed-native.jpg") }));
    }

    [Fact]
    public async Task Opt_in_prepare_release_candidate_archive_workspace()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_RC_NATIVE") != "1") return;
        using var f = new Fixture(preserve: true);
        var (photo, original, backup, destination) = await Seed(f, jpeg: MetadataFixtures.PaddedJpeg(true, padding: 0, ordinaryOnly: true));
        var files = new WindowsArchiveFileSystem(); var other = f.Service(files).Register(destination, "Second synthetic archive");
        f.Store.Enqueue(other.Id); while (await f.Worker(files).RunNextAsync()) { }
        var copy = Path.Combine(f.Base, "embedded-output"); Directory.CreateDirectory(copy);
        f.Store.SaveReviewedDescription(new(photo, 1, 0, "Release candidate expanded title", new string('r', 7000), [], "human", f.Clock.GetUtcNow()));
        var plan = new ArchiveOperationService(f.Store, f.Clock).Preview(photo, ArchiveOperationKind.EmbeddedJpegCopy, backup, copy);
        Assert.True(plan.EmbeddedJpeg!.Resized);
        File.WriteAllText(Path.Combine(f.Catalogue, "workspace-settings.json"), System.Text.Json.JsonSerializer.Serialize(new { WelcomeCompleted = true, Theme = "Light", DefaultBackup = backup }));
        var output = Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!, "completion"); Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "rc-archive-workspace.json"), System.Text.Json.JsonSerializer.Serialize(new
        { Workspace = f.Catalogue, Photograph = photo, Original = original, OriginalHash = Digest(original), Copy = Path.Combine(copy, "fixture.jpg"), plan.EmbeddedJpeg.OutputDigest,
            Destination = Path.Combine(destination, "rc-relocated.jpg"), DestinationSource = other.Id, OriginalSource = plan.Source }));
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
