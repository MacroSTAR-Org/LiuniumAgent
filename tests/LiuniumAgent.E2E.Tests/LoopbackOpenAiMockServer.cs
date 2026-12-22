using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LiuniumAgent.E2E.Tests;

public sealed record MockChatToolCall(string CallId, string Name, object Args);

public sealed record MockChatRequest(
    string Model,
    int ModelHit,
    bool Stream,
    string AllText,
    string SystemText,
    string UserText,
    IReadOnlyList<string> ToolNames,
    JsonElement RawBody);

public sealed record MockChatResponse(
    string? Content = null,
    IReadOnlyList<MockChatToolCall>? ToolCalls = null,
    string? RawErrorJson = null);

public sealed record MockChatHit(
    string Model,
    int StatusCode,
    bool Stream,
    IReadOnlyList<string> ToolNames,
    DateTimeOffset Timestamp);

/// <summary>
/// Loopback OpenAI-compatible HTTP mock server (zero real API key, zero internet).
/// Supports non-streaming JSON and streaming SSE chat completions (text and tool_calls),
/// 429/500 failure injection, and full request recording for real E2E assertions.
/// </summary>
public sealed class LoopbackOpenAiMockServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<MockChatHit> _log = new();
    private Task? _loop;

    public string BaseUrl { get; private set; } = string.Empty;
    public Func<string, int, (int StatusCode, string JsonBody)>? Handler { get; set; }
    public Func<MockChatRequest, (int StatusCode, MockChatResponse Response)>? RichHandler { get; set; }

    public void Start()
    {
        var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();

        BaseUrl = $"http://127.0.0.1:{port}/v1";
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _loop = Task.Run(ServeAsync);
    }

    public int HitsFor(string model) => _hits.GetValueOrDefault(model, 0);
    public IReadOnlyList<MockChatHit> RecordedHits => _log.ToArray();

    public static string CompletionJson(string model, string content) => JsonSerializer.Serialize(new
    {
        id = $"chatcmpl-{Guid.NewGuid():N}",
        @object = "chat.completion",
        created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        model,
        choices = new[]
        {
            new
            {
                index = 0,
                message = new { role = "assistant", content },
                finish_reason = "stop"
            }
        },
        usage = new { prompt_tokens = 12, completion_tokens = 8, total_tokens = 20 }
    });

    public static string ToolCallCompletionJson(string model, string callId, string toolName, object args) => JsonSerializer.Serialize(new
    {
        id = $"chatcmpl-{Guid.NewGuid():N}",
        @object = "chat.completion",
        created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        model,
        choices = new[]
        {
            new
            {
                index = 0,
                message = new
                {
                    role = "assistant",
                    content = (string?)null,
                    tool_calls = new[]
                    {
                        new
                        {
                            id = callId,
                            type = "function",
                            function = new
                            {
                                name = toolName,
                                arguments = JsonSerializer.Serialize(args)
                            }
                        }
                    }
                },
                finish_reason = "tool_calls"
            }
        },
        usage = new { prompt_tokens = 20, completion_tokens = 12, total_tokens = 32 }
    });

    private async Task ServeAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }

            _ = Task.Run(() => HandleContextAsync(ctx));
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url?.AbsolutePath ?? "";
            if (HttpMethodsEqual(ctx.Request.HttpMethod, "GET") && path.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new
                {
                    @object = "list",
                    data = new[]
                    {
                        new { id = "primary-flaky", @object = "model" },
                        new { id = "backup-healthy", @object = "model" }
                    }
                })).ConfigureAwait(false);
                return;
            }

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync().ConfigureAwait(false);

            using var doc = string.IsNullOrWhiteSpace(body) ? JsonDocument.Parse("{}") : JsonDocument.Parse(body);
            var root = doc.RootElement.Clone();

            var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            var stream = root.TryGetProperty("stream", out var st) && st.ValueKind == JsonValueKind.True;
            var toolNames = ExtractToolNames(root);
            var (allText, systemText, userText) = ExtractMessagesText(root);
            var hit = _hits.AddOrUpdate(model, 1, (_, c) => c + 1);

            if (RichHandler is not null)
            {
                var req = new MockChatRequest(model, hit, stream, allText, systemText, userText, toolNames, root);
                var (status, response) = RichHandler(req);
                _log.Enqueue(new MockChatHit(model, status, stream, toolNames, DateTimeOffset.UtcNow));

                if (status >= 400 || response.RawErrorJson is not null)
                {
                    await WriteJsonAsync(ctx, status, response.RawErrorJson ?? """{"error":{"message":"simulated failure","type":"server_error"}}""").ConfigureAwait(false);
                    return;
                }

                if (stream)
                {
                    await WriteSseAsync(ctx, model, response).ConfigureAwait(false);
                }
                else if (response.ToolCalls is { Count: > 0 })
                {
                    var tc = response.ToolCalls[0];
                    await WriteJsonAsync(ctx, status, ToolCallCompletionJson(model, tc.CallId, tc.Name, tc.Args)).ConfigureAwait(false);
                }
                else
                {
                    await WriteJsonAsync(ctx, status, CompletionJson(model, response.Content ?? "")).ConfigureAwait(false);
                }
                return;
            }

            if (Handler is not null)
            {
                var (status, json) = Handler(model, hit);
                _log.Enqueue(new MockChatHit(model, status, stream, toolNames, DateTimeOffset.UtcNow));
                await WriteJsonAsync(ctx, status, json).ConfigureAwait(false);
            }
            else
            {
                _log.Enqueue(new MockChatHit(model, 200, stream, toolNames, DateTimeOffset.UtcNow));
                if (stream)
                    await WriteSseAsync(ctx, model, new MockChatResponse(Content: "mock-ok")).ConfigureAwait(false);
                else
                    await WriteJsonAsync(ctx, 200, CompletionJson(model, "mock-ok")).ConfigureAwait(false);
            }
        }
        catch
        {
            try { ctx.Response.StatusCode = 500; } catch { }
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private static IReadOnlyList<string> ExtractToolNames(JsonElement root)
    {
        var list = new List<string>();
        if (!root.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var t in tools.EnumerateArray())
        {
            if (t.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object
                && fn.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
            {
                list.Add(n.GetString() ?? "");
            }
            else if (t.TryGetProperty("name", out var topName) && topName.ValueKind == JsonValueKind.String)
            {
                list.Add(topName.GetString() ?? "");
            }
        }
        return list;
    }

    private static (string All, string System, string User) ExtractMessagesText(JsonElement root)
    {
        var all = new StringBuilder();
        var sys = new StringBuilder();
        var user = new StringBuilder();

        if (!root.TryGetProperty("messages", out var msgs) || msgs.ValueKind != JsonValueKind.Array)
            return ("", "", "");

        foreach (var msg in msgs.EnumerateArray())
        {
            var role = msg.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "";
            var text = ExtractContentText(msg);
            if (text.Length == 0) continue;

            all.AppendLine($"[{role}] {text}");
            if (role == "system") sys.AppendLine(text);
            else if (role == "user") user.AppendLine(text);
        }

        return (all.ToString(), sys.ToString(), user.ToString());
    }

    private static string ExtractContentText(JsonElement msg)
    {
        if (!msg.TryGetProperty("content", out var content)) return string.Empty;
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? string.Empty;
        if (content.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object
                    && part.TryGetProperty("text", out var t)
                    && t.ValueKind == JsonValueKind.String)
                {
                    sb.Append(t.GetString());
                }
            }
            return sb.ToString();
        }
        return string.Empty;
    }

    private static async Task WriteSseAsync(HttpListenerContext ctx, string model, MockChatResponse response)
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.SendChunked = true;
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var id = $"chatcmpl-{Guid.NewGuid():N}";

        async Task EmitAsync(object chunk)
        {
            var payload = $"data: {JsonSerializer.Serialize(chunk)}\n\n";
            var bytes = Encoding.UTF8.GetBytes(payload);
            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            await ctx.Response.OutputStream.FlushAsync().ConfigureAwait(false);
        }

        if (response.ToolCalls is { Count: > 0 })
        {
            for (var i = 0; i < response.ToolCalls.Count; i++)
            {
                var tc = response.ToolCalls[i];
                var argsJson = JsonSerializer.Serialize(tc.Args);
                await EmitAsync(new
                {
                    id,
                    @object = "chat.completion.chunk",
                    created,
                    model,
                    choices = new[]
                    {
                        new
                        {
                            index = 0,
                            delta = new
                            {
                                role = i == 0 ? "assistant" : (string?)null,
                                content = (string?)null,
                                tool_calls = new[]
                                {
                                    new
                                    {
                                        index = i,
                                        id = tc.CallId,
                                        type = "function",
                                        function = new { name = tc.Name, arguments = argsJson }
                                    }
                                }
                            },
                            finish_reason = (string?)null
                        }
                    }
                }).ConfigureAwait(false);
            }

            await EmitAsync(new
            {
                id,
                @object = "chat.completion.chunk",
                created,
                model,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new { },
                        finish_reason = "tool_calls"
                    }
                }
            }).ConfigureAwait(false);
        }
        else
        {
            var content = response.Content ?? string.Empty;
            await EmitAsync(new
            {
                id,
                @object = "chat.completion.chunk",
                created,
                model,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new { role = "assistant", content },
                        finish_reason = (string?)null
                    }
                }
            }).ConfigureAwait(false);

            await EmitAsync(new
            {
                id,
                @object = "chat.completion.chunk",
                created,
                model,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new { },
                        finish_reason = "stop"
                    }
                }
            }).ConfigureAwait(false);
        }

        await EmitAsync(new
        {
            id,
            @object = "chat.completion.chunk",
            created,
            model,
            choices = Array.Empty<object>(),
            usage = new { prompt_tokens = 18, completion_tokens = 10, total_tokens = 28 }
        }).ConfigureAwait(false);

        var doneBytes = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
        await ctx.Response.OutputStream.WriteAsync(doneBytes).ConfigureAwait(false);
        await ctx.Response.OutputStream.FlushAsync().ConfigureAwait(false);
    }

    private static bool HttpMethodsEqual(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static async Task WriteJsonAsync(HttpListenerContext ctx, int statusCode, string json)
    {
        ctx.Response.StatusCode = statusCode;
        ctx.Response.ContentType = "application/json";
        var bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        _cts.Dispose();
    }
}
