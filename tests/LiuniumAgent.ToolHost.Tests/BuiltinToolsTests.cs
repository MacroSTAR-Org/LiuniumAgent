using System.Text.Json;
using Liunium.Contracts.Dtos;
using LiuniumAgent.ToolHost;
using Xunit;

namespace LiuniumAgent.ToolHost.Tests;

public sealed class BuiltinToolsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"liunium-agent-bt-{Guid.NewGuid():N}");
    private readonly BuiltinTools _tools;

    public BuiltinToolsTests()
    {
        Directory.CreateDirectory(_root);
        _tools = new BuiltinTools(new PathGuard(_root));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static ToolWireRequestDto Req(string toolId, object? args = null, bool approved = true) => new()
    {
        ToolId = toolId,
        SessionId = "test",
        ToolCallId = 1,
        Approved = approved,
        Params = args is null ? null : JsonSerializer.SerializeToElement(args)
    };

    [Fact]
    public async Task Write_Read_Edit_Search_RoundTrip()
    {
        var writeResp = await _tools.ExecuteAsync(Req("write_file", new { path = "src/demo.txt", content = "alpha\nbeta\ngamma\n" }), CancellationToken.None);
        Assert.True(writeResp.IsSuccess, writeResp.Error);

        var readResp = await _tools.ExecuteAsync(Req("read_file", new { path = "src/demo.txt", start_line = 2, end_line = 2 }), CancellationToken.None);
        Assert.True(readResp.IsSuccess, readResp.Error);
        Assert.Equal("beta", readResp.Result!.Value.GetProperty("content").GetString());

        var editResp = await _tools.ExecuteAsync(Req("edit_file", new { path = "src/demo.txt", target = "beta", replacement = "BETA-UPDATED" }), CancellationToken.None);
        Assert.True(editResp.IsSuccess, editResp.Error);

        var searchResp = await _tools.ExecuteAsync(Req("search_text", new { query = "BETA-UPDATED" }), CancellationToken.None);
        Assert.True(searchResp.IsSuccess, searchResp.Error);
        Assert.Single(searchResp.Result!.Value.GetProperty("matches").EnumerateArray());
    }

    [Fact]
    public async Task EditFile_RejectsAmbiguousTarget()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "dup.txt"), "foo\nbar\nfoo\n");
        var resp = await _tools.ExecuteAsync(Req("edit_file", new { path = "dup.txt", target = "foo", replacement = "baz" }), CancellationToken.None);
        Assert.False(resp.IsSuccess);
        Assert.StartsWith("ambiguous_target:", resp.Error);
    }

    [Fact]
    public async Task MutatingTool_RefusedWhenNotApproved()
    {
        var resp = await _tools.ExecuteAsync(Req("write_file", new { path = "blocked.txt", content = "nope" }, approved: false), CancellationToken.None);
        Assert.False(resp.IsSuccess);
        Assert.StartsWith("approval_required:", resp.Error);
        Assert.False(File.Exists(Path.Combine(_root, "blocked.txt")));
    }

    [Fact]
    public async Task ReadFile_RejectsBinaryFile()
    {
        await File.WriteAllBytesAsync(Path.Combine(_root, "bin.dat"), [1, 2, 0, 3, 4]);
        var resp = await _tools.ExecuteAsync(Req("read_file", new { path = "bin.dat" }), CancellationToken.None);
        Assert.False(resp.IsSuccess);
        Assert.StartsWith("binary_file:", resp.Error);
    }

    [Fact]
    public async Task RunCommand_ExecutesAndKillsOnTimeout()
    {
        var ok = await _tools.ExecuteAsync(Req("run_command", new { command = "echo hello-liunium", timeout_seconds = 5 }), CancellationToken.None);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Contains("hello-liunium", ok.Result!.Value.GetProperty("stdout").GetString());

        // A long-running command that works in both cmd.exe and /bin/sh (no `sleep` on Windows).
        var longRunning = OperatingSystem.IsWindows() ? "ping -n 15 127.0.0.1 > nul" : "sleep 15";

        var timedOut = await _tools.ExecuteAsync(Req("run_command", new { command = longRunning, timeout_seconds = 1 }), CancellationToken.None);
        Assert.False(timedOut.IsSuccess);
        Assert.StartsWith("timeout:", timedOut.Error);
    }

    [Fact]
    public async Task ReadFile_Truncation_DoesNotSplitMultiByteUtf8Sequence()
    {
        // 300 x U+00E9 => 600 bytes; every even offset is a 2-byte lead (0xC3). Cutting at 257 bytes
        // used to leave a lone lead byte, which decoded into a trailing U+FFFD.
        var content = new string('\u00E9', 300);
        await File.WriteAllTextAsync(Path.Combine(_root, "unicode.txt"), content, new System.Text.UTF8Encoding(false));

        var resp = await _tools.ExecuteAsync(Req("read_file", new { path = "unicode.txt", max_bytes = 257 }), CancellationToken.None);
        Assert.True(resp.IsSuccess, resp.Error);
        var result = resp.Result!.Value;
        Assert.True(result.GetProperty("truncated").GetBoolean());
        var text = result.GetProperty("content").GetString();
        Assert.NotNull(text);
        Assert.DoesNotContain('\uFFFD', text);
        Assert.Equal(new string('\u00E9', 128), text);
    }

    [Fact]
    public async Task WriteFile_RefusesDanglingSymlinkEscapeAndDoesNotCreateOutsideFile()
    {
        if (OperatingSystem.IsWindows()) return;

        var outsideDir = Path.Combine(Path.GetTempPath(), $"liunium-agent-bt-out-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outsideDir);
        try
        {
            var outsideFile = Path.Combine(outsideDir, "escaped.txt");
            var outsideMissingDir = Path.Combine(outsideDir, "new-dir");
            File.CreateSymbolicLink(Path.Combine(_root, "bad-file-link.txt"), outsideFile);
            File.CreateSymbolicLink(Path.Combine(_root, "bad-dir-link"), outsideMissingDir);

            var r1 = await _tools.ExecuteAsync(Req("write_file", new { path = "bad-file-link.txt", content = "pwn" }), CancellationToken.None);
            Assert.False(r1.IsSuccess);
            Assert.StartsWith("path_out_of_bounds:", r1.Error);
            Assert.False(File.Exists(outsideFile));

            var r2 = await _tools.ExecuteAsync(Req("write_file", new { path = "bad-dir-link/sub/pwn.txt", content = "pwn" }), CancellationToken.None);
            Assert.False(r2.IsSuccess);
            Assert.StartsWith("path_out_of_bounds:", r2.Error);
            Assert.False(Directory.Exists(outsideMissingDir));

            var listResp = await _tools.ExecuteAsync(Req("list_dir", new { path = "." }), CancellationToken.None);
            Assert.True(listResp.IsSuccess, listResp.Error);
            var entries = listResp.Result!.Value.GetProperty("entries").EnumerateArray().ToList();
            Assert.DoesNotContain(entries, e => e.GetProperty("name").GetString() is "bad-file-link.txt" or "bad-dir-link");
        }
        finally
        {
            try { Directory.Delete(outsideDir, true); } catch { }
        }
    }

    [Fact]
    public async Task Manifest_HasAll18Tools_AndAliasesRespectApprovalAndPathGuard()
    {
        var manifest = ToolManifestBuilder.Build();
        Assert.Equal(18, manifest.Tools.Count);

        var expectedIds = new[]
        {
            "read_file", "list_dir", "search_text", "find_files", "write_file", "edit_file",
            "run_command", "git_status", "git_diff", "git_log", "git_commit",
            "ls", "stat", "file_search", "replace_lines", "insert_line", "delete_line", "shell"
        };
        foreach (var id in expectedIds)
            Assert.Contains(manifest.Tools, t => t.Id == id);

        foreach (var mutating in new[] { "replace_lines", "insert_line", "delete_line", "shell" })
        {
            var entry = manifest.Tools.Single(t => t.Id == mutating);
            Assert.True(entry.MutatesWorkspace, mutating);
            Assert.True(entry.RequiresApproval, mutating);
        }

        // Write seed file and exercise read/edit aliases.
        await File.WriteAllTextAsync(Path.Combine(_root, "lines.txt"), "one\ntwo\nthree\n");

        var lsResp = await _tools.ExecuteAsync(Req("ls", new { path = "." }), CancellationToken.None);
        Assert.True(lsResp.IsSuccess, lsResp.Error);

        var statResp = await _tools.ExecuteAsync(Req("stat", new { path = "lines.txt" }), CancellationToken.None);
        Assert.True(statResp.IsSuccess, statResp.Error);

        var fSearchResp = await _tools.ExecuteAsync(Req("file_search", new { query = "two" }), CancellationToken.None);
        Assert.True(fSearchResp.IsSuccess, fSearchResp.Error);

        // Unapproved mutating aliases must be blocked.
        Assert.False((await _tools.ExecuteAsync(Req("replace_lines", new { path = "lines.txt", start_line = 2, end_line = 2, content = "TWO" }, approved: false), CancellationToken.None)).IsSuccess);
        Assert.False((await _tools.ExecuteAsync(Req("insert_line", new { path = "lines.txt", line = 1, content = "zero" }, approved: false), CancellationToken.None)).IsSuccess);
        Assert.False((await _tools.ExecuteAsync(Req("delete_line", new { path = "lines.txt", line = 1 }, approved: false), CancellationToken.None)).IsSuccess);
        Assert.False((await _tools.ExecuteAsync(Req("shell", new { command = "echo blocked" }, approved: false), CancellationToken.None)).IsSuccess);

        // Approved line edit round-trip.
        var rep = await _tools.ExecuteAsync(Req("replace_lines", new { path = "lines.txt", start_line = 2, end_line = 2, content = "TWO" }), CancellationToken.None);
        Assert.True(rep.IsSuccess, rep.Error);
        var ins = await _tools.ExecuteAsync(Req("insert_line", new { path = "lines.txt", line = 1, content = "zero" }), CancellationToken.None);
        Assert.True(ins.IsSuccess, ins.Error);
        var del = await _tools.ExecuteAsync(Req("delete_line", new { path = "lines.txt", line = 4 }), CancellationToken.None);
        Assert.True(del.IsSuccess, del.Error);

        var updated = await File.ReadAllTextAsync(Path.Combine(_root, "lines.txt"));
        Assert.Contains("zero", updated);
        Assert.Contains("TWO", updated);
        Assert.DoesNotContain("three", updated);

        var shOk = await _tools.ExecuteAsync(Req("shell", new { command = "echo alias-ok", timeout_seconds = 5 }), CancellationToken.None);
        Assert.True(shOk.IsSuccess, shOk.Error);
        Assert.Contains("alias-ok", shOk.Result!.Value.GetProperty("stdout").GetString());

        // PathGuard check on alias.
        var escape = await _tools.ExecuteAsync(Req("stat", new { path = "../outside.txt" }), CancellationToken.None);
        Assert.False(escape.IsSuccess);
        Assert.StartsWith("path_out_of_bounds:", escape.Error);
    }
}
