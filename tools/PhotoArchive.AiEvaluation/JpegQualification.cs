using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.AiEvaluation;

internal static class JpegQualification
{
    internal record FileStamp(string Relative, long Bytes, long Created, long Modified, FileAttributes Attributes,
        string Hash, bool Jpeg);

    private record Comparison(string Version, string Profile, InstalledDecoder.Result Outcome);
    private record Inspection(int Id, JpegStructure? Structure, InstalledDecoder.Result? Primary, Comparison[] Results);

    public static int Run(string[] args, CancellationToken token)
    {
        if (args.Length is not (1 or 3 or 4) || args.Length >= 3 && (!long.TryParse(args[2], out var id) || id <= 0))
            return 2;
        var root = new DirectoryInfo(args[0]);
        for (var parent = root; parent != null; parent = parent.Parent) CheckPath(parent);
        var outputRoot = Path.GetFullPath(".artifacts/ai-evaluation");
        if (outputRoot.StartsWith(root.FullName.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        var workspace = Workspace.CreateRun("jpeg-qualification");

        // A pinned inventory selects the current build and includes PNGs. The
        // retained-package comparison remains available for the original command.
        var current = args.Length == 4;
        InstalledDecoder[] packages = current ? [new()] :
        [
            new("engineering-rc-5", "0fceef7a9986b8ae6f28d1feee0ef58e3eeff802"),
            new("engineering-rc-6", "994ba686dbc001bcd5b117cd16738409496ca49f"),
            new("phase16a-validation", "e276f218c9fe24672a6fa623e6510940a6d1f7b7")
        ];
        var policy = SkiaImageDecoder.DefaultPolicy.Key;
        if (!current) policy = policy.Replace("JPEG-v3|", "JPEG-v2|", StringComparison.Ordinal);
        if (packages.Any(p => p.Policy != policy))
            throw new InvalidOperationException("Mismatched limits.");
        var timer = Stopwatch.StartNew();
        var before = Inventory(root, token);
        if (!before.Any(f => f.Jpeg)) throw new InvalidDataException("No JPEG inputs.");
        if (current)
        {
            var baseline = JsonSerializer.Deserialize<FileStamp[]>(File.ReadAllBytes(args[3]));
            if (baseline == null || !before.SequenceEqual(baseline))
                throw new InvalidDataException("Inventory differs from baseline.");
        }
        Save("private-inventory.json", before);
        var inspections = new List<Inspection>();
        try
        {
            if (args.Length >= 3)
                Save("private-revisions.json", TrialRevisions.Read(args[1], long.Parse(args[2]), before, token));
            using var log = new StreamWriter(Path.Combine(workspace, "private-diagnostics.jsonl"));
            for (int i = 0; i < before.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var file = before[i];
                if (!file.Jpeg && !(current && file.Relative.EndsWith(".png", StringComparison.OrdinalIgnoreCase))) continue;
                var row = Diagnose(i, root, file, packages, token);
                inspections.Add(row);
                log.WriteLine(JsonSerializer.Serialize(row));
            }
        }
        finally
        {
            var after = Inventory(root, CancellationToken.None);
            Save("integrity.json", new { Files = before.Length, Unchanged = before.SequenceEqual(after) });
            if (!before.SequenceEqual(after)) throw new InvalidDataException("Input integrity check failed.");
        }
        var outcomes = inspections.SelectMany(i => i.Results.Select(r => new { i.Id, i.Structure, r.Version, r.Profile, r.Outcome }));
        var groups = outcomes.GroupBy(x => new
        {
            x.Version, x.Profile, x.Outcome.Status, x.Outcome.Reason, x.Structure?.Trailer, x.Structure?.Declaration,
            x.Structure?.Exif, x.Structure?.Icc, x.Structure?.Mpf, x.Structure?.Encoding, x.Structure?.StructuralError
        }).Select(g => new { g.Key, Count = g.Count(), Sample = g.First().Id, Milliseconds = g.Sum(x => x.Outcome.Milliseconds) });
        var differences = inspections.Where(i => i.Results.GroupBy(r => r.Profile).Any(g =>
            g.Where(r => r.Outcome.Pixels != null).Select(r =>
                (r.Outcome.Pixels, r.Outcome.Width, r.Outcome.Height, r.Outcome.Orientation)).Distinct().Count() > 1))
            .Select(i => i.Id).ToArray();
        var summary = new
        {
            Packages = packages.Select(p => new { p.Version, p.Commit, p.Policy }),
            Files = before.Length, Jpegs = inspections.Count(i => before[i.Id].Jpeg),
            Pngs = inspections.Count(i => !before[i.Id].Jpeg), UniqueJpegBytes = before.Where(f => f.Jpeg).DistinctBy(f => f.Hash).Count(),
            DifferentPixels = differences, Groups = groups,
            ElapsedSeconds = timer.Elapsed.TotalSeconds, PeakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64
        };
        Save("private-summary.json", summary);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Run = Path.GetFileName(workspace), summary.Files, summary.Jpegs, summary.Pngs, summary.UniqueJpegBytes,
            PixelDifferences = differences.Length, summary.ElapsedSeconds, summary.PeakWorkingSet,
            Coverage = outcomes.GroupBy(x => new { x.Version, x.Profile, Format = before[x.Id].Jpeg ? "JPEG" : "PNG", x.Outcome.Status, x.Outcome.Reason })
                .Select(g => new { g.Key, Count = g.Count() })
        }));
        return differences.Length == 0 ? 0 : 1;

        void Save(string name, object data)
        {
            using var output = new FileStream(Path.Combine(workspace, name), FileMode.CreateNew);
            JsonSerializer.Serialize(output, data);
        }
    }

    private static Inspection Diagnose(int id, DirectoryInfo root, FileStamp file, InstalledDecoder[] packages,
        CancellationToken token)
    {
        if (file.Bytes > packages[0].Limit)
        {
            var deferred = new InstalledDecoder.Result("Deferred", "VisualResourceLimit", 0, 0, 0, null, 0, 0, 0);
            return new(id, null, null, packages.SelectMany(p => new[]
            {
                new Comparison(p.Version, "Analysis", deferred), new Comparison(p.Version, "OCR", deferred)
            }).ToArray());
        }
        var entry = new FileInfo(Path.Combine(root.FullName, file.Relative));
        CheckPath(entry);
        using var stream = entry.OpenRead();
        if (stream.Length != file.Bytes) throw new InvalidDataException();
        var bytes = new byte[(int)file.Bytes];
        stream.ReadExactly(bytes);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != file.Hash) throw new InvalidDataException();
        var structure = file.Jpeg ? JpegStructure.Inspect(bytes, token) : null;
        var results = new List<Comparison>();
        foreach (var package in packages)
        {
            results.Add(new(package.Version, "Analysis", package.Run(bytes, bytes.Length, false, token)));
            results.Add(new(package.Version, "OCR", package.Run(bytes, bytes.Length, true, token)));
        }
        var primary = results[^2].Outcome;
        if (primary.Reason != null && structure is { PrimaryEnd: > 0 } && structure.PrimaryEnd < bytes.Length)
            primary = packages[^1].Run(bytes, structure.PrimaryEnd, false, token);
        return new(id, structure, primary, results.ToArray());
    }

    internal static void CheckPath(FileSystemInfo entry)
    {
        if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Missing or redirected input.");
    }

    private static FileStamp[] Inventory(DirectoryInfo root, CancellationToken token)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        var stamps = new List<FileStamp>();
        var buffer = new byte[128 * 1024];
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                CheckPath(entry);
                if (entry is DirectoryInfo child)
                {
                    pending.Push(child);
                    continue;
                }
                using var stream = File.OpenRead(entry.FullName);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var jpeg = entry.Extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".jpe" or ".jfif";
                var first = true;
                int count;
                while ((count = stream.Read(buffer)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (first && count >= 2 && buffer[0] == 255 && buffer[1] == 216) jpeg = true;
                    first = false;
                    hash.AppendData(buffer, 0, count);
                }
                stamps.Add(new(Path.GetRelativePath(root.FullName, entry.FullName), stream.Length, entry.CreationTimeUtc.Ticks,
                    entry.LastWriteTimeUtc.Ticks, entry.Attributes, Convert.ToHexString(hash.GetHashAndReset()), jpeg));
            }
        }
        return stamps.OrderBy(f => f.Relative, StringComparer.Ordinal).ToArray();
    }
}
