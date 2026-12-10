using System.Globalization;
using PhotoArchive.Application.Ocr;

namespace PhotoArchive.Infrastructure.AiExperiments;

public static class OcrTsv
{
    private sealed record Word(string Block, string Paragraph, string Line, int X, int Y, int Width, int Height,
        float Score, string Text);

    public static OcrResult Parse(string tsv, int width, int height)
    {
        if (width < 1 || height < 1 || width > 2048 || height > 2048 || tsv.Length > 1024 * 1024)
            throw new InvalidDataException("OcrOutputLimit");
        var words = new List<Word>();
        using var lines = new StringReader(tsv);
        while (lines.ReadLine() is { } line)
        {
            var fields = line.Split('\t', 12);
            if (fields.Length != 12 || fields[0] != "5" || string.IsNullOrWhiteSpace(fields[11])) continue;
            if (!int.TryParse(fields[6], CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(fields[7], CultureInfo.InvariantCulture, out var y) ||
                !int.TryParse(fields[8], CultureInfo.InvariantCulture, out var w) ||
                !int.TryParse(fields[9], CultureInfo.InvariantCulture, out var h) ||
                !float.TryParse(fields[10], CultureInfo.InvariantCulture, out var confidence))
                throw new InvalidDataException("OcrInvalidRegion");
            if (words.Count >= 10000) throw new InvalidDataException("OcrOutputLimit");
            words.Add(new(fields[2], fields[3], fields[4], x, y, w, h, confidence, fields[11]));
        }
        var regions = new List<OcrRegion>();
        foreach (var group in words.GroupBy(w => (w.Block, w.Paragraph, w.Line)))
        {
            var left = group.Min(w => w.X);
            var top = group.Min(w => w.Y);
            var right = group.Max(w => w.X + w.Width);
            var bottom = group.Max(w => w.Y + w.Height);
            regions.Add(new(regions.Count, string.Join(" ", group.Select(w => w.Text)), (double)left / width,
                (double)top / height, (double)(right - left) / width, (double)(bottom - top) / height,
                group.Average(w => w.Score)));
        }
        var text = string.Join("\n", regions.Select(r => r.Text));
        var result = new OcrResult(regions.Count == 0 ? OcrStatus.NoText : OcrStatus.Complete, text, regions);
        OcrValidation.Validate(result);
        return result;
    }
}
