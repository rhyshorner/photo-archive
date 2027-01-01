using System.Globalization;
using System.Text.Json;

namespace PhotoArchive.Application.Metadata;

public static class MetadataDisplay
{
    public static string? Exposure(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var seconds) ||
            !double.IsFinite(seconds) || seconds <= 0) return null;

        // Only show a reciprocal when it agrees with the observed duration.
        // A rounded or non-reciprocal exposure retains its seconds value.
        if (seconds < 1)
        {
            var denominator = Math.Round(1 / seconds);
            if (denominator is >= 2 and <= 1_000_000 && Math.Abs(seconds * denominator - 1) <= 0.000001)
                return $"1/{denominator:0} s";
        }
        return seconds.ToString("G", CultureInfo.CurrentCulture) + " s";
    }
}
