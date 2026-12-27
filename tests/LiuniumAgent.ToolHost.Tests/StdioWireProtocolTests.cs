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

    [Fact]
    public async Task ReadRootsEnvironmentVariable_FromKernel_HonoursReadOnlyRoots()
    {
        // The kernel publishes extra read-only roots as TINADEC_TOOLS_READ_ROOTS
        // (Liunium.Tools.ToolHostEnvironment.AdditionalReadRootsVariable). The tool host used to read
        // only TINADEC_TOOLS_ADDITIONAL_READ_ROOTS, so host-configured read roots were silently ignored.
        var outside = Path.Combine(Path.GetTempPath(), $"liunium-agent-wire-out-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        try
        {
            var secretPath = Path.Combine(outside, "extra.txt");
            await File.WriteAllTextAsync(secretPath, "readable-but-not-writable");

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
            psi.Environment["TINADEC_TOOLS_READ_ROOTS"] = outside;

            using var proc = Process.Start(psi)!;
            long seq = 0;

            async Task<ToolWireResponseDto> CallAsync(string toolId, object? args = null, bool approved = true)
            {
                var id = ++seq;
                var line = JsonSerializer.Serialize(new ToolWireRequestDto
                {
                    ToolId = toolId,
                    SessionId = "wire-read-roots",
                    ToolCallId = id,
                    Approved = approved,
                    Params = args is null ? null : JsonSerializer.SerializeToElement(args)
                });
                await proc.StandardInput.WriteLineAsync(line);
                await proc.StandardInput.FlushAsync();
                var respLine = await proc.StandardOutput.ReadLineAsync();
                Assert.NotNull(respLine);
                return JsonSerializer.Deserialize<ToolWireResponseDto>(respLine!)!;
            }

            var readResp = await CallAsync("read_file", new { path = secretPath });
            Assert.True(readResp.IsSuccess, readResp.Error);
            Assert.Contains("readable-but-not-writable", readResp.Result!.Value.GetProperty("content").GetString());

            // The extra root stays read-only: writes must still be rejected by PathGuard.
            var writeResp = await CallAsync("write_file", new { path = Path.Combine(outside, "pwn.txt"), content = "nope" });
            Assert.False(writeResp.IsSuccess);
            Assert.StartsWith("path_out_of_bounds:", writeResp.Error);
            Assert.False(File.Exists(Path.Combine(outside, "pwn.txt")));

            proc.StandardInput.Close();
            await proc.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        }
        finally
        {
            try { Directory.Delete(outside, true); } catch { }
        }
    }
}
