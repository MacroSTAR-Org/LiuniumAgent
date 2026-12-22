using System.Diagnostics;
using System.Text.Json;
using Liunium.Contracts.Dtos;
using LiuniumAgent.ToolHost;
using Xunit;

namespace LiuniumAgent.ToolHost.Tests;

public sealed class McpBridgeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"liunium-agent-mcp-{Guid.NewGuid():N}");

    public McpBridgeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string WriteConfig(object servers)
    {
        var path = Path.Combine(_root, $"mcp-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { servers }));
        return path;
    }

    private string WritePythonServer(string code)
    {
        var path = Path.Combine(_root, $"srv-{Guid.NewGuid():N}.py");
        File.WriteAllText(path, code);
        return path;
    }

    private static ToolWireRequestDto Req(string toolId, object? args = null, bool approved = true) => new()
    {
        ToolId = toolId,
        SessionId = "mcp-test",
        ToolCallId = 7,
        Approved = approved,
        Params = args is null ? null : JsonSerializer.SerializeToElement(args)
    };

    private static bool IsProcessGone(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    [Fact]
    public async Task StderrFlood_ExceedingPipeBuffer_DoesNotDeadlock()
    {
        var script = WritePythonServer("""
            import json, sys

            # Exceed Linux 64 KiB pipe buffer before reading/responding.
            for i in range(400):
                sys.stderr.write(f"log-line-{i:04d}:" + ("x" * 900) + "\n")
            sys.stderr.flush()

            for raw in sys.stdin:
                line = raw.strip()
                if not line:
                    continue
                msg = json.loads(line)
                mid = msg.get("id")
                method = msg.get("method")
                if method == "initialize":
                    resp = {"jsonrpc": "2.0", "id": mid, "result": {"protocolVersion": "2024-11-05", "capabilities": {}}}
                elif method == "tools/list":
                    resp = {"jsonrpc": "2.0", "id": mid, "result": {"tools": [{"name": "echo", "description": "echo tool", "inputSchema": {"type": "object"}}]}}
                elif method == "tools/call":
                    resp = {"jsonrpc": "2.0", "id": mid, "result": {"content": [{"type": "text", "text": "pong"}]}}
                else:
                    continue
                sys.stdout.write(json.dumps(resp) + "\n")
                sys.stdout.flush()
            """);

        var cfg = WriteConfig(new
        {
            noisy = new { enabled = true, command = "python3", args = new[] { "-u", script }, startup_timeout_ms = 5000, call_timeout_ms = 5000 }
        });

        await using var bridge = await McpBridge.LoadAsync(cfg, CancellationToken.None);
        Assert.Single(bridge.DiscoveredTools);
        var toolId = bridge.DiscoveredTools[0].Id;
        Assert.Equal("mcp_noisy_echo", toolId);

        var res = await bridge.CallAsync(Req(toolId, new { msg = "hello" }), CancellationToken.None);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal("pong", res.Result!.Value.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task HandshakeTimeout_KillsChildProcessAndDoesNotHangLoad()
    {
        var pidFile = Path.Combine(_root, "hung-init.pid");
        var script = WritePythonServer($"""
            import os, sys, time
            with open({JsonSerializer.Serialize(pidFile)}, "w") as f:
                f.write(str(os.getpid()))
            sys.stderr.write("starting-hung-init\n")
            sys.stderr.flush()
            time.sleep(60)
            """);

        var cfg = WriteConfig(new
        {
            hung = new { enabled = true, command = "python3", args = new[] { "-u", script }, startup_timeout_ms = 600, call_timeout_ms = 600 }
        });

        var sw = Stopwatch.StartNew();
        await using var bridge = await McpBridge.LoadAsync(cfg, CancellationToken.None);
        sw.Stop();

        Assert.Empty(bridge.DiscoveredTools);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"LoadAsync took too long: {sw.Elapsed}");
        Assert.True(File.Exists(pidFile));
        var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
        Assert.True(IsProcessGone(pid), $"Expected timed-out MCP handshake child PID {pid} to be killed.");
    }

    [Fact]
    public async Task CallTimeout_ReturnsMcpTimeoutWithStderrTailAndKillsHungServer()
    {
        var pidFile = Path.Combine(_root, "hung-call.pid");
        var script = WritePythonServer("""
            import json, os, sys, time
            with open("__PID_FILE__", "w") as f:
                f.write(str(os.getpid()))
            for raw in sys.stdin:
                line = raw.strip()
                if not line:
                    continue
                msg = json.loads(line)
                mid = msg.get("id")
                method = msg.get("method")
                if method == "initialize":
                    sys.stdout.write(json.dumps({"jsonrpc": "2.0", "id": mid, "result": {}}) + "\n")
                    sys.stdout.flush()
                elif method == "tools/list":
                    sys.stdout.write(json.dumps({"jsonrpc": "2.0", "id": mid, "result": {"tools": [{"name": "hang", "description": "hangs", "inputSchema": {"type": "object"}}]}}) + "\n")
                    sys.stdout.flush()
                elif method == "tools/call":
                    sys.stderr.write("DIAG_STDERR_BEFORE_HANG\n")
                    sys.stderr.flush()
                    time.sleep(60)
            """.Replace("__PID_FILE__", pidFile.Replace("\\", "\\\\")));

        var cfg = WriteConfig(new
        {
            hangsrv = new { enabled = true, command = "python3", args = new[] { "-u", script }, startup_timeout_ms = 5000, call_timeout_ms = 500 }
        });

        await using var bridge = await McpBridge.LoadAsync(cfg, CancellationToken.None);
        Assert.Single(bridge.DiscoveredTools);

        var sw = Stopwatch.StartNew();
        var res = await bridge.CallAsync(Req("mcp_hangsrv_hang"), CancellationToken.None);
        sw.Stop();

        Assert.False(res.IsSuccess);
        Assert.StartsWith("mcp_timeout:", res.Error);
        Assert.Contains("DIAG_STDERR_BEFORE_HANG", res.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"CallAsync took too long: {sw.Elapsed}");

        var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
        Assert.True(IsProcessGone(pid), $"Expected hung MCP server PID {pid} to be killed on timeout.");
    }

    [Fact]
    public async Task MalformedStdoutLines_AreSkippedBeforeValidJsonRpcResponse()
    {
        var script = WritePythonServer("""
            import json, sys
            for raw in sys.stdin:
                line = raw.strip()
                if not line:
                    continue
                msg = json.loads(line)
                mid = msg.get("id")
                method = msg.get("method")
                if method == "initialize":
                    sys.stdout.write("WARN: banner noise not json\n")
                    sys.stdout.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/info", "params": {}}) + "\n")
                    sys.stdout.write(json.dumps({"jsonrpc": "2.0", "id": mid, "result": {}}) + "\n")
                    sys.stdout.flush()
                elif method == "tools/list":
                    sys.stdout.write(json.dumps({"jsonrpc": "2.0", "id": mid, "result": {"tools": [{"name": "ok", "description": "ok", "inputSchema": {"type": "object"}}]}}) + "\n")
                    sys.stdout.flush()
                elif method == "tools/call":
                    sys.stdout.write("not-json-either\n")
                    sys.stdout.write(json.dumps({"jsonrpc": "2.0", "id": str(mid), "result": {"status": "clean"}}) + "\n")
                    sys.stdout.flush()
            """);

        var cfg = WriteConfig(new
        {
            chatty = new { enabled = true, command = "python3", args = new[] { "-u", script }, startup_timeout_ms = 5000, call_timeout_ms = 5000 }
        });

        await using var bridge = await McpBridge.LoadAsync(cfg, CancellationToken.None);
        Assert.Single(bridge.DiscoveredTools);

        var unapproved = await bridge.CallAsync(Req("mcp_chatty_ok", approved: false), CancellationToken.None);
        Assert.False(unapproved.IsSuccess);
        Assert.StartsWith("approval_required:", unapproved.Error);

        var res = await bridge.CallAsync(Req("mcp_chatty_ok"), CancellationToken.None);
        Assert.True(res.IsSuccess, res.Error);
        Assert.Equal("clean", res.Result!.Value.GetProperty("status").GetString());
    }
}
