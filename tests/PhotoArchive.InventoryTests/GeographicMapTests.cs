using System.Diagnostics;
using System.Text.Json;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Places;
using PhotoArchive.Infrastructure.Geography;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class GeographicMapTests(ITestOutputHelper output)
{
    private static Guid Id(int n)=>new(n,0,0,new byte[8]);
    [Fact]
    public void Navigation_projection_wrap_poles_and_fit_preserve_bounded_coordinates()
    {
        var view=new MapView(0,179,8);var at=view.At(.7,.3);var zoom=view.Scale(2,.7,.3);var after=zoom.At(.7,.3);
        Assert.Equal(at.Latitude,after.Latitude,8);Assert.Equal(at.Longitude,after.Longitude,8);Assert.True(view.Box.West>view.Box.East);
        var points=new[]{new MapCoordinate(1,179.9),new MapCoordinate(-1,-179.9),new MapCoordinate(0,175)};var fit=MapView.FitPoints(points);
        Assert.True(fit.Zoom>10);Assert.All(points,p=>{var projected=fit.Project(p.Latitude,p.Longitude);Assert.InRange(projected.X,0,1);Assert.InRange(projected.Y,0,1);});
        foreach(var lat in new[]{-90d,90d}){var polar=new MapView(lat,0,64).Normalised();Assert.InRange(polar.Box.South,-90,90);Assert.InRange(polar.Box.North,-90,90);}
        var circle=MapView.Circle(89,179,100_000);Assert.Equal(97,circle.Count);Assert.All(circle,p=>GeographicMath.ValidateCoordinate(p.Latitude,p.Longitude));
        Assert.Equal(new GeographicBox(-90,-180,90,180),new MapView().Box);Assert.Equal(4096,new MapView().Scale(1e9).Zoom);
    }
    [Fact]
    public async Task Indexed_clusters_pages_dates_places_and_ineligible_gps_are_consistent()
    {
        using var f=new Fixture();var source=ContextualLocationTests.Seed(f,120);
        for(var n=1;n<=120;n++)TemporalLocationTests.Save(f,Id(n),TemporalLocationTests.Record(Id(n),300,true,latitude:n%2==0?-33.8731:1,longitude:n%2==0?151.2062:179.9));
        await f.Store.RebuildGeographyAsync();var world=new GeographicQuery(Box:new(-90,-180,90,180),Recursive:true);
        Assert.Equal(120,f.Store.MapClusters(world).Sum(c=>c.Count));
        foreach(var cluster in f.Store.MapClusters(world))Assert.Equal(cluster.Count,f.Store.SearchGeography(world with {Box=cluster.Box,Size=200}).Items.Count);
        Assert.Empty(f.Store.MapClusters(world with {Source=Guid.NewGuid()}));
        var all=new List<Guid>();long? cursor=0;do{var page=f.Store.SearchGeography(world with { After=cursor??0,Size=17 });all.AddRange(page.Items.Select(i=>i.Occurrence));cursor=page.Next;}while(cursor.HasValue);
        Assert.Equal(120,all.Distinct().Count());
        var dateLine=world with {Box=new(-2,179,2,-179)};Assert.Equal(60,f.Store.MapClusters(dateLine).Sum(c=>c.Count));
        var direct=world with {Recursive=false};Assert.Equal(f.Store.SearchGeography(direct with {Size=200}).Items.Count,f.Store.MapClusters(direct).Sum(c=>c.Count));
        var place=f.Store.SavePlace(new(Guid.NewGuid(),"Fictional map park",null,null,["Lantern grounds"],new(-33.8731,151.2062,500),null,false,0,0,default,default));
        f.Store.DecidePlaces(place.Id,[Id(2)],PlaceDecision.Confirmed);
        var filtered=world with {Browse=new(Place:place.Id)};Assert.Equal(1,f.Store.MapClusters(filtered).Sum(c=>c.Count));
        Assert.Single(f.Store.SearchGeography(filtered).Items);Assert.Single(f.Store.MapPlaces(new(-34,150,-33,152)));
        Assert.Equal(1,f.Store.MapClusters(world with {Browse=new(Name:"Lantern grounds")}).Sum(c=>c.Count));
        using(var c=f.Connect())using(var q=c.CreateCommand()) {q.CommandText="UPDATE metadata_current SET capture_date='2026-12-18T12:05:00' WHERE occurrence_id=@id";q.Parameters.AddWithValue("@id",Id(2).ToString("N"));q.ExecuteNonQuery();}
        Assert.Equal(1,f.Store.MapClusters(world with {Browse=new(new(2026,12,18),new(2026,12,18))}).Sum(c=>c.Count));
        Assert.Empty(f.Store.MapClusters(world with {Browse=new(new(2026,12,19))}));
        using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="UPDATE geographic_current SET projection_version=0 WHERE occurrence_id=@id";q.Parameters.AddWithValue("@id",Id(2).ToString("N"));q.ExecuteNonQuery();}
        Assert.Equal(119,f.Store.MapClusters(world).Sum(c=>c.Count));Assert.Contains(f.Store.MapUnlocated(world,MapEvidence.Stale).Items,p=>p.Occurrence==Id(2));
        f.Store.DecidePlaces(place.Id,[Id(4)],PlaceDecision.Confirmed);f.Store.SavePlace(place with {Definition=place.Definition with {RadiusMetres=1}});
        Assert.Contains(f.Store.MapUnlocated(world,MapEvidence.Stale).Items,p=>p.Occurrence==Id(4));Assert.True(f.Store.ReadGeography(Id(4))!.Current);
        using var cancel=new CancellationTokenSource();cancel.Cancel();Assert.Throws<OperationCanceledException>(()=>f.Store.MapClusters(world,cancel.Token));
        Assert.Throws<ArgumentException>(()=>f.Store.MapClusters(world with {Folder="../private"}));
    }
    [Fact]
    public async Task Unlocated_associations_and_inference_never_become_precise_markers()
    {
        using var f=new Fixture();var source=ContextualLocationTests.Seed(f);await f.Store.RebuildGeographyAsync();
        var place=f.Store.SavePlace(new(Guid.NewGuid(),"Fictional map pier",null,null,[],new(-33.8731,151.2062,1000),null,false,0,0,default,default));
        f.Store.DecidePlaces(place.Id,[Id(2),Id(3)],PlaceDecision.Confirmed);
        ContextualLocationTests.Cache(f,Id(2),"same");ContextualLocationTests.Cache(f,Id(3),"same");ContextualLocationTests.Queue(f.Store,source);await ContextualLocationTests.Worker(f).RunNextAsync();
        var query=new GeographicQuery(Box:new(-90,-180,90,180),Recursive:true);
        Assert.Equal(1,f.Store.MapClusters(query).Sum(c=>c.Count));
        Assert.Contains(f.Store.MapUnlocated(query,MapEvidence.ConfirmedPlace).Items,p=>p.Occurrence==Id(3));
        Assert.Contains(f.Store.MapUnlocated(query,MapEvidence.Contextual).Items,p=>p.Occurrence==Id(3));
        Assert.Equal(GeographicState.Missing,f.Store.ReadGeography(Id(3))!.Projection.State);
        f.Store.SavePlace(place with {Archived=true});Assert.Empty(f.Store.MapUnlocated(query,MapEvidence.ConfirmedPlace).Items);
        Assert.Contains(f.Store.MapUnlocated(query,MapEvidence.Stale).Items,p=>p.Occurrence==Id(3));
    }
    [Fact]
    public void Missing_basemap_is_a_local_grid_and_installed_world_geometry_is_bounded()
    {
        using(var missing=new LocalReverseGeocoder(Path.Combine(Fixture.FixtureRoot,"missing-map-pack")))Assert.Empty(missing.ReadBasemap().Rings);
        var directory=Path.GetFullPath(Path.Combine(Fixture.FixtureRoot,"..","geography","world-pack"));
        if(!File.Exists(Path.Combine(directory,"active.json"))){output.WriteLine("Installed basemap verification unavailable; missing-data path passed.");return;}
        using var world=new LocalReverseGeocoder(directory);var timer=Stopwatch.StartNew();var map=world.ReadBasemap();Assert.NotEmpty(map.Rings);Assert.InRange(map.Rings.Sum(r=>r.Count),1,100_000);Assert.Contains("Natural Earth",map.Attribution);
        var report=new {Rings=map.Rings.Count,Points=map.Rings.Sum(r=>r.Count),LoadMs=timer.Elapsed.TotalMilliseconds};File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase5e-basemap-performance.json"),JsonSerializer.Serialize(report));output.WriteLine(JsonSerializer.Serialize(report));
    }
    [Fact]
    public void Retained_100000_coordinate_map_query_and_clustering_measurement()
    {
        var prior=Environment.GetEnvironmentVariable("PHOTOARCHIVE_MAP_SCALE_CATALOGUE");if(prior is null){output.WriteLine("Retained map scale fixture is explicitly selected.");return;}
        Assert.StartsWith(Fixture.FixtureRoot,Path.GetFullPath(prior),StringComparison.OrdinalIgnoreCase);
        using var f=new Fixture(preserve:true);
        using(var old=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder {DataSource=prior,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))using(var dest=f.Connect()){old.Open();old.BackupDatabase(dest);}
        using var store=new SqliteCatalogue(f.Catalogue,f.Clock);var before=GC.GetTotalMemory(true);var measurements=new List<object>();
        foreach(var (name,box) in new (string,GeographicBox)[]{("world",new(-90,-180,90,180)),("Australia",new(-45,110,-10,155)),("date-line",new(-15,170,15,-170)),("north-pole",new(85,-180,90,180)),("small",new(-34,150,-33,152))})
        {
            var query=new GeographicQuery(Box:box,Recursive:true);var timer=Stopwatch.StartNew();var clusters=store.MapClusters(query);var clusterMs=timer.Elapsed.TotalMilliseconds;timer.Restart();var page=store.SearchGeography(query);var pageMs=timer.Elapsed.TotalMilliseconds;
            Assert.InRange(clusters.Count,0,288);Assert.InRange(page.Items.Count,0,50);measurements.Add(new{name,Count=clusters.Sum(c=>c.Count),Clusters=clusters.Count,ClusterMs=clusterMs,PageMs=pageMs});
        }
        var report=new {ReusedExisting=true,Measurements=measurements,RetainedManagedBytes=GC.GetTotalMemory(true)-before,PeakProcessBytes=Process.GetCurrentProcess().PeakWorkingSet64};
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase5e-map-performance.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions {WriteIndented=true}));output.WriteLine(JsonSerializer.Serialize(report));
    }
    [Fact]
    public async Task Prepare_isolated_map_acceptance_workspace()
    {
        if(Environment.GetEnvironmentVariable("PHOTOARCHIVE_MAP_FIXTURE")!="1"){output.WriteLine("Map fixture copying is opt-in.");return;}
        var original=File.ReadAllText(Path.Combine(Fixture.FixtureRoot,"phase5d34-desktop-workspace.txt")).Trim();
        Assert.StartsWith(Fixture.FixtureRoot,Path.GetFullPath(original),StringComparison.OrdinalIgnoreCase);using var f=new Fixture(preserve:true);
        using(var old=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder {DataSource=Path.Combine(original,"catalogue.sqlite"),Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))using(var dest=f.Connect()){old.Open();old.BackupDatabase(dest);}
        var source=f.Store.Sources().Single();
        using(var c=f.Connect())using(var q=c.CreateCommand()){q.CommandText="UPDATE metadata_current SET capture_date=(SELECT json_extract(r.record_json,'$.Assertions[0].Value.local') FROM metadata_runs r WHERE r.id=metadata_current.run_id)";q.ExecuteNonQuery();}
        f.Store.EnqueueProcessing(source.Id,new("",false,false,new("unused","1","local","unused","unused","",null,0,false),new()),false,false,false,false,discover:false,temporalLocation:true);
        var worker=new ScanWorker(f.Store,new WindowsArchiveFileSystem(),f.Clock,temporal:new TemporalLocationWorker(f.Store));Assert.True(await worker.RunNextAsync());
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot,"phase5e-desktop-workspace.txt"),f.Catalogue);
        Assert.Equal(2,f.Store.MapClusters(new(Box:new(-90,-180,90,180),Recursive:false)).Sum(c=>c.Count));
    }
    [Fact]
    public async Task Browsing_and_private_place_saves_preserve_original_and_companion_without_jobs()
    {
        using var f=new Fixture();var source=ContextualLocationTests.Seed(f,2);await f.Store.RebuildGeographyAsync();
        var image=Path.Combine(f.Archive,"selected","point-000001.jpg");Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        File.WriteAllBytes(image,VisualFixtures.Encode(32,24,VisualFixtures.Pattern,SkiaSharp.SKEncodedImageFormat.Jpeg));
        File.WriteAllText(image+".xmp","<fictional>private synthetic companion</fictional>");
        var before=new[]{image,image+".xmp"}.ToDictionary(p=>p,GeographicPackFiles.Hash);
        long Jobs(){using var c=f.Connect();using var q=c.CreateCommand();q.CommandText="SELECT COUNT(*) FROM jobs";return(long)q.ExecuteScalar()!;}
        var jobs=Jobs();var query=new GeographicQuery(Box:new(-90,-180,90,180),Source:source,Recursive:true);
        f.Store.MapClusters(query);f.Store.SearchGeography(query);f.Store.MapUnlocated(query,MapEvidence.Insufficient);
        f.Store.SavePlace(new(Guid.NewGuid(),"Fictional safety place",null,null,[],new(-33.8,151.2,100),null,false,0,0,default,default));
        Assert.Equal(jobs,Jobs());Assert.All(before,p=>Assert.Equal(p.Value,GeographicPackFiles.Hash(p.Key)));
    }
}
