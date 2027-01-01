using System.Diagnostics;
using System.Text.Json;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

// Explicit opt-in, local public NASA fixtures only. Never downloads inputs or weights.
public sealed class FaceQualificationTests
{
    private sealed class ApprovedFaceSampleAttribute : FactAttribute
    {
        public ApprovedFaceSampleAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACE_QUALIFICATION")))
                Skip = "Requires the approved local face models and public sample.";
        }
    }

    [ApprovedFaceSample]
    public async Task Pinned_face_models_process_approved_sample_without_storing_vectors()
    {
        var root = Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACE_QUALIFICATION")!;
        var artifacts = Path.GetDirectoryName(Fixture.FixtureRoot)!;
        Assert.Equal(Path.Combine(artifacts, "phase6a"), Path.GetFullPath(root));
        var sample = Path.Combine(root, "photos", "s114e6730.jpg");
        var before = GeographicPackFiles.Hash(sample);
        var image = VisualFixtures.Read(File.ReadAllBytes(sample));
        using var detector = new YuNetFaceProvider(Path.Combine(root, "models", YuNetFaceProvider.FileName));
        var result = await detector.DetectAsync(detector.Prepare(image, default), default);
        FaceValidation.Validate(result);
        Assert.Equal(7, result.Faces.Count(face => face.Score >= .8));
        using var recognizer = new SFaceProvider(Path.Combine(artifacts, "phase6b", "models", SFaceProvider.FileName));
        var input = recognizer.Prepare(image, result.Faces.First(face => face.Score >= .8), default);
        FacialSimilarity.ValidateVector(await recognizer.EmbedAsync(input, default), 128);
        using var original = SkiaSharp.SKBitmap.Decode(sample);
        using var enlarged = new SkiaSharp.SKBitmap(8160, 6120);
        using var canvas = new SkiaSharp.SKCanvas(enlarged);
        canvas.DrawBitmap(original, new SkiaSharp.SKRect(0, 0, 8160, 6120));
        using var encoded = enlarged.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 95);
        using var stream = new MemoryStream(CameraAnalysisTests.SamsungMotion(encoded.ToArray()));
        var camera = PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder.ForAnalysis(VisualFixtures.Policy).Decode(stream, default);
        var detections = await detector.DetectAsync(detector.Prepare(camera, default), default);
        Assert.Equal(7, detections.Faces.Count(face => face.Score >= .8));
        var aligned = recognizer.Prepare(camera, detections.Faces.First(face => face.Score >= .8), default);
        FacialSimilarity.ValidateVector(await recognizer.EmbedAsync(aligned, default), 128);
        Assert.Equal(before, GeographicPackFiles.Hash(sample));
    }

    private sealed record Sample(string Name,byte[] Bytes,DetectedFace[] Expected);
    private static DetectedFace Box(double x,double y,double w,double h)=>new("annotation",x,y,w,h,1,[]);
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    [Fact]
    public async Task Approved_YuNet_photographic_qualification_and_isolated_workspace()
    {
        var root=Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACE_QUALIFICATION");if(string.IsNullOrEmpty(root))return;
        root=Path.GetFullPath(root);Assert.StartsWith(Path.GetDirectoryName(Fixture.FixtureRoot)!,root,StringComparison.OrdinalIgnoreCase);
        var photos=Path.Combine(root,"photos");var model=Path.Combine(root,"models",YuNetFaceProvider.FileName);
        byte[] Read(string id)=>File.ReadAllBytes(Path.Combine(photos,id+".jpg"));
        // Manually annotated from source photographs BEFORE inference. Tight visible face rectangles,
        // excluding most hair; occluded cases retain the estimated whole facial extent.
        DetectedFace[] group=[Box(.194,.290,.071,.132),Box(.374,.305,.065,.137),Box(.568,.250,.064,.143),Box(.717,.330,.065,.121),Box(.265,.453,.072,.151),Box(.509,.493,.073,.157),Box(.725,.530,.069,.157)];
        DetectedFace[] seated=[Box(.215,.255,.052,.126),Box(.301,.269,.051,.110),Box(.378,.367,.045,.073),Box(.500,.360,.044,.090),Box(.598,.260,.049,.125),Box(.220,.400,.065,.119),Box(.374,.480,.051,.114),Box(.507,.472,.053,.121),Box(.651,.460,.060,.121)];
        DetectedFace[] suits=[Box(.147,.172,.071,.137),Box(.325,.202,.069,.132),Box(.471,.293,.070,.119),Box(.614,.241,.061,.113),Box(.782,.190,.061,.126),Box(.225,.342,.074,.125),Box(.711,.342,.068,.125)];
        DetectedFace[] portrait=[Box(.447,.162,.192,.201)];
        var samples=new List<Sample>{new("crew-cabin.jpg",Read("s114e6730"),group),new("crew-nine.jpg",Read("iss011e11403"),seated),new("crew-suits.jpg",Read("KSC-04pd1239"),suits),new("portrait.jpg",Read("jsc2025e068207_alt"),portrait),new("occluded-monochrome.jpg",Read("S65-66703"),[Box(.437,.202,.439,.331)]),new("occluded-profile.jpg",Read("iss036e006524"),[Box(.447,.259,.136,.240)]),new("dark-profile.jpg",Read("art002e014198"),[Box(.473,.360,.220,.360)])};
        static byte[] Render(byte[] source,int w,int h,Action<SKCanvas,SKBitmap>? draw=null){using var original=SKBitmap.Decode(source);using var b=new SKBitmap(w,h);using var c=new SKCanvas(b);c.Clear(SKColors.Gray);if(draw is null)c.DrawBitmap(original,new SKRect(0,0,w,h));else draw(c,original);using var encoded=b.Encode(SKEncodedImageFormat.Jpeg,95);return encoded.ToArray();}
        samples.Add(new("small-group.jpg",Render(samples[0].Bytes,320,212),group));
        samples.Add(new("tiny-group.jpg",Render(samples[0].Bytes,160,106),group));
        var upright=Render(samples[3].Bytes,640,800);
        // Construct raw pixels inverse to each EXIF transform; the expected corrected image stays upright.
        using(var normal=SKBitmap.Decode(upright))for(byte orientation=2;orientation<=8;orientation++){
            var rw=orientation>=5?800:640;var rh=orientation>=5?640:800;using var raw=new SKBitmap(rw,rh);
            var shape=new DecodedImage(rw,rh,orientation,[],"jpeg");
            for(var y=0;y<800;y++)for(var x=0;x<640;x++){var(sx,sy)=CanonicalPixels.SourceCoordinates(shape,x,y);raw.SetPixel(sx,sy,normal.GetPixel(x,y));}
            using var data=raw.Encode(SKEncodedImageFormat.Jpeg,95);samples.Add(new("portrait-exif-"+orientation+".jpg",VisualFixtures.OrientedJpeg(data.ToArray(),orientation),portrait));
        }
        samples.Add(new("portrait-dim.jpg",Render(upright,640,800,(c,b)=>{using var p=new SKPaint{ColorFilter=SKColorFilter.CreateColorMatrix([.3f,0,0,0,0,0,.3f,0,0,0,0,0,.3f,0,0,0,0,0,1,0])};c.DrawBitmap(b,new SKRect(0,0,640,800),p);}),portrait));
        // 20-degree image roll; annotation is the enclosing rectangle of the rotated original box.
        const double angle=20*Math.PI/180;var f=portrait[0];var corners=new[]{(f.X,f.Y),(f.X+f.Width,f.Y),(f.X,f.Y+f.Height),(f.X+f.Width,f.Y+f.Height)}.Select(p=>((Math.Cos(angle)*(p.Item1*640-320)-Math.Sin(angle)*(p.Item2*800-400)+320)/640,(Math.Sin(angle)*(p.Item1*640-320)+Math.Cos(angle)*(p.Item2*800-400)+400)/800)).ToArray();
        var rotated=Box(corners.Min(p=>p.Item1),corners.Min(p=>p.Item2),corners.Max(p=>p.Item1)-corners.Min(p=>p.Item1),corners.Max(p=>p.Item2)-corners.Min(p=>p.Item2));
        samples.Add(new("portrait-roll20.jpg",Render(upright,640,800,(c,b)=>{c.Translate(320,400);c.RotateDegrees(20);c.DrawBitmap(b,new SKRect(-320,-400,320,400));}),[rotated]));
        samples.Add(new("equipment-no-faces.jpg",Render(samples[0].Bytes,640,100,(c,b)=>c.DrawBitmap(b,new SKRect(0,0,1280,190),new SKRect(0,0,640,100))),[]));
        samples.Add(new("helmet-no-faces.jpg",Render(samples[3].Bytes,400,600,(c,b)=>c.DrawBitmap(b,new SKRect(0,1050,630,1900),new SKRect(0,0,400,600))),[]));
        samples.Add(new("face-like-object.jpg",VisualFixtures.Encode(400,400,(x,y)=>{var d=(x-200)*(x-200)+(y-200)*(y-200);return d<150*150?((x-145)*(x-145)+(y-155)*(y-155)<12*12||(x-255)*(x-255)+(y-155)*(y-155)<12*12||(y>255&&y<265&&x>140&&x<260)?SKColors.Black:SKColors.Yellow):SKColors.Gray;}),[]));
        samples.Add(new("texture-no-faces.jpg",VisualFixtures.Encode(400,300,VisualFixtures.Pattern),[]));
        var annotations=samples.Select(s=>new{s.Name,Sha256=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(s.Bytes)),s.Expected}).ToArray();
        File.WriteAllText(Path.Combine(root,"annotations.json"),JsonSerializer.Serialize(annotations,Json));
        var process=Process.GetCurrentProcess();process.Refresh();var baseline=process.WorkingSet64;var init=Stopwatch.StartNew();
        using var detector=new YuNetFaceProvider(model,.6);var initMs=init.Elapsed.TotalMilliseconds;
        var results=new List<(Sample Sample,FaceResult Result)>();var total=Stopwatch.StartNew();var cpu=process.TotalProcessorTime;var cold=0d;
        foreach(var sample in samples){var image=VisualFixtures.Read(sample.Bytes);var input=detector.Prepare(image,default);var clock=Stopwatch.StartNew();var result=await detector.DetectAsync(input,default);if(results.Count==0)cold=clock.Elapsed.TotalMilliseconds;FaceValidation.Validate(result);Assert.True(result.Status is FaceStatus.Complete or FaceStatus.NoFaces);results.Add((sample,result));}
        var allMs=total.Elapsed.TotalMilliseconds;process.Refresh();var cpuMs=(process.TotalProcessorTime-cpu).TotalMilliseconds;
        var inputWarm=detector.Prepare(VisualFixtures.Read(samples[0].Bytes),default);var warm=new List<double>();
        for(var n=0;n<20;n++){var clock=Stopwatch.StartNew();await detector.DetectAsync(inputWarm,default);warm.Add(clock.Elapsed.TotalMilliseconds);}
        using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>detector.DetectAsync(inputWarm,cancelled.Token));}
        Assert.Equal(7,(await detector.DetectAsync(inputWarm,default)).Faces.Count(f=>f.Score>=.7));
        var sweep=new List<object>();
        foreach(var threshold in new[]{.6,.7,.8,.9}){var tp=0;var fp=0;var fn=0;var overlaps=new List<double>();var rows=new List<object>();foreach(var(sample,result) in results){var unmatched=sample.Expected.ToList();var hits=0;var extra=0;foreach(var found in result.Faces.Where(f=>f.Score>=threshold).OrderByDescending(f=>f.Score)){var best=unmatched.OrderByDescending(e=>FaceValidation.IoU(found,e)).FirstOrDefault();var iou=best is null?0:FaceValidation.IoU(found,best);if(iou>=.5){hits++;unmatched.Remove(best!);overlaps.Add(iou);}else extra++;}tp+=hits;fp+=extra;fn+=unmatched.Count;rows.Add(new{sample.Name,TP=hits,FP=extra,FN=unmatched.Count});}sweep.Add(new{Threshold=threshold,TP=tp,FP=fp,FN=fn,Precision=(double)tp/Math.Max(1,tp+fp),Recall=(double)tp/(tp+fn),MeanIou=overlaps.Average(),MinimumIou=overlaps.Min(),Rows=rows});}
        // Actual-model orientation equivalence, multiple faces and meaningful five-point landmark positions.
        var normalFace=Assert.Single(results.Single(r=>r.Sample.Name=="portrait.jpg").Result.Faces,f=>f.Score>=.8);
        foreach(var r in results.Where(r=>r.Sample.Name.StartsWith("portrait-exif-"))){var face=Assert.Single(r.Result.Faces,f=>f.Score>=.8);Assert.True(FaceValidation.IoU(normalFace,face)>.90);Assert.Equal(5,face.Landmarks.Count);}
        FacePoint[] expectedPoints=[new(.483,.230),new(.572,.226),new(.528,.264),new(.492,.287),new(.562,.284)];
        Assert.Equal(5,normalFace.Landmarks.Count);var errors=normalFace.Landmarks.Zip(expectedPoints,(a,b)=>Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2))).ToArray();Assert.All(errors,e=>Assert.True(e<.035));
        Assert.Equal(7,results[0].Result.Faces.Count(f=>f.Score>=.8));
        using var workspace=new Fixture(preserve:true);foreach(var sample in samples)File.WriteAllBytes(Path.Combine(workspace.Archive,sample.Name),sample.Bytes);
        File.WriteAllBytes(Path.Combine(workspace.Archive,"malformed.jpg"),[1,2,3]);File.WriteAllBytes(Path.Combine(workspace.Archive,"unsupported.jpg"),"GIF89a-unqualified"u8.ToArray());File.WriteAllText(Path.Combine(workspace.Archive,"portrait.jpg.xmp"),"<fixture>unchanged companion</fixture>");
        var hashes=Directory.GetFiles(workspace.Archive).ToDictionary(p=>p,GeographicPackFiles.Hash);var files=new WindowsArchiveFileSystem();var source=workspace.Service(files).Register(workspace.Archive,"Public NASA face qualification");workspace.Store.Enqueue(source.Id);while(await workspace.Worker(files).RunNextAsync()){}
        long Size(){using var c=workspace.Connect();using var q=c.CreateCommand();q.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";q.ExecuteNonQuery();return new FileInfo(workspace.Store.DatabasePath).Length;}
        var before=Size();using var production=new YuNetFaceProvider(model);workspace.Store.EnqueueProcessing(source.Id,new("",false,false,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,faces:true,faceProfile:production.Profile);
        var worker=new ScanWorker(workspace.Store,files,workspace.Clock,faces:new FaceWorker(workspace.Store,files,new WindowsBinaryFiles(files),production));while(await worker.RunNextAsync()){}
        var after=Size();var inventory=workspace.Store.GetInventory(new()).Items;Assert.Equal(7,inventory.Single(i=>i.FileName=="crew-cabin.jpg").FaceCount);Assert.Equal(FaceStatus.Unsupported,inventory.Single(i=>i.FileName=="malformed.jpg").FaceState);Assert.Equal(FaceStatus.Unsupported,inventory.Single(i=>i.FileName=="unsupported.jpg").FaceState);
        Assert.All(hashes,p=>Assert.Equal(p.Value,GeographicPackFiles.Hash(p.Key)));
        File.WriteAllText(Path.Combine(root,"qualified-workspace.txt"),workspace.Catalogue);File.WriteAllText(Path.Combine(root,"qualified-original-hashes.json"),JsonSerializer.Serialize(hashes));
        var report=new{Model=production.Profile,SampleCount=samples.Count,AnnotatedFaces=samples.Sum(s=>s.Expected.Length),InitMs=initMs,ColdInferenceMs=cold,WarmMeanMs=warm.Average(),WarmUpperMedianMs=warm.Order().ElementAt(10),WarmP95Ms=warm.Order().ElementAt(18),SequentialIncludingDecodePrepareMs=allMs,ImagesPerSecond=samples.Count*1000/allMs,CpuMs=cpuMs,CpuOneCorePercent=cpuMs/allMs*100,LogicalProcessors=Environment.ProcessorCount,BaselineWorkingSet=baseline,WorkingSet=process.WorkingSet64,PeakWorkingSet=process.PeakWorkingSet64,ModelBytes=new FileInfo(model).Length,CatalogueBeforeBytes=before,CatalogueAfterBytes=after,CatalogueGrowthBytes=after-before,LandmarkNormalisedErrors=errors,Sweep=sweep,Results=results.Select(r=>new{r.Sample.Name,r.Result})};
        File.WriteAllText(Path.Combine(root,"qualification.json"),JsonSerializer.Serialize(report,Json));
    }
}
