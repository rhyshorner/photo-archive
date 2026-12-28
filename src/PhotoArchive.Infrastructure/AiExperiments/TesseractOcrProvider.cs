using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.ComponentModel;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed record OcrHostRequest(byte[] Png, int Width, int Height);
public sealed record OcrHostResponse(string EngineVersion, OcrResult Result);

public sealed class TesseractOcrProvider(string dataFolder, string hostExecutable, string modelDigest) : IOcrProvider
{
    private readonly SemaphoreSlim serial = new(1);
    public const string EnglishDigest = "7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2";
    public const string NativeVersion = "5.5.5-17-gfe4a1";
    internal TimeSpan Deadline { get; init; } = TimeSpan.FromSeconds(30);
    internal IReadOnlyList<string> HostArguments { get; init; } = ["--ocr-host"];
    internal Action<double, double, long>? Measure { get; init; }
    public static string? ConfiguredData => Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_DATA");
    public OcrProfile Profile { get; } = new("TesseractOCR-5.5.6", NativeVersion, modelDigest, "eng",
        OcrPreprocessor.Identity, "LSTM-SparseText-OMP2-v1");
    public OcrInput Prepare(DecodedImage image, CancellationToken cancellation) => OcrPreprocessor.Prepare(image, cancellation);

    public static TesseractOcrProvider? OpenConfigured(string host, out string availability)
    {
        var result = ProbeAsync(ConfiguredData, host, default).GetAwaiter().GetResult();
        availability = result.Message;
        return result.Provider;
    }

    public static async Task<(TesseractOcrProvider? Provider, string Message)> ProbeAsync(
        string? folder, string host, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(folder)) return (null, "OCR unavailable: set PHOTOARCHIVE_OCR_DATA to the folder containing the approved eng.traineddata.");
        try
        {
            using var model = File.OpenRead(Path.Combine(folder, "eng.traineddata"));
            if (model.Length != EnglishData.Bytes || Convert.ToHexString(await SHA256.HashDataAsync(model, cancellation).ConfigureAwait(false)) != EnglishDigest)
            {
                return (null, "OCR unavailable: English language data checksum differs from the approved version.");
            }
            var provider = new TesseractOcrProvider(Path.GetFullPath(folder), host, EnglishDigest);
            var result = await provider.InvokeAsync(new([], 0, 0), cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (result.Status == OcrStatus.Failed)
            {
                return (null, $"OCR unavailable ({result.Issue}). Check the bundled native runtime and English data, then restart.");
            }
            return (provider, "OCR available: local Tesseract 5.5.5, English, CPU.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, "OCR unavailable: cannot read the configured English language data. Check PHOTOARCHIVE_OCR_DATA and restart.");
        }
    }

    public static void ValidateInput(byte[] png, int width, int height)
    {
        if (width is < 1 or > 2048 || height is < 1 or > 2048 || png.Length is < 33 or > 20 * 1024 * 1024 ||
            !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new ArgumentException("OcrInputLimit");
    }

    public async Task<OcrResult> RecogniseAsync(OcrInput input, CancellationToken cancellation)
    {
        ValidateInput(input.Png, input.Width, input.Height);
        return await InvokeAsync(new(input.Png, input.Width, input.Height), cancellation).ConfigureAwait(false);
    }

    private async Task<OcrResult> InvokeAsync(OcrHostRequest request, CancellationToken cancellation)
    {
        await serial.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            bounded.CancelAfter(Deadline);
            var start = new ProcessStartInfo(hostExecutable)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(hostExecutable)!
            };
            foreach (var argument in HostArguments) start.ArgumentList.Add(argument);
            start.Environment["PHOTOARCHIVE_OCR_DATA"] = Path.GetFullPath(dataFolder);
            start.Environment["PHOTOARCHIVE_OCR_MODEL_SHA256"] = modelDigest;
            start.Environment["OMP_THREAD_LIMIT"] = "2";
            using var process = new Process { StartInfo = start };
            try { if (!process.Start()) return new(OcrStatus.Failed, "", [], "OcrHostUnavailable"); }
            catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
            { return new(OcrStatus.Failed, "", [], "OcrHostUnavailable"); }
            var stderr = DrainAsync(process.StandardError);
            var started = Stopwatch.GetTimestamp();
            var memory = Measure is null ? Task.FromResult(0L) : SampleMemoryAsync(process);
            var reading = ReadBoundedAsync(process.StandardOutput, 1024 * 1024, bounded.Token);
            try
            {
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(request).AsMemory(),
                    bounded.Token).ConfigureAwait(false);
                process.StandardInput.Close();
                var json = await reading.ConfigureAwait(false);
                await process.WaitForExitAsync(bounded.Token).ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    try
                    {
                        var failure = JsonSerializer.Deserialize<OcrHostResponse>(json);
                        if (failure?.Result?.Issue is "OcrNativeRuntimeUnavailable" or "OcrHostRejectedInputOrModel")
                            return new(OcrStatus.Failed, "", [], failure.Result.Issue);
                    }
                    catch (JsonException) { }
                    return new(OcrStatus.Failed, "", [], "OcrProviderFailure");
                }
                var response = JsonSerializer.Deserialize<OcrHostResponse>(json) ?? throw new JsonException();
                if (response.Result is null || response.Result.Text is null || response.Result.Regions is null ||
                    response.Result.Regions.Any(r => r is null || r.Text is null)) throw new JsonException();
                if (response.EngineVersion != Profile.Version) return new(OcrStatus.Failed, "", [], "OcrEngineVersionChanged");
                OcrValidation.Validate(response.Result);
                return response.Result;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { return new(OcrStatus.Failed, "", [], "OcrTimeout"); }
            catch (Exception exception) when (exception is JsonException or ArgumentException or IOException)
            { return new(OcrStatus.Failed, "", [], "OcrInvalidResponse"); }
            finally
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                try { await reading.ConfigureAwait(false); }
                catch (Exception exception) when (exception is IOException or OperationCanceledException) { }
                Measure?.Invoke(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    process.TotalProcessorTime.TotalMilliseconds, await memory.ConfigureAwait(false));
            }
        }
        finally { serial.Release(); }
    }

    public static async Task<string> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken cancellation)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false) is var read && read > 0)
        {
            if (text.Length + read > limit) throw new IOException("OcrOutputLimit");
            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer).ConfigureAwait(false) > 0) { }
    }

    private static async Task<long> SampleMemoryAsync(Process process)
    {
        long peak = 0;
        while (!process.HasExited)
        {
            try { process.Refresh(); peak = Math.Max(peak, process.PeakWorkingSet64); }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) { break; }
            await Task.Delay(20).ConfigureAwait(false);
        }
        return peak;
    }
}
