using System.Diagnostics;
using System.Security.Cryptography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class DiscoveryTests
{
    [Fact]
    public async Task Windows_junctions_do_not_follow_escape_or_cycle()
    {
        // Windows policy can deny recursive cleanup of a junction even when both paths are fixtures.
        using var fixture = new Fixture(preserve: true);
        var outside = Path.Combine(fixture.Base, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "outside.jpg"), "synthetic outside fixture");
        fixture.Put("inside.png");
        var escape = Path.Combine(fixture.Archive, "junction");
        var cycle = Path.Combine(fixture.Archive, "cycle");
        await Junction(escape, outside);
        await Junction(cycle, fixture.Archive);
        var fs = new WindowsArchiveFileSystem();
        var service = fixture.Service(fs);
        Assert.Throws<InventoryPolicyException>(() => service.Register(escape, "Junction"));
        var source = service.Register(fixture.Archive, "Archive");
        var job = service.Enqueue(source.Id);
        await fixture.Worker(fs).RunNextAsync();
        var candidate = Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items);
        Assert.Equal("inside.png", candidate.FileName);
        Assert.Equal(JobState.Completed, fixture.Store.Job(job).State);
        Assert.True(fixture.Store.Job(job).Partial);
        Assert.Equal(2, fixture.Store.Job(job).Skipped);
        Assert.Equal("synthetic outside fixture", File.ReadAllText(Path.Combine(outside, "outside.jpg")));
    }

    private static async Task Junction(string link, string target)
    {
        var command = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        using var process = Process.Start(command)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task Windows_discovery_handles_nested_empty_long_unicode_and_candidate_paths_read_only()
    {
        using var fixture = new Fixture();
        var windows = new WindowsArchiveFileSystem();
        var longFolder = string.Join('/', Enumerable.Repeat(new string('x', 52), 5));
        foreach (var name in new[]
        {
            "album/Árbol.JPG", "second/Árbol.JPG", "album/file.txt", "photo.HEIC", "negative.NEF",
            "dng.DNG", "bitmap.BMP", "animation.GIF", "graphic.PNG", "large.TIFF", "thumb.WEBP",
            "raw.ORF", "raw.RAF", "raw.CR3", "movie.MP4", longFolder + "/long.PNG"
        })
        {
            fixture.Put(name, "fixture bytes for " + name);
        }
        Directory.CreateDirectory(Path.Combine(fixture.Archive, "empty"));
        fixture.Put("hidden.jpeg");
        File.SetAttributes(Path.Combine(fixture.Archive, "hidden.jpeg"), FileAttributes.Hidden | FileAttributes.System);
        Assert.True(Path.Combine(fixture.Archive, longFolder).Length > 260);
        var before = Snapshot(fixture.Archive);
        var service = fixture.Service(windows);
        var source = service.Register(fixture.Archive, "Synthetic archive");
        var id = service.Enqueue(source.Id);
        var events = new List<OperationEvent>();
        var log = new OperationLog(fixture.Catalogue);
        Assert.True(await fixture.Worker(windows, entry => { events.Add(entry); log.Write(entry); }).RunNextAsync());

        var job = fixture.Store.Job(id);
        Assert.Equal(JobState.Completed, job.State);
        Assert.False(job.Partial, job.LastError);
        Assert.Equal(15, job.Candidates);
        Assert.Equal(2, job.Skipped);
        Assert.Equal(9, job.Directories);
        var rows = fixture.Store.GetInventory(new InventoryFilter()).Items;
        Assert.Equal(2, rows.Count(item => item.FileName == "Árbol.JPG"));
        Assert.Contains(rows, item => item.RelativePath == longFolder + "/long.PNG");
        Assert.Contains(rows, item => item.FileName == "hidden.jpeg" && item.Attributes.HasFlag(FileAttributes.System));
        Assert.All(rows, item => Assert.Equal(FileAvailability.Present, item.Availability));
        Assert.Equal(before, Snapshot(fixture.Archive));
        Assert.Empty(fixture.Store.GetInventory(new InventoryFilter(Extension: ".txt")).Items);
        Assert.Equal(2, fixture.Store.GetInventory(new InventoryFilter(source.Id, "árbol", "JPG", FileAvailability.Present)).Items.Count);
        Assert.All(events, entry => Assert.Equal(source.Id, entry.SourceId));
        var diagnostics = File.ReadAllText(Path.Combine(fixture.Catalogue, "operations.jsonl"));
        Assert.DoesNotContain("Árbol", diagnostics, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fixture bytes", diagnostics, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("archive", diagnostics, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Overlapping_roots_workspace_and_unsafe_entries_are_rejected()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        var service = fixture.Service(files);
        var source = service.Register(fixture.Archive, "First");
        Assert.Throws<InventoryPolicyException>(() => service.Register(Path.Combine(fixture.Archive, "nested"), "Child"));
        Assert.Throws<InventoryPolicyException>(() => service.Register(fixture.Base, "Parent"));
        Assert.Throws<InventoryPolicyException>(() => service.Register(fixture.Catalogue, "Catalogue"));
        foreach (var path in new[] { "../outside", "/outside", "folder/../../escape", "C:/outside" })
        {
            Assert.Throws<ArchiveReadException>(() => ArchivePaths.Resolve(fixture.Archive, path));
        }
        files.Entries[""] = [FakeArchive.Directory(".."), FakeArchive.Directory("a/b"),
            new FileSystemEntry(EntryKind.Skipped, "junction", Error: "ReparsePoint"),
            new FileSystemEntry(EntryKind.Skipped, "target.jpg", Error: "ReparsePoint"), FakeArchive.File("safe.JPG")];
        var job = service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        Assert.Equal([""], files.Opened);
        Assert.True(fixture.Store.Job(job).Partial);
        Assert.Equal("safe.JPG", Assert.Single(fixture.Store.GetInventory(new InventoryFilter()).Items).FileName);
    }

    [Fact]
    public async Task Case_policy_preserves_distinct_names_and_reuses_insensitive_case_rename()
    {
        using var fixture = new Fixture();
        var files = new FakeArchive(fixture.Archive);
        files.Entries[""] = [FakeArchive.Directory("exact"), FakeArchive.File("Mixed.JPG")];
        files.Entries["exact"] = [FakeArchive.File("IMAGE.png"), FakeArchive.File("image.png")];
        files.Stamps["exact"] = new DirectoryStamp("case-sensitive", 1, true);
        var service = fixture.Service(files);
        var source = service.Register(fixture.Archive, "Archive");
        service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        var all = fixture.Store.GetInventory(new InventoryFilter()).Items;
        Assert.Equal(3, all.Count);
        var original = all.Single(item => item.FileName == "Mixed.JPG");
        files.Entries[""] = [FakeArchive.Directory("exact"), FakeArchive.File("MIXED.jpg")];
        service.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        var renamed = Assert.Single(fixture.Store.GetInventory(new InventoryFilter(FileName: "mixed")).Items);
        Assert.Equal(original.Id, renamed.Id);
        Assert.Equal("MIXED.jpg", renamed.RelativePath);
        Assert.Equal(original.Revision + 1, renamed.Revision);
    }

    [Theory]
    [InlineData(".JPG", "JPEG")]
    [InlineData(".jpeg", "JPEG")]
    [InlineData(".tif", "TIFF")]
    [InlineData(".heif", "HEIF")]
    [InlineData(".rwl", "RAW")]
    [InlineData(".iiq", "RAW")]
    [InlineData(".jpg.exe", null)]
    [InlineData(".zip", null)]
    public void Candidate_classification_is_extension_based(string extension, string? expected)
    {
        var file = FakeArchive.File("fixture" + extension).File!;
        Assert.Equal(expected, CandidateFormats.Recognize(new WorkDirectory("", ""), file.Name, file)?.Format);
    }

    internal static string[] Snapshot(string path) => Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)
        .Select(entry => Directory.Exists(entry)
            ? Path.GetRelativePath(path, entry) + "/"
            : Path.GetRelativePath(path, entry) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(entry))) +
              ":" + File.GetLastWriteTimeUtc(entry).Ticks + ":" + File.GetAttributes(entry))
        .Order(StringComparer.Ordinal).ToArray();
}
