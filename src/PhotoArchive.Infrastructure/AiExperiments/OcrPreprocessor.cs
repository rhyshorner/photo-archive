using PhotoArchive.Application.Ocr;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.VisualIdentity;

namespace PhotoArchive.Infrastructure.AiExperiments;

public static class OcrPreprocessor
{
    public static string Identity => "ocr-fullframe-srgb-gray127-box2048-png-v1/" + SkiaImageDecoder.DefaultPolicy.Decoder;

    public static OcrInput Prepare(DecodedImage image, CancellationToken cancellation)
    {
        var decoder = new SkiaImageDecoder(SkiaImageDecoder.DefaultPolicy);
        var input = new ModelPreprocessor(decoder, 2048).Prepare(image, 2048, cancellation);
        return new(input.Png.ToArray(), input.Sha256, input.Width, input.Height);
    }
}
