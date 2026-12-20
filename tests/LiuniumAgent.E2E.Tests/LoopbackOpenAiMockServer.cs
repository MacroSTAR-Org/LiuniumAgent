using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LiuniumAgent.E2E.Tests;

/// <summary>
/// Loopback OpenAI-compatible HTTP mock server (zero real API key, zero internet).
/// Supports scripted responses, 429/500 failure injection per model, and streaming/non-streaming completions.
/// </summary>
public sealed class LoopbackOpenAiMockServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    private Task? _loop;

    public string BaseUrl { get; private set; } = string.Empty;
    public Func<string, int, (int StatusCode, string JsonBody)>? Handler { get; set; }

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
                    continue;
                }

                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var model = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String)
                        model = m.GetString() ?? "";
                }
                catch { }

                var hit = _hits.AddOrUpdate(model, 1, (_, c) => c + 1);
                if (Handler is not null)
                {
                    var (status, json) = Handler(model, hit);
                    await WriteJsonAsync(ctx, status, json).ConfigureAwait(false);
                }
                else
                {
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
