using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class CatalogueScaleQualificationTests(ITestOutputHelper output)
{
    [IntegratedFact]
    public async Task Reused_vectors_inventory_ocr_and_target_selection_at_10k_and_100k()
    {
        var prior = Environment.GetEnvironmentVariable("PHOTOARCHIVE_SCALE_CATALOGUE")!;
        Assert.True(File.Exists(prior), "Configure the existing synthetic vector catalogue.");
        foreach (var count in new[] { 10_000, 100_000 })
        {
            using var fixture = new Fixture(preserve: true);
            if (count == 100_000)
            {
                using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=prior,Mode=SqliteOpenMode.ReadOnly }.ToString());
                using var destination = fixture.Connect();
                source.Open(); source.BackupDatabase(destination);
            }
            else
            {
                using var connection=fixture.Connect();
                using var attach=connection.CreateCommand();
                attach.CommandText="ATTACH DATABASE @prior AS prior";
                attach.Parameters.AddWithValue("@prior",prior);
                attach.ExecuteNonQuery();
                using var copy=connection.CreateCommand();
                copy.CommandText="""
                    INSERT INTO sources SELECT * FROM prior.sources;
                    INSERT INTO jobs SELECT * FROM prior.jobs;
                    INSERT INTO occurrences SELECT * FROM prior.occurrences ORDER BY row_id LIMIT 10000;
                    INSERT INTO semantic_inputs SELECT v.* FROM prior.semantic_inputs v
                        WHERE v.input_identity IN (SELECT input_identity FROM prior.semantic_runs WHERE occurrence_id IN (SELECT id FROM occurrences));
                    INSERT INTO semantic_runs SELECT r.* FROM prior.semantic_runs r WHERE r.occurrence_id IN (SELECT id FROM occurrences);
                    INSERT INTO semantic_current SELECT c.* FROM prior.semantic_current c WHERE c.occurrence_id IN (SELECT id FROM occurrences);
                    """;
                copy.ExecuteNonQuery();
            }
            using var store=new SqliteCatalogue(fixture.Catalogue,fixture.Clock);
            var space=new EmbeddingSpace("synthetic-random","1","none","synthetic",512);
            var profile=new OcrProfile("synthetic","1","none","eng","synthetic","synthetic");
            var synthetic = new OcrResult(OcrStatus.Complete,"SILVER WILLOW MARKET",[]);
            using(var connection=fixture.Connect())
            using(var transaction=connection.BeginTransaction())
            using(var seed=connection.CreateCommand())
            {
                seed.Transaction=transaction;
                seed.CommandText="""
                    UPDATE occurrences SET file_name='image-'||row_id||'.jpg',relative_path='image-'||row_id||'.jpg',
                        path_key='image-'||row_id||'.jpg';
                    INSERT INTO ocr_runs(job_id,occurrence_id,revision,profile,input_identity,result,status)
                        SELECT (SELECT MIN(id) FROM jobs),id,revision,@profile,'synthetic',@result,0 FROM occurrences;
                    INSERT INTO ocr_current SELECT occurrence_id,id FROM ocr_runs;
                    INSERT INTO ocr_text(rowid,text) SELECT id,'SILVER WILLOW MARKET' FROM ocr_runs;
                    """;
                seed.Parameters.AddWithValue("@profile",profile.Key);
                seed.Parameters.AddWithValue("@result",JsonSerializer.Serialize(synthetic));
                seed.ExecuteNonQuery();transaction.Commit();
            }
            var queries=new List<object>();
            double Time(Action action) { var start=Stopwatch.GetTimestamp();action();return Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
            for(var i=0;i<3;i++)
            {
                var inventory=Time(()=>Assert.Equal(100,store.GetInventory(new InventoryFilter()).Items.Count));
                var overview=Time(()=>Assert.True(store.GetOverview().Candidates>=count));
                var ocr=Time(()=>Assert.Equal(100,store.SearchOcr("SILVER WILLOW").Count));
                var semantic=Time(()=>Assert.Equal(30,store.SearchSemantic(space,Enumerable.Repeat(1f,512).ToArray()).Count));
                queries.Add(new { inventory,overview,ocr,semantic });
            }
            var sourceId=store.Sources()[0].Id;
            var scope=new DescriptionScope("",true,false,new("synthetic","1","ollama","1","synthetic",new string('a',64),null,0,true),new());
            var workflow=store.EnqueueProcessing(sourceId,scope,false,false,false,true,discover:false,
                embeddings:true,semanticSpace:space,ocr:true,ocrProfile:profile);
            var lease=store.Claim(ScanWorker.LeaseDuration)!;
            var selection=new List<double>();
            for(var i=0;i<3;i++) selection.Add(Time(()=>Assert.NotNull(store.NextDescription(lease).Target)));
            store.Control(workflow,JobAction.Cancel);
            using var measured=fixture.Connect();using var size=measured.CreateCommand();
            size.CommandText="SELECT (SELECT page_count FROM pragma_page_count())*(SELECT page_size FROM pragma_page_size())";
            var report=new { count,queries,TargetSelection=IntegratedQualificationTests.Summary(selection),StorageBytes=(long)size.ExecuteScalar()! };
            File.WriteAllText(Path.Combine(fixture.Base,"catalogue-scale-qualification.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions {WriteIndented=true}));
            output.WriteLine(JsonSerializer.Serialize(report));output.WriteLine(fixture.Base);
        }
    }
}
