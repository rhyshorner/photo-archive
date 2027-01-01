using System.Diagnostics;
using System.Security.Cryptography;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.Faces;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.BinaryIdentity;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace PhotoArchive.InventoryTests;

public sealed class CameraAnalysisTests(ITestOutputHelper output)
{
    private static byte[] Camera()
    {
        using var bitmap = new SKBitmap(8160, 6120);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.LightBlue);
        using var paint = new SKPaint { Color = SKColors.OrangeRed, IsAntialias = true };
        canvas.DrawCircle(2300, 2000, 1550, paint);
        using var font = new SKFont(SKTypeface.Default, 680);
        paint.Color = SKColors.Black;
        canvas.DrawText("ARCHIVE", 1600, 4800, SKTextAlign.Left, font, paint);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        return data.ToArray();
    }

    internal static byte[] SamsungMotion(byte[] primary)
    {
        // One declared 58-byte block with a complete, synthetic MP4 envelope.
        return [.. primary, 0, 0, 0x30, 0x0a, 16, 0, 0, 0, .. "MotionPhoto_Data"u8,
            .. "\0\0\0\u0010ftypisom\0\0\0\0\0\0\0\x09moov\0\0\0\0\x09mdat\0"u8,
            .. "SEFH"u8, 101, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0x30, 0x0a, 58, 0, 0, 0,
            58, 0, 0, 0, 24, 0, 0, 0, .. "SEFT"u8];
    }

    private static DecodedImage Decode(byte[] bytes, SkiaImageDecoder? decoder = null)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return (decoder ?? SkiaImageDecoder.ForAnalysis(VisualFixtures.Policy)).Decode(stream, default);
    }

    [Fact]
    public async Task Camera_retry_retains_full_results_and_only_suggests_scaled_matches()
    {
        using var fixture = new Fixture();
        var bytes = Camera();
        var image = Path.Combine(fixture.Archive, "camera.jpg");
        File.WriteAllBytes(image, SamsungMotion(bytes));
        File.WriteAllBytes(Path.Combine(fixture.Archive, "other.jpg"), SamsungMotion(VisualFixtures.JpegMarker(bytes, 0xfe, "other"u8)));
        File.WriteAllBytes(Path.Combine(fixture.Archive, "small.png"), VisualFixtures.Encode(96, 72, VisualFixtures.Pattern));
        File.WriteAllText(image + ".xmp", "<fixture>unchanged</fixture>");
        static (string Hash, DateTime Created, DateTime Modified, FileAttributes Attributes) Observe(string path)
        {
            var info = new FileInfo(path);
            return (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), info.CreationTimeUtc, info.LastWriteTimeUtc, info.Attributes);
        }
        var hashes = Directory.GetFiles(fixture.Archive).ToDictionary(path => path, Observe);
        var files = new WindowsArchiveFileSystem();
        var source = fixture.Service(files).Register(fixture.Archive, "Synthetic camera");
        fixture.Store.Enqueue(source.Id);
        while (await fixture.Worker(files).RunNextAsync()) { }
        var reads = new WindowsBinaryFiles(files);
        var scope = new DescriptionScope("", false, false, new("unused", "1", "local", "unused", "unused", "", null, 0, false), new());
        async Task<ScanJob> Run(SkiaImageDecoder decoder, long? retry = null)
        {
            var job = fixture.Store.EnqueueProcessing(source.Id, scope, false, false, true, false, discover: false, retryWorkflow: retry);
            var worker = new ScanWorker(fixture.Store, files, fixture.Clock,
                visual: new VisualWorker(fixture.Store, fixture.Store, files, reads, decoder));
            while (await worker.RunNextAsync()) { }
            return fixture.Store.Job(job);
        }
        var previous = await Run(new(fixture.Store.VisualPolicy));
        Assert.Equal((1L, 2L), (previous.Candidates, previous.Unsupported));
        var decoder = SkiaImageDecoder.ForAnalysis(fixture.Store.VisualPolicy);
        var result = await Run(decoder, previous.Id);
        Assert.Equal((2L, 0L, 0L), (result.Candidates, result.Skipped, result.Unsupported));
        Assert.Equal((2L, 2L), fixture.Store.ProcessingTargetCounts(result));
        Assert.Empty(fixture.Store.VisualGroups(null, null).Items);
        var anchor = fixture.Store.GetInventory(new()).Items.Single(i => i.FileName == "camera.jpg");
        Assert.False(anchor.HasVisualEquivalent);
        var match = Assert.Single(fixture.Store.Similar(anchor.Id, 0).Items);
        Assert.Equal("", match.Digest);
        Assert.Equal(3, (await Run(decoder)).Skipped);
        Assert.All(hashes, pair => Assert.Equal(pair.Value, Observe(pair.Key)));
    }

    [Fact]
    public void Camera_preparation_is_bounded_oriented_and_cancellable()
    {
        var bytes = Camera();
        var rotated = SamsungMotion(VisualFixtures.OrientedJpeg(bytes, 6));
        var decoder = SkiaImageDecoder.ForAnalysis(VisualFixtures.Policy);
        var process = Process.GetCurrentProcess();
        var before = process.WorkingSet64;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        var image = Decode(rotated, decoder);
        var decodeTime = timer.ElapsedMilliseconds;
        var managed = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var hash = CanonicalPixels.Fingerprint(image);
        var prepared = new ModelPreprocessor(decoder).Prepare(image, 640, default);
        var face = YuNetFaceProvider.PrepareInput(image);
        var aligned = SFaceAlignment.Prepare(image, FaceTests.Face() with { Landmarks =
            [new(.3, .3), new(.4, .3), new(.35, .36), new(.3, .42), new(.4, .42)] });
        var ocr = OcrPreprocessor.Prepare(Decode(rotated, SkiaImageDecoder.ForOcr(VisualFixtures.Policy)), default);
        process.Refresh();
        output.WriteLine($"Decode {decodeTime} ms, all preparation {timer.ElapsedMilliseconds} ms, managed decode {managed:N0} bytes, RGBA {image.Rgba.Length:N0}, working set {before:N0} to {process.WorkingSet64:N0}, peak {process.PeakWorkingSet64:N0}");
        Assert.Equal(DecodedImage.ScaledJpeg, image.Format);
        Assert.Equal((4080, 3060, 6), (image.Width, image.Height, image.Orientation));
        Assert.Equal((3060, 4080), (hash.Width, hash.Height));
        Assert.Equal((480, 640), (prepared.Width, prepared.Height));
        Assert.EndsWith(DecodedImage.ScaledJpeg, prepared.Representation);
        Assert.Equal((480, 640), (face.ResizedWidth, face.ResizedHeight));
        Assert.Equal(3 * 112 * 112, aligned.Pixels.Length);
        Assert.True(ocr.Width < ocr.Height && ocr.Height <= 2048);
        Assert.True(managed < 64 * 1024 * 1024);
        Assert.Equal(8, Decode(VisualFixtures.OrientedJpeg(bytes, 8)).Orientation);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => decoder.Decode(new MemoryStream(bytes), cancel.Token));
        Assert.Throws<DecodeException>(() => Decode(bytes, SkiaImageDecoder.ForAnalysis(VisualFixtures.Policy with { MaxPixels = 1 })));
        Assert.Throws<DecodeException>(() => Decode(bytes, SkiaImageDecoder.ForAnalysis(VisualFixtures.Policy with { MaxEdge = 8000 })));
        Assert.Throws<DecodeException>(() => Decode(bytes[..^2]));
        var header = bytes.AsSpan().IndexOf(new byte[] { 0xff, 0xc0 });
        bytes[header + 7] = 0x20;
        bytes[header + 8] = 0x00;
        Assert.Equal("VisualResourceLimit", Assert.Throws<DecodeException>(() => Decode(bytes)).Category);
    }

    [Fact]
    public void Read_only_Jpeg_accepts_validated_colour_and_motion_envelopes()
    {
        using var colour = SKColorSpace.CreateSrgbLinear();
        using var bitmap = new SKBitmap(new SKImageInfo(240, 160, SKColorType.Rgba8888, SKAlphaType.Opaque, colour));
        bitmap.Erase(SKColors.CornflowerBlue);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        var jpeg = encoded.ToArray();
        Assert.Equal(Decode(jpeg, SkiaImageDecoder.ForBrowsing(VisualFixtures.Policy, 240)).Rgba, Decode(jpeg).Rgba);
        Assert.Throws<DecodeException>(() => VisualFixtures.Read(jpeg));
        var plain = VisualFixtures.Encode(96, 72, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
        var xmp = "http://ns.adobe.com/xap/1.0/\0<rdf:Description GCamera:MicroVideoOffset=\"4128\"/>"u8;
        var motion = VisualFixtures.JpegMarker(plain, 0xe1, xmp);
        var video = new byte[4128];
        "\0\0\0\u0010ftypisom\0\0\0\0\0\0\0\x09moov\0\0\0\x10\x07mdat"u8.CopyTo(video);
        Assert.Equal(Decode(plain).Rgba, Decode([.. motion, .. video]).Rgba);
        Assert.Throws<DecodeException>(() => Decode([.. motion, .. video[..^1]]));
        Assert.Throws<DecodeException>(() => Decode([.. plain, .. plain]));
        Assert.Throws<DecodeException>(() => Decode(VisualFixtures.JpegMarker(plain, 0xe2, "MPF\0"u8)));
        Assert.Throws<DecodeException>(() => Decode(VisualFixtures.JpegMarker(plain, 0xe2, "ICC_PROFILE\0\x01\x02broken"u8)));
    }

    [Fact]
    public void Analysis_checks_declared_motion_boundaries_and_preserves_primary_pixels()
    {
        var plain = VisualFixtures.Encode(96, 72, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
        var xmp = """
            <r xmlns:c="http://ns.google.com/photos/1.0/container/" xmlns:i="http://ns.google.com/photos/1.0/container/item/">
              <c:Directory>
                <c:Item i:Mime="image/jpeg" i:Semantic="Primary" i:Padding="3"/>
                <c:Item i:Mime="video/mp4" i:Semantic="MotionPhoto" i:Length="34"/>
              </c:Directory>
            </r>
            """;
        var motion = VisualFixtures.JpegMarker(plain, 0xe1,
            [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. System.Text.Encoding.UTF8.GetBytes(xmp)]);
        var video = "\0\0\0\u0010ftypisom\0\0\0\0\0\0\0\x09moov\0\0\0\0\x09mdat\0"u8.ToArray();
        byte[] bytes = [.. motion, 0, 255, 0, .. video];
        var expected = Decode(plain);
        Assert.Equal(expected.Rgba, Decode(bytes).Rgba);
        Assert.Equal(expected.Rgba, Decode(bytes, SkiaImageDecoder.ForOcr(VisualFixtures.Policy)).Rgba);
        Assert.Throws<DecodeException>(() => Decode([.. motion, 0, 255, .. video]));
        Assert.Throws<DecodeException>(() => Decode([.. motion, 0, 1, 0, .. video]));
        Assert.Throws<DecodeException>(() => Decode([.. bytes, 0]));
        Assert.Throws<DecodeException>(() => Decode([.. plain, .. video]));
        Assert.Throws<DecodeException>(() => Decode([.. plain, 1, 2, 3]));
        Assert.Throws<DecodeException>(() => Decode([.. plain, .. plain]));
        Assert.Equal(expected.Rgba, Decode([.. plain, 0, 255, 0]).Rgba);
        Assert.Throws<DecodeException>(() => Decode([.. plain, .. new byte[4097]]));
        var samsung = SamsungMotion(plain);
        Assert.Equal(expected.Rgba, Decode(samsung).Rgba);
        Assert.Throws<DecodeException>(() => Decode([.. plain, 1, .. samsung[plain.Length..]]));
        samsung[^16]--;
        Assert.Throws<DecodeException>(() => Decode(samsung));
    }

    [Fact]
    public void Uncalibrated_exif_requires_a_valid_embedded_colour_profile()
    {
        using var colour = SKColorSpace.CreateSrgbLinear();
        using var bitmap = new SKBitmap(new SKImageInfo(96, 72, SKColorType.Rgba8888, SKAlphaType.Opaque, colour));
        bitmap.Erase(SKColors.CornflowerBlue);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        var plain = VisualFixtures.Encode(96, 72, VisualFixtures.Pattern, SKEncodedImageFormat.Jpeg);
        byte[] exif = [.. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 1, 0, 1, 160, 3, 0, 1, 0, 0, 0, 255, 255, 0, 0, 0, 0, 0, 0];
        var tagged = VisualFixtures.JpegMarker(encoded.ToArray(), 0xe1, exif);
        Assert.Equal(Decode(encoded.ToArray()).Rgba, Decode(tagged).Rgba);
        Assert.Throws<DecodeException>(() => Decode(VisualFixtures.JpegMarker(plain, 0xe1, exif)));
    }

    [ApprovedLocalRuntimeFact]
    public async Task Local_description_of_synthetic_camera_input()
    {
        using var provider = AiRuntimeIntegrationTests.OpenApprovedProvider();
        var model = await provider.InspectAsync(OllamaDescriptionProvider.StandardModel, default);
        Assert.Equal(InferenceStatus.Success, model.Status);
        Assert.Equal("84f7ed8042fa7cdbd902f7dcb7d0370e032095047cc3244179f263b77b5bc318", model.Model!.Revision);
        var decoder = SkiaImageDecoder.ForAnalysis(VisualFixtures.Policy);
        using var stream = new MemoryStream(SamsungMotion(Camera()));
        var input = new ModelPreprocessor(decoder).Prepare(stream, 640, default);
        var result = await provider.DescribeAsync(new(model.Model, input, new(KeepAliveSeconds: 0)), default);
        Assert.True(result.Status is InferenceStatus.Success or InferenceStatus.Partial, result.Status.ToString());
        Assert.NotNull(result.Description);
        output.WriteLine(result.ExperimentalOutput);
    }

    [OcrNativeFact]
    public async Task Camera_text_and_visual_search_use_local_providers()
    {
        var bytes = SamsungMotion(Camera());
        var ocr = TesseractOcrProvider.OpenConfigured(Environment.GetEnvironmentVariable("PHOTOARCHIVE_OCR_HOST")!, out var availability);
        Assert.True(ocr is not null, availability);
        var input = ocr.Prepare(Decode(bytes, SkiaImageDecoder.ForOcr(VisualFixtures.Policy)), default);
        var result = await ocr.RecogniseAsync(input, default);
        Assert.Contains("ARCHIVE", result.Text, StringComparison.OrdinalIgnoreCase);
        var root = Path.GetDirectoryName(Fixture.FixtureRoot)!;
        using var clip = new ClipSemanticProvider(Path.Combine(root, "semantic-model", "clip-vit-base-patch32"));
        var embedding = await clip.ImageAsync(clip.Prepare(Decode(bytes), default), default);
        Assert.Equal(512, embedding.Length);
        Assert.All(embedding, value => Assert.True(float.IsFinite(value)));
    }
}
