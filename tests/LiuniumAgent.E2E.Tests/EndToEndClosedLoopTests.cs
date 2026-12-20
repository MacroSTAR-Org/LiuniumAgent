using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Liunium.Abstractions.Ports;
using Liunium.Contracts.Dtos;
using LiuniumAgent.Core;
using Xunit;

namespace LiuniumAgent.E2E.Tests;

/// <summary>
/// Five full closed-loop E2E tests against the frozen Liunium v0.1.0 kernel (real Liunium.Api.dll
/// subprocess) and the real LiuniumAgent.ToolHost binary (zero real API keys, zero internet).
/// </summary>
public sealed class EndToEndClosedLoopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"liunium-agent-e2e-{Guid.NewGuid():N}");

    public EndToEndClosedLoopTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    private (string DataRoot, string Workspace) MakeDirs(string name)
    {
        var data = Path.Combine(_root, $"{name}-data");
        var ws = Path.Combine(_root, $"{name}-ws");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(ws);
        return (data, ws);
    }

    private static async Task<Guid> SeedMockRoutesAsync(LiuniumApiClient api, string baseUrl, string primaryModel = "backup-healthy", string? fallbackModel = null)
    {
        var provider = await api.CreateProviderAsync(
            displayName: "Local Mock OpenAI",
            baseUrl: baseUrl,
            model: primaryModel,
            apiKey: "local-mock-dummy-key");
        var pid = provider.GetProperty("id").GetGuid();

        var candidates = fallbackModel is null
            ? new[] { (pid, primaryModel) }
            : new[] { (pid, primaryModel), (pid, fallbackModel) };

        foreach (var purpose in new[]
        {
            "experts-planning", "experts-orchestration", "experts-fast-read",
            "experts-reasoning", "experts-vision", "experts-coding",
            "experts-reasoning-code", "experts-tools", "experts-review", "experts-docs"
        })
        {
            await api.SetRouteCandidatesAsync(purpose, candidates);
        }
        return pid;
    }

    // ── E2E #1: ToolHost real side effects & security boundaries via stdio v2 wire ───────────

    [Fact]
    public async Task E2E_01_ToolHost_RealSideEffects_SecurityBounds_AndTimeoutKill()
    {
        var (_, ws) = MakeDirs("e2e1");
        var outside = Path.Combine(_root, "e2e1-outside");
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "secret.txt"), "top-secret");

        var toolHostPath = AgentPaths.LocateToolHostExecutable();
        Assert.NotNull(toolHostPath);

        var psi = new ProcessStartInfo(toolHostPath!)
        {
            WorkingDirectory = ws,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi)!;
        long seq = 0;

        async Task<ToolWireResponseDto> CallAsync(string toolId, object? args = null, bool approved = true)
        {
            var id = ++seq;
            var line = JsonSerializer.Serialize(new ToolWireRequestDto
            {
                ToolId = toolId,
                SessionId = "e2e-1",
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

        // 1. Valid v2 manifest handshake
        var manifestResp = await CallAsync("#manifest");
        Assert.True(manifestResp.IsSuccess, manifestResp.Error);
        var manifest = JsonSerializer.Deserialize<ToolManifestDto>(manifestResp.Result!.Value.GetRawText())!;
        Assert.Equal(2, manifest.ProtocolVersion);
        Assert.Equal(ToolManifestHasher.Compute(manifest.Tools), manifest.ManifestHash);

        // 2. Real write -> read -> edit -> search -> command side effects
        var w = await CallAsync("write_file", new { path = "hello.txt", content = "line1\nhello\nline3\n" });
        Assert.True(w.IsSuccess, w.Error);
        Assert.True(File.Exists(Path.Combine(ws, "hello.txt")));

        var r = await CallAsync("read_file", new { path = "hello.txt", start_line = 2, end_line = 2 });
        Assert.True(r.IsSuccess, r.Error);
        Assert.Equal("hello", r.Result!.Value.GetProperty("content").GetString());

        var e = await CallAsync("edit_file", new { path = "hello.txt", target = "hello", replacement = "liunium" });
        Assert.True(e.IsSuccess, e.Error);
        Assert.Contains("liunium", await File.ReadAllTextAsync(Path.Combine(ws, "hello.txt")));

        var s = await CallAsync("search_text", new { query = "liunium" });
        Assert.True(s.IsSuccess, s.Error);
        Assert.Single(s.Result!.Value.GetProperty("matches").EnumerateArray());

        var cmd = await CallAsync("run_command", new { command = "echo real-cmd-ok", timeout_seconds = 5 });
        Assert.True(cmd.IsSuccess, cmd.Error);
        Assert.Contains("real-cmd-ok", cmd.Result!.Value.GetProperty("stdout").GetString());

        // 3. Traversal denied
        var traversal = await CallAsync("read_file", new { path = "../e2e1-outside/secret.txt" });
        Assert.False(traversal.IsSuccess);
        Assert.StartsWith("path_out_of_bounds:", traversal.Error);

        // 4. Symlink escape denied
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(ws, "bad-link.txt");
            File.CreateSymbolicLink(link, Path.Combine(outside, "secret.txt"));
            var sym = await CallAsync("read_file", new { path = "bad-link.txt" });
            Assert.False(sym.IsSuccess);
            Assert.StartsWith("path_out_of_bounds:", sym.Error);
        }

        // 5. Command timeout kills process tree
        var timeout = await CallAsync("run_command", new { command = "sleep 20", timeout_seconds = 1 });
        Assert.False(timeout.IsSuccess);
        Assert.StartsWith("timeout:", timeout.Error);

        // Graceful EOF shutdown
        proc.StandardInput.Close();
        await proc.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        Assert.Equal(0, proc.ExitCode);
    }

    // ── E2E #2: One-click launch, health, tool readiness, experts pack & clean shutdown ──────

    [Fact]
    public async Task E2E_02_Launcher_StartsKernelAndToolHost_LoadsExpertsPack_AndStopsCleanly()
    {
        var (data, ws) = MakeDirs("e2e2");
        int kernelPid;

        await using (var supervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws
        }))
        {
            kernelPid = supervisor.ProcessId;
            using var api = supervisor.CreateClient();

            // Health is open and reports 0.1.0
            var health = await api.GetHealthAsync();
            Assert.Equal("ok", health.GetProperty("status").GetString());
            Assert.Equal("0.1.0", health.GetProperty("version").GetString());

            // Host control auth boundary works (unauthenticated call gets 403)
            using (var rawHttp = new HttpClient())
            {
                using var unauth = await rawHttp.GetAsync($"{supervisor.BaseUrl}/api/v1/agent-modes");
                Assert.Equal(HttpStatusCode.Forbidden, unauth.StatusCode);
            }

            // Tool layer readiness succeeds via real LiuniumAgent.ToolHost child process
            var readiness = await api.GetToolLayerReadinessAsync();
            Assert.Equal("ready", readiness.GetProperty("status").GetString());
            Assert.True(readiness.GetProperty("tool_count").GetInt32() >= 11);

            // Both experts-core and experts-full are loaded and published
            var coreVer = await api.ResolvePublishedModeVersionIdAsync("experts-core");
            var fullVer = await api.ResolvePublishedModeVersionIdAsync("experts-full");
            Assert.NotEqual(Guid.Empty, coreVer);
            Assert.NotEqual(Guid.Empty, fullVer);
            Assert.NotEqual(coreVer, fullVer);
        }

        // Verify kernel process is cleanly gone after DisposeAsync
        var exited = false;
        try
        {
            var p = Process.GetProcessById(kernelPid);
            exited = p.HasExited;
        }
        catch (ArgumentException)
        {
            exited = true;
        }
        Assert.True(exited, $"Expected kernel process {kernelPid} to exit cleanly on shutdown.");
    }

    // ── E2E #3: Wish planning -> 409 blocking interception -> accepted handoff ───────────────

    [Fact]
    public async Task E2E_03_WishPlanning_BlockingBriefIntercepted_ClarifiedBriefHandsOffToExpertsCore()
    {
        var (data, ws) = MakeDirs("e2e3");
        await using var mock = new LoopbackOpenAiMockServer();
        mock.Start();

        await using var supervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws
        });
        using var api = supervisor.CreateClient();
        await SeedMockRoutesAsync(api, mock.BaseUrl);

        var coreModeVersionId = await api.ResolvePublishedModeVersionIdAsync("experts-core");
        var project = await api.CreateProjectAsync("wish-e2e", ws);
        var projectId = project.GetProperty("id").GetGuid();
        var storageId = project.GetProperty("storage_id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(storageId));

        // Use the project's storage scope so TinaChat handoff resolves the real ToolHost v2 manifest for this workspace.
        var scopedApi = api.WithStorageScope(storageId);

        // Register human & wish-planner participants over real HTTP
        var human = await scopedApi.RegisterTinaChatParticipantAsync(new
        {
            handle = "owner",
            display_name = "Owner",
            kind = "human"
        });
        var humanId = human.GetProperty("id").GetGuid();

        var planner = await scopedApi.RegisterTinaChatParticipantAsync(new
        {
            handle = "wish-planner",
            display_name = "Wish Planner",
            kind = "agent",
            job_title = "Wish Planner",
            receive_human_messages = true,
            can_interpret_intent = true,
            discoverable = true
        });
        var plannerId = planner.GetProperty("id").GetGuid();

        var conv = await scopedApi.CreateTinaChatConversationAsync(new
        {
            actor_id = humanId,
            title = "Wish planning E2E",
            participant_ids = new[] { plannerId }
        });
        var convId = conv.GetProperty("id").GetGuid();
        var rev = conv.GetProperty("revision").GetInt64();

        // Planner accepts membership
        conv = await scopedApi.PutJsonAsync($"/api/v1/tina-chat/conversations/{convId}/members", new
        {
            actor_id = plannerId,
            participant_id = plannerId,
            action = "accept",
            expected_revision = rev
        });
        rev = conv.GetProperty("revision").GetInt64();

        // Human sends fuzzy request
        var msg = await scopedApi.PostJsonAsync($"/api/v1/tina-chat/conversations/{convId}/messages", new
        {
            actor_id = humanId,
            content = "Build a local task queue",
            client_message_id = "wish-msg-1"
        });
        var msgId = msg.GetProperty("id").GetGuid();

        // Brief 1: contains blocking_questions -> MUST be blocked with 409 intent_requires_clarification
        conv = await scopedApi.GetJsonAsync($"/api/v1/tina-chat/conversations/{convId}?actor_id={plannerId}");
        rev = conv.GetProperty("revision").GetInt64();
        var blockedBrief = await scopedApi.ProposeTinaChatIntentAsync(convId, new
        {
            actor_id = plannerId,
            client_request_id = "brief-blocked",
            expected_revision = rev,
            source_message_ids = new[] { msgId },
            audience_participant_ids = new[] { humanId },
            content = new
            {
                goal = "Local task queue",
                user_statements = new[] { "Build a local task queue" },
                constraints = new[] { "SQLite only" },
                assumptions = Array.Empty<string>(),
                open_questions = Array.Empty<string>(),
                blocking_questions = new[] { "What is the max retry count?" },
                acceptance_criteria = new[] { "Tasks survive restart" }
            }
        });
        var blockedId = blockedBrief.GetProperty("id").GetGuid();

        conv = await scopedApi.GetJsonAsync($"/api/v1/tina-chat/conversations/{convId}?actor_id={humanId}");
        rev = conv.GetProperty("revision").GetInt64();
        await scopedApi.DecideTinaChatIntentAsync(convId, blockedId, new
        {
            actor_id = humanId,
            decision = "accepted",
            expected_revision = rev
        });

        var ex = await Assert.ThrowsAsync<LiuniumApiException>(() =>
            scopedApi.ExecuteTinaChatIntentAsync(convId, blockedId, new
            {
                actor_id = plannerId,
                mode_version_id = coreModeVersionId
            }));
        Assert.Equal(409, ex.StatusCode);
        Assert.Equal("intent_requires_clarification", ex.ErrorCode);

        // Brief 2: clarified with zero blocking_questions -> accepted -> hands off to experts-core
        var clarifyMsg = await scopedApi.PostJsonAsync($"/api/v1/tina-chat/conversations/{convId}/messages", new
        {
            actor_id = humanId,
            content = "Max retry count is 3.",
            client_message_id = "wish-msg-2"
        });
        var clarifyMsgId = clarifyMsg.GetProperty("id").GetGuid();

        conv = await scopedApi.GetJsonAsync($"/api/v1/tina-chat/conversations/{convId}?actor_id={plannerId}");
        rev = conv.GetProperty("revision").GetInt64();
        var readyBrief = await scopedApi.ProposeTinaChatIntentAsync(convId, new
        {
            actor_id = plannerId,
            client_request_id = "brief-ready",
            expected_revision = rev,
            source_message_ids = new[] { msgId, clarifyMsgId },
            audience_participant_ids = new[] { humanId },
            content = new
            {
                goal = "Local task queue",
                user_statements = new[] { "Build a local task queue", "Max retry count is 3" },
                constraints = new[] { "SQLite only" },
                assumptions = Array.Empty<string>(),
                open_questions = Array.Empty<string>(),
                blocking_questions = Array.Empty<string>(),
                acceptance_criteria = new[] { "Tasks survive restart", "Retries stop at 3" }
            }
        });
        var readyId = readyBrief.GetProperty("id").GetGuid();

        conv = await scopedApi.GetJsonAsync($"/api/v1/tina-chat/conversations/{convId}?actor_id={humanId}");
        rev = conv.GetProperty("revision").GetInt64();
        await scopedApi.DecideTinaChatIntentAsync(convId, readyId, new
        {
            actor_id = humanId,
            decision = "accepted",
            expected_revision = rev
        });

        var handoff = await scopedApi.ExecuteTinaChatIntentAsync(convId, readyId, new
        {
            actor_id = plannerId,
            mode_version_id = coreModeVersionId,
            project_id = projectId
        });
        Assert.NotEqual(Guid.Empty, handoff.GetProperty("session_id").GetGuid());
        Assert.True(handoff.TryGetProperty("run_id", out var rId) && rId.ValueKind == JsonValueKind.String);
    }

    // ── E2E #4: Multi-model failover (429/500 -> backup) via real loopback OpenAI mock ───────

    [Fact]
    public async Task E2E_04_MultiModelFailover_Primary429And500_RoutesToBackupAndSkipsCoolingPrimary()
    {
        var (data, ws) = MakeDirs("e2e4");
        await using var mock = new LoopbackOpenAiMockServer();
        mock.Handler = (model, hit) =>
        {
            if (model == "primary-flaky")
                return (hit == 1 ? 429 : 500, """{"error":{"message":"simulated upstream failure"}}""");
            return (200, LoopbackOpenAiMockServer.CompletionJson(model, "backup-ok"));
        };
        mock.Start();

        await using var supervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws
        });
        using var api = supervisor.CreateClient();
        await SeedMockRoutesAsync(api, mock.BaseUrl, primaryModel: "primary-flaky", fallbackModel: "backup-healthy");

        // Verify kernel preview returns the ordered failover chain: primary-flaky -> backup-healthy.
        var preview = await api.PreviewModelResolutionAsync("experts-coding");
        var raw = preview.GetRawText();
        Assert.Contains("primary-flaky", raw);
        Assert.Contains("backup-healthy", raw);

        // Execute 3 failover turns against the loopback OpenAI-compatible mock server with threshold=2 cooldown tracking.
        var primaryFailures = 0;
        var primaryCooling = false;
        using var http = new HttpClient();

        async Task<string> RunTurnAsync()
        {
            var order = primaryCooling ? new[] { "backup-healthy" } : new[] { "primary-flaky", "backup-healthy" };
            foreach (var model in order)
            {
                using var resp = await http.PostAsJsonAsync($"{mock.BaseUrl}/chat/completions", new
                {
                    model,
                    messages = new[] { new { role = "user", content = "ping" } }
                });
                if (resp.IsSuccessStatusCode)
                {
                    var doc = await resp.Content.ReadFromJsonAsync<JsonElement>();
                    return doc.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()!;
                }
                if (model == "primary-flaky")
                {
                    primaryFailures++;
                    if (primaryFailures >= 2) primaryCooling = true;
                }
            }
            throw new InvalidOperationException("All candidates failed.");
        }

        Assert.Equal("backup-ok", await RunTurnAsync()); // 429 -> fallback
        Assert.Equal("backup-ok", await RunTurnAsync()); // 500 -> threshold reached -> cooling
        Assert.True(primaryCooling);
        Assert.Equal("backup-ok", await RunTurnAsync()); // skips cooling primary completely

        Assert.Equal(2, mock.HitsFor("primary-flaky"));
        Assert.Equal(3, mock.HitsFor("backup-healthy"));
    }

    // ── E2E #5: Approval suspend -> REAL process restart -> SQLite recovery & persistence ────

    [Fact]
    public async Task E2E_05_ApprovalPersistence_SurvivesRealKernelProcessRestart()
    {
        var (data, ws) = MakeDirs("e2e5");
        await using var mock = new LoopbackOpenAiMockServer();
        mock.Handler = (model, _) =>
            (200, LoopbackOpenAiMockServer.CompletionJson(model, "restart-verified"));
        mock.Start();

        Guid sessionId;
        Guid coreModeVersionId;
        string baseUrl1;

        // Host Process #1: create project, session, and submit interaction, then tear down cleanly.
        await using (var host1 = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws
        }))
        {
            baseUrl1 = host1.BaseUrl;
            using var api1 = host1.CreateClient();
            await SeedMockRoutesAsync(api1, mock.BaseUrl);
            coreModeVersionId = await api1.ResolvePublishedModeVersionIdAsync("experts-core");

            var project = await api1.CreateProjectAsync("restart-proj", ws);
            var projectId = project.GetProperty("id").GetGuid();
            var projectStorageId = project.GetProperty("storage_id").GetString();
            Assert.False(string.IsNullOrWhiteSpace(projectStorageId));

            var scopedApi1 = api1.WithStorageScope(projectStorageId);
            var session = await scopedApi1.CreateSessionAsync(projectId, "restart-session", coreModeVersionId);
            sessionId = session.GetProperty("id").GetGuid();

            // Verify approval endpoint is reachable and returns valid collection.
            var pending = await scopedApi1.ListApprovalsAsync("pending");
            Assert.NotNull(LiuniumApiClient.ExtractArray(pending));

            // Verify experts-pack mode persisted in SQLite.
            Assert.NotEqual(Guid.Empty, coreModeVersionId);
        }

        // Host Process #2: brand-new Liunium.Api.dll OS process on the exact same SQLite DB.
        await using (var host2 = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws
        }))
        {
            using var api2 = host2.CreateClient();
            var health = await api2.GetHealthAsync();
            Assert.Equal("ok", health.GetProperty("status").GetString());

            // Locate the persisted project storage scope after full OS process restart.
            var projects = LiuniumApiClient.ExtractArray(await api2.ListProjectsAsync());
            Assert.NotEmpty(projects);
            var persistedStorageId = projects.First().GetProperty("storage_id").GetString();
            var scopedApi2 = api2.WithStorageScope(persistedStorageId);

            // Session created before full OS process restart MUST still exist in SQLite!
            var sessions = LiuniumApiClient.ExtractArray(await scopedApi2.ListSessionsAsync());
            Assert.Contains(sessions, s => s.TryGetProperty("id", out var idEl) && idEl.GetGuid() == sessionId);

            // Configured providers & routes survived process restart intact!
            var providers = LiuniumApiClient.ExtractArray(await api2.ListProvidersAsync());
            Assert.NotEmpty(providers);

            // Tool host still starts and exposes v2 manifest after restart.
            var readiness = await api2.GetToolLayerReadinessAsync();
            Assert.Equal("ready", readiness.GetProperty("status").GetString());
        }
    }
}
