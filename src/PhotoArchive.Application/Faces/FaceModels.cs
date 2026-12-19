using System.Text.Json;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Application.Faces;

public enum FaceStatus { Complete, NoFaces, Unsupported, Failed, Stale, Pending }
public sealed record FacePoint(double X,double Y);
// Optional five-point order follows YuNet: right eye, left eye, nose, right mouth, left mouth.
// Boxes/points are in the orientation-corrected full photograph; scores are not probabilities.
public sealed record DetectedFace(string Id,double X,double Y,double Width,double Height,double Score,IReadOnlyList<FacePoint> Landmarks);
public sealed record FaceProfile(string Model,string Digest,string Runtime,string Preprocessing,int Edge=640,double Threshold=.7,double Overlap=.3,int MaximumFaces=256)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Key=>JsonSerializer.Serialize(this);
    public void Validate(){if(new[]{Model,Digest,Runtime,Preprocessing}.Any(s=>string.IsNullOrWhiteSpace(s)||s.Length>1024)||Edge!=640||!double.IsFinite(Threshold)||Threshold is <.1 or >1||!double.IsFinite(Overlap)||Overlap is <.01 or >.9||MaximumFaces is <1 or >256)throw new ArgumentException("Unsupported face profile.");}
}
public sealed record FaceInput(float[] Pixels,string Identity,int Width,int Height,int ResizedWidth,int ResizedHeight,int Left,int Top);
public sealed record FaceTransform(int Width,int Height,int ResizedWidth,int ResizedHeight,int Left,int Top);
public sealed record FaceResult(FaceStatus Status,IReadOnlyList<DetectedFace> Faces,string? Issue=null,FaceTransform? Transform=null);
public sealed record FaceRecord(long Run,long Revision,bool Current,FaceProfile Profile,string InputIdentity,FaceResult Result,DateTimeOffset ProcessedAt);
public interface IFaceProvider
{
    FaceProfile Profile {get;}
    FaceInput Prepare(DecodedImage image,CancellationToken cancellation);
    Task<FaceResult> DetectAsync(FaceInput input,CancellationToken cancellation);
}
public interface IFaceWorker {Task ProcessAsync(ScanLease lease,CancellationToken cancellation);}
public sealed record FaceFilter(FaceStatus? Status=null,bool? Present=null);
public sealed record FaceDisplayRect(double X,double Y,double Width,double Height);
public static class FaceGeometry
{
    public static FaceDisplayRect Fit(double width,double height,double viewportWidth,double viewportHeight)
    {
        if(!double.IsFinite(width)||!double.IsFinite(height)||!double.IsFinite(viewportWidth)||!double.IsFinite(viewportHeight)||width<=0||height<=0||viewportWidth<=0||viewportHeight<=0)throw new ArgumentException("Invalid face viewport.");
        var scale=Math.Min(viewportWidth/width,viewportHeight/height);return new((viewportWidth-width*scale)/2,(viewportHeight-height*scale)/2,width*scale,height*scale);
    }
    public static FaceDisplayRect Box(DetectedFace face,FaceDisplayRect image)=>new(image.X+face.X*image.Width,image.Y+face.Y*image.Height,face.Width*image.Width,face.Height*image.Height);
}
public static class FaceValidation
{
    public static void Validate(FaceResult result,int maximum=256)
    {
        if(result.Transform is { } t&&(t.Width<=0||t.Height<=0||t.ResizedWidth is <1 or >640||t.ResizedHeight is <1 or >640||t.Left<0||t.Top<0||t.Left+t.ResizedWidth>640||t.Top+t.ResizedHeight>640))throw new ArgumentException("Invalid face preprocessing transform.");
        if(result.Status is not (FaceStatus.Complete or FaceStatus.NoFaces or FaceStatus.Unsupported or FaceStatus.Failed)||result.Faces.Count>maximum||
            result.Status==FaceStatus.Complete&&result.Faces.Count==0||result.Status!=FaceStatus.Complete&&result.Faces.Count!=0||result.Faces.Select(f=>f.Id).Distinct(StringComparer.Ordinal).Count()!=result.Faces.Count)
            throw new ArgumentException("Inconsistent face result.");
        foreach(var face in result.Faces)
        {
            if(face.Id.Length is <1 or >64||!double.IsFinite(face.X)||!double.IsFinite(face.Y)||!double.IsFinite(face.Width)||!double.IsFinite(face.Height)||!double.IsFinite(face.Score)||
                face.X<0||face.Y<0||face.Width<=0||face.Height<=0||face.X+face.Width>1.000001||face.Y+face.Height>1.000001||face.Score is <0 or >1||face.Landmarks.Count is not (0 or 5)||
                face.Landmarks.Any(p=>!double.IsFinite(p.X)||!double.IsFinite(p.Y)||p.X is <0 or >1||p.Y is <0 or >1))throw new ArgumentException("Invalid face geometry.");
        }
    }
    public static double IoU(DetectedFace a,DetectedFace b)
    {
        var overlap=Math.Max(0,Math.Min(a.X+a.Width,b.X+b.Width)-Math.Max(a.X,b.X))*Math.Max(0,Math.Min(a.Y+a.Height,b.Y+b.Height)-Math.Max(a.Y,b.Y));
        return overlap/(a.Width*a.Height+b.Width*b.Height-overlap);
    }
    public static IReadOnlyList<DetectedFace> Suppress(IEnumerable<DetectedFace> candidates,FaceProfile profile)
    {
        profile.Validate();var result=new List<DetectedFace>();
        foreach(var face in candidates.OrderByDescending(f=>f.Score).ThenBy(f=>f.X).ThenBy(f=>f.Y).ThenBy(f=>f.Width).ThenBy(f=>f.Height))
        {if(result.Count>=profile.MaximumFaces)break;if(result.All(previous=>IoU(face,previous)<=profile.Overlap))result.Add(face);}
        return result;
    }
}
