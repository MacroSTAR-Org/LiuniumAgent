using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LiuniumAgent.Core;
using LiuniumAgent.Gateway;
using Xunit;

namespace LiuniumAgent.Gateway.Tests;

public sealed class GatewayTests : IDisposable
{
    private readonly string _ws = Path.Combine(Path.GetTempPath(), $"liunium-gw-ws-{Guid.NewGuid():N}");
    private readonly string _outside = Path.Combine(Path.GetTempPath(), $"liunium-gw-out-{Guid.NewGuid():N}");
    private const string Token = "test-gateway-host-control-token-0123456789abcdef";

    public GatewayTests()
    {
        Directory.CreateDirectory(_ws);
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "top-secret");
        File.WriteAllText(Path.Combine(_ws, "hello.cs"), "namespace Demo;\npublic class Hello { }\n");
        Directory.CreateDirectory(Path.Combine(_ws, "src"));
        File.WriteAllText(Path.Combine(_ws, "src", "app.ts"), "export const x = 1;\n");

        // Initialize a real git repo for VCS status/diff tests.
        RunGit("init", "-b", "main");
        RunGit("config", "user.email", "test@liunium.local");
        RunGit("config", "user.name", "Liunium Test");
        RunGit("add", "hello.cs", "src/app.ts");
        RunGit("commit", "-m", "init");

        // Modify one tracked file and create one untracked file.
        File.WriteAllText(Path.Combine(_ws, "hello.cs"), "namespace Demo;\npublic class Hello { public int V => 2; }\n");
        File.WriteAllText(Path.Combine(_ws, "untracked.txt"), "new-line-1\nnew-line-2\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_ws, recursive: true); } catch { }
        try { Directory.Delete(_outside, recursive: true); } catch { }
    }

    private void RunGit(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = _ws,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit(5000);
    }

    private HttpClient AuthedClient(string baseUrl)
    {
        var c = new HttpClient { BaseAddress = new Uri(baseUrl) };
        c.DefaultRequestHeaders.TryAddWithoutValidation(LiuniumApiClient.HostControlHeader, Token);
        return c;
    }

    [Fact]
    public async Task Auth_RejectsRequestsWithoutValidToken()
    {
        await using var gw = await GatewayHost.StartAsync(new GatewayOptions
        {
            KernelBaseUrl = "http://127.0.0.1:1",
            HostControlToken = Token,
            WorkspaceRoot = _ws
        });

        using var raw = new HttpClient { BaseAddress = new Uri(gw.BaseUrl) };
        using var resp = await raw.GetAsync("/client/v1/fs/tree");
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }

    [Fact]
    public async Task Fs_TreeSearchRead_AndRejectsDanglingSymlinkEscape()
    {
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(_ws, "escape.txt"), Path.Combine(_outside, "secret.txt"));
            File.CreateSymbolicLink(Path.Combine(_ws, "dangling.txt"), Path.Combine(_outside, "nonexistent.txt"));
        }

        await using var gw = await GatewayHost.StartAsync(new GatewayOptions
        {
            KernelBaseUrl = "http://127.0.0.1:1",
            HostControlToken = Token,
            WorkspaceRoot = _ws
        });
        using var http = AuthedClient(gw.BaseUrl);

        var tree = await http.GetFromJsonAsync<JsonElement>("/client/v1/fs/tree?depth=2");
        var entries = tree.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToList();
        Assert.Contains("src", entries);
        Assert.Contains("hello.cs", entries);
        Assert.DoesNotContain("escape.txt", entries);
        Assert.DoesNotContain("dangling.txt", entries);

        var search = await http.GetFromJsonAsync<JsonElement>("/client/v1/fs/search?q=appt");
        Assert.Contains(search.GetProperty("matches").EnumerateArray(), m => m.GetProperty("path").GetString() == "src/app.ts");

        var readOk = await http.GetFromJsonAsync<JsonElement>("/client/v1/fs/read?path=src/app.ts");
        Assert.Equal("typescript", readOk.GetProperty("language").GetString());
        Assert.Contains("export const x = 1;", readOk.GetProperty("content").GetString());

        var symbols = await http.GetFromJsonAsync<JsonElement>("/client/v1/fs/symbols?q=Hello&limit=50");
        Assert.Contains(
            symbols.GetProperty("symbols").EnumerateArray(),
            s => s.GetProperty("name").GetString() == "Hello" && s.GetProperty("path").GetString() == "hello.cs");

        if (!OperatingSystem.IsWindows())
        {
            using var esc = await http.GetAsync("/client/v1/fs/read?path=dangling.txt");
            Assert.Equal(HttpStatusCode.Forbidden, esc.StatusCode);
        }
    }

    [Fact]
    public async Task Vcs_StatusDiff_AndPreviewDiffForApprovalCards()
    {
        await using var gw = await GatewayHost.StartAsync(new GatewayOptions
        {
            KernelBaseUrl = "http://127.0.0.1:1",
            HostControlToken = Token,
            WorkspaceRoot = _ws
        });
        using var http = AuthedClient(gw.BaseUrl);

        var statusResp = await http.GetAsync("/client/v1/vcs/status");
        var statusRaw = await statusResp.Content.ReadAsStringAsync();
        Assert.True(statusResp.IsSuccessStatusCode, $"HTTP {(int)statusResp.StatusCode}: {statusRaw}");
        Assert.False(string.IsNullOrWhiteSpace(statusRaw), $"Empty body on HTTP {(int)statusResp.StatusCode}");
        var status = JsonSerializer.Deserialize<JsonElement>(statusRaw);
        Assert.True(status.GetProperty("is_git_repo").GetBoolean());
        Assert.Equal("main", status.GetProperty("branch").GetString());
        var changes = status.GetProperty("changes").EnumerateArray().ToList();
        Assert.Contains(changes, c => c.GetProperty("path").GetString() == "hello.cs" && c.GetProperty("status").GetString() == "M");
        Assert.Contains(changes, c => c.GetProperty("path").GetString() == "untracked.txt" && c.GetProperty("status").GetString() == "?");

        var modDiff = await http.GetFromJsonAsync<JsonElement>("/client/v1/vcs/diff?path=hello.cs");
        Assert.Contains("public int V => 2;", modDiff.GetProperty("diff").GetString());
        Assert.True(modDiff.GetProperty("additions").GetInt32() >= 1);

        var untrackedDiff = await http.GetFromJsonAsync<JsonElement>("/client/v1/vcs/diff?path=untracked.txt");
        Assert.True(untrackedDiff.GetProperty("is_new_file").GetBoolean());
        Assert.Contains("+new-line-1", untrackedDiff.GetProperty("diff").GetString());

        using var previewResp = await http.PostAsJsonAsync("/client/v1/vcs/preview-diff", new
        {
            tool_id = "edit_file",
            path = "src/app.ts",
            target = "x = 1",
            replacement = "x = 42"
        });
        previewResp.EnsureSuccessStatusCode();
        var preview = await previewResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("-export const x = 1;", preview.GetProperty("diff").GetString());
        Assert.Contains("+export const x = 42;", preview.GetProperty("diff").GetString());
        // Read-only preview MUST NOT modify disk!
        Assert.Contains("x = 1", await File.ReadAllTextAsync(Path.Combine(_ws, "src", "app.ts")));
    }

    [Fact]
    public async Task Fs_Read_Truncation_DoesNotSplitMultiByteUtf8Sequence()
    {
        // 300 x U+00E9 => 600 bytes; a 257-byte cap used to cut a 2-byte sequence in half and emit U+FFFD.
        await File.WriteAllTextAsync(Path.Combine(_ws, "unicode.txt"), new string('\u00E9', 300), new UTF8Encoding(false));

        await using var gw = await GatewayHost.StartAsync(new GatewayOptions
        {
            KernelBaseUrl = "http://127.0.0.1:1",
            HostControlToken = Token,
            WorkspaceRoot = _ws
        });
        using var http = AuthedClient(gw.BaseUrl);

        var dto = await http.GetFromJsonAsync<JsonElement>("/client/v1/fs/read?path=unicode.txt&max_bytes=257");
        Assert.True(dto.GetProperty("truncated").GetBoolean());
        var content = dto.GetProperty("content").GetString();
        Assert.NotNull(content);
        Assert.Equal(new string('\u00E9', 128), content);
        Assert.DoesNotContain('\uFFFD', content);
    }

    [Fact]
    public async Task Gateway_BindsEphemeralPort_AndReportsActualBoundPort()
    {
        await using var gw = await GatewayHost.StartAsync(new GatewayOptions
        {
            KernelBaseUrl = "http://127.0.0.1:1",
            HostControlToken = Token,
            WorkspaceRoot = _ws
        });

        Assert.True(gw.Port > 0, $"Expected a real bound port, got {gw.Port}");
        Assert.Equal($"http://127.0.0.1:{gw.Port}", gw.BaseUrl);

        using var http = AuthedClient(gw.BaseUrl);
        using var resp = await http.GetAsync("/client/v1/fs/tree?depth=1");
        Assert.True(resp.IsSuccessStatusCode, $"HTTP {(int)resp.StatusCode}");
    }

    [Fact]
    public async Task Pty_OnWindows_ReturnsGuardedUnsupportedError()
    {
        if (!OperatingSystem.IsWindows()) return;

        await using var gw = await GatewayHost.StartAsync(new GatewayOptions
        {
            KernelBaseUrl = "http://127.0.0.1:1",
            HostControlToken = Token,
            WorkspaceRoot = _ws
        });
        using var http = AuthedClient(gw.BaseUrl);

        using var createResp = await http.PostAsJsonAsync("/client/v1/pty", new { session_id = "sess-win", cols = 80, rows = 24 });
        Assert.Equal(HttpStatusCode.NotImplemented, createResp.StatusCode);
        var body = await createResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pty_unsupported", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Pty_RealOsPseudoTerminal_WebSocketIo_Resize_AndCredentialStrip()
    {
        if (OperatingSystem.IsWindows()) return;

        Environment.SetEnvironmentVariable("TINADEC_HOST_CONTROL_TOKEN", "should-be-stripped");
        try
        {
            await using var gw = await GatewayHost.StartAsync(new GatewayOptions
            {
                KernelBaseUrl = "http://127.0.0.1:1",
                HostControlToken = Token,
                WorkspaceRoot = _ws
            });
            using var http = AuthedClient(gw.BaseUrl);

            using var createResp = await http.PostAsJsonAsync("/client/v1/pty", new
            {
                session_id = "sess-pty-1",
                cols = 80,
                rows = 24
            });
            createResp.EnsureSuccessStatusCode();
            var pty = await createResp.Content.ReadFromJsonAsync<JsonElement>();
            var ptyId = pty.GetProperty("id").GetString()!;

            using var ws = new ClientWebSocket();
            var wsUri = new Uri($"{gw.BaseUrl.Replace("http://", "ws://")}/client/v1/pty/{ptyId}/ws?token={Uri.EscapeDataString(Token)}");
            await ws.ConnectAsync(wsUri, CancellationToken.None);

            async Task<string> ReadUntilAsync(string marker, TimeSpan timeout)
            {
                var sb = new StringBuilder();
                var buf = new byte[4096];
                using var cts = new CancellationTokenSource(timeout);
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        var res = await ws.ReceiveAsync(buf, cts.Token);
                        if (res.MessageType == WebSocketMessageType.Close) break;
                        if (res.MessageType == WebSocketMessageType.Binary || res.MessageType == WebSocketMessageType.Text)
                            sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));
                        if (sb.ToString().Contains(marker, StringComparison.Ordinal))
                            return sb.ToString();
                    }
                    catch (OperationCanceledException) { break; }
                }
                return sb.ToString();
            }

            // 1. Verify real /dev/pts/* pseudo-terminal and stripped secret env var.
            var cmd1 = Encoding.UTF8.GetBytes("echo TTY=$(tty) TOK=[$TINADEC_HOST_CONTROL_TOKEN] END''1\n");
            await ws.SendAsync(cmd1, WebSocketMessageType.Binary, true, CancellationToken.None);
            var out1 = await ReadUntilAsync("END1", TimeSpan.FromSeconds(5));
            Assert.Contains("/dev/pts/", out1);
            Assert.Contains("TOK=[]", out1);

            // 2. Verify real TIOCSWINSZ resize updates stty size inside the PTY.
            var resizeMsg = Encoding.UTF8.GetBytes("""{"type":"resize","cols":112,"rows":34}""");
            await ws.SendAsync(resizeMsg, WebSocketMessageType.Text, true, CancellationToken.None);
            await Task.Delay(120);

            var cmd2 = Encoding.UTF8.GetBytes("echo SIZE=$(stty size) END''2\n");
            await ws.SendAsync(cmd2, WebSocketMessageType.Binary, true, CancellationToken.None);
            var out2 = await ReadUntilAsync("END2", TimeSpan.FromSeconds(5));
            Assert.Contains("SIZE=34 112", out2);

            // 3. Clean DELETE terminates the PTY session.
            using var delResp = await http.DeleteAsync($"/client/v1/pty/{ptyId}");
            delResp.EnsureSuccessStatusCode();

            var list = await http.GetFromJsonAsync<JsonElement>("/client/v1/pty?session_id=sess-pty-1");
            Assert.Empty(list.EnumerateArray());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TINADEC_HOST_CONTROL_TOKEN", null);
        }
    }
}
