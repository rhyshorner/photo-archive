using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class FacialScaleTests
{
    [Fact]
    public async Task Opt_in_exact_SQLite_retrieval_at_ten_and_hundred_thousand_synthetic_vectors()
    {
        if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_FACIAL_SCALE")!="1")return;
        using var f=new Fixture();f.Put("seed.jpg","synthetic scale metadata; no photographic inference");var files=new WindowsArchiveFileSystem();var source=f.Service(files).Register(f.Archive,"Synthetic facial scale");f.Store.Enqueue(source.Id);while(await f.Worker(files).RunNextAsync()){}
        var faceProfile=new FaceTests.Detector().Profile;var unused=new PhotoArchive.Application.AiExperiments.LocalModel("unused","1","local","unused","unused","",null,0,false);var scope=new PhotoArchive.Application.AiExperiments.DescriptionScope("",false,false,unused,new());
        f.Store.EnqueueProcessing(source.Id,scope,false,false,false,false,discover:false,faces:true,faceProfile:faceProfile);var lease=f.Store.Claim(ScanWorker.LeaseDuration)!;var target=f.Store.NextFace(lease).Target!;f.Store.SaveFace(lease,target,faceProfile,"synthetic",new(FaceStatus.Complete,[FaceTests.Face()]),false);f.Store.Finish(lease,false,null);var original=f.Store.ReadFace(target.OccurrenceId)!;
        var profile=new FacialProfile("synthetic-scale-NOT-model-output","fixture","test","synthetic","synthetic",128,"synthetic");var job=f.Store.EnqueueProcessing(source.Id,scope,false,false,false,false,discover:false,facial:true,facialProfile:profile);lease=f.Store.Claim(ScanWorker.LeaseDuration)!;f.Store.Finish(lease,false,null);
        var report=new List<object>();var random=new Random(1729);long firstFace=0;var previous=0;
        foreach(var count in new[]{10000,100000}){
            using(var c=f.Connect())using(var transaction=c.BeginTransaction()){
                SqliteCommand Q(string sql){var q=c.CreateCommand();q.Transaction=transaction;q.CommandText=sql;return q;}
                using var occurrence=Q("INSERT INTO occurrences(id,source_id,binding,path_key,relative_path,file_name,extension,format,size,created_ticks,modified_ticks,attributes,first_seen,last_seen,revision,last_job) SELECT @id,source_id,binding,@path,@path,@path,extension,format,size,created_ticks,modified_ticks,attributes,first_seen,last_seen,revision,last_job FROM occurrences WHERE id=@base");occurrence.Parameters.AddWithValue("@id","");occurrence.Parameters.AddWithValue("@path","");occurrence.Parameters.AddWithValue("@base",target.OccurrenceId.ToString("N"));
                using var faceRun=Q("INSERT INTO face_runs(job_id,occurrence_id,revision,profile,input_identity,result,status,created_at) SELECT job_id,@id,revision,profile,input_identity,result,status,created_at FROM face_runs WHERE id=@base RETURNING id");faceRun.Parameters.AddWithValue("@id","");faceRun.Parameters.AddWithValue("@base",original.Run);
                using var detection=Q("INSERT INTO face_detections(run_id,detection_id,record_json) VALUES(@run,@key,@json) RETURNING id");detection.Parameters.AddWithValue("@run",0L);detection.Parameters.AddWithValue("@key",FaceTests.Face().Id);detection.Parameters.AddWithValue("@json",JsonSerializer.Serialize(FaceTests.Face()));
                using var facialRun=Q("INSERT INTO facial_runs(job_id,occurrence_id,revision,detection_run,profile,status,results,created_at) VALUES(@job,@id,1,@run,@profile,0,'[]',0) RETURNING id");facialRun.Parameters.AddWithValue("@job",job);facialRun.Parameters.AddWithValue("@id","");facialRun.Parameters.AddWithValue("@run",0L);facialRun.Parameters.AddWithValue("@profile",profile.Key);
                using var vector=Q("INSERT INTO facial_vectors(run_id,face_id,input_identity,status,dimensions,representation,vector) VALUES(@run,@face,@input,0,128,@representation,@vector)");vector.Parameters.AddWithValue("@run",0L);vector.Parameters.AddWithValue("@face",0L);vector.Parameters.AddWithValue("@input","");vector.Parameters.AddWithValue("@representation",profile.Representation);vector.Parameters.Add("@vector",SqliteType.Blob);
                using var pointers=Q("INSERT INTO face_current VALUES(@id,@face);INSERT INTO facial_current VALUES(@id,@facial)");pointers.Parameters.AddWithValue("@id","");pointers.Parameters.AddWithValue("@face",0L);pointers.Parameters.AddWithValue("@facial",0L);
                for(var n=previous;n<count;n++){
                    var id=Guid.NewGuid().ToString("N");occurrence.Parameters["@id"].Value=id;occurrence.Parameters["@path"].Value="synthetic-"+n+".jpg";occurrence.ExecuteNonQuery();faceRun.Parameters["@id"].Value=id;var fr=(long)faceRun.ExecuteScalar()!;detection.Parameters["@run"].Value=fr;var fd=(long)detection.ExecuteScalar()!;if(firstFace==0)firstFace=fd;
                    facialRun.Parameters["@id"].Value=id;facialRun.Parameters["@run"].Value=fr;var er=(long)facialRun.ExecuteScalar()!;var values=new float[128];for(var d=0;d<128;d++)values[d]=(float)(random.NextDouble()*2-1);values=SemanticVectors.Normalise(values,128);
                    vector.Parameters["@run"].Value=er;vector.Parameters["@face"].Value=fd;vector.Parameters["@input"].Value="synthetic-vector-"+n;vector.Parameters["@vector"].Value=SemanticVectors.Encode(values);vector.ExecuteNonQuery();pointers.Parameters["@id"].Value=id;pointers.Parameters["@face"].Value=fr;pointers.Parameters["@facial"].Value=er;pointers.ExecuteNonQuery();
                }transaction.Commit();
            }
            previous=count;var service=new FacialSimilarity(f.Store);var process=Process.GetCurrentProcess();process.Refresh();var memory=process.WorkingSet64;var clock=Stopwatch.StartNew();var matches=await service.FindAsync(firstFace,20);var firstMs=clock.Elapsed.TotalMilliseconds;Assert.Equal(20,matches.Count);Assert.DoesNotContain(matches,m=>m.Face==firstFace);clock.Restart();var second=await service.FindAsync(firstFace,20);var repeatMs=clock.Elapsed.TotalMilliseconds;Assert.Equal(matches,second);
            var query=await f.Store.EligibleFaceAsync(firstFace,default);var expected=new PriorityQueue<long,(double,long)>();await foreach(var candidate in f.Store.FacialCandidatesAsync(profile,default)){if(candidate.Face==firstFace)continue;var score=SemanticVectors.Cosine(query.Vector,candidate.Vector);expected.Enqueue(candidate.Face,(score,-candidate.Face));if(expected.Count>20)expected.Dequeue();}Assert.Equal(expected.UnorderedItems.OrderByDescending(x=>x.Priority.Item1).ThenBy(x=>x.Element).Select(x=>x.Element),matches.Select(x=>x.Face));
            using var connection=f.Connect();using var checkpoint=connection.CreateCommand();checkpoint.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";checkpoint.ExecuteNonQuery();using var size=connection.CreateCommand();size.CommandText="SELECT SUM(length(vector)) FROM facial_vectors";var bytes=(long)size.ExecuteScalar()!;Assert.Equal(count*128L*4,bytes);process.Refresh();report.Add(new{Count=count,Dimensions=128,FirstRetrievalMs=firstMs,RepeatRetrievalMs=repeatMs,VectorBytes=bytes,CatalogueBytes=new FileInfo(f.Store.DatabasePath).Length,WorkingSetBefore=memory,WorkingSetAfter=process.WorkingSet64,PeakWorkingSet=process.PeakWorkingSet64});
        }
        var output=Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!,"phase6b","scale.json");File.WriteAllText(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    }
}
