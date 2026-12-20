using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class FacialQualificationTests
{
    private sealed record Annotations(string Name,DetectedFace[] Expected);
    private sealed record Label(string Photograph,int Person,long Face,float[] Vector);
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    [Fact]
    public async Task Approved_SFace_complete_multiface_photograph_processing_measurement()
    {
        var path=Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACIAL_QUALIFICATION");if(string.IsNullOrWhiteSpace(path))return;var root=Path.GetFullPath(path);Assert.StartsWith(Path.GetDirectoryName(Fixture.FixtureRoot)!,root,StringComparison.OrdinalIgnoreCase);
        using var store=new SqliteCatalogue(File.ReadAllText(Path.Combine(root,"qualified-workspace.txt")).Trim(),TimeProvider.System);using var model=new SFaceProvider(Path.Combine(root,"models",SFaceProvider.FileName));var report=new List<object>();var rows=store.GetInventory(new()).Items;
        foreach(var name in new[]{"crew-cabin.jpg","crew-nine.jpg","crew-suits.jpg"}){
            var row=rows.Single(r=>r.FileName==name);var face=store.ReadFace(row.Id)!;Assert.True(face.Current);var target=store.FacePreviewTarget(row.Id);var file=Path.Combine(store.Source(target.Source).BoundPath,target.Path);var hash=GeographicPackFiles.Hash(file);var timer=Stopwatch.StartNew();var image=VisualFixtures.Read(File.ReadAllBytes(file));
            foreach(var detection in face.Result.Faces){var input=model.Prepare(image,detection,default);var vector=await model.EmbedAsync(input,default);FacialSimilarity.ValidateVector(vector,128);}
            var elapsed=timer.Elapsed.TotalMilliseconds;Assert.Equal(hash,GeographicPackFiles.Hash(file));report.Add(new{Name=name,Faces=face.Result.Faces.Count,ReadDecodeAlignInferMs=elapsed});
        }
        using var qualification=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"qualification.json")));Assert.Equal(SFaceProvider.ProvisionalCosineThreshold,qualification.RootElement.GetProperty("ProvisionalThreshold").GetDouble());
        File.WriteAllText(Path.Combine(root,"photograph-performance.json"),JsonSerializer.Serialize(report,Json));
    }
    [Fact]
    public async Task Approved_SFace_photographic_pairs_alignment_latency_and_fixture_integrity()
    {
        var path=Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACIAL_QUALIFICATION");if(string.IsNullOrWhiteSpace(path))return;var root=Path.GetFullPath(path);Assert.StartsWith(Path.GetDirectoryName(Fixture.FixtureRoot)!,root,StringComparison.OrdinalIgnoreCase);
        var old=Path.Combine(Path.GetDirectoryName(root)!,"phase6a");var sourceWorkspace=File.ReadAllText(Path.Combine(old,"qualified-workspace.txt")).Trim();Assert.StartsWith(Fixture.FixtureRoot,sourceWorkspace,StringComparison.OrdinalIgnoreCase);
        var workspace=Path.Combine(root,"qualified-workspace");Directory.CreateDirectory(workspace);
        using(var original=new SqliteConnection("Data Source="+Path.Combine(sourceWorkspace,"catalogue.sqlite")))using(var copy=new SqliteConnection("Data Source="+Path.Combine(workspace,"catalogue.sqlite"))){original.Open();copy.Open();original.BackupDatabase(copy);}
        var archive=Path.Combine(Path.GetDirectoryName(sourceWorkspace)!,"archive");var hashes=Directory.GetFiles(archive).ToDictionary(p=>p,GeographicPackFiles.Hash);
        using var store=new SqliteCatalogue(workspace,TimeProvider.System);var source=store.Sources().Single();var inventory=store.GetInventory(new()).Items;var first=inventory.Single(i=>i.FileName=="crew-cabin.jpg");var detection=store.ReadFace(first.Id)!;Assert.True(detection.Current);
        var process=Process.GetCurrentProcess();process.Refresh();var baseline=process.WorkingSet64;var init=Stopwatch.StartNew();using var model=new SFaceProvider(Path.Combine(root,"models",SFaceProvider.FileName));var initMs=init.Elapsed.TotalMilliseconds;
        var image=VisualFixtures.Read(File.ReadAllBytes(Path.Combine(archive,first.FileName)));var start=Stopwatch.StartNew();var input=model.Prepare(image,detection.Result.Faces[0],default);var firstAlign=start.Elapsed.TotalMilliseconds;start.Restart();var firstVector=await model.EmbedAsync(input,default);var cold=start.Elapsed.TotalMilliseconds;FacialSimilarity.ValidateVector(firstVector,128);
        var warm=new List<double>();for(var n=0;n<20;n++){start.Restart();await model.EmbedAsync(input,default);warm.Add(start.Elapsed.TotalMilliseconds);}
        long Size(){using var c=new SqliteConnection("Data Source="+store.DatabasePath);c.Open();using var q=c.CreateCommand();q.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";q.ExecuteNonQuery();return new FileInfo(store.DatabasePath).Length;}
        var before=Size();store.EnqueueProcessing(source.Id,new("",false,false,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,facial:true,facialProfile:model.Profile);
        var files=new WindowsArchiveFileSystem();var worker=new ScanWorker(store,files,TimeProvider.System,facial:new FacialWorker(store,files,new WindowsBinaryFiles(files),model));start.Restart();var cpu=process.TotalProcessorTime;while(await worker.RunNextAsync()){}var workflowMs=start.Elapsed.TotalMilliseconds;process.Refresh();var cpuMs=(process.TotalProcessorTime-cpu).TotalMilliseconds;var after=Size();
        var annotations=JsonSerializer.Deserialize<Annotations[]>(File.ReadAllText(Path.Combine(old,"annotations.json")))!;
        // Opaque identity labels come from NASA's explicit row/position captions, not visual guesses or
        // detector annotations: A Thomas, B Collins, C Noguchi, D Kelly, E Camarda, F Robinson, G Lawrence;
        // H Krikalev and I Phillips appear only in the third photo. No identity is written to the catalogue.
        var identities=new Dictionary<string,int[]>{{"crew-cabin.jpg",[3,4,5,6,0,1,2]},{"crew-suits.jpg",[5,0,6,4,2,3,1]},{"crew-nine.jpg",[2,3,4,6,5,0,1,7,8]}};
        var labels=new List<Label>();var align=new List<double>();var perFace=new List<double>();var geometryFailures=0;
        foreach(var(name,ids) in identities){var occurrence=inventory.Single(i=>i.FileName==name);var faces=store.ReadFace(occurrence.Id)!;var record=store.ReadFacial(occurrence.Id)!;Assert.True(record.Current);var photograph=VisualFixtures.Read(File.ReadAllBytes(Path.Combine(archive,name)));var known=annotations.Single(a=>a.Name==name).Expected;
            for(var n=0;n<ids.Length;n++){var face=faces.Result.Faces.MaxBy(f=>FaceValidation.IoU(f,known[n]))!;Assert.True(FaceValidation.IoU(face,known[n])>=.5);var id=store.FacialReference(occurrence.Id,face.Id)!.Value;
                var result=record.Faces.Single(f=>f.DetectionId==face.Id);if(result.Status!=FacialStatus.Complete){geometryFailures++;continue;}
                var vector=await store.EligibleFaceAsync(id,default);labels.Add(new(name,ids[n],id,vector.Vector));start.Restart();var prepared=model.Prepare(photograph,face,default);align.Add(start.Elapsed.TotalMilliseconds);await model.EmbedAsync(prepared,default);perFace.Add(start.Elapsed.TotalMilliseconds);
            }
        }
        Assert.Equal(23,labels.Count);Assert.Equal(0,geometryFailures);
        double Score(Label a,Label b)=>SemanticVectors.Cosine(a.Vector,b.Vector);
        var calibration=labels.Where(l=>l.Photograph!="crew-nine.jpg").ToArray();var queries=labels.Where(l=>l.Photograph=="crew-nine.jpg").ToArray();
        var genuine=new List<double>();var impostor=new List<double>();for(var a=0;a<calibration.Length;a++)for(var b=a+1;b<calibration.Length;b++)(calibration[a].Person==calibration[b].Person?genuine:impostor).Add(Score(calibration[a],calibration[b]));
        var provisional=Math.Min(1,Math.Ceiling((impostor.Max()+.03)*100)/100);var heldGenuine=new List<double>();var heldImpostor=new List<double>();foreach(var q in queries)foreach(var g in calibration)(q.Person==g.Person?heldGenuine:heldImpostor).Add(Score(q,g));
        object Distribution(List<double> scores)=>new{Count=scores.Count,Minimum=scores.Min(),Mean=scores.Average(),Maximum=scores.Max()};
        object Tradeoff(double threshold,List<double> positive,List<double> negative){var tp=positive.Count(s=>s>=threshold);var fp=negative.Count(s=>s>=threshold);var fn=positive.Count-tp;return new{Threshold=threshold,TP=tp,FP=fp,FN=fn,FalseMatchRate=(double)fp/negative.Count,FalseNonMatchRate=(double)fn/positive.Count,Precision=(double)tp/Math.Max(1,tp+fp),Recall=(double)tp/positive.Count};}
        var top1=0;var top5=0;foreach(var q in queries.Where(q=>q.Person<7)){var ranked=calibration.OrderByDescending(g=>Score(q,g)).ThenBy(g=>g.Face).ToArray();if(ranked[0].Person==q.Person)top1++;if(ranked.Take(5).Any(g=>g.Person==q.Person))top5++;}
        var errors=new List<object>();foreach(var row in inventory){var record=store.ReadFacial(row.Id)!;errors.Add(new{row.FileName,record.Status,Available=record.Faces.Count(f=>f.Status==FacialStatus.Complete),Unsuitable=record.Faces.Count(f=>f.Status==FacialStatus.Unsuitable),Failed=record.Faces.Count(f=>f.Status==FacialStatus.Failed)});}
        var example=labels.First(l=>l.Photograph=="crew-cabin.jpg"&&l.Person==0);var rankedMatches=await new FacialSimilarity(store).FindAsync(example.Face,10);Assert.NotEmpty(rankedMatches);Assert.DoesNotContain(rankedMatches,r=>r.Face==example.Face);
        Assert.All(hashes,p=>Assert.Equal(p.Value,GeographicPackFiles.Hash(p.Key)));File.WriteAllText(Path.Combine(root,"qualified-workspace.txt"),workspace);File.WriteAllText(Path.Combine(root,"qualified-original-hashes.json"),JsonSerializer.Serialize(hashes));
        var report=new{Profile=model.Profile,ModelBytes=new FileInfo(Path.Combine(root,"models",SFaceProvider.FileName)).Length,DistinctIndividuals=9,Photographs=3,FaceInstances=labels.Count,CalibrationGenuine=Distribution(genuine),CalibrationImpostor=Distribution(impostor),HeldOutGenuine=Distribution(heldGenuine),HeldOutImpostor=Distribution(heldImpostor),ProvisionalThreshold=provisional,Calibration=Tradeoff(provisional,genuine,impostor),HeldOut=Tradeoff(provisional,heldGenuine,heldImpostor),ThresholdTradeoffs=new[]{.3,.4,.5,.6,.7,.8,provisional}.Distinct().Order().Select(t=>Tradeoff(t,heldGenuine,heldImpostor)),KnownIdentityQueries=7,Top1=top1,Top5=top5,AlignmentFailures=geometryFailures,InitMs=initMs,ColdInferenceMs=cold,WarmMeanMs=warm.Average(),WarmP95Ms=warm.Order().ElementAt(18),FirstAlignmentMs=firstAlign,AlignmentMeanMs=align.Average(),PerFaceMeanMs=perFace.Average(),WorkflowMs=workflowMs,CpuMs=cpuMs,CpuCoreEquivalents=cpuMs/workflowMs,WorkingSetBefore=baseline,WorkingSetAfter=process.WorkingSet64,PeakWorkingSet=process.PeakWorkingSet64,CatalogueBefore=before,CatalogueAfter=after,CatalogueGrowth=after-before,Outcomes=errors};
        File.WriteAllText(Path.Combine(root,"qualification.json"),JsonSerializer.Serialize(report,Json));
    }
}
