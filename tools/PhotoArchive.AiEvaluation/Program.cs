using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using PhotoArchive.AiEvaluation;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.VisualIdentity;

using var cancelled = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancelled.Cancel(); };
var token = cancelled.Token;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
json.Converters.Add(new JsonStringEnumConverter());
var pretty = new JsonSerializerOptions(json) { WriteIndented = true };
var preprocessor = new ModelPreprocessor(new SkiaImageDecoder(SkiaImageDecoder.DefaultPolicy));

try
{
    if (args is ["jpeg-qualification", ..])
        return JpegQualification.Run(args[1..], token);
    if (args is ["hardware"])
    {
        Print(await HardwareProbe.ReadAsync(token));
        return 0;
    }
    if (args is ["fixtures"])
    {
        Print(new { Fixtures.Origin, Fixtures.SharedUnknowns, Fixtures.All });
        return 0;
    }
    if (args is ["export-fixtures"])
    {
        var folder = Workspace.CreateRun("fixtures");
        var entries = new List<object>();
        foreach (var fixture in Fixtures.All)
        {
            token.ThrowIfCancellationRequested();
            using var image = Fixtures.Create(fixture);
            var bytes = image.ToArray();
            var input = preprocessor.Prepare(image, 512, token);
            await WriteNewAsync(folder, fixture.Id + ".png", bytes);
            entries.Add(new { fixture, SourceSha256 = DescriptionContract.HashInput(bytes),
                ModelInput = InputEvidence(input) });
        }
        await WriteNewAsync(folder, "manifest.json",
            JsonSerializer.SerializeToUtf8Bytes(new { Fixtures.Origin, Fixtures.SharedUnknowns, Entries = entries }, pretty));
        Console.WriteLine(Path.GetFileName(folder));
        return 0;
    }

    using var provider = new OllamaDescriptionProvider();
    if (args is ["inspect", var tag])
    {
        var inspection = await provider.InspectAsync(tag, token);
        Print(inspection);
        return inspection.Status == InferenceStatus.Success ? 0 : 2;
    }
    if (args is ["run", var model, var digest, var size, var mode, var repeats, .. var fixtureIds] &&
        digest.Length == 64 && digest.All(Uri.IsHexDigit) &&
        int.TryParse(size, out var edge) && edge is >= 128 and <= ModelPreprocessor.MaxEdge &&
        mode is "cpu" or "auto" && int.TryParse(repeats, out var repetitions) && repetitions is >= 1 and <= 5 &&
        fixtureIds is { Length: > 0 } && SelectFixtures(fixtureIds) is { } selected)
    {
        if (Environment.GetEnvironmentVariable("PHOTOARCHIVE_AI_OFFLINE_SERVICE_VERIFIED") != "1")
        {
            Console.Error.WriteLine("Attest that the loopback Ollama service is approved, local and offline before inference.");
            return 2;
        }
        var inspection = await provider.InspectAsync(model, token);
        if (inspection.Model is not { Vision: true } identity || inspection.Status != InferenceStatus.Success ||
            !string.Equals(digest, identity.Revision, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine(inspection.Status == InferenceStatus.Success
                ? "The installed model digest differs from the approved digest." : inspection.Status.ToString());
            return 2;
        }
        var settings = new GenerationSettings(GpuLayers: mode == "cpu" ? 0 : null);
        var folder = Workspace.CreateRun("inference");
        await WriteNewAsync(folder, "run.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            StartedUtc = DateTimeOffset.UtcNow, Model = identity, settings, edge, repetitions, mode,
            Hardware = await HardwareProbe.ReadAsync(token), Fixtures = selected.Select(f => f.Id)
        }, pretty));
        using var report = new StreamWriter(new FileStream(Path.Combine(folder, "results.jsonl"), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        var samples = new List<double>();
        var statuses = new Dictionary<InferenceStatus, int>();
        var sequence = 0;
        foreach (var fixture in selected)
        for (var round = 1; round <= repetitions; round++)
        {
            if (token.IsCancellationRequested)
                break;
            var e2e = Stopwatch.GetTimestamp();
            var setup = Stopwatch.GetTimestamp();
            using var image = Fixtures.Create(fixture);
            var source = DescriptionContract.HashInput(image.ToArray());
            var prepare = Stopwatch.GetTimestamp();
            var fixtureMs = Stopwatch.GetElapsedTime(setup, prepare).TotalMilliseconds;
            var input = preprocessor.Prepare(image, edge, token);
            var preprocessMs = Stopwatch.GetElapsedTime(prepare).TotalMilliseconds;
            var request = new DescriptionRequest(identity, input, settings);
            using var memory = new MemorySampler();
            var response = await provider.DescribeAsync(request, token);
            var elapsedMs = Stopwatch.GetElapsedTime(e2e).TotalMilliseconds;
            var memoryEvidence = await memory.FinishAsync();
            var score = Score(fixture, response.Description);
            await report.WriteLineAsync(JsonSerializer.Serialize(new
            {
                Sequence = ++sequence, round, Fixture = fixture, SourceSha256 = source, FixtureMs = fixtureMs,
                PreprocessMs = preprocessMs, EndToEndMs = elapsedMs, Input = InputEvidence(input),
                Request = request.ReuseKey, response, Score = score, Memory = memoryEvidence
            }, json));
            statuses[response.Status] = statuses.GetValueOrDefault(response.Status) + 1;
            if (response.Status is InferenceStatus.Success or InferenceStatus.Partial)
                samples.Add(elapsedMs);
        }
        samples.Sort();
        var median = samples.Count == 0 ? (double?)null : (samples[(samples.Count - 1) / 2] + samples[samples.Count / 2]) / 2;
        var p95 = samples.Count == 0 ? (double?)null : samples[(int)Math.Ceiling(samples.Count * .95) - 1];
        Print(new { Run = Path.GetFileName(folder), statuses, ValidEndToEndSampleCount = samples.Count,
            MedianEndToEndMs = median, P95EndToEndMs = p95 });
        return token.IsCancellationRequested ? 130 : samples.Count == sequence ? 0 : 2;
    }
    Console.Error.WriteLine("""
        Commands (run from the repository root):
          jpeg-qualification <approved-copy-folder> [<standalone-RC6-snapshot> <workflow-id> [<baseline-inventory>]]
          hardware
          fixtures
          export-fixtures
          inspect <explicit-local-tag>
          run <tag> <approved-full-sha256> <128–1024 edge> <cpu|auto> <1–5 repetitions> <fixture-id ...|all>
        """);
    return 2;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
catch (DecodeException e)
{
    Console.Error.WriteLine(e.Category);
    return 2;
}
catch (Exception e) when (args is ["jpeg-qualification", ..])
{
    Console.Error.WriteLine($"JPEG qualification failed ({e.GetType().Name}).");
    return 2;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
{
    Console.Error.WriteLine($"Evaluation failed ({e.GetType().Name}).");
    return 2;
}

void Print(object value) => Console.WriteLine(JsonSerializer.Serialize(value, pretty));

async Task WriteNewAsync(string folder, string name, ReadOnlyMemory<byte> content)
{
    await using var file = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read,
        bufferSize: 4096, useAsync: true);
    await file.WriteAsync(content, token);
}

static object InputEvidence(ModelInput input) => new { input.Representation, input.Sha256, input.Width, input.Height,
    EncodedBytes = input.Png.Length };

static Fixture[]? SelectFixtures(string[] ids)
{
    if (ids is ["all"])
        return Fixtures.All;
    var unique = ids.ToHashSet(StringComparer.Ordinal);
    var selected = Fixtures.All.Where(f => unique.Contains(f.Id)).ToArray();
    return selected.Length == ids.Length ? selected : null;
}

static object? Score(Fixture fixture, PhotoDescription? description)
{
    if (description is null)
        return null;
    var text = string.Join(" ", new[] { description.Title, description.ShortDescription, description.DetailedDescription }
        .Concat(description.Objects ?? []).Concat(description.Animals ?? []).Concat(description.Keywords ?? []));
    bool Mentions(string term) => System.Text.RegularExpressions.Regex.IsMatch(text,
        $@"\b{System.Text.RegularExpressions.Regex.Escape(term.TrimEnd('s'))}(?:s|es)?\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    return new
    {
        ImageTypeExact = fixture.ImageType == description.ImageType,
        SceneExact = fixture.Scene == description.Scene,
        EventExact = fixture.Event == description.Event,
        PeopleCountExact = fixture.PeopleCount == description.PeopleCount,
        MissedObjectMentions = fixture.Objects.Concat(fixture.Animals ?? []).Where(term => !Mentions(term)).ToArray(),
        SmallSubjectMention = fixture.SmallSubject is { } small ? (bool?)Mentions(small) : null,
        FlaggedStrings = fixture.UnsafeClaims?.Where(term => text.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray()
    };
}

internal static class Workspace
{
    public static string CreateRun(string category)
    {
        var root = new DirectoryInfo(Directory.GetCurrentDirectory());
        if (!File.Exists(Path.Combine(root.FullName, "PhotoArchive.slnx")))
            throw new InvalidOperationException();
        for (var parent = root; parent is not null; parent = parent.Parent)
            RejectLink(parent);
        var artifacts = Directory.CreateDirectory(Path.Combine(root.FullName, ".artifacts"));
        RejectLink(artifacts);
        var workspace = Directory.CreateDirectory(Path.Combine(artifacts.FullName, "ai-evaluation"));
        RejectLink(workspace);
        var run = Directory.CreateDirectory(Path.Combine(workspace.FullName, $"{category}-{Guid.NewGuid():N}"));
        RejectLink(run);
        return run.FullName;
    }

    private static void RejectLink(DirectoryInfo directory)
    {
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException();
    }
}
