using PhotoArchive.Application.VisualIdentity;

namespace PhotoArchive.Application.Semantics;

public sealed record EmbeddingSpace(string Model, string Digest, string Runtime, string Preprocessing,
    int Dimensions, string Normalisation = "L2-float32-v1")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Key => System.Text.Json.JsonSerializer.Serialize(this);
}

public sealed record EmbeddingInput(float[] Pixels, string Identity);
public sealed record SemanticMatch(Guid Occurrence, string Name, string Folder, string Source,
    double Score, string? Description, Guid SourceId = default);

public interface ISemanticProvider
{
    EmbeddingSpace Space { get; }
    EmbeddingInput Prepare(DecodedImage image, CancellationToken cancellation);
    Task<float[]> ImageAsync(EmbeddingInput input, CancellationToken cancellation);
    Task<float[]> TextAsync(string text, CancellationToken cancellation);
}

public interface ISemanticWorker
{
    Task ProcessAsync(PhotoArchive.Application.Inventory.ScanLease lease, CancellationToken cancellation);
}

public static class SemanticVectors
{
    public static float[] Normalise(ReadOnlySpan<float> vector, int dimensions)
    {
        if (vector.Length != dimensions || dimensions is < 1 or > 4096)
            throw new ArgumentException("Embedding dimensions are incompatible.");
        double square = 0;
        foreach (var value in vector)
        {
            if (!float.IsFinite(value)) throw new ArgumentException("Embedding contains non-finite values.");
            square += (double)value * value;
        }
        if (square < 1e-20) throw new ArgumentException("Embedding has zero magnitude.");
        var norm = Math.Sqrt(square);
        var normalised = new float[dimensions];
        for (var i = 0; i < dimensions; i++) normalised[i] = (float)(vector[i] / norm);
        return normalised;
    }

    public static double Cosine(ReadOnlySpan<float> first, ReadOnlySpan<float> second)
    {
        if (first.Length != second.Length) throw new ArgumentException("Incompatible embedding dimensions.");
        double score = 0;
        for (var i = 0; i < first.Length; i++) score += (double)first[i] * second[i];
        return Math.Clamp(score, -1, 1);
    }

    public static byte[] Encode(ReadOnlySpan<float> vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        return bytes;
    }

    public static float[] Decode(ReadOnlySpan<byte> bytes, int dimensions)
    {
        if (bytes.Length != dimensions * sizeof(float)) throw new ArgumentException("Invalid embedding byte length.");
        var vector = new float[dimensions];
        for (var i = 0; i < dimensions; i++)
            vector[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * sizeof(float))..]);
        return Normalise(vector, dimensions);
    }
}
