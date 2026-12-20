using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Liunium.Abstractions.Ports;
using Liunium.Contracts.Dtos;
using Xunit;

namespace LiuniumAgent.ToolHost.Tests;

public sealed class StdioWireProtocolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"liunium-agent-wire-{Guid.NewGuid():N}");

    public StdioWireProtocolTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task ManifestHandshake_ReturnsValidV2ManifestAndMatchingHash()
    {
        var exeName = OperatingSystem.IsWindows() ? "LiuniumAgent.ToolHost.exe" : "LiuniumAgent.ToolHost";
        var toolHostPath = Path.Combine(AppContext.BaseDirectory, exeName);
        Assert.True(File.Exists(toolHostPath), $"ToolHost executable not found at {toolHostPath}");

        var psi = new ProcessStartInfo(toolHostPath)
        {
            WorkingDirectory = _root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi)!;
        var req = JsonSerializer.Serialize(new ToolWireRequestDto
        {
            ToolId = "#manifest",
            SessionId = "core",
            ToolCallId = 1,
            Approved = true
        });
        await proc.StandardInput.WriteLineAsync(req);
        await proc.StandardInput.FlushAsync();

        var respLine = await proc.StandardOutput.ReadLineAsync();
        Assert.NotNull(respLine);
        var resp = JsonSerializer.Deserialize<ToolWireResponseDto>(respLine!);
        Assert.NotNull(resp);
        Assert.True(resp!.IsSuccess, resp.Error);
        Assert.Equal(1, resp.CallId);

        var manifest = JsonSerializer.Deserialize<ToolManifestDto>(resp.Result!.Value.GetRawText())!;
        Assert.Equal(2, manifest.ProtocolVersion);
        Assert.Equal(ToolManifestHasher.Compute(manifest.Tools), manifest.ManifestHash);
        Assert.Contains(manifest.Tools, t => t.Id == "write_file" && t.MutatesWorkspace && t.RequiresApproval);
        Assert.Contains(manifest.Tools, t => t.Id == "run_command" && t.Risk == "high" && t.RequiresApproval);

        // Clean EOF shutdown.
        proc.StandardInput.Close();
        await proc.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        Assert.Equal(0, proc.ExitCode);
    }
}
