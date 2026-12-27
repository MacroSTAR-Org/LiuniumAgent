using System.Text;
using System.Text.Json;
using Liunium.Contracts.Dtos;

namespace LiuniumAgent.ToolHost;

/// <summary>
/// External tool host apphost speaking Liunium's line-delimited JSON stdio wire protocol v2.
/// Spawned by Liunium.Api via TinadecTools:ExecutablePath.
/// </summary>
public static class Program
{
    private const string ManifestToolId = "#manifest";
    private const string ReleaseContextToolId = "#release_execution_context";
    private const string SandboxProbeToolId = "#sandbox_probe";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly SemaphoreSlim StdoutLock = new(1, 1);

    public static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = Utf8NoBom;
        Console.OutputEncoding = Utf8NoBom;

        if (args.Contains("--probe-sandbox", StringComparer.OrdinalIgnoreCase))
        {
            var probe = SandboxProbe.Probe();
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(probe)).ConfigureAwait(false);
            return 0;
        }

        if (args.Contains("--manifest", StringComparer.OrdinalIgnoreCase))
        {
            var manifest = ToolManifestBuilder.Build();
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(manifest)).ConfigureAwait(false);
            return 0;
        }

        var workspaceRoot = Environment.CurrentDirectory;
        // The kernel (Liunium.Tools.ToolHostEnvironment.AdditionalReadRootsVariable) publishes extra
        // read-only roots as TINADEC_TOOLS_READ_ROOTS. TINADEC_TOOLS_ADDITIONAL_READ_ROOTS is honoured
        // as a legacy alias so older host builds keep working.
        var additionalReadRoots = ParseAdditionalReadRoots(
            Environment.GetEnvironmentVariable("TINADEC_TOOLS_READ_ROOTS"),
            Environment.GetEnvironmentVariable("TINADEC_TOOLS_ADDITIONAL_READ_ROOTS"));

        var guard = new PathGuard(workspaceRoot, additionalReadRoots);
        var builtin = new BuiltinTools(guard);

        var mcpConfigPath = Environment.GetEnvironmentVariable("LIUNIUM_AGENT_MCP_CONFIG");
        if (string.IsNullOrWhiteSpace(mcpConfigPath))
        {
            var home = Environment.GetEnvironmentVariable("TINADEC_HOME");
            if (!string.IsNullOrWhiteSpace(home))
                mcpConfigPath = Path.Combine(home, "mcp.json");
        }

        using var shutdownCts = new CancellationTokenSource();
        await using var mcpBridge = await McpBridge.LoadAsync(mcpConfigPath, shutdownCts.Token).ConfigureAwait(false);
        var cachedManifest = ToolManifestBuilder.Build(mcpBridge.DiscoveredTools);

        while (true)
        {
            var line = await Console.In.ReadLineAsync().ConfigureAwait(false);
            if (line is null) break; // EOF on stdin -> graceful shutdown
            if (string.IsNullOrWhiteSpace(line)) continue;

            ToolWireRequestDto? request;
            try
            {
                request = JsonSerializer.Deserialize<ToolWireRequestDto>(line);
            }
            catch (JsonException ex)
            {
                await WriteResponseAsync(BuiltinTools.Fail(-1, "invalid_json", ex.Message)).ConfigureAwait(false);
                continue;
            }

            if (request is null) continue;

            ToolWireResponseDto response;
            if (string.Equals(request.ToolId, ManifestToolId, StringComparison.OrdinalIgnoreCase))
            {
                response = BuiltinTools.Ok(request.ToolCallId, cachedManifest);
            }
            else if (string.Equals(request.ToolId, ReleaseContextToolId, StringComparison.OrdinalIgnoreCase))
            {
                response = BuiltinTools.Ok(request.ToolCallId, new { released = true });
            }
            else if (string.Equals(request.ToolId, SandboxProbeToolId, StringComparison.OrdinalIgnoreCase))
            {
                response = BuiltinTools.Ok(request.ToolCallId, SandboxProbe.Probe());
            }
            else if (builtin.CanHandle(request.ToolId))
            {
                response = await builtin.ExecuteAsync(request, shutdownCts.Token).ConfigureAwait(false);
            }
            else if (mcpBridge.CanHandle(request.ToolId))
            {
                response = await mcpBridge.CallAsync(request, shutdownCts.Token).ConfigureAwait(false);
            }
            else
            {
                response = BuiltinTools.Fail(request.ToolCallId, "unknown_tool", $"Tool '{request.ToolId}' is not registered in LiuniumAgent.ToolHost.");
            }

            await WriteResponseAsync(response).ConfigureAwait(false);
        }

        await shutdownCts.CancelAsync().ConfigureAwait(false);
        return 0;
    }

    private static async Task WriteResponseAsync(ToolWireResponseDto response)
    {
        var json = JsonSerializer.Serialize(response);
        await StdoutLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await Console.Out.WriteLineAsync(json).ConfigureAwait(false);
            await Console.Out.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            StdoutLock.Release();
        }
    }

    private static string[] ParseAdditionalReadRoots(params string?[] rawValues)
    {
        var roots = new List<string>();
        foreach (var raw in rawValues)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            foreach (var entry in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!roots.Contains(entry, StringComparer.Ordinal))
                    roots.Add(entry);
            }
        }
        return roots.ToArray();
    }
}
