using System.Diagnostics;
using System.Text.Json;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class IntegratedRecoveryQualificationTests(ITestOutputHelper output)
{
    [IntegratedFact]
    public async Task Desktop_termination_preserves_cursor_and_recovers_expired_ocr_lease()
    {
        using var fixture=new Fixture(preserve:true);
        for(var i=0;i<16;i++)
            File.WriteAllBytes(Path.Combine(fixture.Archive,$"fixture-{i:D2}.png"),VisualFixtures.Encode(450+i,300,VisualFixtures.Pattern));
        var before=DiscoveryTests.Snapshot(fixture.Archive);
        var files=new WindowsArchiveFileSystem();
        using var store=new SqliteCatalogue(fixture.Catalogue,TimeProvider.System);
        var source=new InventoryService(store,files,TimeProvider.System).Register(fixture.Archive,"Crash recovery synthetic");
        var provider=new TesseractOcrProvider(TesseractOcrProvider.ConfiguredData!,Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_HOST")!,TesseractOcrProvider.EnglishDigest);
        var scope=new DescriptionScope("",false,false,new("unused","1","unused","unused","unused","",null,0,false),new());
        var workflow=store.EnqueueProcessing(source.Id,scope,false,false,false,false,ocr:true,ocrProfile:provider.Profile);
        Process Start()
        {
            var info=new ProcessStartInfo(Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_HOST")!)
            { UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden };
            info.ArgumentList.Add("--workspace");info.ArgumentList.Add(fixture.Catalogue);
            info.Environment.Remove("PHOTOARCHIVE_CLIP_MODEL");
            return Process.Start(info)!;
        }
        long completed=0;long peak=0;
        using(var desktop=Start())
        {
            try
            {
                var limit=Stopwatch.StartNew();
                while(limit.Elapsed<TimeSpan.FromSeconds(25))
                {
                    var ocr=store.ProcessingJobs(workflow).Last();
                    if(!desktop.HasExited){desktop.Refresh();peak=Math.Max(peak,desktop.WorkingSet64);}
                    if(ocr.Candidates>=2 && ocr.State==JobState.Running){completed=ocr.Candidates;break;}
                    Assert.False(desktop.HasExited,"Desktop exited before processing.");
                    await Task.Delay(100);
                }
                Assert.InRange(completed,2,15);
            }
            finally { if(!desktop.HasExited)desktop.Kill(entireProcessTree:true);await desktop.WaitForExitAsync(); }
        }
        // Expire only this synthetic catalogue's dead lease, avoiding a 30-second idle wait.
        using(var connection=fixture.Connect())using(var expire=connection.CreateCommand())
        {expire.CommandText="UPDATE jobs SET lease_until=0 WHERE state=1";expire.ExecuteNonQuery();}
        using(var desktop=Start())
        {
            try
            {
                var limit=Stopwatch.StartNew();
                while(store.ProcessingJobs(workflow).Last().State!=JobState.Completed && limit.Elapsed<TimeSpan.FromSeconds(35))
                {Assert.False(desktop.HasExited);await Task.Delay(200);}
                Assert.Equal(JobState.Completed,store.ProcessingJobs(workflow).Last().State);
            }
            finally { if(!desktop.HasExited)desktop.Kill(entireProcessTree:true);await desktop.WaitForExitAsync(); }
        }
        using(var connection=fixture.Connect())using(var count=connection.CreateCommand())
        {count.CommandText="SELECT COUNT(*) FROM ocr_runs";Assert.Equal(16L,(long)count.ExecuteScalar()!);}
        Assert.Equal(before,DiscoveryTests.Snapshot(fixture.Archive));
        File.WriteAllText(Path.Combine(fixture.Base,"desktop-recovery.json"),JsonSerializer.Serialize(new { completed,DesktopPeakBytes=peak,TotalResults=16,SimulatedLeaseExpiry=true }));
        output.WriteLine($"Recovered after {completed} durable results, desktop peak {peak} bytes; {fixture.Base}");
    }
}
