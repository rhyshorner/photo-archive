using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Ocr;
using PhotoArchive.Infrastructure.AiExperiments;
using TesseractOCR;
using TesseractOCR.Enums;

namespace PhotoArchive.Desktop;

// Runs before Avalonia or the catalogue is opened. Only the prepared image crosses this boundary.
internal static class OcrHost
{
    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    public static async Task<int> RunAsync()
    {
        if (OperatingSystem.IsWindows()) SetErrorMode(0x0001 | 0x0002 | 0x8000);
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            var json = await TesseractOcrProvider.ReadBoundedAsync(input, 28 * 1024 * 1024, default);
            var request = JsonSerializer.Deserialize<OcrHostRequest>(json) ?? throw new InvalidDataException();
            var data = TesseractOcrProvider.ConfiguredData ?? throw new InvalidDataException();
            using var model = File.OpenRead(Path.Combine(data, "eng.traineddata"));
            if (Convert.ToHexString(SHA256.HashData(model)) != TesseractOcrProvider.EnglishDigest)
                throw new InvalidDataException();
            var probe = request is { Width: 0, Height: 0, Png.Length: 0 };
            if (!probe) TesseractOcrProvider.ValidateInput(request.Png, request.Width, request.Height);
            // Validate PNG dimensions before the native decoder allocates its pixel buffer.
            if (!probe && (BinaryPrimitives.ReadInt32BigEndian(request.Png.AsSpan(16)) != request.Width ||
                BinaryPrimitives.ReadInt32BigEndian(request.Png.AsSpan(20)) != request.Height))
                throw new InvalidDataException();
            using var engine = new Engine(data, Language.English, EngineMode.LstmOnly);
            if (engine.Version != TesseractOcrProvider.NativeVersion) throw new InvalidDataException();
            OcrResult result;
            if (probe) result = new(OcrStatus.NoText, "", []);
            else
            {
                using var image = TesseractOCR.Pix.Image.LoadFromMemory(request.Png);
                if (image.Width != request.Width || image.Height != request.Height) throw new InvalidDataException();
                using var page = engine.Process(image, PageSegMode.SparseText);
                result = OcrTsv.Parse(page.TsvText, request.Width, request.Height);
            }
            var response = JsonSerializer.Serialize(new OcrHostResponse(engine.Version, result));
            if (response.Length > 1024 * 1024) throw new InvalidDataException();
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            await output.WriteAsync(response);
            return 0;
        }
        catch (Exception exception)
        {
            // Native diagnostics are drained privately by the parent. Never echo text or paths.
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            await output.WriteAsync(JsonSerializer.Serialize(new OcrHostResponse(TesseractOcrProvider.NativeVersion,
                new(OcrStatus.Failed, "", [], exception is DllNotFoundException or TypeInitializationException
                    ? "OcrNativeRuntimeUnavailable" : "OcrHostRejectedInputOrModel"))));
            return 2;
        }
    }
}
