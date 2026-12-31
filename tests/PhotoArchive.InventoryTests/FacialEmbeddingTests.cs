using System.Runtime.CompilerServices;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class FacialEmbeddingTests
{
    internal sealed class Provider(float[]? output=null) : IFacialProvider
    {
        public FacialProfile Profile {get;}=new("synthetic-facial-fixture","fixture","test",SFaceAlignment.Identity,"RGB-test",2,"synthetic");
        public int Calls {get;private set;}
        public FacialInput Prepare(DecodedImage image,DetectedFace face,CancellationToken cancellation)=>SFaceAlignment.Prepare(image,face,cancellation);
        public Task<float[]> EmbedAsync(FacialInput input,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();Calls++;return Task.FromResult(output??new float[]{1,0});}
    }
    private sealed class Vectors(IReadOnlyList<FacialVector> rows) : IFacialSimilarityStore
    {
        public Task<FacialVector> EligibleFaceAsync(long face,CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();return Task.FromResult(rows.Single(r=>r.Face==face));}
        public async IAsyncEnumerable<FacialVector> FacialCandidatesAsync(FacialProfile profile,[EnumeratorCancellation] CancellationToken cancellation){await Task.CompletedTask;foreach(var r in rows){cancellation.ThrowIfCancellationRequested();yield return r;}}
    }
    [Fact]
    public async Task Strict_vectors_compatibility_ranking_bounds_ties_and_cancellation()
    {
        var p=new Provider().Profile;FacialVector Row(long n,float[] v)=>new(n,Guid.NewGuid(),"synthetic","","fixture",p,v);
        var rows=new[]{Row(1,[1,0]),Row(2,[1,0]),Row(3,[0,1]),Row(4,[1,0])};var service=new FacialSimilarity(new Vectors(rows));
        Assert.Equal(new long[]{2,4},(await service.FindAsync(1,2,.5)).Select(r=>r.Face));Assert.Equal(0,FacialSimilarity.Compare(rows[0],rows[2]));
        Assert.Throws<ArgumentException>(()=>FacialSimilarity.Compare(rows[0],rows[1] with {Profile=p with {Alignment="different"}}));
        Assert.Throws<ArgumentException>(()=>FacialSimilarity.ValidateVector([float.NaN,0],2));Assert.Throws<ArgumentException>(()=>FacialSimilarity.ValidateVector([0,0],2));Assert.Throws<ArgumentException>(()=>FacialSimilarity.ValidateVector([2,0],2));
        Assert.Throws<ArgumentException>(()=>FacialSimilarity.Decode(SemanticVectors.Encode([2,0]),2));Assert.Throws<ArgumentException>(()=>FacialSimilarity.Decode([0],2));
        await Assert.ThrowsAsync<ArgumentException>(()=>service.FindAsync(1,101));await Assert.ThrowsAsync<ArgumentException>(()=>service.FindAsync(1,10,double.NaN));
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.FindAsync(1,cancellation:cancelled.Token));
    }
    [Fact]
    public void Alignment_is_deterministic_orientation_aware_and_rejects_unsuitable_geometry()
    {
        var bytes=VisualFixtures.Encode(240,160,VisualFixtures.Pattern);var image=VisualFixtures.Read(bytes);var face=FaceTests.Face();var first=SFaceAlignment.Prepare(image,face);var second=SFaceAlignment.Prepare(image,face);
        Assert.Equal(first.Identity,second.Identity);Assert.Equal(3*112*112,first.Pixels.Length);Assert.InRange(first.Coverage,.8,1);Assert.All(first.Pixels,v=>Assert.InRange(v,0,255));
        // Lossless inverse-pixel EXIF fixtures compare the exact same aligned tensor.
        for(var orientation=2;orientation<=8;orientation++){
            var width=orientation>=5?image.Height:image.Width;var height=orientation>=5?image.Width:image.Height;var pixels=new byte[width*height*4];var raw=new DecodedImage(width,height,orientation,pixels,"synthetic");
            for(var y=0;y<image.Height;y++)for(var x=0;x<image.Width;x++){var(sx,sy)=CanonicalPixels.SourceCoordinates(raw,x,y);image.Rgba.AsSpan((y*image.Width+x)*4,4).CopyTo(pixels.AsSpan((sy*width+sx)*4,4));}
            Assert.Equal(first.Identity,SFaceAlignment.Prepare(raw,face).Identity);
        }
        Assert.Throws<UnsuitableFaceException>(()=>SFaceAlignment.Prepare(image,face with {Landmarks=[]}));
        Assert.Throws<UnsuitableFaceException>(()=>SFaceAlignment.Prepare(image,face with {Landmarks=face.Landmarks.Reverse().ToArray()}));
        Assert.Throws<UnsuitableFaceException>(()=>SFaceAlignment.Prepare(image,face with {Landmarks=Enumerable.Repeat(new FacePoint(.3,.3),5).ToArray()}));
        Assert.Throws<UnsuitableFaceException>(()=>SFaceAlignment.Prepare(image,face with {Width=.01}));
        Assert.Throws<ArgumentException>(()=>SFaceAlignment.Prepare(image,face with {Landmarks=[new(double.NaN,0)]}));
    }
    private static long Queue(Fixture f,Guid source,Provider p,bool detect=false,bool force=false)=>f.Store.EnqueueProcessing(source,new("selected",false,force,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,faces:detect,faceProfile:detect?new FaceTests.Detector().Profile:null,facial:true,facialProfile:p.Profile);
    private static ScanWorker Worker(Fixture f,WindowsArchiveFileSystem files,Provider provider)=>new(f.Store,files,f.Clock,faces:new FaceWorker(f.Store,files,new WindowsBinaryFiles(files),new FaceTests.Detector()),facial:new FacialWorker(f.Store,files,new WindowsBinaryFiles(files),provider));
    private static (WindowsArchiveFileSystem Files,Guid Source) Seed(Fixture f)
    {
        Directory.CreateDirectory(Path.Combine(f.Archive,"selected","nested"));var image=VisualFixtures.Encode(240,160,VisualFixtures.Pattern);File.WriteAllBytes(Path.Combine(f.Archive,"selected","one.png"),image);File.WriteAllBytes(Path.Combine(f.Archive,"selected","copy.png"),image);File.WriteAllBytes(Path.Combine(f.Archive,"selected","nested","hidden.png"),image);File.WriteAllBytes(Path.Combine(f.Archive,"selected","none.png"),VisualFixtures.Encode(240,160,(_,_)=>SkiaSharp.SKColors.Black));File.WriteAllText(Path.Combine(f.Archive,"selected","one.xmp"),"<fictional>unchanged</fictional>");var files=new WindowsArchiveFileSystem();var source=f.Service(files).Register(f.Archive,"Synthetic facial fixture");f.Store.Enqueue(source.Id);while(f.Worker(files).RunNextAsync().GetAwaiter().GetResult()){}return(files,source.Id);
    }
    [Fact]
    public async Task Explicit_dependencies_scope_reuse_force_history_staleness_and_original_integrity()
    {
        using var f=new Fixture();var(files,source)=Seed(f);var provider=new Provider();var hashes=Directory.GetFiles(f.Archive,"*",SearchOption.AllDirectories).ToDictionary(p=>p,GeographicPackFiles.Hash);
        var excluded = Queue(f,source,provider);while(await Worker(f,files,provider).RunNextAsync()){}Assert.Equal(0,provider.Calls);Assert.All(f.Store.GetInventory(new(Facial:FacialStatus.MissingDetections)).Items,i=>Assert.Equal(FaceStatus.Pending,i.FaceState));
        Assert.Contains("3 photographs without compatible detections", f.Store.ProcessingDetails(f.Store.Job(excluded)));
        Queue(f,source,provider,detect:true);while(await Worker(f,files,provider).RunNextAsync()){}Assert.Equal(1,provider.Calls);var rows=f.Store.GetInventory(new()).Items;var one=rows.Single(r=>r.FileName=="one.png");var copy=rows.Single(r=>r.FileName=="copy.png");Assert.Equal(FacialStatus.Complete,one.FacialState);Assert.Equal(FacialStatus.NoFaces,rows.Single(r=>r.FileName=="none.png").FacialState);Assert.Equal(FacialStatus.Pending,rows.Single(r=>r.FileName=="hidden.png").FacialState);
        var face=f.Store.ReadFace(one.Id)!;var reference=f.Store.FacialReference(one.Id,face.Result.Faces[0].Id)!.Value;var matches=await new FacialSimilarity(f.Store).FindAsync(reference);Assert.Single(matches);Assert.Equal(copy.Id,matches[0].Occurrence);
        var original=f.Store.ReadFacial(one.Id)!;Assert.True(original.Current);Assert.Null(original.Faces[0].Vector);Queue(f,source,provider);while(await Worker(f,files,provider).RunNextAsync()){}Assert.Equal(1,provider.Calls);
        Queue(f,source,provider,force:true);while(await Worker(f,files,provider).RunNextAsync()){}Assert.Equal(3,provider.Calls);Assert.NotEqual(original.Run,f.Store.ReadFacial(one.Id)!.Run);
        using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="SELECT typeof(vector),length(vector) FROM facial_vectors WHERE status=0 LIMIT 1";using var r=q.ExecuteReader();Assert.True(r.Read());Assert.Equal("blob",r.GetString(0));Assert.Equal(8,r.GetInt32(1));}
        Assert.All(hashes,p=>Assert.Equal(p.Value,GeographicPackFiles.Hash(p.Key)));using(var reopened=new SqliteCatalogue(f.Catalogue,f.Clock))Assert.True(reopened.ReadFacial(one.Id)!.Current);
        var detect=f.Store.EnqueueProcessing(source,new("selected",false,true,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,faces:true,faceProfile:new FaceTests.Detector().Profile);while(await Worker(f,files,provider).RunNextAsync()){}Assert.Equal(JobState.Completed,f.Store.Job(detect).State);Assert.False(f.Store.ReadFacial(one.Id)!.Current);await Assert.ThrowsAsync<InventoryPolicyException>(()=>f.Store.EligibleFaceAsync(reference,default));
        Queue(f,source,provider);while(await Worker(f,files,provider).RunNextAsync()){}Assert.True(f.Store.ReadFacial(one.Id)!.Current);File.WriteAllBytes(Path.Combine(f.Archive,"selected","one.png"),VisualFixtures.Encode(250,160,VisualFixtures.Pattern));f.Store.Enqueue(source);while(await f.Worker(files).RunNextAsync()){}Assert.False(f.Store.ReadFacial(one.Id)!.Current);
    }
    [Fact]
    public async Task Requested_embedding_profile_invalidates_eligibility_without_erasing_history()
    {
        using var f=new Fixture();var(files,source)=Seed(f);var p=new Provider();Queue(f,source,p,detect:true);while(await Worker(f,files,p).RunNextAsync()){}
        var row=f.Store.GetInventory(new(Facial:FacialStatus.Complete)).Items[0];var old=f.Store.ReadFacial(row.Id)!;var face=f.Store.ReadFace(row.Id)!.Result.Faces[0];var reference=f.Store.FacialReference(row.Id,face.Id)!.Value;
        var job=f.Store.EnqueueProcessing(source,new("selected",false,false,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,facial:true,facialProfile:p.Profile with {Preprocessing="incompatible"});
        Assert.False(f.Store.ReadFacial(row.Id)!.Current);Assert.Equal(old.Run,f.Store.ReadFacial(row.Id)!.Run);await Assert.ThrowsAsync<InventoryPolicyException>(()=>f.Store.EligibleFaceAsync(reference,default));Assert.NotEmpty(f.Store.GetInventory(new(Facial:FacialStatus.Stale)).Items);f.Store.Control(job,JobAction.Cancel);
        Queue(f,source,p);while(await Worker(f,files,p).RunNextAsync()){}Assert.True(f.Store.ReadFacial(row.Id)!.Current);Assert.Equal(1,p.Calls);
    }
    [Fact]
    public async Task Lease_pause_cancel_recovery_and_requested_profile_fences()
    {
        using var f=new Fixture();var(files,source)=Seed(f);var p=new Provider();var job=Queue(f,source,p);f.Store.Control(job,JobAction.Pause);Assert.False(await Worker(f,files,p).RunNextAsync());f.Store.Control(job,JobAction.Resume);var old=f.Store.Claim(ScanWorker.LeaseDuration)!;f.Clock.Advance(TimeSpan.FromMinutes(1));var recovered=f.Store.Claim(ScanWorker.LeaseDuration)!;Assert.True(recovered.Recovered);
        var processor=new FacialWorker(f.Store,files,new WindowsBinaryFiles(files),p);await processor.ProcessAsync(old,default);Assert.Equal(0,p.Calls);using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>processor.ProcessAsync(recovered,cancelled.Token));f.Store.Release(recovered);while(await Worker(f,files,p).RunNextAsync()){}Assert.Equal(JobState.Completed,f.Store.Job(job).State);
        job=Queue(f,source,p,detect:true);f.Store.Control(job,JobAction.Cancel);while(await Worker(f,files,p).RunNextAsync()){}Assert.Equal(0,p.Calls);
    }
    [Fact]
    public async Task Schema_sixteen_migration_preserves_face_evidence_and_missing_models_are_isolated()
    {
        using var f=new Fixture();var(files,source)=Seed(f);var p=new Provider();Queue(f,source,p,detect:true);while(await Worker(f,files,p).RunNextAsync()){}var occurrence=f.Store.GetInventory(new(Faces:new(Present:true))).Items[0].Id;var faceRun=f.Store.ReadFace(occurrence)!.Run;
        f.RemoveFacialSchemaForLegacyTest();using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="PRAGMA user_version=16";q.ExecuteNonQuery();}using var reopened=new SqliteCatalogue(f.Catalogue,f.Clock);Assert.Null(reopened.Claim(ScanWorker.LeaseDuration));Assert.Equal(faceRun,reopened.ReadFace(occurrence)!.Run);Assert.True(reopened.ReadFace(occurrence)!.Current);Assert.Null(reopened.ReadFacial(occurrence));
        Assert.Throws<FileNotFoundException>(()=>new SFaceProvider(Path.Combine(f.Base,"missing.onnx")));var path=Path.Combine(f.Base,"invalid.onnx");File.WriteAllBytes(path,[1]);Assert.Throws<InvalidDataException>(()=>new SFaceProvider(path));
        using(var file=File.Create(path))file.SetLength(SFaceProvider.FileSize);Assert.Throws<InvalidDataException>(()=>new SFaceProvider(path));
    }
    [Fact]
    public async Task Mixed_suitable_unsuitable_and_malformed_outputs_keep_distinct_private_outcomes()
    {
        using var f=new Fixture();var(files,source)=Seed(f);var p=new Provider();var workflow = Queue(f,source,p,detect:true);
        var detector=new FaceTests.Detector(multiple:true);var worker=new ScanWorker(f.Store,files,f.Clock,faces:new FaceWorker(f.Store,files,new WindowsBinaryFiles(files),detector),facial:new FacialWorker(f.Store,files,new WindowsBinaryFiles(files),p));while(await worker.RunNextAsync()){}
        var comparison = f.Store.ProcessingJobs(workflow).Single(stage => stage.Kind == JobKind.FacialEmbeddings);
        Assert.Equal((3L, 0L, 0L, 0L), (comparison.Candidates, comparison.Skipped, comparison.Unsupported, comparison.Errors));
        var details = f.Store.ProcessingDetails(comparison);
        Assert.Contains("4 face instances checked", details);
        Assert.Contains("2 embeddings", details);
        Assert.Contains("2 unsuitable", details);
        Assert.Equal(2, f.Store.SearchPhotos(new(AffectedWorkflow: workflow)).Items.Count);
        var row=f.Store.GetInventory(new(Facial:FacialStatus.Complete)).Items[0];var record=f.Store.ReadFacial(row.Id)!;Assert.Contains(record.Faces,r=>r.Status==FacialStatus.Complete);Assert.Contains(record.Faces,r=>r.Status==FacialStatus.Unsuitable);Assert.All(record.Faces,r=>Assert.Null(r.Vector));
        var broken=new Provider([float.NaN,0]);var job=Queue(f,source,broken,force:true);while(await Worker(f,files,broken).RunNextAsync()){}Assert.Equal(2,f.Store.Job(job).Errors);Assert.Equal(FacialStatus.Failed,f.Store.ReadFacial(row.Id)!.Status);Assert.DoesNotContain(f.Store.ReadFacial(row.Id)!.Faces,r=>r.Status==FacialStatus.Complete);
    }
}
