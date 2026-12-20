using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class PeopleQualificationTests
{
    private sealed record Annotation(string Name, DetectedFace[] Expected);
    [Fact]
    public async Task Opt_in_cached_photographic_clustering_baseline_without_inference_or_transformed_copies()
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_PEOPLE_PHOTOS") != "1") return;
        var artifacts = Path.GetDirectoryName(Fixture.FixtureRoot)!; var output = Path.Combine(artifacts, "phase6c"); Directory.CreateDirectory(output);
        var originalWorkspace = File.ReadAllText(Path.Combine(artifacts, "phase6b", "qualified-workspace.txt")).Trim();
        Assert.StartsWith(Path.Combine(artifacts, "phase6b") + Path.DirectorySeparatorChar, originalWorkspace, StringComparison.OrdinalIgnoreCase);
        var workspace = Path.Combine(output, "qualified-workspace"); Directory.CreateDirectory(workspace);
        using (var source = new SqliteConnection("Data Source=" + Path.Combine(originalWorkspace, "catalogue.sqlite")))
        using (var destination = new SqliteConnection("Data Source=" + Path.Combine(workspace, "catalogue.sqlite"))) { source.Open(); destination.Open(); source.BackupDatabase(destination); }
        using var store = new SqliteCatalogue(workspace, TimeProvider.System);
        var annotations = JsonSerializer.Deserialize<Annotation[]>(File.ReadAllText(Path.Combine(artifacts, "phase6a", "annotations.json")))!;
        var identities = new Dictionary<string, int[]> { { "crew-cabin.jpg", [3,4,5,6,0,1,2] }, { "crew-suits.jpg", [5,0,6,4,2,3,1] }, { "crew-nine.jpg", [2,3,4,6,5,0,1,7,8] } };
        var inventory = store.GetInventory(new()).Items; var faces = new List<PeopleFace>(); var labels = new Dictionary<long, int>(); var calibration = new List<PeopleFace>();
        foreach (var (name, people) in identities)
        {
            var row = inventory.Single(i => i.FileName == name); var detections = store.ReadFace(row.Id)!; Assert.True(detections.Current);
            var expected = annotations.Single(a => a.Name == name).Expected;
            for (var n = 0; n < people.Length; n++)
            {
                var detected = detections.Result.Faces.MaxBy(f => FaceValidation.IoU(f, expected[n]))!; Assert.True(FaceValidation.IoU(detected, expected[n]) >= .5);
                var reference = store.FacialReference(row.Id, detected.Id)!.Value; var vector = await store.EligibleFaceAsync(reference, default);
                var input = new PeopleFace(reference, reference, row.Id, vector.Profile, vector.Vector); faces.Add(input); labels[reference] = people[n];
                if (name != "crew-nine.jpg") calibration.Add(input);
            }
        }
        Assert.Equal(23, faces.Count); var profile = new PeopleProfile();
        var timer = Stopwatch.StartNew(); var train = RecurringPeople.Discover(calibration, profile, n => "fixture-" + n); var calibrationMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart(); var incremental = RecurringPeople.Discover(faces, profile, n => "fixture-" + n, train); var incrementalMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart(); var rebuilt = RecurringPeople.Discover(faces, profile, n => "fixture-" + n); var rebuiltMs = timer.Elapsed.TotalMilliseconds;
        object Metrics(PeopleResult result)
        {
            var members = result.Members.ToDictionary(m => m.Face); int tp = 0, fp = 0, fn = 0;
            var ids = members.Keys.ToArray();
            for (var a = 0; a < ids.Length; a++) for (var b = a + 1; b < ids.Length; b++)
            {
                var same = labels[ids[a]] == labels[ids[b]]; var grouped = members[ids[a]].Group is { } group && group == members[ids[b]].Group;
                if (same && grouped) tp++; if (!same && grouped) fp++; if (same && !grouped) fn++;
            }
            var groups = result.Members.Where(m => m.Group is not null).GroupBy(m => m.Group).ToArray();
            var correct = groups.Sum(g => g.GroupBy(m => labels[m.Face]).Max(p => p.Count()));
            var incorrect = groups.Sum(g => g.Count()) - correct;
            return new { Individuals = ids.Select(id => labels[id]).Distinct().Count(), Photographs = result.Members.Select(m => m.Photograph).Distinct().Count(), Faces = members.Count,
                Groups = groups.Length, CorrectlyGrouped = correct, IncorrectlyGrouped = incorrect, ContaminatedGroups = groups.Count(g => g.Select(m => labels[m.Face]).Distinct().Count() > 1),
                FragmentedIndividuals = groups.SelectMany(g => g.Select(m => labels[m.Face]).Distinct()).GroupBy(id => id).Count(g => g.Count() > 1),
                Unassigned = result.Members.Count(m => m.Strength == PeopleMembership.Unassigned), Ambiguous = result.Members.Count(m => m.Strength == PeopleMembership.Ambiguous),
                Coverage = (double)(correct + incorrect) / members.Count, TP = tp, FP = fp, FN = fn, PairPrecision = (double)tp / Math.Max(1, tp + fp), PairRecall = (double)tp / Math.Max(1, tp + fn),
                RepresentativePurity = groups.Length == 0 ? 0 : groups.Average(g => (double)g.GroupBy(m => labels[m.Face]).Max(p => p.Count()) / g.Count()), result.Comparisons };
        }
        Assert.All(rebuilt.Groups, g => Assert.Single(rebuilt.Members.Where(m => m.Group == g.Id).Select(m => labels[m.Face]).Distinct()));
        File.WriteAllText(Path.Combine(output, "photographic-clustering.json"), JsonSerializer.Serialize(new { Profile = profile, Calibration = Metrics(train), IncrementalImageHoldout = Metrics(incremental), Rebuilt = Metrics(rebuilt), calibrationMs, incrementalMs, rebuiltMs,
            Limitation = "9 subjects, 3 correlated NASA photographs; image holdout shares subjects. Experimental thresholds fixed independently of 6B retrieval cutoff. No hard-lookalike or long-term recognition qualification. No new material acquired." }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(output, "qualified-workspace.txt"), workspace);
        // Also prepare the native browsing fixture using cached evidence only.
        store.EnqueuePeople(new(store.Sources().Single().Id, "", false), true);
        var worker = new ScanWorker(store, new WindowsArchiveFileSystem(), TimeProvider.System, people: new Infrastructure.AiExperiments.PeopleWorker(store)); while (await worker.RunNextAsync()) { }
        Assert.NotEmpty(store.PeopleGroups(store.PeopleRuns()[0].Id));
    }
}
