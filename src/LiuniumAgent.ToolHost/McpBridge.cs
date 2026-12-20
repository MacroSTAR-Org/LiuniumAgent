using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Liunium.Contracts.Dtos;

namespace LiuniumAgent.ToolHost;

/// <summary>
/// Configuration-driven bridge for mounting external stdio MCP servers into the
/// unified Liunium v2 tool manifest. All MCP tools are marked high-risk / approval-gated.
/// </summary>
public sealed class McpBridge : IAsyncDisposable
{
    private readonly List<McpServerHandle> _servers = [];
    private readonly Dictionary<string, (McpServerHandle Server, string RemoteName)> _toolMap = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ToolManifestEntryDto> DiscoveredTools { get; private set; } = [];

    public static async Task<McpBridge> LoadAsync(string? configPath, CancellationToken ct)
    {
        var bridge = new McpBridge();
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
            return bridge;

        McpBridgeConfig? config;
        try
        {
            var json = await File.ReadAllTextAsync(configPath, ct).ConfigureAwait(false);
            config = JsonSerializer.Deserialize<McpBridgeConfig>(json);
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"[McpBridge] Failed to parse '{configPath}': {ex.Message}").ConfigureAwait(false);
            return bridge;
        }

        if (config?.Servers is null || config.Servers.Count == 0)
            return bridge;

        var discovered = new List<ToolManifestEntryDto>();
        foreach (var (name, def) in config.Servers)
        {
            if (def is null || !def.Enabled || string.IsNullOrWhiteSpace(def.Command)) continue;
            try
            {
                var handle = await McpServerHandle.StartAsync(name, def, ct).ConfigureAwait(false);
                bridge._servers.Add(handle);
                var tools = await handle.ListToolsAsync(ct).ConfigureAwait(false);
                foreach (var tool in tools)
                {
                    var qualifiedId = $"mcp_{SanitizeId(name)}_{SanitizeId(tool.Name)}";
                    bridge._toolMap[qualifiedId] = (handle, tool.Name);
                    discovered.Add(new ToolManifestEntryDto
                    {
                        Id = qualifiedId,
                        Description = string.IsNullOrWhiteSpace(tool.Description)
                            ? $"External MCP tool '{tool.Name}' from server '{name}'."
                            : $"[MCP:{name}] {tool.Description}",
                        Risk = "high",
                        MutatesWorkspace = true,
                        RequiresApproval = true,
                        RetrySafety = "unsafe",
                        InputSchema = tool.InputSchema.ValueKind is JsonValueKind.Object
                            ? tool.InputSchema.Clone()
                            : ToolManifestSchema.DefaultInputSchema
                    });
                }
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync($"[McpBridge] Failed to start MCP server '{name}': {ex.Message}").ConfigureAwait(false);
            }
        }

        bridge.DiscoveredTools = discovered;
        return bridge;
    }

    public bool CanHandle(string toolId) => _toolMap.ContainsKey(toolId);

    public async Task<ToolWireResponseDto> CallAsync(ToolWireRequestDto request, CancellationToken ct)
    {
        if (!_toolMap.TryGetValue(request.ToolId, out var entry))
            return BuiltinTools.Fail(request.ToolCallId, "unknown_mcp_tool", $"Unknown MCP tool '{request.ToolId}'.");

        if (!request.Approved)
            return BuiltinTools.Fail(request.ToolCallId, "approval_required",
                $"External MCP tool '{request.ToolId}' requires explicit kernel approval.");

        try
        {
            var result = await entry.Server.CallToolAsync(entry.RemoteName, request.Params, ct).ConfigureAwait(false);
            return BuiltinTools.Ok(request.ToolCallId, result);
        }
        catch (Exception ex)
        {
            return BuiltinTools.Fail(request.ToolCallId, "mcp_call_failed", ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers)
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }
        _servers.Clear();
        _toolMap.Clear();
    }

    private static string SanitizeId(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? char.ToLowerInvariant(c) : '_');
        }
        return sb.ToString();
    }

    private sealed class McpBridgeConfig
    {
        [JsonPropertyName("servers")]
        public Dictionary<string, McpServerDef>? Servers { get; set; }
    }

    private sealed class McpServerDef
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("command")]
        public string Command { get; set; } = string.Empty;

        [JsonPropertyName("args")]
        public List<string>? Args { get; set; }

        [JsonPropertyName("env")]
        public Dictionary<string, string>? Env { get; set; }
    }

    private sealed record McpToolSpec(string Name, string Description, JsonElement InputSchema);

    private sealed class McpServerHandle : IAsyncDisposable
    {
        private readonly string _name;
        private readonly Process _process;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private long _nextId;

        private McpServerHandle(string name, Process process)
        {
            _name = name;
            _process = process;
        }

        public static async Task<McpServerHandle> StartAsync(string name, McpServerDef def, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(def.Command)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                CreateNoWindow = true
            };
            if (def.Args is not null)
            {
                foreach (var a in def.Args) psi.ArgumentList.Add(a);
            }
            if (def.Env is not null)
            {
                foreach (var (k, v) in def.Env) psi.Environment[k] = v;
            }
            psi.Environment.Remove("TINADEC_HOST_CONTROL_TOKEN");

            var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start MCP server '{name}'.");
            var handle = new McpServerHandle(name, proc);

            // Standard MCP initialize handshake.
            await handle.RpcAsync("initialize", new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "liunium-agent-toolhost", version = "0.1.0" }
            }, ct).ConfigureAwait(false);
            await handle.NotifyAsync("notifications/initialized", new { }, ct).ConfigureAwait(false);
            return handle;
        }

        public async Task<List<McpToolSpec>> ListToolsAsync(CancellationToken ct)
        {
            var res = await RpcAsync("tools/list", new { }, ct).ConfigureAwait(false);
            var list = new List<McpToolSpec>();
            if (res.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tools.EnumerateArray())
                {
                    var name = t.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var desc = t.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                    var schema = t.TryGetProperty("inputSchema", out var s) ? s.Clone() : ToolManifestSchema.DefaultInputSchema;
                    list.Add(new McpToolSpec(name, desc, schema));
                }
            }
            return list;
        }

        public Task<JsonElement> CallToolAsync(string name, JsonElement? args, CancellationToken ct) =>
            RpcAsync("tools/call", new { name, arguments = args ?? ToolManifestBuilder.Schema("{}") }, ct);

        private async Task NotifyAsync(string method, object? @params, CancellationToken ct)
        {
            await _lock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params });
                await _process.StandardInput.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }
            finally { _lock.Release(); }
        }

        private async Task<JsonElement> RpcAsync(string method, object? @params, CancellationToken ct)
        {
            await _lock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var id = Interlocked.Increment(ref _nextId);
                var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params });
                await _process.StandardInput.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);

                while (true)
                {
                    var respLine = await _process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)
                        ?? throw new IOException($"MCP server '{_name}' closed stdout unexpectedly.");
                    if (string.IsNullOrWhiteSpace(respLine)) continue;

                    using var doc = JsonDocument.Parse(respLine);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || idEl.GetInt64() != id)
                        continue;

                    if (root.TryGetProperty("error", out var err))
                        throw new InvalidOperationException($"MCP error from '{_name}': {err.GetRawText()}");

                    return root.TryGetProperty("result", out var result) ? result.Clone() : ToolManifestBuilder.Schema("{}");
                }
            }
            finally { _lock.Release(); }
        }

        public async ValueTask DisposeAsync()
        {
            try { _process.StandardInput.Close(); } catch { }
            try
            {
                if (!_process.HasExited)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try { await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                    catch { _process.Kill(entireProcessTree: true); }
                }
            }
            catch { }
            _process.Dispose();
            _lock.Dispose();
        }
    }
}
