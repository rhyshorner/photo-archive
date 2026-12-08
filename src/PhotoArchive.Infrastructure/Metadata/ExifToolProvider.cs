using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Metadata;

public sealed class ExifToolProvider(string? executable, bool persistent = true, TimeSpan? timeout = null)
    : IMetadataProvider, IDisposable
{
    private const int OutputLimit = 2 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] ReadOptions =
        ["-j", "-G0:1:4:7", "-a", "-u", "-struct", "-n", "-e", "-api", "StructFormat=JSONQ"];
    private readonly SemaphoreSlim serial = new(1);
    private Process? process;
    private Task? errors;
    private long request;
    private MetadataProviderInfo? provider;
    internal int? ProcessId => process is { HasExited: false } running ? running.Id : null;

    public async Task<MetadataProviderInfo> IdentifyAsync(CancellationToken cancellation)
    {
        await serial.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (provider is not null)
            {
                return provider;
            }
            var version = (await RunOnce(["-ver"], cancellation).ConfigureAwait(false)).Trim();
            if (!Version.TryParse(version, out _))
            {
                throw new ArchiveReadException("ProviderVersion");
            }
            return provider = new MetadataProviderInfo("ExifTool", version, "grouped-structured-numeric-v1");
        }
        finally
        {
            serial.Release();
        }
    }

    public async Task<ProviderRead> ReadAsync(string absolutePath, CancellationToken cancellation)
    {
        if (!Path.IsPathFullyQualified(absolutePath) || absolutePath.Any(char.IsControl) ||
            absolutePath.StartsWith(@"\\?\", StringComparison.Ordinal) || absolutePath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new ArchiveReadException("UnsafeProviderPath");
        }

        var path = absolutePath.Replace('\\', '/');
        await serial.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            string json;
            if (persistent)
            {
                json = await RunPersistent(path, cancellation).ConfigureAwait(false);
            }
            else
            {
                json = await RunOnce([.. ReadOptions, path], cancellation, allowReadError: true).ConfigureAwait(false);
            }
            return Parse(json);
        }
        catch (JsonException)
        {
            Reset();
            throw new ArchiveReadException("ProviderProtocol", true);
        }
        catch (DecoderFallbackException)
        {
            Reset();
            throw new ArchiveReadException("ProviderEncoding", true);
        }
        finally
        {
            serial.Release();
        }
    }

    private async Task<string> RunPersistent(string path, CancellationToken cancellation)
    {
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timed.CancelAfter(timeout ?? TimeSpan.FromSeconds(12));
        try
        {
            if (process is null || process.HasExited)
            {
                Reset();
                process = Start(["-stay_open", "True", "-@", "-"]);
                errors = DrainErrors(process.StandardError);
            }
            var id = (++request).ToString(CultureInfo.InvariantCulture);
            var invocation = string.Join("\n", ReadOptions) + "\n" + path + "\n-execute" + id + "\n";
            await process.StandardInput.WriteAsync(invocation.AsMemory(), timed.Token).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(timed.Token).ConfigureAwait(false);
            return await ReadBounded(process.StandardOutput, "{ready" + id + "}", timed.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            Reset();
            throw new ArchiveReadException("ProviderTimeout", true);
        }
        catch (IOException exception)
        {
            Reset();
            if (exception is ArchiveReadException classified)
            {
                throw classified;
            }
            throw new ArchiveReadException("ProviderProcess", true);
        }
        catch (OperationCanceledException)
        {
            Reset();
            throw;
        }
    }

    private async Task<string> RunOnce(string[] options, CancellationToken cancellation, bool allowReadError = false)
    {
        using var local = Start(["-@", "-"]);
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timed.CancelAfter(timeout ?? TimeSpan.FromSeconds(12));
        var stderr = DrainErrors(local.StandardError);
        try
        {
            await local.StandardInput.WriteAsync((string.Join("\n", options) + "\n").AsMemory(), timed.Token).ConfigureAwait(false);
            local.StandardInput.Close();
            var result = await ReadBounded(local.StandardOutput, null, timed.Token).ConfigureAwait(false);
            await local.WaitForExitAsync(timed.Token).ConfigureAwait(false);
            if (local.ExitCode != 0 && (!allowReadError || string.IsNullOrWhiteSpace(result)))
            {
                throw new ArchiveReadException("ProviderProcess", true);
            }
            return result;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new ArchiveReadException("ProviderTimeout", true);
        }
        finally
        {
            Kill(local);
            await stderr.ConfigureAwait(false);
        }
    }

    private Process Start(string[] args)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
            !Path.GetFileName(executable).Equals("exiftool.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
        {
            throw new ArchiveReadException("ProviderUnavailable", true);
        }
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment.Remove("PERL5OPT");
        start.Environment.Remove("PERL5LIB");
        start.Environment.Remove("PERLLIB");
        start.Environment["LC_ALL"] = "C";
        foreach (var arg in new[] { "-config", "", "-charset", "filename=UTF8" }.Concat(args))
        {
            start.ArgumentList.Add(arg);
        }
        try
        {
            return Process.Start(start) ?? throw new ArchiveReadException("ProviderProcess", true);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new ArchiveReadException("ProviderProcess", true);
        }
    }

    private static async Task<string> ReadBounded(StreamReader reader, string? marker, CancellationToken token)
    {
        var result = new StringBuilder();
        var buffer = new char[8192];
        while (await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var count && count > 0)
        {
            var prior = result.Length;
            if (prior + count > OutputLimit)
            {
                throw new ArchiveReadException("ProviderOutputLimit");
            }
            result.Append(buffer, 0, count);
            if (marker is not null)
            {
                var start = Math.Max(0, prior - marker.Length - 3);
                var tail = result.ToString(start, result.Length - start);
                var index = tail.IndexOf("\n" + marker + "\r\n", StringComparison.Ordinal);
                if (index < 0)
                {
                    index = tail.IndexOf("\n" + marker + "\n", StringComparison.Ordinal);
                }
                if (index >= 0)
                {
                    return result.ToString(0, start + index + 1);
                }
            }
        }
        return marker is null ? result.ToString() : throw new ArchiveReadException("ProviderProcess", true);
    }

    private static async Task DrainErrors(StreamReader reader)
    {
        try
        {
            var buffer = new char[4096];
            while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public static ProviderRead Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 48 });
        if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() != 1 ||
            document.RootElement[0].ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected a single metadata response.");
        }
        var tags = new List<MetadataTag>();
        string? issue = null;
        var failed = false;
        foreach (var property in document.RootElement[0].EnumerateObject())
        {
            if (property.Name == "SourceFile")
            {
                continue;
            }
            var parts = property.Name.Split(':');
            var tag = parts[^1];
            if (tag is "Error" or "Warning" && parts[0] == "ExifTool")
            {
                failed |= tag == "Error";
                issue = failed ? "MalformedOrUnreadableImage" : "ProviderWarning";
                continue;
            }
            if (tags.Count >= 4096)
            {
                issue ??= "EvidenceTagLimit";
                break;
            }
            var container = parts[0] switch
            {
                "EXIF" => "exif", "IPTC" => "iptc-iim", "XMP" => "xmp", "File" or "System" => "file", _ => "other"
            };
            var hasGroup = parts.Length > 2 && !parts[1].StartsWith("ID-", StringComparison.Ordinal) &&
                !parts[1].StartsWith("Copy", StringComparison.Ordinal);
            var group = hasGroup ? parts[1] : parts[0];
            var identifierStart = hasGroup ? 2 : 1;
            if (group == "System")
            {
                continue;
            }
            string? language = null;
            if (container == "xmp" && tag.IndexOf('-') is > 0 and var suffix)
            {
                language = tag[(suffix + 1)..];
                tag = tag[..suffix];
            }
            else if (container == "xmp" && tag is "Title" or "Description" or "Rights" or "UsageTerms")
            {
                language = "x-default";
            }
            tags.Add(new MetadataTag(container, group, container == "xmp" ? group : null, tag,
                parts.Length - 1 > identifierStart ? string.Join(":", parts[identifierStart..^1]) : null,
                language, property.Value.Clone()));
        }
        return new ProviderRead(tags, issue, failed);
    }

    private void Reset()
    {
        if (process is not null)
        {
            Kill(process);
            process.Dispose();
            process = null;
            errors = null;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        Reset();
        serial.Dispose();
    }
}
