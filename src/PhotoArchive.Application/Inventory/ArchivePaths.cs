namespace PhotoArchive.Application.Inventory;

public static class ArchivePaths
{
    public static string NormalizeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new InventoryPolicyException("Select a fully qualified filesystem directory.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    public static bool Overlaps(string first, string second) =>
        Under(first, second) || Under(second, first);

    public static bool Under(string root, string path) =>
        string.Equals(root, path, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    public static bool SafeSegment(string name) =>
        name.Length > 0 && name is not "." and not ".." &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !name.Contains('/') && !name.Contains('\\') && !name.Contains(':') &&
        !name.EndsWith(' ') && !name.EndsWith('.');

    public static string Append(string prefix, string name) => prefix.Length == 0 ? name : prefix + "/" + name;

    public static string Resolve(string root, string relative)
    {
        if (relative.Length == 0)
        {
            return root;
        }

        var parts = relative.Split('/');
        if (!parts.All(SafeSegment))
        {
            throw new ArchiveReadException("UnsafePath");
        }

        var result = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        return Under(root, result) ? result : throw new ArchiveReadException("UnsafePath");
    }
}
