using System.Text.Json;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Geography;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class FaceTests
{
    internal sealed class Detector(bool multiple=false, bool portrait=false) : IFaceProvider
    {
        public FaceProfile Profile {get;}=new("synthetic-face-fixture","synthetic","test","orientation/padding-fixture-v1");
        public int Calls {get;private set;}
        public FaceInput Prepare(DecodedImage image,CancellationToken cancellation)=>YuNetFaceProvider.PrepareInput(image,cancellation);
        public Task<FaceResult> DetectAsync(FaceInput input,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Calls++;
            if (portrait) return Task.FromResult(new FaceResult(FaceStatus.Complete,
                [new("synthetic-portrait", .29, .16, .42, .49, .9, [new(.41,.34),new(.59,.34),new(.5,.43),new(.44,.51),new(.56,.51)])]));
            return Task.FromResult(input.Pixels.Any(x=>x>0)?new FaceResult(FaceStatus.Complete,multiple?[Face("synthetic-region"),Face("synthetic-second",.65) with {Landmarks=[]}]:[Face("synthetic-region")]):new(FaceStatus.NoFaces,[]));
        }
    }
    internal static DetectedFace Face(string id="fixture-face",double x=.25)=>new(id,x,.2,.25,.4,.9,[new(.3,.3),new(.4,.3),new(.35,.4),new(.3,.5),new(.4,.5)]);
    [Fact]
    public void Validation_overlap_and_letterboxed_preview_geometry_are_explicit()
    {
        var f=Face();FaceValidation.Validate(new(FaceStatus.Complete,[f]));
        Assert.Throws<ArgumentException>(()=>FaceValidation.Validate(new(FaceStatus.NoFaces,[f])));
        Assert.Throws<ArgumentException>(()=>FaceValidation.Validate(new(FaceStatus.Complete,[f with {X=double.NaN}])));
        Assert.Throws<ArgumentException>(()=>FaceValidation.Validate(new(FaceStatus.Complete,[f with {Score=double.PositiveInfinity}])));
        Assert.Throws<ArgumentException>(()=>FaceValidation.Validate(new(FaceStatus.Complete,[f,f])));
        Assert.Throws<ArgumentException>(()=>FaceValidation.Validate(new(FaceStatus.Complete,Enumerable.Range(0,257).Select(n=>f with {Id="face-"+n}).ToArray())));
        var kept=FaceValidation.Suppress([f,f with {Id="duplicate",Score=.8},Face("separate",.7)],new("test","test","test","test"));Assert.Equal(2,kept.Count);
        Assert.Single(FaceValidation.Suppress([f,Face("separate",.7)],new("test","test","test","test",MaximumFaces:1)));
        var view=FaceGeometry.Fit(400,200,300,300);Assert.Equal(new FaceDisplayRect(0,75,300,150),view);
        var rectangle=FaceGeometry.Box(f,view);Assert.Equal(75,rectangle.X);Assert.Equal(105,rectangle.Y);Assert.Equal(75,rectangle.Width);Assert.Equal(60,rectangle.Height);
        var resized=FaceGeometry.Fit(400,200,600,300);Assert.Equal(FaceGeometry.Box(f,resized).Width,rectangle.Width*2);
    }
    private static Dictionary<string,float[]> Outputs()
    {
        var values=new Dictionary<string,float[]>();foreach(var stride in new[]{8,16,32})foreach(var (type,width) in new[]{("cls",1),("obj",1),("bbox",4),("kps",10)})values[type+"_"+stride]=new float[(640/stride)*(640/stride)*width];return values;
    }
    [Fact]
    public void YuNet_decoding_restores_oriented_full_frame_and_rejects_bad_outputs()
    {
        var p=new FaceProfile("test","test","test","test");var input=new FaceInput([],"fixture",320,160,320,160,160,240);var values=Outputs();
        Assert.Equal(FaceStatus.NoFaces,YuNetFaceProvider.DecodeOutputs(input,values,p).Status);
        var n=10*20+10;values["cls_32"][n]=values["obj_32"][n]=.9f;values["bbox_32"][n*4+2]=values["bbox_32"][n*4+3]=(float)Math.Log(2);
        var result=YuNetFaceProvider.DecodeOutputs(input,values,p);var face=Assert.Single(result.Faces);Assert.Equal(.4,face.X,5);Assert.Equal(.3,face.Y,5);Assert.Equal(.2,face.Width,5);Assert.Equal(.4,face.Height,5);
        values["kps_32"][0]=float.NaN;Assert.Equal(FaceStatus.Failed,YuNetFaceProvider.DecodeOutputs(input,values,p).Status);values["kps_32"][0]=0;
        values["obj_32"][n]=2;Assert.Equal(FaceStatus.Failed,YuNetFaceProvider.DecodeOutputs(input,values,p).Status);
        var pixels=Enumerable.Range(0,80*40).SelectMany(_=>new byte[]{255,0,0,255}).ToArray();
        var oriented=YuNetFaceProvider.PrepareInput(new(80,40,6,pixels,"synthetic"));Assert.Equal(40,oriented.Width);Assert.Equal(80,oriented.Height);Assert.Equal(300,oriented.Left);Assert.Equal(280,oriented.Top);
        Assert.Equal(255,oriented.Pixels[2*640*640+280*640+300]);Assert.Equal(0,oriented.Pixels[280*640+300]);
    }
    [Fact]
    public void Missing_and_unapproved_models_fail_before_native_session_creation()
    {
        using var f=new Fixture();Assert.Throws<FileNotFoundException>(()=>new YuNetFaceProvider(Path.Combine(f.Base,"missing.onnx")));
        var invalid=Path.Combine(f.Base,"invalid.onnx");File.WriteAllText(invalid,"not approved model weights");Assert.Throws<InvalidDataException>(()=>new YuNetFaceProvider(invalid));
        File.WriteAllBytes(invalid,new byte[232589]);Assert.Throws<InvalidDataException>(()=>new YuNetFaceProvider(invalid));
        Assert.Equal(.7,new FaceProfile("test","test","test","test").Threshold);
        Assert.Throws<InventoryPolicyException>(()=>f.Store.EnqueueProcessing(Guid.NewGuid(),new("",false,false,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,faces:true));
    }
    private static (StorageSource Source,WindowsArchiveFileSystem Files) Seed(Fixture f)
    {
        Directory.CreateDirectory(Path.Combine(f.Archive,"selected","nested"));
        var image=VisualFixtures.Encode(240,160,VisualFixtures.Pattern,SkiaSharp.SKEncodedImageFormat.Jpeg);
        File.WriteAllBytes(Path.Combine(f.Archive,"selected","one.jpg"),image);File.WriteAllBytes(Path.Combine(f.Archive,"selected","copy.jpg"),image);
        File.WriteAllBytes(Path.Combine(f.Archive,"selected","none.png"),VisualFixtures.Encode(240,160,(_,_)=>new SkiaSharp.SKColor(0,0,0),SkiaSharp.SKEncodedImageFormat.Png));
        File.WriteAllBytes(Path.Combine(f.Archive,"selected","bad.jpg"),[1,2,3]);File.WriteAllBytes(Path.Combine(f.Archive,"selected","nested","hidden.jpg"),image);
        File.WriteAllText(Path.Combine(f.Archive,"selected","one.jpg.xmp"),"<fictional>private companion</fictional>");
        var files=new WindowsArchiveFileSystem();var source=f.Service(files).Register(f.Archive,"Synthetic face workflow");return(source,files);
    }
    private static long Queue(SqliteCatalogue store,Guid source,FaceProfile profile,bool force=false,bool recursive=false)=>store.EnqueueProcessing(source,new("selected",recursive,force,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,faces:true,faceProfile:profile);
    private static ScanWorker Worker(Fixture f,WindowsArchiveFileSystem files,IFaceProvider provider)=>new(f.Store,files,f.Clock,faces:new FaceWorker(f.Store,files,new WindowsBinaryFiles(files),provider));
    [Fact]
    public async Task Scoped_processing_exact_input_reuse_force_revision_filters_and_integrity()
    {
        using var f=new Fixture();var(source,files)=Seed(f);f.Store.Enqueue(source.Id);while(await f.Worker(files).RunNextAsync()){}
        var hashes=Directory.GetFiles(f.Archive,"*",SearchOption.AllDirectories).ToDictionary(p=>p,GeographicPackFiles.Hash);
        var detector=new Detector();var job=Queue(f.Store,source.Id,detector.Profile);await Worker(f,files,detector).RunNextAsync();Assert.Equal(JobState.Completed,f.Store.Job(job).State);Assert.Equal(2,detector.Calls);
        var rows=f.Store.GetInventory(new()).Items;var one=rows.Single(r=>r.FileName=="one.jpg");var copy=rows.Single(r=>r.FileName=="copy.jpg");var hidden=rows.Single(r=>r.FileName=="hidden.jpg");
        Assert.Equal(FaceStatus.Complete,one.FaceState);Assert.Equal(1,one.FaceCount);Assert.Equal(FaceStatus.NoFaces,rows.Single(r=>r.FileName=="none.png").FaceState);Assert.Equal(FaceStatus.Unsupported,rows.Single(r=>r.FileName=="bad.jpg").FaceState);Assert.Equal(FaceStatus.Pending,hidden.FaceState);
        var first=f.Store.ReadFace(one.Id)!;Assert.Equal(first.InputIdentity,f.Store.ReadFace(copy.Id)!.InputIdentity);Assert.Equal(first.Result.Faces[0].Id,f.Store.ReadFace(copy.Id)!.Result.Faces[0].Id);
        Assert.Equal(2,f.Store.GetInventory(new(Faces:new(Present:true))).Items.Count);Assert.Single(f.Store.GetInventory(new(Faces:new(Present:false))).Items);
        Queue(f.Store,source.Id,detector.Profile);await Worker(f,files,detector).RunNextAsync();Assert.Equal(2,detector.Calls);
        Queue(f.Store,source.Id,detector.Profile,force:true);await Worker(f,files,detector).RunNextAsync();Assert.Equal(5,detector.Calls);Assert.Equal(first.Result.Faces[0].Id,f.Store.ReadFace(one.Id)!.Result.Faces[0].Id);
        var latest=f.Store.ReadFace(one.Id)!;
        Assert.All(hashes,p=>Assert.Equal(p.Value,GeographicPackFiles.Hash(p.Key)));
        File.WriteAllBytes(Path.Combine(f.Archive,"selected","one.jpg"),VisualFixtures.Encode(200,120,VisualFixtures.Pattern,SkiaSharp.SKEncodedImageFormat.Jpeg));f.Store.Enqueue(source.Id);while(await f.Worker(files).RunNextAsync()){}
        Assert.False(f.Store.ReadFace(one.Id)!.Current);Assert.Contains(f.Store.GetInventory(new(Faces:new(FaceStatus.Stale))).Items,r=>r.Id==one.Id);
        using var reopened=new SqliteCatalogue(f.Catalogue,f.Clock);Assert.Equal(latest.Run,reopened.ReadFace(one.Id)!.Run);Assert.False(reopened.ReadFace(one.Id)!.Current);
    }
    [Fact]
    public async Task Lease_fencing_pause_cancel_recovery_and_profile_invalidation()
    {
        using var f=new Fixture();var(source,files)=Seed(f);f.Store.Enqueue(source.Id);while(await f.Worker(files).RunNextAsync()){}
        var provider=new Detector();var job=Queue(f.Store,source.Id,provider.Profile);f.Store.Control(job,JobAction.Pause);Assert.False(await Worker(f,files,provider).RunNextAsync());f.Store.Control(job,JobAction.Resume);
        var old=f.Store.Claim(ScanWorker.LeaseDuration)!;f.Clock.Advance(TimeSpan.FromMinutes(1));var recovered=f.Store.Claim(ScanWorker.LeaseDuration)!;Assert.True(recovered.Recovered);
        var processor=new FaceWorker(f.Store,files,new WindowsBinaryFiles(files),provider);await processor.ProcessAsync(old,default);Assert.Equal(0,provider.Calls);
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>processor.ProcessAsync(recovered,cancelled.Token));f.Store.Release(recovered);await Worker(f,files,provider).RunNextAsync();
        var id=f.Store.GetInventory(new(Faces:new(Present:true))).Items[0].Id;Assert.True(f.Store.ReadFace(id)!.Current);
        var changed=provider.Profile with {Threshold=.9};job=Queue(f.Store,source.Id,changed);Assert.False(f.Store.ReadFace(id)!.Current);f.Store.Control(job,JobAction.Cancel);Assert.False(await Worker(f,files,provider).RunNextAsync());
        Assert.NotEmpty(f.Store.ReadFace(id)!.Result.Faces);
    }
    [Fact]
    public void Schema_fifteen_upgrade_preserves_saved_places_without_starting_face_jobs()
    {
        using var f=new Fixture();var place=f.Store.SavePlace(new(Guid.NewGuid(),"Fictional preserved place",null,null,[],new(0,0,100),null,false,0,0,default,default));f.RemoveFaceSchemaForLegacyTest();
        using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="PRAGMA user_version=15";q.ExecuteNonQuery();}
        using var reopened=new SqliteCatalogue(f.Catalogue,f.Clock);Assert.Equal(place.Id,reopened.ReadPlace(place.Id)!.Id);Assert.False(reopened.Claim(ScanWorker.LeaseDuration) is not null);
    }
    [Fact]
    public async Task Prepare_synthetic_face_overlay_workspace_without_real_model()
    {
        if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACE_FIXTURE")!="1")return;
        using var f=new Fixture(preserve:true);var(source,files)=Seed(f);f.Store.Enqueue(source.Id);while(await f.Worker(files).RunNextAsync()){}
        var hashes=Directory.GetFiles(f.Archive,"*",SearchOption.AllDirectories).ToDictionary(p=>p,GeographicPackFiles.Hash);
        var detector=new Detector(multiple:true);Queue(f.Store,source.Id,detector.Profile);await Worker(f,files,detector).RunNextAsync();
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase6a-ui-workspace.txt"),f.Catalogue);
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase6a-ui-original-hashes.json"),JsonSerializer.Serialize(hashes));
        Assert.All(hashes,p=>Assert.Equal(p.Value,GeographicPackFiles.Hash(p.Key)));
    }
}
