using PhotoArchive.Application.Inventory;

namespace PhotoArchive.Application.Faces;

public sealed record NamedPerson(Guid Id, string Name, string[] Aliases, bool Archived = false,
    long Version = 0, Guid? Representative = null)
{
    public override string ToString() => Archived ? Name + " (archived)" : Name;

    public NamedPerson Normalised()
    {
        var name = Name.Trim();
        var aliases = Aliases.Select(a => a.Trim()).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (Id == Guid.Empty || name.Length is < 1 or > 200 || aliases.Length > 30 || aliases.Any(a => a.Length > 200) ||
            name.Any(char.IsControl) || aliases.Any(a => a.Any(char.IsControl)))
            throw new InventoryPolicyException("Enter a valid person name and up to 30 aliases.");
        return this with { Name = name, Aliases = aliases };
    }
}

// Exact detector reference, with optimistic review version. A new inference run never edits a decision.
public sealed record IdentityFace(long Face, Guid Photograph, long Revision, string Detection, string Name,
    string Path, string Source, Guid SourceId, Guid? Person, long DecisionVersion, bool Current, bool Rejected)
{
    public override string ToString() => $"{Source} / {Path}";
}

public sealed record IdentityChoice(long Face, long ExpectedVersion);
public sealed record PersonCover(Guid Photograph, long Face, double Horizontal = 0, double Vertical = 0, double Zoom = 1)
{
    public void Validate()
    {
        if (Photograph == Guid.Empty || Face <= 0 || !double.IsFinite(Horizontal) || !double.IsFinite(Vertical) ||
            !double.IsFinite(Zoom) || Horizontal is < -1 or > 1 || Vertical is < -1 or > 1 || Zoom is < 1 or > 4)
            throw new InventoryPolicyException("Choose a confirmed face and a valid crop.");
    }
}

public sealed record PotentialMatch(IdentityFace Face, long Reference, double Score, long Vector, long ReferenceVector);
public sealed record ReviewCandidate(IdentityFace Face, bool Excluded, string? AssignedName);
public sealed record IdentityDescription(Guid Photograph, long Revision, string? Original, string Text,
    IReadOnlyList<NamedPerson> ConfirmedPeople, long? OriginalRun, DateTimeOffset DerivedAt,
    IReadOnlyList<string>? ConfirmedEvents = null, bool IncludesPeople = true);
