using System.Security.Cryptography;

namespace PhotoArchive.Infrastructure.AiExperiments;

// A single pinned data file. No archive extraction, installer or executable is involved.
public static class EnglishData
{
    public const int Bytes = 4113088;
    public const string Revision = "87416418657359cb625c412a48b6e1d6d41c29bd";
    public const string Url = "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/" + Revision + "/eng.traineddata";
    public const string Licence = "https://github.com/tesseract-ocr/tessdata_fast/blob/" + Revision + "/LICENSE";

    public static string Folder(string workspace) => Path.Combine(workspace, "components", "english-" + Revision);

    public static Task<string> DownloadAsync(string workspace, bool approved, IProgress<int>? progress, CancellationToken token) =>
        DownloadAsync(workspace, approved, new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, Credentials = null
        }, progress, token);

    internal static async Task<string> DownloadAsync(string workspace, bool approved, HttpMessageHandler handler,
        IProgress<int>? progress, CancellationToken token)
    {
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        if (!approved) throw new InvalidOperationException("Download needs your approval.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var bounded = deadline.Token;
        var folder = Folder(workspace);
        if (await InstalledAsync(folder, bounded).ConfigureAwait(false)) return folder;
        using var response = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, bounded).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long size && size != Bytes)
            throw new InvalidDataException("Unexpected download size.");
        await using var input = await response.Content.ReadAsStreamAsync(bounded).ConfigureAwait(false);
        return await StageAsync(folder, input, progress, bounded).ConfigureAwait(false);
    }

    public static async Task<string> ImportAsync(string workspace, string file, IProgress<int>? progress, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(file) || !Path.GetFileName(file).Equals("eng.traineddata", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose the English language file named eng.traineddata.");
        CheckPath(file);
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (input.Length != Bytes) throw new InvalidDataException("The English language file has an unexpected size.");
        var folder = Folder(workspace);
        if (await InstalledAsync(folder, token).ConfigureAwait(false)) return folder;
        return await StageAsync(folder, input, progress, token).ConfigureAwait(false);
    }

    private static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Choose a local drive.");
        for (var item = path; item is not null; item = Path.GetDirectoryName(item))
            if (Path.Exists(item) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Redirected component paths are unavailable.");
    }

    private static async Task<bool> InstalledAsync(string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var destination = Path.Combine(folder, "eng.traineddata");
        CheckPath(destination);
        if (!File.Exists(destination)) return false;
        await using var input = File.OpenRead(destination);
        if (input.Length != Bytes || Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)) != TesseractOcrProvider.EnglishDigest)
            throw new InvalidDataException("The managed copy failed verification. Choose another local installation.");
        return true;
    }

    private static async Task<string> StageAsync(string folder, Stream input, IProgress<int>? progress, CancellationToken token)
    {
        CheckPath(folder);
        Directory.CreateDirectory(folder);
        CheckPath(folder);
        var stage = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        var target = Path.Combine(folder, "eng.traineddata");
        var created = false;
        try
        {
            await using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true))
            {
                created = true;
                var buffer = new byte[65536];
                var total = 0;
                while (true)
                {
                    var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (count == 0) break;
                    total += count;
                    if (total > Bytes) throw new InvalidDataException("The file exceeds its approved size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    progress?.Report(total);
                }
                if (total != Bytes) throw new InvalidDataException("The file is incomplete.");
                output.Position = 0;
                if (Convert.ToHexString(await SHA256.HashDataAsync(output, token).ConfigureAwait(false)) != TesseractOcrProvider.EnglishDigest)
                    throw new InvalidDataException("The English data failed its SHA-256 check.");
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            CheckPath(target);
            File.Move(stage, target);
            created = false;
            return folder;
        }
        finally
        {
            if (created) File.Delete(stage);
        }
    }
}
