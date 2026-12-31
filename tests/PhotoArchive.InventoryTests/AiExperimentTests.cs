using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhotoArchive.Application.AiExperiments;
using PhotoArchive.Application.VisualIdentity;
using PhotoArchive.Infrastructure.AiExperiments;
using PhotoArchive.Infrastructure.VisualIdentity;
using SkiaSharp;
using Xunit;

namespace PhotoArchive.InventoryTests;

public sealed class AiExperimentTests
{
    private const string Model = "qwen3-vl:4b-instruct-q4_K_M";
    private static readonly string Digest = new('a', 64);
    private static readonly CancellationToken NoCancellation = CancellationToken.None;

    [Fact]
    public void Preprocessing_is_deterministic_oriented_and_preserves_archive()
    {
        using var fixture = new Fixture();
        var image = Path.Combine(fixture.Archive, "test.jpg");
        var companion = Path.Combine(fixture.Archive, "test.xmp");
        var jpeg = VisualFixtures.Encode(120, 60, (_, y) => y < 30 ? SKColors.Red : SKColors.Blue,
            SKEncodedImageFormat.Jpeg);
        var original = VisualFixtures.OrientedJpeg(jpeg, 6);
        File.WriteAllBytes(image, original);
        File.WriteAllText(companion, "synthetic companion");
        var processor = new ModelPreprocessor(new SkiaImageDecoder(VisualFixtures.Policy));
        using (var stream = File.OpenRead(image))
        {
            var first = processor.Prepare(stream, 80, NoCancellation);
            stream.Position = 0;
            var second = processor.Prepare(stream, 80, NoCancellation);
            stream.Position = 0;
            var versioned = processor.Prepare(stream, 160, NoCancellation);
            Assert.Equal((40, 80), (first.Width, first.Height));
            Assert.Equal(first.Sha256, second.Sha256);
            Assert.True(first.Png.Span.SequenceEqual(second.Png.Span));
            Assert.NotEqual(first.Representation, versioned.Representation);
            Assert.NotEqual(first.Sha256, versioned.Sha256);
            using var decoded = SKBitmap.Decode(first.Png.ToArray());
            Assert.True(decoded.GetPixel(5, 20).Blue > 220);
            Assert.True(decoded.GetPixel(35, 20).Red > 220);
        }
        Assert.Equal(original, File.ReadAllBytes(image));
        Assert.Equal("synthetic companion", File.ReadAllText(companion));
        Assert.Equal(new[] { image, companion }, Directory.GetFiles(fixture.Archive).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Preprocessing_rejects_limits_and_unsupported_formats_and_flattens_transparency()
    {
        var bytes = VisualFixtures.Encode(8, 4, (_, _) => new SKColor(200, 10, 100, 0));
        var limited = new ModelPreprocessor(new SkiaImageDecoder(VisualFixtures.Policy with { MaxPixels = 20 }));
        Assert.Equal(VisualStatus.Deferred,
            Assert.Throws<DecodeException>(() => limited.Prepare(new MemoryStream(bytes), 8, NoCancellation)).Status);
        var full = new ModelPreprocessor(new SkiaImageDecoder(VisualFixtures.Policy));
        Assert.Equal(VisualStatus.Unsupported,
            Assert.Throws<DecodeException>(() => full.Prepare(new MemoryStream("GIF89a"u8.ToArray()), 8, NoCancellation)).Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => full.Prepare(new MemoryStream(bytes), 1025, NoCancellation));
        var result = full.Prepare(new MemoryStream(bytes), 8, NoCancellation);
        using var decoded = SKBitmap.Decode(result.Png.ToArray());
        Assert.Equal(new SKColor(127, 127, 127), decoded.GetPixel(0, 0));
    }

    [Fact]
    public void Contract_accepts_complete_and_partial_output()
    {
        var complete = DescriptionContract.Validate(Output().ToJsonString());
        Assert.Equal(InferenceStatus.Success, complete.Status);
        Assert.Equal("Cup", complete.Description?.Title);
        var json = Output();
        json["environment"] = null;
        var partial = DescriptionContract.Validate(json.ToJsonString());
        Assert.Equal(InferenceStatus.Partial, partial.Status);
        Assert.Null(partial.Description?.Environment);
    }

    [Theory]
    [InlineData("unclosed")]
    [InlineData("wrongType")]
    [InlineData("wrongEnum")]
    [InlineData("longField")]
    [InlineData("largeArray")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("version")]
    [InlineData("duplicate")]
    [InlineData("overLimit")]
    public void Contract_rejects_invalid_output(string fault)
    {
        var json = Output();
        switch (fault)
        {
            case "wrongType": json["peopleCount"] = "0"; break;
            case "wrongEnum": json["scene"] = "Mars"; break;
            case "longField": json["title"] = new string('a', 121); break;
            case "largeArray": json["animals"] = new JsonArray(Enumerable.Range(0, 11)
                .Select(i => (JsonNode?)JsonValue.Create(i.ToString())).ToArray()); break;
            case "missing": json.Remove("title"); break;
            case "extra": json["gps"] = "unknown"; break;
            case "version": json["schemaVersion"] = 2; break;
        }
        var text = fault switch
        {
            "unclosed" => "{",
            "duplicate" => json.ToJsonString().Insert(1, "\"title\":\"Another\","),
            "overLimit" => new string(' ', DescriptionContract.MaxOutputBytes + 1),
            _ => json.ToJsonString()
        };
        Assert.Equal(InferenceStatus.InvalidOutput, DescriptionContract.Validate(text).Status);
    }

    [Fact]
    public void Only_exact_compatible_model_inputs_authorise_reuse()
    {
        var request = Request();
        Assert.Equal(request.ReuseKey, (request with { Input = Input() }).ReuseKey);
        Assert.NotEqual(request.ReuseKey, (request with { Model = request.Model with { Revision = new string('b', 64) } }).ReuseKey);
        Assert.NotEqual(request.ReuseKey, (request with { Model = request.Model with { RuntimeVersion = "1.2.0" } }).ReuseKey);
        Assert.NotEqual(request.ReuseKey, (request with { Prompt = DescriptionContract.PromptVersion + 1 }).ReuseKey);
        Assert.NotEqual(request.ReuseKey, (request with { Schema = 2 }).ReuseKey);
        Assert.NotEqual(request.ReuseKey, (request with { Settings = request.Settings with { Seed = 42 } }).ReuseKey);
        Assert.NotEqual(request.ReuseKey, (request with { Input = request.Input with { Representation = "version-2" } }).ReuseKey);
        Assert.NotEqual(request.ReuseKey, (request with { Input = request.Input with { Sha256 = new string('d', 64) } }).ReuseKey);
    }

    [Theory]
    [InlineData("http://localhost:11434/")]
    [InlineData("http://192.0.2.1:11434/")]
    [InlineData("http://127.0.0.1.example.com:11434/")]
    [InlineData("http://user@127.0.0.1/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("http://127.0.0.1/api/chat")]
    public void Provider_rejects_external_and_nonstandard_endpoints(string endpoint) =>
        Assert.Throws<ArgumentException>(() => new OllamaDescriptionProvider(new Uri(endpoint)));

    [Theory]
    [InlineData("complete", InferenceStatus.Success, "CPU resident")]
    [InlineData("partial", InferenceStatus.Partial, null)]
    [InlineData("invalid", InferenceStatus.InvalidOutput, "CPU resident")]
    [InlineData("truncated", InferenceStatus.InvalidOutput, "CPU resident")]
    [InlineData("outOfMemory", InferenceStatus.ResourceExhausted, null)]
    [InlineData("unavailableGpu", InferenceStatus.UnsupportedHardware, null)]
    [InlineData("crash", InferenceStatus.ProviderFailure, null)]
    [InlineData("redirect", InferenceStatus.ProviderFailure, null)]
    [InlineData("excessive", InferenceStatus.InvalidOutput, null)]
    [InlineData("mutatedTag", InferenceStatus.ModelUnavailable, null)]
    public async Task Provider_handles_local_responses(string scenario, InferenceStatus status, string? placement)
    {
        var requests = new ConcurrentBag<string>();
        var changed = false;
        var redirectPort = 0;
        string? chat = null;
        await using var server = new LoopbackDouble((route, body) =>
        {
            requests.Add(route);
            if (route == "POST /api/chat")
            {
                chat = body;
                changed = scenario == "mutatedTag";
                return scenario switch
                {
                    "outOfMemory" => new(500, """{"error":"model requires more system memory"}"""),
                    "unavailableGpu" => new(500, """{"error":"no compatible GPU"}"""),
                    "crash" => new(500, """{"error":"private-output-must-not-be-logged"}"""),
                    "redirect" => new(307, "", $"http://127.0.0.1:{redirectPort}/redirect-trap"),
                    "excessive" => new(200, new string('x', 1024 * 1024 + 1)),
                    "invalid" => Chat("not-json"),
                    "truncated" => Chat(Output().ToJsonString(), "length"),
                    "partial" => Chat(Output(false).ToJsonString()),
                    _ => Chat(Output().ToJsonString())
                };
            }
            if (route == "GET /api/tags" && changed)
                return new(200, """{"models":[]}""");
            if (route == "GET /api/ps" && scenario == "partial")
                return new(200, """{"models":[]}""");
            return Standard(route);
        });
        redirectPort = server.Endpoint.Port;
        using var provider = new OllamaDescriptionProvider(server.Endpoint);
        var result = await provider.DescribeAsync(Request(), NoCancellation);
        Assert.Equal(status, result.Status);
        Assert.Equal(placement, result.ComputePlacement);
        Assert.DoesNotContain(requests, p => p.Contains("pull") || p.Contains("redirect-trap"));
        Assert.NotNull(chat);
        using var parsed = JsonDocument.Parse(chat);
        Assert.Equal(0, parsed.RootElement.GetProperty("options").GetProperty("num_gpu").GetInt32());
        Assert.False(parsed.RootElement.TryGetProperty("tools", out _));
        Assert.Single(parsed.RootElement.GetProperty("messages")[0].GetProperty("images").EnumerateArray());
        if (scenario == "crash")
            Assert.Null(result.ExperimentalOutput);
    }

    [Theory]
    [InlineData("missing", InferenceStatus.ModelUnavailable)]
    [InlineData("remote", InferenceStatus.ModelUnavailable)]
    [InlineData("text", InferenceStatus.UnsupportedCapability)]
    [InlineData("runtime", InferenceStatus.ProviderUnavailable)]
    public async Task Provider_inspects_runtime_and_model_before_sending_images(string scenario, InferenceStatus status)
    {
        var requests = new ConcurrentBag<string>();
        await using var server = new LoopbackDouble((route, _) =>
        {
            requests.Add(route);
            return (scenario, route) switch
            {
                ("missing", "GET /api/tags") => new(200, """{"models":[]}"""),
                ("remote", "POST /api/show") => new(200, """{"remote_host":"https://example.com","capabilities":["vision"]}"""),
                ("text", "POST /api/show") => new(200, """{"details":{},"capabilities":["completion"]}"""),
                ("runtime", "GET /api/version") => new(404, "{}"),
                _ => Standard(route)
            };
        });
        using var provider = new OllamaDescriptionProvider(server.Endpoint);
        Assert.Equal(status, (await provider.InspectAsync(Model, NoCancellation)).Status);
        Assert.Equal(status, (await provider.DescribeAsync(Request(), NoCancellation)).Status);
        Assert.Equal(InferenceStatus.UnsupportedCapability,
            (await provider.DescribeAsync(Request() with { Capability = "unsupported" }, NoCancellation)).Status);
        Assert.DoesNotContain(requests, route => route.Contains("chat") || route.Contains("pull"));
    }

    [Theory]
    [InlineData(false, InferenceStatus.Timeout)]
    [InlineData(true, InferenceStatus.Cancelled)]
    public async Task Stalled_local_provider_respects_deadline_and_cancellation(bool cancel, InferenceStatus status)
    {
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LoopbackDouble((_, _) => { requested.TrySetResult(); return null; });
        using var provider = new OllamaDescriptionProvider(server.Endpoint, TimeSpan.FromSeconds(cancel ? 5 : 1));
        using var token = new CancellationTokenSource();
        var response = provider.InspectAsync(Model, token.Token);
        if (cancel)
        {
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await token.CancelAsync();
        }
        Assert.Equal(status, (await response).Status);
    }

    [Fact]
    public async Task Runtime_distinguishes_unconfigured_missing_and_ready_models_on_reconnect()
    {
        var requests = new ConcurrentBag<string>();
        await using var server = new LoopbackDouble((route, _) =>
        {
            requests.Add(route);
            return Standard(route);
        });
        async Task<RuntimeStatus> Check(string? tag) =>
            await LocalAiRuntime.ProbeAsync(server.Endpoint, tag, true, default);
        Assert.Contains("choose a model", (await Check(null)).Message);
        Assert.Contains("missing", (await Check(OllamaDescriptionProvider.LightweightModel)).Message);
        Assert.Equal(Model, (await Check(Model)).Model?.Model);
        var running = await new LocalAiRuntime().CheckAsync(new(AutoStart: true), null, true, null, default,
            server.Endpoint, _ => throw new InvalidOperationException("An existing service must be reused."));
        Assert.Equal(RuntimeState.Running, running.State);
        Assert.DoesNotContain(requests, route => route.Contains("chat") || route.Contains("pull"));
        await using var invalid = new LoopbackDouble((_, _) => new(404, "{}"));
        Assert.Equal(RuntimeState.Unresponsive, (await LocalAiRuntime.ProbeAsync(invalid.Endpoint, Model, true, default)).State);
    }

    [Fact]
    public async Task Runtime_requires_approval_and_rechecks_the_executable_before_start_and_retry()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Base, "ollama.exe");
        File.WriteAllText(path, "synthetic executable fixture");
        var approval = LocalAiRuntime.InspectFiles(path, fixture.Base);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        listener.Stop();
        var runtime = new LocalAiRuntime();
        int calls = 0, progress = 0;
        async Task<RuntimeStatus> Check(LocalAiSettings settings, bool manual = false) =>
            await runtime.CheckAsync(settings, path, manual || settings.AutoStart, () => progress++, default, endpoint, info =>
            {
                calls++;
                Assert.Equal("127.0.0.1:11434", info.Environment["OLLAMA_HOST"]);
                Assert.Equal("1", info.Environment["OLLAMA_NO_CLOUD"]);
                Assert.Equal(fixture.Base, info.Environment["OLLAMA_MODELS"]);
                Assert.Equal("serve", info.Arguments);
                Assert.False(info.UseShellExecute);
                return null;
            });
        Assert.Equal(RuntimeState.Stopped, (await Check(new(AutoStart: true))).State);
        Assert.Equal(RuntimeState.Unavailable, (await runtime.CheckAsync(new(), null, false, null, default,
            endpoint, _ => throw new InvalidOperationException())).State);
        Assert.Equal(RuntimeState.Stopped, (await Check(new(Approval: approval))).State);
        Assert.Equal(0, calls);
        Assert.Equal(RuntimeState.Failed, (await Check(new(Approval: approval), true)).State);
        Assert.Equal(RuntimeState.Failed, (await Check(new(Approval: approval, AutoStart: true))).State);
        Assert.Equal((2, 2), (calls, progress));
        LoopbackDouble? server = null;
        try
        {
            var started = await runtime.CheckAsync(new(Approval: approval, AutoStart: true), path, true,
                () => progress++, default, endpoint, _ =>
                {
                    server = new LoopbackDouble((route, _) => Standard(route), endpoint.Port);
                    return System.Diagnostics.Process.GetCurrentProcess();
                });
            Assert.Equal(RuntimeState.Running, started.State);
            Assert.Equal(Model, started.Model?.Model);
        }
        finally
        {
            if (server is not null) await server.DisposeAsync();
        }
        File.WriteAllText(path, "different file");
        Assert.Contains("changed", (await Check(new(Approval: approval, AutoStart: true))).Message);
        Assert.Equal(2, calls);
    }

    private static Reply Standard(string route) => route switch
    {
        "GET /api/version" => new(200, """{"version":"1.1.0"}"""),
        "GET /api/tags" => new(200, JsonSerializer.Serialize(new { models = new[] { new { name = Model, digest = Digest, size = 123 } } })),
        "POST /api/show" => new(200, """{"details":{"quantization_level":"Q4_K_M"},"capabilities":["vision"]}"""),
        "GET /api/ps" => new(200, JsonSerializer.Serialize(new { models = new[] { new { digest = Digest, size = 321, size_vram = 0 } } })),
        _ => new(404, "{}")
    };

    private static Reply Chat(string text, string reason = "stop") => new(200, JsonSerializer.Serialize(new
    {
        model = Model, done = true, done_reason = reason, message = new { content = text }
    }));

    private static DescriptionRequest Request() => new(new("photoarchive.ollama-local", "1", "ollama", "1.1.0",
        Model, Digest, "Q4_K_M", 123, true), Input(), new(GpuLayers: 0));

    private static ModelInput Input()
    {
        using var clean = new MemoryStream(VisualFixtures.Encode(24, 16, VisualFixtures.Pattern));
        return new ModelPreprocessor(new SkiaImageDecoder(VisualFixtures.Policy)).Prepare(clean, 24, NoCancellation);
    }

    private static JsonObject Output(bool complete = true) => new()
    {
        ["schemaVersion"] = 1, ["title"] = "Cup", ["shortDescription"] = "A cup.",
        ["detailedDescription"] = "A cup stands on a table.", ["imageType"] = "illustration", ["scene"] = "indoor",
        ["environment"] = "room", ["event"] = complete ? "ordinary_activity" : null,
        ["activities"] = new JsonArray(), ["objects"] = new JsonArray("cup"), ["animals"] = new JsonArray(),
        ["clothing"] = new JsonArray(), ["peopleCount"] = 0, ["lighting"] = "daylight", ["composition"] = "centred",
        ["keywords"] = new JsonArray("cup")
    };

    private sealed record Reply(int Code, string Body, string? Location = null);

    private sealed class LoopbackDouble : IAsyncDisposable
    {
        private readonly TcpListener listener;
        private readonly CancellationTokenSource shutdown = new();
        private readonly Task serving;
        public Uri Endpoint => new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");

        public LoopbackDouble(Func<string, string, Reply?> respond, int port = 0)
        {
            listener = new(IPAddress.Loopback, port);
            listener.Start();
            serving = ServeAsync(respond, shutdown.Token);
        }

        private async Task ServeAsync(Func<string, string, Reply?> respond, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                using var connection = await listener.AcceptTcpClientAsync(token);
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                var line = await reader.ReadLineAsync(token);
                if (line is null)
                    continue;
                var pieces = line.Split(' ');
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
                {
                    var colon = header.IndexOf(':');
                    headers[header[..colon]] = header[(colon + 1)..].Trim();
                }
                var body = new StringBuilder();
                if (headers.TryGetValue("Content-Length", out var length))
                {
                    var payload = new char[int.Parse(length)];
                    await reader.ReadBlockAsync(payload.AsMemory(), token);
                    body.Append(payload);
                }
                else if (headers.ContainsKey("Transfer-Encoding"))
                {
                    while (await reader.ReadLineAsync(token) is { } chunk && Convert.ToInt32(chunk, 16) is > 0 and var size)
                    {
                        var payload = new char[size];
                        await reader.ReadBlockAsync(payload.AsMemory(), token);
                        body.Append(payload);
                        await reader.ReadLineAsync(token);
                    }
                }
                var reply = respond(pieces[0] + " " + pieces[1], body.ToString());
                if (reply is null)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    continue;
                }
                var bytes = Encoding.UTF8.GetBytes(reply.Body);
                var location = reply.Location is null ? "" : $"Location: {reply.Location}\r\n";
                var envelope = Encoding.ASCII.GetBytes($"HTTP/1.1 {reply.Code} Fixture\r\nContent-Length: {bytes.Length}\r\n" +
                    $"Content-Type: application/json\r\n{location}Connection: close\r\n\r\n");
                try
                {
                    await stream.WriteAsync(envelope, token);
                    await stream.WriteAsync(bytes, token);
                }
                catch (IOException) when (bytes.Length > 1024 * 1024) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await shutdown.CancelAsync();
            try { await serving; }
            catch (OperationCanceledException) { }
            finally { listener.Stop(); shutdown.Dispose(); }
        }
    }
}
