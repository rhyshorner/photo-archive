namespace PhotoArchive.Application.Inventory;

public static class CandidateFormats
{
    private static readonly Dictionary<string, string> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "JPEG", [".jpeg"] = "JPEG", [".png"] = "PNG", [".tif"] = "TIFF",
        [".tiff"] = "TIFF", [".bmp"] = "BMP", [".gif"] = "GIF", [".webp"] = "WebP",
        [".heic"] = "HEIC", [".heif"] = "HEIF", [".dng"] = "DNG", [".arw"] = "RAW",
        [".cr2"] = "RAW", [".cr3"] = "RAW", [".crw"] = "RAW", [".nef"] = "RAW",
        [".nrw"] = "RAW", [".orf"] = "RAW", [".raf"] = "RAW", [".rw2"] = "RAW",
        [".pef"] = "RAW", [".srw"] = "RAW", [".rwl"] = "RAW", [".3fr"] = "RAW",
        [".iiq"] = "RAW", [".x3f"] = "RAW"
    };

    public static Candidate? Recognize(WorkDirectory directory, string key, FileObservation file)
    {
        var extension = Path.GetExtension(file.Name).ToLowerInvariant();
        return Formats.TryGetValue(extension, out var format)
            ? new Candidate(key, ArchivePaths.Append(directory.RelativePath, file.Name), extension, format, file)
            : null;
    }
}
