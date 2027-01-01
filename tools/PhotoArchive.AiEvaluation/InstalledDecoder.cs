using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

namespace PhotoArchive.AiEvaluation;

internal sealed class InstalledDecoder : AssemblyLoadContext
{
    private readonly string app;
    private readonly MethodInfo decode;
    private readonly object analysis;
    private readonly object ocr;
    public string Version { get; }
    public string Commit { get; }
    public string Policy { get; }
    public long Limit { get; }

    public InstalledDecoder() : this("current-build", Convert.ToHexString(SHA256.HashData(
        File.ReadAllBytes(typeof(PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder).Assembly.Location))), true)
    {
    }

    public InstalledDecoder(string version, string commit) : this(version, commit, false)
    {
    }

    private InstalledDecoder(string version, string commit, bool current)
    {
        Version = version;
        Commit = commit;
        app = current ? AppContext.BaseDirectory : VerifyPackage(version, commit);
        var assembly = current ? typeof(PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder).Assembly :
            LoadFromAssemblyPath(Path.Combine(app, "PhotoArchive.Infrastructure.dll"));
        var type = assembly.GetType("PhotoArchive.Infrastructure.VisualIdentity.SkiaImageDecoder", true)!;
        var policy = type.GetProperty("DefaultPolicy")!.GetValue(null)!;
        Policy = (string)policy.GetType().GetProperty("Key")!.GetValue(policy)!;
        Limit = (long)policy.GetType().GetProperty("MaxEncodedBytes")!.GetValue(policy)!;
        analysis = type.GetMethod("ForAnalysis")?.Invoke(null, [policy]) ?? Activator.CreateInstance(type, policy)!;
        ocr = type.GetMethod("ForOcr")!.Invoke(null, [policy])!;
        decode = type.GetMethod("Decode")!;
    }

    private static string VerifyPackage(string version, string commit)
    {
        var folder = Path.GetFullPath($".artifacts/release/PhotoArchive-win-x64-{version}");
        var app = Path.Combine(folder, "app");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
        var root = manifest.RootElement;
        if (root.GetProperty("SourceCommit").GetString() != commit || root.GetProperty("SourceDirty").GetBoolean())
            throw new InvalidDataException("Unexpected package source.");
        var files = root.GetProperty("Files").EnumerateArray().ToDictionary(f => f.GetProperty("Path").GetString()!);
        foreach (var name in new[] { "PhotoArchive.Application.dll", "PhotoArchive.Infrastructure.dll", "SkiaSharp.dll",
            "runtimes/win-x64/native/libSkiaSharp.dll" })
        {
            using var input = File.OpenRead(Path.Combine(app, name));
            if (Convert.ToHexString(SHA256.HashData(input)) != files["app/" + name].GetProperty("SHA256").GetString())
                throw new InvalidDataException("Package hash mismatch.");
        }

        return app;
    }

    protected override Assembly? Load(AssemblyName name) => name.Name is "PhotoArchive.Application" or "SkiaSharp"
        ? LoadFromAssemblyPath(Path.Combine(app, name.Name + ".dll")) : null;

    protected override nint LoadUnmanagedDll(string name) => name is "libSkiaSharp" or "libSkiaSharp.dll"
        ? LoadUnmanagedDllFromPath(Path.Combine(app, "runtimes/win-x64/native/libSkiaSharp.dll")) : 0;

    public record Result(string Status, string? Reason, int Width, int Height, int Orientation, string? Pixels,
        double Milliseconds, long AllocatedBytes, long WorkingSetBytes);

    public Result Run(byte[] bytes, int length, bool forOcr, CancellationToken token)
    {
        using var stream = new MemoryStream(bytes, 0, length, writable: false);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        Result result;
        try
        {
            var image = decode.Invoke(forOcr ? ocr : analysis, [stream, token])!;
            var type = image.GetType();
            var rgba = (byte[])type.GetProperty("Rgba")!.GetValue(image)!;
            result = new("Complete", null, (int)type.GetProperty("Width")!.GetValue(image)!,
                (int)type.GetProperty("Height")!.GetValue(image)!, (int)type.GetProperty("Orientation")!.GetValue(image)!,
                Convert.ToHexString(SHA256.HashData(rgba)), 0, 0, 0);
        }
        catch (TargetInvocationException e) when (e.InnerException?.GetType().FullName ==
            "PhotoArchive.Application.VisualIdentity.DecodeException")
        {
            var failure = e.InnerException!;
            var type = failure.GetType();
            result = new(type.GetProperty("Status")!.GetValue(failure)!.ToString()!,
                (string)type.GetProperty("Category")!.GetValue(failure)!, 0, 0, 0, null, 0, 0, 0);
        }
        catch (TargetInvocationException e) when (e.InnerException is OperationCanceledException)
        {
            throw new OperationCanceledException(token);
        }
        return result with { Milliseconds = timer.Elapsed.TotalMilliseconds,
            AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated, WorkingSetBytes = Environment.WorkingSet };
    }
}
