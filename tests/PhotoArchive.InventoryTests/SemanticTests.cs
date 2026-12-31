using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.Discovery;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class SemanticTests
{
    [ClipModelFact]
    public async Task Qualified_clip_generates_compatible_local_vectors()
    {
        using var provider = new PhotoArchive.Infrastructure.AiExperiments.ClipSemanticProvider(
            PhotoArchive.Infrastructure.AiExperiments.ClipSemanticProvider.ConfiguredFolder!);
        var image = VisualFixtures.Read(VisualFixtures.Encode(64, 48, (_, _) => SkiaSharp.SKColors.Orange));
        var prepared = provider.Prepare(image, default);
        var vision = await provider.ImageAsync(prepared, default);
        var text = await provider.TextAsync("an orange rectangle", default);
        Assert.Equal(512, vision.Length);
        Assert.Equal(512, text.Length);
        Assert.InRange(SemanticVectors.Cosine(vision, text), -1, 1);
        Assert.Equal(prepared.Identity, provider.Prepare(image, default).Identity);
    }
    private static readonly EmbeddingSpace Space = new("synthetic", "revision-1", "double", "pixels-v1", 3);

    [Fact]
    public void Vector_validation_rejects_incompatible_or_nonfinite_data()
    {
        var vector = SemanticVectors.Normalise([3, 4, 0], 3);
        Assert.Equal(1, SemanticVectors.Cosine(vector, vector), 6);
        Assert.Equal(vector, SemanticVectors.Decode(SemanticVectors.Encode(vector), 3));
        Assert.Throws<ArgumentException>(() => SemanticVectors.Normalise([0, 0, 0], 3));
        Assert.Throws<ArgumentException>(() => SemanticVectors.Normalise([float.NaN, 1, 0], 3));
        Assert.Throws<ArgumentException>(() => SemanticVectors.Normalise([1, 2], 3));
        Assert.Throws<ArgumentException>(() => SemanticVectors.Decode(new byte[3], 3));
    }

    [Fact]
    public async Task Index_keeps_spaces_separate_filters_scope_and_fences_stale_results()
    {
        using var fixture = new Fixture();
        fixture.Put("inside/first.jpg");
        fixture.Put("outside/second.jpg");
        var files = new PhotoArchive.Infrastructure.Inventory.WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Synthetic vectors");
        fixture.Store.Enqueue(source.Id);
        await fixture.Worker(files).RunNextAsync();
        fixture.Store.EnqueueBinary(source.Id, false);
        var lease = fixture.Store.Claim(ScanWorker.LeaseDuration)!;
        var targets = fixture.Store.NextBinary(lease, 16);
        var first = targets.Single(t => t.RelativePath.StartsWith("inside/", StringComparison.Ordinal));
        var second = targets.Single(t => t.RelativePath.StartsWith("outside/", StringComparison.Ordinal));
        Assert.True(fixture.Store.SaveSemantic(lease, first, Space, new string('a', 64), [1, 0, 0]));
        Assert.True(fixture.Store.SaveSemantic(lease, second, Space, new string('b', 64), [0, 1, 0]));
        var ranked = fixture.Store.SearchPhotos(new(Size: 1), new(Space, [1, 0, 0]));
        Assert.Equal(2, ranked.Total);
        Assert.True(ranked.More);
        Assert.Equal("Stronger visual similarity", Assert.Single(ranked.Items).Match);
        Assert.Equal("Weak visual similarity", Assert.Single(fixture.Store.SearchPhotos(new(Size: 1, Offset: 1),
            new(Space, [1, 0, 0])).Items).Match);
        Assert.NotNull(fixture.Store.ReusableSemantic(Space, new string('a', 64)));
        Assert.Equal(new string('a',64),fixture.Store.CurrentSemanticInput(first.OccurrenceId,Space)!.Value.Identity);
        Assert.Null(fixture.Store.CurrentSemanticInput(first.OccurrenceId,Space with {Preprocessing="changed"}));
        Assert.Null(fixture.Store.ReusableSemantic(Space with { Digest = "other" }, new string('a', 64)));
        Assert.Equal(first.OccurrenceId, fixture.Store.SearchSemantic(Space, [1, 0, 0])[0].Occurrence);
        Assert.Equal(second.OccurrenceId, Assert.Single(fixture.Store.SearchSemantic(Space, [1, 0, 0], folder: "outside")).Occurrence);
        Assert.Empty(fixture.Store.SearchSemantic(Space with { Preprocessing = "pixels-v2" }, [1, 0, 0]));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => fixture.Store.SearchSemantic(Space, [1, 0, 0], cancellation: cancelled.Token));
        fixture.Clock.Advance(ScanWorker.LeaseDuration + TimeSpan.FromSeconds(1));
        Assert.False(fixture.Store.SaveSemantic(lease, first, Space, new string('c', 64), [0, 0, 1]));
        using var connection = fixture.Connect();
        using var change = connection.CreateCommand();
        change.CommandText = "UPDATE occurrences SET revision=revision+1 WHERE relative_path='inside/first.jpg'";
        change.ExecuteNonQuery();
        Assert.Null(fixture.Store.SemanticForOccurrence(first.OccurrenceId, Space));
        Assert.Null(fixture.Store.CurrentSemanticInput(first.OccurrenceId,Space));
        Assert.Equal(second.OccurrenceId, Assert.Single(fixture.Store.SearchSemantic(Space, [1, 0, 0])).Occurrence);
    }
}

internal sealed class ClipModelFactAttribute : FactAttribute
{
    public ClipModelFactAttribute()
    {
        if (PhotoArchive.Infrastructure.AiExperiments.ClipSemanticProvider.ConfiguredFolder is null)
            Skip = "Configure the separately approved local CLIP model for actual inference.";
    }
}
