using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PhotoArchive.Application.AiExperiments;

namespace PhotoArchive.Infrastructure.AiExperiments;

public sealed class OllamaDescriptionProvider : ILocalDescriptionProvider, IDisposable
{
    public const string StandardModel = "qwen3-vl:4b-instruct-q4_K_M";
    public const string LightweightModel = "qwen3-vl:2b-instruct-q4_K_M";
    private const string Provider = "photoarchive.ollama-local";
    private const string ProviderVersion = "1";
    private const int EnvelopeLimit = 1024 * 1024;
    private readonly HttpClient client;
    private readonly TimeSpan timeout;
    private readonly SemaphoreSlim gate = new(1);

    public OllamaDescriptionProvider(Uri? endpoint = null, TimeSpan? timeout = null)
    {
        endpoint ??= new Uri("http://127.0.0.1:11434/");
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != "http" || endpoint.Host != "127.0.0.1" ||
            endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("Use an HTTP endpoint on 127.0.0.1.", nameof(endpoint));
        this.timeout = timeout ?? TimeSpan.FromMinutes(3);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = endpoint,
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
    }

    public Task<ModelInspection> InspectAsync(string model, CancellationToken cancellation) =>
        RunAsync(token => InspectCoreAsync(model, token), status => new ModelInspection(status), cancellation,
            InferenceStatus.ProviderUnavailable);

    public async Task<DescriptionResult> DescribeAsync(DescriptionRequest request, CancellationToken cancellation)
    {
        if (request.Capability != DescriptionContract.Capability || request.Schema != DescriptionContract.SchemaVersion ||
            request.Prompt != DescriptionContract.PromptVersion)
            return new(InferenceStatus.UnsupportedCapability);
        if (!request.Model.Vision)
            return new(InferenceStatus.UnsupportedCapability);
        if (request.Input.Width is < 1 or > ModelPreprocessor.MaxEdge ||
            request.Input.Height is < 1 or > ModelPreprocessor.MaxEdge ||
            request.Input.Png.Length is < 8 or > ModelPreprocessor.MaxInputBytes ||
            !request.Input.Png.Span.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            request.Input.Sha256 != DescriptionContract.HashInput(request.Input.Png.Span))
            return new(InferenceStatus.InvalidInput);
        if (request.Settings is not { Context: >= 2048 and <= 16384, MaxTokens: >= 64 and <= 2048,
            Temperature: >= 0 and <= 1, KeepAliveSeconds: >= 0 and <= 600, GpuLayers: null or 0 })
            return new(InferenceStatus.InvalidInput);

        var started = Stopwatch.GetTimestamp();
        var result = await RunAsync(token => DescribeCoreAsync(request, token),
            status => new DescriptionResult(status), cancellation, InferenceStatus.ProviderFailure);
        return result with { Metrics = (result.Metrics ?? new(0, 0)) with
            { RequestMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds } };
    }

    private async Task<ModelInspection> InspectCoreAsync(string model, CancellationToken token)
    {
        if (!ValidLocalTag(model))
            return new(InferenceStatus.ModelUnavailable);
        using var version = await SendAsync("api/version", null, token);
        var runtimeVersion = String(version.RootElement, "version");
        if (!Version.TryParse(runtimeVersion?.Split('-')[0], out _))
            return new(InferenceStatus.ProviderUnavailable);
        using var tags = await SendAsync("api/tags", null, token);
        foreach (var tag in tags.RootElement.GetProperty("models").EnumerateArray())
        {
            if (String(tag, "name") != model || HasRemote(tag))
                continue;
            var digest = String(tag, "digest");
            if (digest is not { Length: 64 } || !digest.All(Uri.IsHexDigit) || Count(tag, "size") is not > 0)
                return new(InferenceStatus.ModelUnavailable);
            using var show = await SendAsync("api/show", new { model }, token);
            var details = show.RootElement;
            if (HasRemote(details))
                return new(InferenceStatus.ModelUnavailable);
            var vision = details.GetProperty("capabilities").EnumerateArray().Any(c => c.GetString() == "vision");
            var modelDetails = details.GetProperty("details");
            long? context = null;
            if (details.TryGetProperty("model_info", out var info) && String(info, "general.architecture") is { } architecture)
                context = Count(info, architecture + ".context_length");
            var resolved = new LocalModel(Provider, ProviderVersion, "ollama", runtimeVersion!, model,
                digest.ToLowerInvariant(), String(modelDetails, "quantization_level"), Count(tag, "size")!.Value, vision,
                String(modelDetails, "parameter_size"), context);
            return new(vision ? InferenceStatus.Success : InferenceStatus.UnsupportedCapability, resolved);
        }
        return new(InferenceStatus.ModelUnavailable);
    }

    private async Task<DescriptionResult> DescribeCoreAsync(DescriptionRequest request, CancellationToken token)
    {
        var before = await InspectCoreAsync(request.Model.Model, token);
        if (before.Status != InferenceStatus.Success)
            return new(before.Status);
        if (before.Model != request.Model)
            return new(InferenceStatus.ModelUnavailable);
        var settings = request.Settings;
        var options = new Dictionary<string, object>
        {
            ["num_ctx"] = settings.Context, ["num_predict"] = settings.MaxTokens,
            ["seed"] = settings.Seed, ["temperature"] = settings.Temperature
        };
        if (settings.GpuLayers.HasValue)
            options["num_gpu"] = settings.GpuLayers.Value;
        using var response = await SendAsync("api/chat", new
        {
            model = request.Model.Model, stream = false, think = false, keep_alive = settings.KeepAliveSeconds,
            format = DescriptionContract.Schema(), options,
            messages = new[]
            {
                new { role = "user", content = DescriptionContract.PromptText,
                    images = new[] { Convert.ToBase64String(request.Input.Png.Span) } }
            }
        }, token);
        var root = response.RootElement;
        if (String(root, "model") != request.Model.Model)
            return new(InferenceStatus.ProviderFailure);
        var validation = Stopwatch.GetTimestamp();
        var output = String(root.GetProperty("message"), "content");
        var result = root.GetProperty("done").ValueKind == JsonValueKind.True && String(root, "done_reason") == "stop" &&
            output is not null ? DescriptionContract.Validate(output) : new(InferenceStatus.InvalidOutput);
        var validationMs = Stopwatch.GetElapsedTime(validation).TotalMilliseconds;
        var (size, vram) = settings.KeepAliveSeconds == 0 ? (null, null) : await PlacementAsync(request.Model, token);
        var after = await InspectCoreAsync(request.Model.Model, token);
        if (after.Model != before.Model)
            return new(InferenceStatus.ModelUnavailable);
        string? placement = (size, vram) switch
        {
            (> 0, 0) => "CPU resident",
            (> 0, > 0) => vram >= size ? "GPU resident" : "mixed residency",
            _ => null
        };
        return result with { ComputePlacement = placement, Metrics = new(0, validationMs, Milliseconds(root, "load_duration"),
            Milliseconds(root, "total_duration"), size, vram) };
    }

    private async Task<(long?, long?)> PlacementAsync(LocalModel model, CancellationToken token)
    {
        try
        {
            using var response = await SendAsync("api/ps", null, token);
            foreach (var item in response.RootElement.GetProperty("models").EnumerateArray())
                if (String(item, "digest") == model.Revision)
                    return (Count(item, "size"), Count(item, "size_vram"));
        }
        catch (Exception e) when (e is HttpRequestException or ProviderException or JsonException or
            KeyNotFoundException or InvalidOperationException or IOException)
        {
            // Residency is optional evidence. Missing data leaves backend placement unknown.
        }
        return (null, null);
    }

    private async Task<JsonDocument> SendAsync(string path, object? payload, CancellationToken token)
    {
        using var request = new HttpRequestMessage(payload is null ? HttpMethod.Get : HttpMethod.Post, path);
        if (payload is not null)
            request.Content = JsonContent.Create(payload);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest)
            throw new ProviderException(InferenceStatus.ProviderFailure);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ProviderException(path is "api/chat" or "api/show" ? InferenceStatus.ModelUnavailable : InferenceStatus.ProviderUnavailable);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or
            HttpStatusCode.InsufficientStorage or HttpStatusCode.RequestEntityTooLarge)
            throw new ProviderException(InferenceStatus.ResourceExhausted);
        if (response.Content.Headers.ContentLength > EnvelopeLimit)
            throw new ProviderException(path == "api/chat" ? InferenceStatus.InvalidOutput : InferenceStatus.ProviderFailure);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read == 0)
                break;
            if (body.Length + read > EnvelopeLimit)
                throw new ProviderException(path == "api/chat" ? InferenceStatus.InvalidOutput : InferenceStatus.ProviderFailure);
            body.Write(buffer, 0, read);
        }
        body.Position = 0;
        if (!response.IsSuccessStatusCode)
            throw new ProviderException(ClassifyError(body));
        return JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
    }

    private static InferenceStatus ClassifyError(Stream body)
    {
        try
        {
            using var error = JsonDocument.Parse(body);
            var message = String(error.RootElement, "error") ?? "";
            if (message.Contains("out of memory", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("requires more system memory", StringComparison.OrdinalIgnoreCase))
                return InferenceStatus.ResourceExhausted;
            if (message.Contains("unsupported hardware", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("no compatible GPU", StringComparison.OrdinalIgnoreCase))
                return InferenceStatus.UnsupportedHardware;
        }
        catch (JsonException) { }
        return InferenceStatus.ProviderFailure;
    }

    private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, Func<InferenceStatus, T> failed,
        CancellationToken cancellation, InferenceStatus disconnected)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        bounded.CancelAfter(timeout);
        try
        {
            await gate.WaitAsync(bounded.Token);
            try { return await run(bounded.Token); }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) { return failed(cancellation.IsCancellationRequested ?
            InferenceStatus.Cancelled : InferenceStatus.Timeout); }
        catch (ProviderException e) { return failed(e.Status); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return failed(disconnected); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { return failed(InferenceStatus.ProviderFailure); }
    }

    private static bool ValidLocalTag(string tag)
    {
        var parts = tag.Split(':');
        return tag.Length <= 100 && parts.Length == 2 && parts.All(p => p.Length > 0 &&
            p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) &&
            !tag.Contains("cloud", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasRemote(JsonElement model) => String(model, "remote_model") is { Length: > 0 } ||
        String(model, "remote_host") is { Length: > 0 };
    private static string? String(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static long? Count(JsonElement value, string key) => value.TryGetProperty(key, out var property) &&
        property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var count) && count >= 0 ? count : null;
    private static double? Milliseconds(JsonElement value, string key) => Count(value, key) / 1_000_000d;

    public void Dispose()
    {
        client.Dispose();
        gate.Dispose();
    }

    private sealed class ProviderException(InferenceStatus status) : Exception
    {
        public InferenceStatus Status { get; } = status;
    }
}
