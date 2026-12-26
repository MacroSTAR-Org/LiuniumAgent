using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LiuniumAgent.E2E.Tests;

public sealed record MultiProtocolRecordedRequest(
    string Protocol,
    string Path,
    string Method,
    string Model,
    int ModelHit,
    bool Stream,
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<string> ToolNames,
    string AllText,
    JsonElement RawBody,
    int StatusCode,
    DateTimeOffset Timestamp);

public sealed record MultiProtocolResponse(
    int StatusCode = 200,
    string? Content = null,
    IReadOnlyList<MockChatToolCall>? ToolCalls = null,
    string? RawErrorJson = null);

/// <summary>
/// Loopback HTTP mock server implementing all three kernel HTTP model protocols on one dynamic
/// localhost port (zero real API keys, zero internet):
/// - GET  /v1/models
/// - POST /v1/chat/completions  (openai-chat, JSON + SSE)
/// - POST /v1/responses         (openai-responses, JSON + SSE)
/// - POST /v1/messages          (anthropic-messages, JSON + SSE)
/// Captures every header, path, method, model, and body for strict passthrough & failover assertions.
/// </summary>
public sealed class LoopbackMultiProtocolMockServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, int> _modelHits = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<MultiProtocolRecordedRequest> _requests = new();
    private Task? _loop;

    public string BaseUrl { get; private set; } = string.Empty;
    public Func<string, string, int, IReadOnlyDictionary<string, string>, IReadOnlyList<string>, string, JsonElement, MultiProtocolResponse>? Handler { get; set; }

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

    public int HitsFor(string model) => _modelHits.GetValueOrDefault(model, 0);
    public IReadOnlyList<MultiProtocolRecordedRequest> RecordedRequests => _requests.ToArray();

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
            var method = ctx.Request.HttpMethod;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? key in ctx.Request.Headers.AllKeys)
            {
                if (!string.IsNullOrEmpty(key))
                    headers[key] = ctx.Request.Headers[key] ?? string.Empty;
            }

            if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                && path.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx, 200, JsonSerializer.Serialize(new
                {
                    @object = "list",
                    data = new[]
                    {
                        new { id = "gpt-4o-primary", @object = "model" },
                        new { id = "o3-responses", @object = "model" },
                        new { id = "claude-sonnet-4-5", @object = "model" }
                    }
                })).ConfigureAwait(false);
                return;
            }

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync().ConfigureAwait(false);
            using var doc = string.IsNullOrWhiteSpace(body) ? JsonDocument.Parse("{}") : JsonDocument.Parse(body);
            var root = doc.RootElement.Clone();

            var protocol = DetectProtocol(path);
            var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            var stream = root.TryGetProperty("stream", out var st) && st.ValueKind == JsonValueKind.True;
            var toolNames = ExtractToolNames(root);
            var allText = ExtractAllText(protocol, root);
            var modelHit = _modelHits.AddOrUpdate(model, 1, (_, c) => c + 1);

            var resp = Handler is not null
                ? Handler(protocol, path, modelHit, headers, toolNames, allText, root)
                : new MultiProtocolResponse(200, $"ok:{protocol}:{model}");

            _requests.Enqueue(new MultiProtocolRecordedRequest(
                protocol, path, method, model, modelHit, stream, headers, toolNames, allText, root, resp.StatusCode, DateTimeOffset.UtcNow));

            if (resp.StatusCode >= 400 || resp.RawErrorJson is not null)
            {
                var errJson = resp.RawErrorJson ?? DefaultErrorJson(protocol, resp.StatusCode);
                await WriteJsonAsync(ctx, resp.StatusCode, errJson).ConfigureAwait(false);
                return;
            }

            switch (protocol)
            {
                case "openai-responses":
                    if (stream)
                        await WriteOpenAiResponsesSseAsync(ctx, model, resp.Content ?? "").ConfigureAwait(false);
                    else
                        await WriteJsonAsync(ctx, resp.StatusCode, OpenAiResponsesJson(model, resp.Content ?? "")).ConfigureAwait(false);
                    break;
                case "anthropic-messages":
                    if (stream)
                        await WriteAnthropicSseAsync(ctx, model, resp.Content ?? "").ConfigureAwait(false);
                    else
                        await WriteJsonAsync(ctx, resp.StatusCode, AnthropicMessageJson(model, resp.Content ?? "")).ConfigureAwait(false);
                    break;
                default:
                    if (stream)
                        await WriteOpenAiChatSseAsync(ctx, model, resp).ConfigureAwait(false);
                    else if (resp.ToolCalls is { Count: > 0 })
                        await WriteJsonAsync(ctx, resp.StatusCode, LoopbackOpenAiMockServer.ToolCallCompletionJson(model, resp.ToolCalls[0].CallId, resp.ToolCalls[0].Name, resp.ToolCalls[0].Args)).ConfigureAwait(false);
                    else
                        await WriteJsonAsync(ctx, resp.StatusCode, LoopbackOpenAiMockServer.CompletionJson(model, resp.Content ?? "")).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            try { await WriteJsonAsync(ctx, 500, JsonSerializer.Serialize(new { error = new { message = ex.Message, type = "mock_server_error" } })).ConfigureAwait(false); } catch { }
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private static string DetectProtocol(string path)
    {
        if (path.EndsWith("/responses", StringComparison.OrdinalIgnoreCase)) return "openai-responses";
        if (path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)) return "anthropic-messages";
        return "openai-chat";
    }

    private static string DefaultErrorJson(string protocol, int status)
    {
        var type = status == 429 ? "rate_limit_error" : "server_error";
        return protocol == "anthropic-messages"
            ? JsonSerializer.Serialize(new { type = "error", error = new { type, message = $"simulated HTTP {status}" } })
            : JsonSerializer.Serialize(new { error = new { message = $"simulated HTTP {status}", type, code = status == 429 ? "rate_limit_exceeded" : "upstream_error" } });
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
                list.Add(n.GetString() ?? "");
            else if (t.TryGetProperty("name", out var topName) && topName.ValueKind == JsonValueKind.String)
                list.Add(topName.GetString() ?? "");
        }
        return list;
    }

    private static string ExtractAllText(string protocol, JsonElement root)
    {
        var sb = new StringBuilder();
        if (protocol == "anthropic-messages" && root.TryGetProperty("system", out var sys))
            AppendTextElement(sb, sys);

        if (root.TryGetProperty("instructions", out var inst))
            AppendTextElement(sb, inst);

        if (root.TryGetProperty("messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array)
        {
            foreach (var msg in msgs.EnumerateArray())
            {
                if (msg.TryGetProperty("content", out var content))
                    AppendTextElement(sb, content);
            }
        }

        if (root.TryGetProperty("input", out var input))
            AppendTextElement(sb, input);

        return sb.ToString();
    }

    private static void AppendTextElement(StringBuilder sb, JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                sb.AppendLine(el.GetString());
                break;
            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                    AppendTextElement(sb, item);
                break;
            case JsonValueKind.Object:
                if (el.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    sb.AppendLine(t.GetString());
                else if (el.TryGetProperty("content", out var c))
                    AppendTextElement(sb, c);
                break;
        }
    }

    private static string OpenAiResponsesJson(string model, string content) => JsonSerializer.Serialize(new
    {
        id = $"resp_{Guid.NewGuid():N}",
        @object = "response",
        created_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        status = "completed",
        model,
        output = new[]
        {
            new
            {
                id = $"msg_{Guid.NewGuid():N}",
                type = "message",
                role = "assistant",
                status = "completed",
                content = new[]
                {
                    new
                    {
                        type = "output_text",
                        text = content,
                        annotations = Array.Empty<object>()
                    }
                }
            }
        },
        usage = new
        {
            input_tokens = 14,
            output_tokens = 9,
            total_tokens = 23
        }
    });

    private static async Task WriteOpenAiResponsesSseAsync(HttpListenerContext ctx, string model, string content)
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.SendChunked = true;
        var respId = $"resp_{Guid.NewGuid():N}";
        var itemId = $"msg_{Guid.NewGuid():N}";
        var createdAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        async Task EmitEventAsync(string eventName, object payload)
        {
            var raw = $"event: {eventName}\ndata: {JsonSerializer.Serialize(payload)}\n\n";
            var bytes = Encoding.UTF8.GetBytes(raw);
            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            await ctx.Response.OutputStream.FlushAsync().ConfigureAwait(false);
        }

        var outputItem = new
        {
            id = itemId,
            type = "message",
            role = "assistant",
            status = "completed",
            content = new[] { new { type = "output_text", text = content, annotations = Array.Empty<object>() } }
        };

        await EmitEventAsync("response.created", new
        {
            type = "response.created",
            sequence_number = 0,
            response = new { id = respId, @object = "response", created_at = createdAt, status = "in_progress", model, output = Array.Empty<object>() }
        }).ConfigureAwait(false);
        await EmitEventAsync("response.output_item.added", new
        {
            type = "response.output_item.added",
            sequence_number = 1,
            output_index = 0,
            item = new { id = itemId, type = "message", role = "assistant", status = "in_progress", content = Array.Empty<object>() }
        }).ConfigureAwait(false);
        await EmitEventAsync("response.output_text.delta", new
        {
            type = "response.output_text.delta",
            sequence_number = 2,
            item_id = itemId,
            output_index = 0,
            content_index = 0,
            delta = content
        }).ConfigureAwait(false);
        await EmitEventAsync("response.output_text.done", new
        {
            type = "response.output_text.done",
            sequence_number = 3,
            item_id = itemId,
            output_index = 0,
            content_index = 0,
            text = content
        }).ConfigureAwait(false);
        await EmitEventAsync("response.output_item.done", new
        {
            type = "response.output_item.done",
            sequence_number = 4,
            output_index = 0,
            item = outputItem
        }).ConfigureAwait(false);
        await EmitEventAsync("response.completed", new
        {
            type = "response.completed",
            sequence_number = 5,
            response = new
            {
                id = respId,
                @object = "response",
                created_at = createdAt,
                status = "completed",
                model,
                output = new[] { outputItem },
                usage = new { input_tokens = 14, output_tokens = 9, total_tokens = 23 }
            }
        }).ConfigureAwait(false);
    }

    private static string AnthropicMessageJson(string model, string content) => JsonSerializer.Serialize(new
    {
        id = $"msg_{Guid.NewGuid():N}",
        type = "message",
        role = "assistant",
        model,
        content = new[] { new { type = "text", text = content } },
        stop_reason = "end_turn",
        stop_sequence = (string?)null,
        usage = new { input_tokens = 15, output_tokens = 10 }
    });

    private static async Task WriteAnthropicSseAsync(HttpListenerContext ctx, string model, string content)
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.SendChunked = true;
        var msgId = $"msg_{Guid.NewGuid():N}";

        async Task EmitEventAsync(string eventName, object payload)
        {
            var raw = $"event: {eventName}\ndata: {JsonSerializer.Serialize(payload)}\n\n";
            var bytes = Encoding.UTF8.GetBytes(raw);
            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            await ctx.Response.OutputStream.FlushAsync().ConfigureAwait(false);
        }

        await EmitEventAsync("message_start", new
        {
            type = "message_start",
            message = new
            {
                id = msgId,
                type = "message",
                role = "assistant",
                model,
                content = Array.Empty<object>(),
                stop_reason = (string?)null,
                stop_sequence = (string?)null,
                usage = new { input_tokens = 15, output_tokens = 1 }
            }
        }).ConfigureAwait(false);
        await EmitEventAsync("content_block_start", new
        {
            type = "content_block_start",
            index = 0,
            content_block = new { type = "text", text = "" }
        }).ConfigureAwait(false);
        await EmitEventAsync("content_block_delta", new
        {
            type = "content_block_delta",
            index = 0,
            delta = new { type = "text_delta", text = content }
        }).ConfigureAwait(false);
        await EmitEventAsync("content_block_stop", new
        {
            type = "content_block_stop",
            index = 0
        }).ConfigureAwait(false);
        await EmitEventAsync("message_delta", new
        {
            type = "message_delta",
            delta = new { stop_reason = "end_turn", stop_sequence = (string?)null },
            usage = new { output_tokens = 10 }
        }).ConfigureAwait(false);
        await EmitEventAsync("message_stop", new { type = "message_stop" }).ConfigureAwait(false);
    }

    private static async Task WriteOpenAiChatSseAsync(HttpListenerContext ctx, string model, MultiProtocolResponse resp)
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

        if (resp.ToolCalls is { Count: > 0 })
        {
            for (var i = 0; i < resp.ToolCalls.Count; i++)
            {
                var tc = resp.ToolCalls[i];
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
                                        function = new { name = tc.Name, arguments = JsonSerializer.Serialize(tc.Args) }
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
                choices = new[] { new { index = 0, delta = new { }, finish_reason = "tool_calls" } }
            }).ConfigureAwait(false);
        }
        else
        {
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
                        delta = new { role = "assistant", content = resp.Content ?? "" },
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
                choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } }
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
        var done = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
        await ctx.Response.OutputStream.WriteAsync(done).ConfigureAwait(false);
        await ctx.Response.OutputStream.FlushAsync().ConfigureAwait(false);
    }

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
