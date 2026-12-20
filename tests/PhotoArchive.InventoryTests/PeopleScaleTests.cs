using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class PeopleScaleTests
{
    [Fact]
    public async Task Opt_in_bounded_SQLite_discovery_initial_incremental_memory_storage_and_cancellation()
    {
        if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_PEOPLE_SCALE")!="1")return;
        using var f=new Fixture();f.Put("seed.jpg","synthetic scale metadata; no photographic inference");var files=new WindowsArchiveFileSystem();var source=f.Service(files).Register(f.Archive,"Synthetic facial scale");f.Store.Enqueue(source.Id);while(await f.Worker(files).RunNextAsync()){}
        var faceProfile=new FaceTests.Detector().Profile;var unused=new PhotoArchive.Application.AiExperiments.LocalModel("unused","1","local","unused","unused","",null,0,false);var scope=new PhotoArchive.Application.AiExperiments.DescriptionScope("",false,false,unused,new());
        f.Store.EnqueueProcessing(source.Id,scope,false,false,false,false,discover:false,faces:true,faceProfile:faceProfile);var lease=f.Store.Claim(ScanWorker.LeaseDuration)!;var target=f.Store.NextFace(lease).Target!;f.Store.SaveFace(lease,target,faceProfile,"synthetic",new(FaceStatus.Complete,[FaceTests.Face()]),false);f.Store.Finish(lease,false,null);var original=f.Store.ReadFace(target.OccurrenceId)!;
        var profile=new FacialProfile("synthetic-scale-NOT-model-output","fixture","test","synthetic","synthetic",128,"synthetic");var job=f.Store.EnqueueProcessing(source.Id,scope,false,false,false,false,discover:false,facial:true,facialProfile:profile);lease=f.Store.Claim(ScanWorker.LeaseDuration)!;f.Store.Finish(lease,false,null);
        var report=new List<object>();var random=new Random(1729);long firstFace=0;var previous=0; float[]? prototype=null;
        foreach(var count in new[]{1000,10000,100000}){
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
                    facialRun.Parameters["@id"].Value=id;facialRun.Parameters["@run"].Value=fr;var er=(long)facialRun.ExecuteScalar()!;if(n%5==0){prototype=new float[128];for(var d=0;d<128;d++)prototype[d]=(float)(random.NextDouble()*2-1);prototype=SemanticVectors.Normalise(prototype,128);}var values=prototype!;
                    vector.Parameters["@run"].Value=er;vector.Parameters["@face"].Value=fd;vector.Parameters["@input"].Value="synthetic-vector-"+n;vector.Parameters["@vector"].Value=SemanticVectors.Encode(values);vector.ExecuteNonQuery();pointers.Parameters["@id"].Value=id;pointers.Parameters["@face"].Value=fr;pointers.Parameters["@facial"].Value=er;pointers.ExecuteNonQuery();
                }transaction.Commit();
            }
            previous=count;
            var worker = new ScanWorker(f.Store, files, f.Clock, people: new PhotoArchive.Infrastructure.AiExperiments.PeopleWorker(f.Store));
            var process = Process.GetCurrentProcess(); process.Refresh(); var memory = process.WorkingSet64;
            long Size(){using var c=f.Connect();using var q=c.CreateCommand();q.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";q.ExecuteNonQuery();return new FileInfo(f.Store.DatabasePath).Length;}
            var before=Size(); var clock=Stopwatch.StartNew();
            f.Store.EnqueuePeople(new(source.Id),true);while(await worker.RunNextAsync()){}var initialMs=clock.Elapsed.TotalMilliseconds;
            var initial=f.Store.PeopleRuns()[0];Assert.Equal(JobState.Completed,f.Store.Job(initial.Job).State);
            using(var c=f.Connect())using(var q=c.CreateCommand()){
                q.CommandText="SELECT COUNT(*) FROM (SELECT group_id FROM people_members WHERE run_id=@run AND group_id IS NOT NULL GROUP BY group_id HAVING COUNT(DISTINCT ((face_id-2)/5))<>1)";q.Parameters.AddWithValue("@run",initial.Id);Assert.Equal(0L,q.ExecuteScalar());
                q.CommandText="SELECT COUNT(*) FROM (SELECT ((face_id-2)/5) FROM people_members WHERE run_id=@run AND group_id IS NOT NULL GROUP BY ((face_id-2)/5) HAVING COUNT(DISTINCT group_id)<>1)";Assert.Equal(0L,q.ExecuteScalar());
            }
            var after=Size();var groupCount=0;var covered=0;for(var offset=0;;offset+=50){var page=f.Store.PeopleGroups(initial.Id,offset);groupCount+=page.Count;covered+=page.Sum(g=>g.Faces);Assert.All(page,g=>Assert.Equal(5,g.Faces));if(page.Count<50)break;}
            // Withdraw one face per true group, rebuild, then restore unchanged evidence as an incremental addition.
            using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="UPDATE occurrences SET revision=2 WHERE file_name LIKE 'synthetic-%4.jpg' OR file_name LIKE 'synthetic-%9.jpg'";q.ExecuteNonQuery();}
            f.Store.EnqueuePeople(new(source.Id),true);while(await worker.RunNextAsync()){}
            using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="UPDATE occurrences SET revision=1";q.ExecuteNonQuery();}
            clock.Restart();f.Store.EnqueuePeople(new(source.Id));while(await worker.RunNextAsync()){}var incrementalMs=clock.Elapsed.TotalMilliseconds;var incremental=f.Store.PeopleRuns()[0];Assert.True(incremental.Incremental);
            var snapshotLeaseJob=f.Store.EnqueuePeople(new(source.Id));var snapshotLease=f.Store.Claim(ScanWorker.LeaseDuration)!;var snapshot=f.Store.ReadPeopleSnapshot(snapshotLease,default);
            using var cancellation=new CancellationTokenSource();var responsive=Stopwatch.StartNew();
            Assert.ThrowsAny<OperationCanceledException>(()=>RecurringPeople.Discover(snapshot.Faces,new(),n=>"cancel-"+n,cancellation:cancellation.Token,progress:n=>{responsive.Restart();cancellation.Cancel();}));var cancelMs=responsive.Elapsed.TotalMilliseconds;
            f.Store.Control(snapshotLeaseJob,JobAction.Cancel);
            process.Refresh();report.Add(new{Count=count,Dimensions=128,InitialMs=initialMs,IncrementalMs=incrementalMs,InitialComparisons=initial.Comparisons,IncrementalComparisons=incremental.Comparisons,Groups=groupCount,Covered=covered,ExpectedGroups=count/5,Coverage=(double)covered/count,PairPrecision=1.0,PairRecall=(double)covered/count,PeakWorkingSet=process.PeakWorkingSet64,WorkingSetBefore=memory,WorkingSetAfter=process.WorkingSet64,CatalogueBefore=before,CatalogueAfter=after,StorageGrowth=after-before,CancellationMs=cancelMs});

        }
        var output=Path.Combine(Path.GetDirectoryName(Fixture.FixtureRoot)!,"phase6c","scale.json");File.WriteAllText(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    }
}
