using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using PhotoArchive.Application.AiExperiments;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed record RuntimeApproval(string Executable, string Models, string Digest);
public sealed record LocalAiSettings(string? Model = OllamaDescriptionProvider.StandardModel,
    RuntimeApproval? Approval = null, bool AutoStart = false);

public enum RuntimeState { Unavailable, Stopped, Starting, Unresponsive, Running, Failed }

public sealed record RuntimeStatus(RuntimeState State, string Message, LocalModel? Model = null);

public sealed class LocalAiRuntime
{
    private readonly SemaphoreSlim gate = new(1);
    private static readonly Uri Endpoint = new("http://127.0.0.1:11434/");

    public static RuntimeApproval InspectFiles(string executable, string models)
    {
        if (!Path.GetFileName(executable).Equals("ollama.exe", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(models)) throw new InvalidDataException("Choose ollama.exe and an existing model folder.");
        foreach (var path in new[] { executable, models })
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
                throw new InvalidDataException("Choose a local installation on a fixed drive.");
            for (var part = Path.GetFullPath(path); part is not null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Choose an installation without redirected paths.");
        }
        using var file = File.OpenRead(executable);
        return new(executable, models, Convert.ToHexString(SHA256.HashData(file)));
    }

    internal static ProcessStartInfo LaunchInfo(RuntimeApproval approval)
    {
        var start = new ProcessStartInfo(approval.Executable, "serve")
        {
            WorkingDirectory = Path.GetDirectoryName(approval.Executable)!,
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("OLLAMA_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["OLLAMA_HOST"] = "127.0.0.1:11434";
        start.Environment["OLLAMA_NO_CLOUD"] = "1";
        start.Environment["OLLAMA_MODELS"] = approval.Models;
        start.Environment["OLLAMA_NUM_PARALLEL"] = "1";
        return start;
    }

    internal static async Task<RuntimeStatus> ProbeAsync(Uri endpoint, string? model, bool installed, CancellationToken token)
    {
        using var provider = new OllamaDescriptionProvider(endpoint, TimeSpan.FromSeconds(3));
        var selected = model is OllamaDescriptionProvider.StandardModel or OllamaDescriptionProvider.LightweightModel;
        var result = await provider.InspectAsync(selected ? model! : OllamaDescriptionProvider.StandardModel, token);
        token.ThrowIfCancellationRequested();
        if (result.Status == InferenceStatus.ProviderUnavailable)
        {
            using var socket = new TcpClient();
            try { await socket.ConnectAsync(IPAddress.Loopback, endpoint.Port, token); }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                return installed ? new(RuntimeState.Stopped, "Installed · stopped") :
                    new(RuntimeState.Unavailable, "Ollama unavailable · choose an installation");
            }
            catch (SocketException) { return new(RuntimeState.Unavailable, "Local service unavailable · reconnect"); }
        }
        if (result.Status is not (InferenceStatus.Success or InferenceStatus.ModelUnavailable or InferenceStatus.UnsupportedCapability))
            return new(RuntimeState.Unresponsive, "Local service unresponsive · check Ollama and reconnect");
        if (!selected) return new(RuntimeState.Running, "Running · choose a model");
        return result.Status switch
        {
            InferenceStatus.Success => new(RuntimeState.Running, "Running · model ready", result.Model),
            InferenceStatus.UnsupportedCapability => new(RuntimeState.Running, "Running · model lacks vision support"),
            _ => new(RuntimeState.Running, "Running · model missing or unavailable locally")
        };
    }

    public Task<RuntimeStatus> CheckAsync(LocalAiSettings settings, string? installedPath,
        bool start, Action? starting, CancellationToken token) =>
        CheckAsync(settings, installedPath, start, starting, token, Endpoint, Process.Start);

    internal async Task<RuntimeStatus> CheckAsync(LocalAiSettings settings, string? installedPath,
        bool start, Action? starting, CancellationToken token, Uri endpoint, Func<ProcessStartInfo, Process?> launch)
    {
        await gate.WaitAsync(token);
        try
        {
            var state = await ProbeAsync(endpoint, settings.Model, File.Exists(installedPath), token);
            if (!start || state.State != RuntimeState.Stopped || settings.Approval is not { } approval) return state;
            starting?.Invoke();
            using var executable = File.OpenRead(approval.Executable);
            if (await Task.Run(() => InspectFiles(approval.Executable, approval.Models), token) != approval)
                return new(RuntimeState.Failed, "Installation changed · approve it again");
            token.ThrowIfCancellationRequested();
            using var process = launch(LaunchInfo(approval));
            if (process is null) return new(RuntimeState.Failed, "Could not start Ollama · retry");
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(25))
            {
                await Task.Delay(500, token);
                state = await ProbeAsync(endpoint, settings.Model, true, token);
                if (state.State == RuntimeState.Running) return state;
                if (process.HasExited) return new(RuntimeState.Failed, "Ollama exited during startup · check installation and retry");
            }
            return new(RuntimeState.Failed, "Startup timed out · reconnect or retry");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(RuntimeState.Failed, "Cannot start Ollama · check the approved installation and model folder");
        }
        finally { gate.Release(); }
    }
}
