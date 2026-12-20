using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class SFaceProvider : IFacialProvider,IDisposable
{
    public const string FileName="face_recognition_sface_2021dec.onnx";
    public const string Digest="0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79";
    public const long FileSize=38696353;
    // Review-only cutoff from the bounded calibration set, not an identity acceptance probability.
    // Desktop retrieval remains explicitly initiated and ranked without applying this automatically.
    public const double ProvisionalCosineThreshold=.45;
    private readonly InferenceSession session;private readonly SemaphoreSlim serial=new(1);
    public FacialProfile Profile {get;}=new("OpenCV-Zoo/SFace-2021dec@"+YuNetFaceProvider.Revision,Digest,"ONNXRuntime-"+typeof(InferenceSession).Assembly.GetName().Version+"-CPU-threads4",SFaceAlignment.Identity,"RGB-float255-NCHW112-v1",128,YuNetFaceProvider.Digest);
    public SFaceProvider(string path)
    {
        byte[] model;using(var file=File.OpenRead(path)){if(file.Length!=FileSize)throw new InvalidDataException("FacialModelIntegrityMismatch");model=new byte[FileSize];file.ReadExactly(model);if(Convert.ToHexStringLower(SHA256.HashData(model))!=Digest)throw new InvalidDataException("FacialModelIntegrityMismatch");}
        OrtEnv.Instance().DisableTelemetryEvents();using var options=new SessionOptions{IntraOpNumThreads=4,InterOpNumThreads=1,ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,GraphOptimizationLevel=GraphOptimizationLevel.ORT_ENABLE_ALL};session=new(model,options);
        try{if(session.InputMetadata.Count!=1||session.OutputMetadata.Count!=1||session.InputMetadata.Values.Any(m=>m.ElementType!=typeof(float)||!m.Dimensions.SequenceEqual(new[]{1,3,112,112}))||session.OutputMetadata.Values.Any(m=>m.ElementType!=typeof(float)||!m.Dimensions.SequenceEqual(new[]{1,128})))throw new InvalidDataException("FacialModelIncompatible");}catch{session.Dispose();throw;}
    }
    public FacialInput Prepare(DecodedImage image,DetectedFace face,CancellationToken cancellation)=>SFaceAlignment.Prepare(image,face,cancellation);
    public async Task<float[]> EmbedAsync(FacialInput input,CancellationToken cancellation)
    {
        if(input.Pixels.Length!=3*112*112||input.Pixels.Any(v=>!float.IsFinite(v)||v is <0 or >255))throw new ArgumentException("Invalid aligned face tensor.");
        await serial.WaitAsync(cancellation).ConfigureAwait(false);
        try{return await Task.Run(()=>{using var run=new RunOptions();using var registration=cancellation.Register(()=>run.Terminate=true);cancellation.ThrowIfCancellationRequested();
            try{using var output=session.Run([NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.Single(),new DenseTensor<float>(input.Pixels,[1,3,112,112]))],session.OutputMetadata.Keys.ToArray(),run);cancellation.ThrowIfCancellationRequested();return SemanticVectors.Normalise(output.Single().AsTensor<float>().ToArray(),Profile.Dimensions);}
            catch(OnnxRuntimeException)when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
        },cancellation).ConfigureAwait(false);}finally{serial.Release();}
    }
    public void Dispose(){session.Dispose();serial.Dispose();}
}
