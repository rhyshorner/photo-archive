using System.Text.Json;
using PhotoArchive.Application.VisualIdentity;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class VisualAccuracyTests(ITestOutputHelper output)
{
    [Fact]
    public void Compare_fingerprints_on_labelled_encoded_transformations()
    {
        const int width = 144;
        const int height = 108;
        var pairs = new List<Pair>();
        for (var seed = 1; seed <= 24; seed++)
        {
            var jpeg = VisualFixtures.Encode(width, height, Pixel, SKEncodedImageFormat.Jpeg, 96);
            var original = VisualFixtures.Read(jpeg);
            var originalHashes = Hashes(original);
            Evaluate("exact copy", jpeg);
            Evaluate("metadata edit", VisualFixtures.JpegMarker(jpeg, 0xfe, "synthetic comment"u8));
            Evaluate("lossless conversion", VisualFixtures.Encode(width, height, Decoded));
            Evaluate("JPEG recompression", VisualFixtures.Encode(width, height, Decoded, SKEncodedImageFormat.Jpeg, 52));
            Evaluate("resize", VisualFixtures.Encode(90, 68, (x, y) => Decoded(x * width / 90, y * height / 68)));
            Evaluate("brightness", VisualFixtures.Encode(width, height, (x, y) => Adjust(Decoded(x, y), 1, 13)));
            Evaluate("contrast", VisualFixtures.Encode(width, height, (x, y) => Adjust(Decoded(x, y), 1.13, -13)));
            Evaluate("colour balance", VisualFixtures.Encode(width, height, (x, y) =>
            {
                var c = Decoded(x, y);
                return new SKColor(Shift(c.Red, 1, 15), c.Green, Shift(c.Blue, 1, -16));
            }));
            Evaluate("crop", VisualFixtures.Encode(128, 96, (x, y) => Decoded(x + 8, y + 6)));
            Evaluate("rotation", VisualFixtures.Encode(height, width, (x, y) => Decoded(y, height - 1 - x)));
            Evaluate("mirror", VisualFixtures.Encode(width, height, (x, y) => Decoded(width - 1 - x, y)));
            Evaluate("watermark", VisualFixtures.Encode(width, height, (x, y) =>
                x > 110 && y > 88 && (x + y) % 5 == 0 ? SKColors.White : Decoded(x, y)));
            Evaluate("text overlay", VisualFixtures.Encode(width, height, (x, y) =>
                y < 16 && x > 16 && x < width - 16 && ((x % 9 < 2 && y > 2) || y % 5 == 1) ? SKColors.White : Decoded(x, y)));
            Evaluate("screenshot", VisualFixtures.Encode(width + 20, height + 30, (x, y) =>
                x is >= 10 and < width + 10 && y is >= 20 and < height + 20 ? Decoded(x - 10, y - 20) :
                y < 19 && x % 12 < 8 ? SKColors.LightGray : SKColors.DarkSlateGray));

            Evaluate("related layout, different subject", VisualFixtures.Encode(width, height,
                (x, y) => Scene(x, y, seed + 24)), false);
            Evaluate("visually similar unrelated scene", VisualFixtures.Encode(width, height,
                (x, y) => Scene(x, y, (seed % 24) + 1)), false);
            Evaluate("same layout with a different small subject", VisualFixtures.Encode(width, height, (x, y) =>
                x is >= 68 and < 76 && y is >= 62 and < 70
                    ? ((x + y) % 2 == 0 ? SKColors.White : SKColors.Black) : Decoded(x, y)), false);
            Evaluate("repetitive", VisualFixtures.Encode(width, height, (x, y) =>
                (x / (9 + seed % 3) + y / 7) % 2 == 0 ? SKColors.LightGray : SKColors.DarkGray), false);
            Evaluate("solid", VisualFixtures.Encode(width, height, (_, _) => new SKColor(92, 95, 99)), false);

            SKColor Pixel(int x, int y) => Scene(x, y, seed);
            SKColor Decoded(int x, int y)
            {
                var offset = (y * width + x) * 4;
                return new SKColor(original.Rgba[offset], original.Rgba[offset + 1], original.Rgba[offset + 2]);
            }
            void Evaluate(string label, byte[] bytes, bool same = true)
            {
                pairs.Add(new Pair(label, same, originalHashes, Hashes(VisualFixtures.Read(bytes))));
            }
        }

        var thresholds = new[] { 0, 2, 4, 7 };
        var report = new
        {
            Pairs = pairs.Count,
            Algorithms = Enumerable.Range(0, 3).Select(index => new
            {
                Algorithm = new[] { "dHash64 production", "aHash64 reference", "pHash63 reference" }[index],
                Metrics = thresholds.Select(radius => Metrics(pairs, index, radius)),
                ByTransformAtFour = pairs.GroupBy(pair => pair.Category).Select(group => new
                {
                    Transform = group.Key, Same = group.First().Same, Matches = Metrics(group, index, 4).TP + Metrics(group, index, 4).FP
                })
            })
        };
        var results = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        output.WriteLine(results);
        Directory.CreateDirectory(Fixture.FixtureRoot);
        File.WriteAllText(Path.Combine(Fixture.FixtureRoot, "visual-accuracy-" + Guid.NewGuid().ToString("N") + ".json"), results);
        var baseline = Metrics(pairs, 0, CanonicalPixels.DefaultRadius);
        Assert.True(baseline.TP > 0);
        Assert.True(baseline.FN > 0);
        Assert.All(pairs.Where(pair => pair.Category is "exact copy" or "metadata edit" or "lossless conversion"),
            pair => Assert.Equal(pair.First[0], pair.Second[0]));
        Assert.All(pairs.Where(pair => pair.Category == "solid"), pair => Assert.Null(pair.Second[0]));
    }

    private static SKColor Scene(int x, int y, int seed)
    {
        var horizon = 40 + 13 * Math.Sin(x / (16.0 + seed % 8) + seed);
        var hill = Math.Exp(-((x - (25 + seed * 13 % 95)) * (x - (25 + seed * 13 % 95))) / 300.0);
        var reflection = Math.Cos(x / 12.0 + seed * .43) * Math.Sin(y / 8.0 + seed);
        var region = y < horizon ? 130 + y * .45 : 85 + hill * 52;
        var contrast = region + 36 * reflection + (seed % 5 - 2) * 4;
        return new SKColor(Shift(0, 0, contrast + 11), Shift(0, 0, contrast + 22 * hill),
            Shift(0, 0, contrast + (y < horizon ? 39 : -16)));
    }

    private static SKColor Adjust(SKColor c, double scale, double offset) =>
        new(Shift(c.Red, scale, offset), Shift(c.Green, scale, offset), Shift(c.Blue, scale, offset));

    private static byte Shift(byte c, double scale, double offset) => (byte)Math.Clamp(Math.Round(c * scale + offset), 0, 255);

    private static ulong?[] Hashes(DecodedImage image)
    {
        var difference = CanonicalPixels.Fingerprint(image).Perceptual;
        var average = Grid(image, 8);
        var mean = average.Average();
        var large = Grid(image, 32);
        var dct = new double[63];
        for (var v = 0; v < 8; v++)
        {
            for (var u = 0; u < 8; u++)
            {
                var index = v * 8 + u - 1;
                if (index < 0) continue;
                for (var y = 0; y < 32; y++)
                {
                    for (var x = 0; x < 32; x++)
                    {
                        dct[index] += large[y * 32 + x] * Cos[u, x] * Cos[v, y];
                    }
                }
            }
        }
        var informative = average.Max() - average.Min() >= 12;
        return [difference, informative ? Bits(average, mean) : null,
            informative ? Bits(dct, dct.Order().ElementAt(dct.Length / 2)) : null];
    }

    private static readonly double[,] Cos = BuildCos();

    private static double[,] BuildCos()
    {
        var result = new double[8, 32];
        for (var basis = 0; basis < 8; basis++)
        {
            for (var point = 0; point < 32; point++)
            {
                result[basis, point] = Math.Cos(Math.PI * (point + .5) * basis / 32) * (basis == 0 ? Math.Sqrt(.5) : 1);
            }
        }
        return result;
    }

    private static double[] Grid(DecodedImage image, int side)
    {
        var grid = new double[side * side];
        var counts = new int[grid.Length];
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var cell = y * side / image.Height * side + x * side / image.Width;
                var px = (y * image.Width + x) * 4;
                grid[cell] += (54 * image.Rgba[px] + 183 * image.Rgba[px + 1] + 19 * image.Rgba[px + 2] + 128) >> 8;
                counts[cell]++;
            }
        }
        return grid.Select((sum, i) => sum / counts[i]).ToArray();
    }

    private static ulong Bits(double[] grid, double threshold)
    {
        ulong result = 0;
        for (var i = 0; i < grid.Length; i++)
        {
            if (grid[i] > threshold) result |= 1UL << i;
        }
        return result;
    }

    private static Score Metrics(IEnumerable<Pair> pairs, int algorithm, int radius)
    {
        int tp = 0, fp = 0, fn = 0, tn = 0;
        foreach (var pair in pairs)
        {
            var match = pair.First[algorithm] is ulong first && pair.Second[algorithm] is ulong second &&
                CanonicalPixels.Distance(first, second) <= radius;
            if (pair.Same && match) tp++;
            else if (!pair.Same && match) fp++;
            else if (pair.Same) fn++;
            else tn++;
        }
        return new Score(radius, tp, fp, fn, tn, tp + fp == 0 ? null : (double)tp / (tp + fp),
            tp + fn == 0 ? null : (double)tp / (tp + fn));
    }

    private sealed record Pair(string Category, bool Same, ulong?[] First, ulong?[] Second);
    private sealed record Score(int Radius, int TP, int FP, int FN, int TN, double? Precision, double? Recall);
}
