using System.Text.Json;
using System.Text.Json.Serialization;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Application.Faces;

public enum FacialStatus { Complete, NoFaces, Unsuitable, MissingDetections, Failed, Unsupported, Stale, Pending }
public sealed record FacialProfile(string Model,string Digest,string Runtime,string Alignment,string Preprocessing,int Dimensions,string DetectorDigest,string Representation="L2-float32-le-v1")
{
    [JsonIgnore] public string Key=>JsonSerializer.Serialize(this);
    public void Validate(){if(new[]{Model,Digest,Runtime,Alignment,Preprocessing,DetectorDigest}.Any(s=>string.IsNullOrWhiteSpace(s)||s.Length>1024)||Dimensions is <1 or >4096||Representation!="L2-float32-le-v1")throw new ArgumentException("Unsupported facial embedding profile.");}
}
public sealed record FacialInput(float[] Pixels,string Identity,double AlignmentError,double Coverage);
public sealed record FacialResult(string DetectionId,FacialStatus Status,string InputIdentity,string? Issue,double? AlignmentError=null,double? Coverage=null,[property:JsonIgnore] float[]? Vector=null);
public sealed record FacialRecord(long Run,long DetectionRun,long Revision,bool Current,FacialProfile Profile,FacialStatus Status,IReadOnlyList<FacialResult> Faces,string? Issue,DateTimeOffset ProcessedAt);
public sealed record FacialVector(long Face,Guid Occurrence,string Name,string Folder,string Source,FacialProfile Profile,[property:JsonIgnore] float[] Vector);
public sealed record SimilarFace(long Face,Guid Occurrence,string Name,string Folder,string Source,double Score);
public interface IFacialProvider
{
    FacialProfile Profile {get;}
    FacialInput Prepare(DecodedImage image,DetectedFace face,CancellationToken cancellation);
    Task<float[]> EmbedAsync(FacialInput input,CancellationToken cancellation);
}
public interface IFacialWorker {Task ProcessAsync(ScanLease lease,CancellationToken cancellation);}
public sealed class UnsuitableFaceException(string category) : Exception(category) { public string Category {get;}=category; }
public interface IFacialSimilarityStore
{
    Task<FacialVector> EligibleFaceAsync(long face,CancellationToken cancellation);
    IAsyncEnumerable<FacialVector> FacialCandidatesAsync(FacialProfile profile,CancellationToken cancellation);
}
public sealed class FacialSimilarity(IFacialSimilarityStore store)
{
    public static double Compare(FacialVector first,FacialVector second)
    {
        first.Profile.Validate();second.Profile.Validate();
        if(first.Profile!=second.Profile)throw new ArgumentException("Facial embedding profiles are incompatible.");
        ValidateVector(first.Vector,first.Profile.Dimensions);ValidateVector(second.Vector,second.Profile.Dimensions);
        return SemanticVectors.Cosine(first.Vector,second.Vector);
    }
    public static void ValidateVector(float[] vector,int dimensions)
    {
        if(vector.Length!=dimensions||dimensions is <1 or >4096||vector.Any(v=>!float.IsFinite(v)))throw new ArgumentException("Invalid facial vector.");
        var square=vector.Sum(v=>(double)v*v);if(Math.Abs(square-1)>.001)throw new ArgumentException("Facial vector is not L2 normalised.");
    }
    public static float[] Decode(ReadOnlySpan<byte> bytes,int dimensions)
    {
        if(dimensions is <1 or >4096||bytes.Length!=dimensions*4)throw new ArgumentException("Invalid facial vector bytes.");
        var vector=new float[dimensions];for(var n=0;n<dimensions;n++)vector[n]=System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes[(n*4)..]);ValidateVector(vector,dimensions);return vector;
    }
    public async Task<IReadOnlyList<SimilarFace>> FindAsync(long face,int limit=20,double? threshold=null,CancellationToken cancellation=default)
    {
        if(limit is <1 or >100||threshold is { } t&&(!double.IsFinite(t)||t is <-1 or >1))throw new ArgumentException("Invalid facial similarity bounds.");
        var query=await store.EligibleFaceAsync(face,cancellation).ConfigureAwait(false);ValidateVector(query.Vector,query.Profile.Dimensions);
        var top=new PriorityQueue<SimilarFace,(double Score,long Tie)>();
        await foreach(var candidate in store.FacialCandidatesAsync(query.Profile,cancellation).ConfigureAwait(false))
        {
            cancellation.ThrowIfCancellationRequested();if(candidate.Face==face)continue;var score=Compare(query,candidate);
            if(threshold is { } minimum&&score<minimum)continue;
            top.Enqueue(new(candidate.Face,candidate.Occurrence,candidate.Name,candidate.Folder,candidate.Source,score),(score,-candidate.Face));if(top.Count>limit)top.Dequeue();
        }
        return top.UnorderedItems.Select(i=>i.Element).OrderByDescending(i=>i.Score).ThenBy(i=>i.Face).ToArray();
    }
}
