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
    public static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultCallTimeout = TimeSpan.FromSeconds(30);

    private readonly List<McpServerHandle> _servers = [];
    private readonly Dictionary<string, (McpServerHandle Server, string RemoteName)> _toolMap = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ToolManifestEntryDto> DiscoveredTools { get; private set; } = [];

    public static Task<McpBridge> LoadAsync(string? configPath, CancellationToken ct) =>
        LoadAsync(configPath, defaultStartupTimeout: null, defaultCallTimeout: null, ct);

    public static async Task<McpBridge> LoadAsync(
        string? configPath,
        TimeSpan? defaultStartupTimeout,
        TimeSpan? defaultCallTimeout,
        CancellationToken ct)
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

            var startupTimeout = ResolveTimeout(def.StartupTimeoutMs, def.StartupTimeoutSeconds, defaultStartupTimeout ?? DefaultStartupTimeout);
            var callTimeout = ResolveTimeout(def.CallTimeoutMs, def.CallTimeoutSeconds, defaultCallTimeout ?? DefaultCallTimeout);

            McpServerHandle? handle = null;
            try
            {
                handle = await McpServerHandle.StartAsync(name, def, startupTimeout, callTimeout, ct).ConfigureAwait(false);
                var tools = await handle.ListToolsAsync(startupTimeout, ct).ConfigureAwait(false);

                bridge._servers.Add(handle);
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
                if (handle is not null)
                    await handle.DisposeAsync().ConfigureAwait(false);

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
        catch (TimeoutException ex)
        {
            return BuiltinTools.Fail(request.ToolCallId, "mcp_timeout", ex.Message);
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

    private static TimeSpan ResolveTimeout(int? timeoutMs, int? timeoutSeconds, TimeSpan fallback)
    {
        if (timeoutMs is > 0)
            return TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs.Value, 50, 300_000));
        if (timeoutSeconds is > 0)
            return TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds.Value, 1, 300));
        return fallback;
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

        [JsonPropertyName("startup_timeout_seconds")]
        public int? StartupTimeoutSeconds { get; set; }

        [JsonPropertyName("startup_timeout_ms")]
        public int? StartupTimeoutMs { get; set; }

        [JsonPropertyName("call_timeout_seconds")]
        public int? CallTimeoutSeconds { get; set; }

        [JsonPropertyName("call_timeout_ms")]
        public int? CallTimeoutMs { get; set; }
    }

    private sealed record McpToolSpec(string Name, string Description, JsonElement InputSchema);

    private sealed class McpServerHandle : IAsyncDisposable
    {
        private const int MaxStderrLines = 64;
        private const int MaxStderrBytes = 16 * 1024;
        private const int MaxMalformedStdoutLines = 100;

        private readonly string _name;
        private readonly Process _process;
        private readonly TimeSpan _callTimeout;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly CancellationTokenSource _stderrCts = new();
        private readonly Task _stderrDrainTask;
        private readonly Queue<string> _stderrLines = new();
        private readonly object _stderrLock = new();
        private int _stderrBytes;
        private long _nextId;
        private volatile bool _faulted;
        private int _disposed;

        private McpServerHandle(string name, Process process, TimeSpan callTimeout)
        {
            _name = name;
            _process = process;
            _callTimeout = callTimeout;
            // Drain stderr continuously immediately after process start so the OS pipe buffer never fills and deadlocks the server.
            _stderrDrainTask = Task.Run(() => DrainStderrAsync(_process.StandardError, _stderrCts.Token));
        }

        public static async Task<McpServerHandle> StartAsync(
            string name,
            McpServerDef def,
            TimeSpan startupTimeout,
            TimeSpan callTimeout,
            CancellationToken ct)
        {
            var psi = new ProcessStartInfo(def.Command)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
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
            psi.Environment.Remove("LIUNIUM_MAGPIE_API_KEY");

            var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start MCP server '{name}'.");
            var handle = new McpServerHandle(name, proc, callTimeout);

            try
            {
                // Standard MCP initialize handshake bounded by startupTimeout.
                await handle.RpcAsync("initialize", new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { },
                    clientInfo = new { name = "liunium-agent-toolhost", version = "0.1.0" }
                }, startupTimeout, ct).ConfigureAwait(false);
                await handle.NotifyAsync("notifications/initialized", new { }, startupTimeout, ct).ConfigureAwait(false);
                return handle;
            }
            catch
            {
                await handle.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        public async Task<List<McpToolSpec>> ListToolsAsync(TimeSpan timeout, CancellationToken ct)
        {
            var res = await RpcAsync("tools/list", new { }, timeout, ct).ConfigureAwait(false);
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
            RpcAsync("tools/call", new { name, arguments = args ?? ToolManifestBuilder.Schema("{}") }, _callTimeout, ct);

        private async Task DrainStderrAsync(StreamReader reader, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null) break;
                    if (line.Length == 0) continue;

                    // Bound individual line length to keep ring buffer compact.
                    var entry = line.Length > 1024 ? line[..1024] + "..." : line;
                    var entryBytes = Encoding.UTF8.GetByteCount(entry);
                    lock (_stderrLock)
                    {
                        _stderrLines.Enqueue(entry);
                        _stderrBytes += entryBytes;
                        while (_stderrLines.Count > MaxStderrLines || _stderrBytes > MaxStderrBytes)
                        {
                            var removed = _stderrLines.Dequeue();
                            _stderrBytes -= Encoding.UTF8.GetByteCount(removed);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        private string GetStderrTail()
        {
            lock (_stderrLock)
            {
                return _stderrLines.Count == 0 ? string.Empty : string.Join(" | ", _stderrLines.TakeLast(10));
            }
        }

        private string StderrSuffix()
        {
            var tail = GetStderrTail();
            return string.IsNullOrWhiteSpace(tail) ? string.Empty : $" Stderr: {tail}";
        }

        private async Task NotifyAsync(string method, object? @params, TimeSpan timeout, CancellationToken ct)
        {
            ThrowIfNotRunning();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);

            try
            {
                await _lock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                try
                {
                    ThrowIfNotRunning();
                    var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params });
                    await _process.StandardInput.WriteLineAsync(line.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
                    await _process.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                finally { _lock.Release(); }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                FaultAndKill();
                throw new TimeoutException($"MCP server '{_name}' timed out after {timeout.TotalMilliseconds:0}ms during notification '{method}'.{StderrSuffix()}");
            }
        }

        private async Task<JsonElement> RpcAsync(string method, object? @params, TimeSpan timeout, CancellationToken ct)
        {
            ThrowIfNotRunning();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);

            var lockAcquired = false;
            try
            {
                await _lock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                lockAcquired = true;

                ThrowIfNotRunning();
                var id = Interlocked.Increment(ref _nextId);
                var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params });
                await _process.StandardInput.WriteLineAsync(line.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

                var malformedCount = 0;
                while (true)
                {
                    var respLine = await _process.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false)
                        ?? throw new IOException($"MCP server '{_name}' closed stdout unexpectedly.{StderrSuffix()}");
                    if (string.IsNullOrWhiteSpace(respLine)) continue;

                    JsonDocument doc;
                    try
                    {
                        doc = JsonDocument.Parse(respLine);
                    }
                    catch (JsonException ex)
                    {
                        malformedCount++;
                        await Console.Error.WriteLineAsync($"[McpBridge:{_name}] Ignored non-JSON stdout line ({malformedCount}): {ex.Message}").ConfigureAwait(false);
                        if (malformedCount > MaxMalformedStdoutLines)
                            throw new IOException($"MCP server '{_name}' emitted more than {MaxMalformedStdoutLines} invalid JSON stdout lines.{StderrSuffix()}");
                        continue;
                    }

                    using (doc)
                    {
                        var root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object) continue;
                        if (!MatchesRequestId(root, id)) continue;

                        if (root.TryGetProperty("error", out var err))
                            throw new InvalidOperationException($"MCP error from '{_name}': {err.GetRawText()}{StderrSuffix()}");

                        return root.TryGetProperty("result", out var result) ? result.Clone() : ToolManifestBuilder.Schema("{}");
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Kill the hung/desynchronized process tree so no stale response corrupts later calls and no zombie lingers.
                FaultAndKill();
                throw new TimeoutException($"MCP server '{_name}' timed out after {timeout.TotalMilliseconds:0}ms during '{method}'.{StderrSuffix()}");
            }
            catch (IOException)
            {
                FaultAndKill();
                throw;
            }
            finally
            {
                if (lockAcquired)
                    _lock.Release();
            }
        }

        private static bool MatchesRequestId(JsonElement root, long expectedId)
        {
            if (!root.TryGetProperty("id", out var idEl)) return false;
            return idEl.ValueKind switch
            {
                JsonValueKind.Number => idEl.TryGetInt64(out var n) && n == expectedId,
                JsonValueKind.String => string.Equals(idEl.GetString(), expectedId.ToString(), StringComparison.Ordinal),
                _ => false
            };
        }

        private void ThrowIfNotRunning()
        {
            bool exited;
            try { exited = _process.HasExited; }
            catch { exited = true; }

            if (_faulted || exited)
                throw new IOException($"MCP server '{_name}' is not running.{StderrSuffix()}");
        }

        private void FaultAndKill()
        {
            _faulted = true;
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(1500);
                }
            }
            catch { }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _faulted = true;
            try { _process.StandardInput.Close(); } catch { }
            try
            {
                if (!_process.HasExited)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try { await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                    catch
                    {
                        try { _process.Kill(entireProcessTree: true); } catch { }
                        try
                        {
                            using var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                            await _process.WaitForExitAsync(killCts.Token).ConfigureAwait(false);
                        }
                        catch { }
                    }
                }
            }
            catch { }

            try
            {
                await _stderrDrainTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch
            {
                try { _stderrCts.Cancel(); } catch { }
            }

            _stderrCts.Dispose();
            _process.Dispose();
            _lock.Dispose();
        }
    }
}
