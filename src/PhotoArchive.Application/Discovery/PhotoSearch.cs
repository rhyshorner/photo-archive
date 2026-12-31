using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Application.Semantics;

namespace PhotoArchive.Application.Discovery;

public enum SearchField { All, ConfirmedPeople, Filename, Folder, Description, Keywords, Ocr, Camera, Observations }
public enum PhotoSort { Catalogue, Name, CaptureDateDescending }
public enum LocationScope { Recorded, Missing, Uncertain, Unprocessed, Suggested, UnsupportedCoordinates, Confirmed }
public enum DescriptionReviewState { Pending, Confirmed, Rejected, Stale, Published }
public sealed record PhotoQuery(string Text = "", string Path = "", string Ocr = "", Guid? Source = null,
    DateOnly? From = null, DateOnly? Through = null, string Camera = "", Guid[]? People = null, Guid? Place = null,
    Guid? Event = null, GeographicBox? Bounds = null, bool ExactDuplicates = false, FileAvailability? Availability = null,
    MetadataStatus? Metadata = null, PhotoSort Sort = PhotoSort.Catalogue, int Offset = 0, int Size = 50,
    DescriptionReviewState? Review = null, Guid? Album = null, LocationScope? Location = null, string? Pack = null, long? AffectedWorkflow = null,
    SearchField Field = SearchField.All);
public sealed record PhotoHit(long Row, Guid Id, Guid SourceId, string Source, string Name, string Path, long Revision,
    FileAvailability Availability, string? CaptureDate, MetadataStatus Metadata, double? Score = null,
    string? ProcessingIssue = null, string? Match = null);
public sealed record PhotoPage(IReadOnlyList<PhotoHit> Items, bool More, long Total = 0);
public sealed record SemanticQuery(EmbeddingSpace Space, float[] Vector, Guid? Exclude = null);
