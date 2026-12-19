using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class YuNetFaceProvider : IFaceProvider,IDisposable
{
    public const string FileName="face_detection_yunet_2023mar.onnx";
    public const string Digest="8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4";
    public const string Revision="48b10fa505aeb51fbd127fc60a5c660040e823b7";
    public const string Preprocessing="yunet-box640-centred-zero-pad-BGR-float255-v1/";
    private readonly InferenceSession session;private readonly SemaphoreSlim serial=new(1);
    public FaceProfile Profile {get;}
    // Qualified on the bounded NASA/derived fixture set; score is not a probability.
    public YuNetFaceProvider(string path,double threshold=.7)
    {
        byte[] model;
        using(var file=File.OpenRead(path))
        {
            if(file.Length!=232589)throw new InvalidDataException("FaceModelIntegrityMismatch");model=new byte[232589];file.ReadExactly(model);
            if(Convert.ToHexStringLower(SHA256.HashData(model))!=Digest)throw new InvalidDataException("FaceModelIntegrityMismatch");
        }
        OrtEnv.Instance().DisableTelemetryEvents();
        Profile=new("OpenCV-Zoo/YuNet-2023mar@"+Revision,Digest,"ONNXRuntime-"+typeof(InferenceSession).Assembly.GetName().Version+"-CPU-threads4",Preprocessing+SkiaImageDecoder.DefaultPolicy.Decoder,Threshold:threshold);Profile.Validate();
        using var options=new SessionOptions {IntraOpNumThreads=4,InterOpNumThreads=1,ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,GraphOptimizationLevel=GraphOptimizationLevel.ORT_ENABLE_ALL};
        session=new(model,options);
        try {
            if(session.InputMetadata.Count!=1||!session.InputMetadata.TryGetValue("input",out var input)||input.ElementType!=typeof(float)||!input.Dimensions.SequenceEqual(new[]{1,3,640,640}))throw new InvalidDataException("FaceModelInputIncompatible");
            foreach(var stride in new[]{8,16,32})foreach(var (kind,width) in new[]{("cls",1),("obj",1),("bbox",4),("kps",10)})
                if(!session.OutputMetadata.TryGetValue(kind+"_"+stride,out var output)||output.ElementType!=typeof(float)||!output.Dimensions.SequenceEqual(new[]{1,(640/stride)*(640/stride),width}))throw new InvalidDataException("FaceModelOutputsIncompatible");
        }catch{session.Dispose();throw;}
    }
    public FaceInput Prepare(DecodedImage image,CancellationToken cancellation)=>PrepareInput(image,cancellation);
    public static FaceInput PrepareInput(DecodedImage image,CancellationToken cancellation=default)
    {
        var decoder=new SkiaImageDecoder(SkiaImageDecoder.DefaultPolicy);var rendered=new ModelPreprocessor(decoder).Prepare(image,640,cancellation);
        using var bitmap=SKBitmap.Decode(rendered.Png.ToArray())??throw new DecodeException(VisualStatus.Failed,"FaceInputEncodingFailed");
        var left=(640-bitmap.Width)/2;var top=(640-bitmap.Height)/2;var pixels=new float[3*640*640];
        for(var y=0;y<bitmap.Height;y++){cancellation.ThrowIfCancellationRequested();for(var x=0;x<bitmap.Width;x++){
            var colour=bitmap.GetPixel(x,y);var offset=(y+top)*640+x+left;pixels[offset]=colour.Blue;pixels[640*640+offset]=colour.Green;pixels[2*640*640+offset]=colour.Red;}}
        var width=image.Orientation>=5?image.Height:image.Width;var height=image.Orientation>=5?image.Width:image.Height;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);hash.AppendData(SemanticVectors.Encode(pixels));hash.AppendData(Encoding.UTF8.GetBytes($"{width}/{height}/{bitmap.Width}/{bitmap.Height}/{left}/{top}"));
        return new(pixels,Convert.ToHexStringLower(hash.GetHashAndReset()),width,height,bitmap.Width,bitmap.Height,left,top);
    }
    public async Task<FaceResult> DetectAsync(FaceInput input,CancellationToken cancellation)
    {
        await serial.WaitAsync(cancellation).ConfigureAwait(false);
        try{return await Task.Run(()=>{
            using var run=new RunOptions();using var registration=cancellation.Register(()=>run.Terminate=true);cancellation.ThrowIfCancellationRequested();
            try {using var output=session.Run([NamedOnnxValue.CreateFromTensor("input",new DenseTensor<float>(input.Pixels,[1,3,640,640]))],session.OutputMetadata.Keys.ToArray(),run);
                cancellation.ThrowIfCancellationRequested();return DecodeOutputs(input,output.ToDictionary(o=>o.Name,o=>o.AsTensor<float>().ToArray()),Profile);}
            catch(OnnxRuntimeException)when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
            catch(OnnxRuntimeException){return new FaceResult(FaceStatus.Failed,[],"FaceRuntimeFailure");}
        },cancellation).ConfigureAwait(false);}finally{serial.Release();}
    }
    public static FaceResult DecodeOutputs(FaceInput input,IReadOnlyDictionary<string,float[]> output,FaceProfile profile)
    {
        profile.Validate();var candidates=new List<DetectedFace>();
        foreach(var stride in new[]{8,16,32})
        {
            var cells=(640/stride)*(640/stride);
            foreach(var (key,width) in new[]{("cls",1),("obj",1),("bbox",4),("kps",10)})
                if(!output.TryGetValue(key+"_"+stride,out var values)||values.Length!=cells*width||values.Any(v=>!float.IsFinite(v)))return new(FaceStatus.Failed,[],"FaceOutputMalformed");
            var cls=output["cls_"+stride];var obj=output["obj_"+stride];var boxes=output["bbox_"+stride];var points=output["kps_"+stride];
            for(var n=0;n<cells;n++)
            {
                if(cls[n] is <0 or >1||obj[n] is <0 or >1)return new(FaceStatus.Failed,[],"FaceOutputScoreInvalid");
                var score=Math.Sqrt(cls[n]*obj[n]);if(score<profile.Threshold)continue;
                var cx=(n%(640/stride)+boxes[n*4])*stride;var cy=(n/(640/stride)+boxes[n*4+1])*stride;
                var w=Math.Exp(boxes[n*4+2])*stride;var h=Math.Exp(boxes[n*4+3])*stride;
                if(!double.IsFinite(cx)||!double.IsFinite(cy)||!double.IsFinite(w)||!double.IsFinite(h)||w<=0||h<=0)return new(FaceStatus.Failed,[],"FaceOutputBoxInvalid");
                var x1=Math.Max(0,(cx-w/2-input.Left)/input.ResizedWidth);var y1=Math.Max(0,(cy-h/2-input.Top)/input.ResizedHeight);
                var x2=Math.Min(1,(cx+w/2-input.Left)/input.ResizedWidth);var y2=Math.Min(1,(cy+h/2-input.Top)/input.ResizedHeight);
                if(x2<=x1||y2<=y1)continue;
                var landmarks=Enumerable.Range(0,5).Select(k=>new FacePoint(((n%(640/stride)+points[n*10+k*2])*stride-input.Left)/input.ResizedWidth,
                    ((n/(640/stride)+points[n*10+k*2+1])*stride-input.Top)/input.ResizedHeight)).ToArray();
                if(landmarks.Any(p=>p.X is <0 or >1||p.Y is <0 or >1))landmarks=[];
                var id=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile.Key+input.Identity+JsonSerializer.Serialize(new{x1,y1,x2,y2}))));
                candidates.Add(new(id,x1,y1,x2-x1,y2-y1,score,landmarks));
            }
        }
        var selected=FaceValidation.Suppress(candidates,profile);var result=new FaceResult(selected.Count>0?FaceStatus.Complete:FaceStatus.NoFaces,selected);FaceValidation.Validate(result,profile.MaximumFaces);return result;
    }
    public void Dispose(){session.Dispose();serial.Dispose();}
}
