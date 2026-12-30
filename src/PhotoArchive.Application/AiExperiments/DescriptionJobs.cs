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
    string? ValidatedOutput, bool Suspicious, long Id = 0)
{
    public string RejectionProvenance => $"Human rejection of AI suggestion #{Id}";

    public PhotoDescription? Reviewable(long revision)
    {
        if (Id <= 0 || Revision != revision || !Current || Suspicious || Status is not ("Success" or "Partial")
            || ValidatedOutput is null) return null;
        var value = DescriptionContract.Validate(ValidatedOutput).Description;
        return value is not null && (!string.IsNullOrWhiteSpace(value.Title) ||
            !string.IsNullOrWhiteSpace(value.DetailedDescription ?? value.ShortDescription) ||
            value.Keywords is { Length: > 0 }) ? value : null;
    }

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
