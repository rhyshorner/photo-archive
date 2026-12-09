using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.AiExperiments;

public interface IDescriptionWorker
{
    Task ProcessAsync(ScanLease lease, CancellationToken cancellation);
}

public interface IDescriptionCatalogue
{
    string? ProcessingLabel(long job);
    IReadOnlyList<ScanJob> ProcessingJobs(long job);
    string ProcessingIssues(long job);
    long DescriptionCount(Guid source, DescriptionScope scope);
    long EnqueueDescription(Guid source, DescriptionScope scope);
    DescriptionSuggestion? ReadDescription(Guid occurrence);
}

public sealed record DescriptionScope(string Folder, bool Recursive, bool Force, LocalModel Model,
    GenerationSettings Settings, int Edge = 640);
public sealed record DescriptionSuggestion(long Revision, bool Current, string Status, string Provenance,
    string? ValidatedOutput, bool Suspicious)
{
    public IReadOnlyList<PhotoArchive.Application.Metadata.MetadataAssertion> Assertions
    {
        get
        {
            if (ValidatedOutput is null || Suspicious || !Current)
                return [];
            using var json = System.Text.Json.JsonDocument.Parse(ValidatedOutput);
            return json.RootElement.EnumerateObject()
                .Where(p => p.Name != "schemaVersion" && p.Value.ValueKind != System.Text.Json.JsonValueKind.Null)
                .Select(p => new PhotoArchive.Application.Metadata.MetadataAssertion(
                    p.Name == "shortDescription" ? "caption" : p.Name == "detailedDescription" ? "description" : p.Name,
                    null, null, p.Value.Clone(), [], "suggested")).ToArray();
        }
    }
}
