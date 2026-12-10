using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed record OcrHostRequest(byte[] Png, int Width, int Height);
public sealed record OcrHostResponse(string EngineVersion, OcrResult Result);

public sealed class TesseractOcrProvider(string dataFolder, string hostExecutable, string modelDigest) : IOcrProvider
{
    private readonly SemaphoreSlim serial = new(1);
    public static string? ConfiguredData => Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_DATA");
    public OcrProfile Profile { get; } = new("TesseractOCR-5.5.6", "5.5.5", modelDigest, "eng",
        OcrPreprocessor.Identity, "LSTM-SparseText-OMP2-v1");
    public OcrInput Prepare(DecodedImage image, CancellationToken cancellation) => OcrPreprocessor.Prepare(image, cancellation);

    public async Task<OcrResult> RecogniseAsync(OcrInput input, CancellationToken cancellation)
    {
        await serial.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            bounded.CancelAfter(TimeSpan.FromSeconds(30));
            var start = new ProcessStartInfo(hostExecutable)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(hostExecutable)!
            };
            start.ArgumentList.Add("--ocr-host");
            start.Environment["PHOTOARCHIVE_OCR_DATA"] = Path.GetFullPath(dataFolder);
            start.Environment["PHOTOARCHIVE_OCR_MODEL_SHA256"] = modelDigest;
            start.Environment["OMP_THREAD_LIMIT"] = "2";
            using var process = Process.Start(start) ?? throw new IOException("OcrHostUnavailable");
            var stderr = DrainAsync(process.StandardError);
            try
            {
                var reading = ReadBoundedAsync(process.StandardOutput, bounded.Token);
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new OcrHostRequest(input.Png, input.Width, input.Height)).AsMemory(),
                    bounded.Token).ConfigureAwait(false);
                process.StandardInput.Close();
                var json = await reading.ConfigureAwait(false);
                await process.WaitForExitAsync(bounded.Token).ConfigureAwait(false);
                if (process.ExitCode != 0) return new(OcrStatus.Failed, "", [], "OcrProviderFailure");
                var response = JsonSerializer.Deserialize<OcrHostResponse>(json) ?? throw new JsonException();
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
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
            }
        }
        finally { serial.Release(); }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken cancellation)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false) is var read && read > 0)
        {
            if (text.Length + read > 1024 * 1024) throw new IOException("OcrOutputLimit");
            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer).ConfigureAwait(false) > 0) { }
    }
}
