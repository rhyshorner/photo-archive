using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PhotoArchive.Application.Semantics;
using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class ClipSemanticProvider : ISemanticProvider, IDisposable
{
    public const string Revision = "6ef1ebc8b0766a7a8d11b146462c99cdf74dd22d";
    private readonly InferenceSession vision;
    private readonly InferenceSession text;
    private readonly ClipTokenizer tokenizer;
    private readonly SemaphoreSlim serial = new(1);
    public EmbeddingSpace Space { get; }
    public static string? ConfiguredFolder => Environment.GetEnvironmentVariable("PHOTOARCHIVE_CLIP_MODEL");

    public ClipSemanticProvider(string folder)
    {
        OrtEnv.Instance().DisableTelemetryEvents();
        var hashes = new Dictionary<string, string>
        {
            ["vision_model_quantized.onnx"] = "583fd1110a514667812fee7d684952aaf82a99b959760c8d7dca7e0ab9839299",
            ["text_model_quantized.onnx"] = "73baab855d406190da9faa498cfedf65f15cf309f4cc7385b7b032e6d08e5c3a",
            ["vocab.json"] = "5047b556ce86ccaf6aa22b3ffccfc52d391ea4accdab9c2f2407da5b742d4363",
            ["merges.txt"] = "9fd691f7c8039210e0fced15865466c65820d09b63988b0174bfe25de299051a"
        };
        foreach (var (file, expected) in hashes)
        {
            using var stream = File.OpenRead(Path.Combine(folder, file));
            if (stream.Length > 100_000_000 || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), expected, StringComparison.Ordinal))
                throw new InvalidDataException("CLIP model or tokenizer checksum differs from the qualified package.");
        }
        var digest = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("|", hashes.Values))));
        Space = new("Xenova/clip-vit-base-patch32@" + Revision, digest, "ONNXRuntime-1.32.0-CPU-threads4",
            "clip-input-v1-orient-srgb-gray127-short224-centercrop-catmullrom-RGB-CHW", 512);
        tokenizer = new(folder);
        using var options = new SessionOptions { IntraOpNumThreads = 4, InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        vision = new(Path.Combine(folder, "vision_model_quantized.onnx"), options);
        try { text = new(Path.Combine(folder, "text_model_quantized.onnx"), options); }
        catch { vision.Dispose(); throw; }
    }

    public EmbeddingInput Prepare(DecodedImage image, CancellationToken cancellation)
    {
        var width = image.Orientation >= 5 ? image.Height : image.Width;
        var height = image.Orientation >= 5 ? image.Width : image.Height;
        var scale = 224.0 / Math.Min(width, height);
        var resizedWidth = Math.Max(224, (int)(width * scale));
        var resizedHeight = Math.Max(224, (int)(height * scale));
        var left = (resizedWidth - 224) / 2;
        var top = (resizedHeight - 224) / 2;
        float[] means = [0.48145466f, 0.4578275f, 0.40821073f];
        float[] deviations = [0.26862954f, 0.26130258f, 0.27577711f];
        var pixels = new float[3 * 224 * 224];
        for (var y = 0; y < 224; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            var sy = (y + top + .5) * height / resizedHeight - .5;
            for (var x = 0; x < 224; x++)
            {
                var sx = (x + left + .5) * width / resizedWidth - .5;
                for (var channel = 0; channel < 3; channel++)
                {
                    double value = 0, weights = 0;
                    for (var dy = -1; dy <= 2; dy++)
                    for (var dx = -1; dx <= 2; dx++)
                    {
                        var px = (int)Math.Floor(sx) + dx;
                        var py = (int)Math.Floor(sy) + dy;
                        var weight = Cubic(sx - px) * Cubic(sy - py);
                        var (ox, oy) = CanonicalPixels.SourceCoordinates(image, Math.Clamp(px, 0, width - 1), Math.Clamp(py, 0, height - 1));
                        var offset = (oy * image.Width + ox) * 4;
                        var alpha = image.Rgba[offset + 3];
                        value += weight * (image.Rgba[offset + channel] * alpha + 127 * (255 - alpha)) / 255.0;
                        weights += weight;
                    }
                    var sample = (float)Math.Clamp(Math.Round(value / weights), 0, 255) / 255;
                    pixels[channel * 224 * 224 + y * 224 + x] = (sample - means[channel]) / deviations[channel];
                }
            }
        }
        var identity = Convert.ToHexStringLower(SHA256.HashData(SemanticVectors.Encode(pixels)));
        return new(pixels, identity);
    }

    private static double Cubic(double distance)
    {
        var x = Math.Abs(distance);
        return x <= 1 ? 1.5 * x * x * x - 2.5 * x * x + 1 :
            x < 2 ? -.5 * x * x * x + 2.5 * x * x - 4 * x + 2 : 0;
    }

    public Task<float[]> ImageAsync(EmbeddingInput input, CancellationToken cancellation) =>
        RunAsync(vision, [NamedOnnxValue.CreateFromTensor("pixel_values", new DenseTensor<float>(input.Pixels, [1, 3, 224, 224]))],
            "image_embeds", cancellation);

    public Task<float[]> TextAsync(string query, CancellationToken cancellation)
    {
        var tokens = tokenizer.Encode(query);
        var values = new List<NamedOnnxValue>();
        foreach (var name in text.InputMetadata.Keys)
        {
            var data = name == "input_ids" ? tokens : Enumerable.Repeat(1L, tokens.Length).ToArray();
            values.Add(NamedOnnxValue.CreateFromTensor(name, new DenseTensor<long>(data, [1, tokens.Length])));
        }
        return RunAsync(text, values, "text_embeds", cancellation);
    }

    private async Task<float[]> RunAsync(InferenceSession session, IReadOnlyCollection<NamedOnnxValue> inputs,
        string output, CancellationToken cancellation)
    {
        await serial.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var run = new RunOptions();
                using var registration = cancellation.Register(() => run.Terminate = true);
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    using var results = session.Run(inputs, [output], run);
                    cancellation.ThrowIfCancellationRequested();
                    return SemanticVectors.Normalise(results.First().AsTensor<float>().ToArray(), Space.Dimensions);
                }
                catch (OnnxRuntimeException) when (cancellation.IsCancellationRequested)
                { throw new OperationCanceledException(cancellation); }
            }, cancellation).ConfigureAwait(false);
        }
        finally { serial.Release(); }
    }

    public void Dispose() { vision.Dispose(); text.Dispose(); serial.Dispose(); }
}
