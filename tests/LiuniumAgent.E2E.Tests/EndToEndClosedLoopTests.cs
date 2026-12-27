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

    /// <summary>A shell command that blocks for roughly the requested seconds on both cmd.exe and /bin/sh.</summary>
    private static string LongRunningCommand(int seconds) =>
        OperatingSystem.IsWindows() ? $"ping -n {seconds} 127.0.0.1 > nul" : $"sleep {seconds}";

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
            "chat",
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
        var timeout = await CallAsync("run_command", new { command = LongRunningCommand(20), timeout_seconds = 1 });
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

            // Tool layer readiness succeeds via real LiuniumAgent.ToolHost child process (18 tools incl. Coding Agent aliases)
            var readiness = await api.GetToolLayerReadinessAsync();
            Assert.Equal("ready", readiness.GetProperty("status").GetString());
            Assert.True(readiness.GetProperty("tool_count").GetInt32() >= 18);

            // Coding-first default pack modes are loaded and published
            var soloVer = await api.ResolvePublishedModeVersionIdAsync("solo");
            var teamVer = await api.ResolvePublishedModeVersionIdAsync("team");
            var planVer = await api.ResolvePublishedModeVersionIdAsync("plan");
            var reviewVer = await api.ResolvePublishedModeVersionIdAsync("review");
            Assert.NotEqual(Guid.Empty, soloVer);
            Assert.NotEqual(Guid.Empty, teamVer);
            Assert.NotEqual(Guid.Empty, planVer);
            Assert.NotEqual(Guid.Empty, reviewVer);
            Assert.NotEqual(soloVer, teamVer);

            // Default workspace mode/agent is solo/coder (NOT wish-planner / experts-core)
            var defaults = await api.GetWorkspaceDefaultsAsync();
            var modes = LiuniumApiClient.ExtractArray(await api.ListAgentModesAsync());
            var soloModeId = modes.First(m => m.GetProperty("slug").GetString() == "solo").GetProperty("id").GetGuid();
            var agents = LiuniumApiClient.ExtractArray(await api.ListAgentsAsync());
            var coderAgentId = agents.First(a => a.GetProperty("slug").GetString() == "coder").GetProperty("id").GetGuid();
            Assert.Equal(soloModeId, defaults.GetProperty("default_agent_mode_id").GetGuid());
            Assert.Equal(coderAgentId, defaults.GetProperty("default_agent_definition_id").GetGuid());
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

        var soloModeVersionId = await api.ResolvePublishedModeVersionIdAsync("solo");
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
                mode_version_id = soloModeVersionId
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
            mode_version_id = soloModeVersionId,
            project_id = projectId
        });
        Assert.NotEqual(Guid.Empty, handoff.GetProperty("session_id").GetGuid());
        Assert.True(handoff.TryGetProperty("run_id", out var rId) && rId.ValueKind == JsonValueKind.String);
    }

    // ── E2E #4: Multi-model failover & circuit breaker cooldown via REAL kernel runs ─────────

    [Fact]
    public async Task E2E_04_MultiModelFailover_Primary429And500_RealRunsTripCooldownAndSkipPrimary()
    {
        var (data, ws) = MakeDirs("e2e4");
        var currentPhase = 1;
        await using var mock = new LoopbackOpenAiMockServer();
        mock.RichHandler = req =>
        {
            if (req.Model == "primary-flaky")
            {
                var status = currentPhase == 1 ? 429 : 500;
                return (status, new MockChatResponse(
                    RawErrorJson: """{"error":{"message":"simulated upstream failure","type":"server_error"}}"""));
            }

            // Detect planner prompt -> return empty DAG so the kernel routes straight to final answer.
            if (req.AllText.Contains("Execution-layer Task Planner", StringComparison.OrdinalIgnoreCase)
                || req.AllText.Contains("task_key", StringComparison.OrdinalIgnoreCase))
            {
                return (200, new MockChatResponse(Content: "[]"));
            }

            return (200, new MockChatResponse(Content: $"backup-ok-phase-{currentPhase}"));
        };
        mock.Start();

        // Both OpenAI SDK transport retries and ModelInvocationChatFactory (MaxAttemptsPerCandidate=3)
        // execute on transient 429/500 responses. With FailureThreshold=2, Run 1 hits primary-flaky
        // with 429 and 500, fails over to backup-healthy, and persists CoolingUntil in SQLite.
        // Subsequent Runs 2 and 3 MUST skip primary-flaky completely (zero new HTTP requests).
        var config = new AgentConfig
        {
            ModelHealthEnabled = true,
            ModelHealthFailureThreshold = 2,
            ModelHealthCooldownSeconds = 120
        };

        await using var supervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws,
            Config = config
        });
        using var api = supervisor.CreateClient();
        var pid = await SeedMockRoutesAsync(api, mock.BaseUrl, primaryModel: "primary-flaky", fallbackModel: "backup-healthy");
        await api.SetRouteCandidatesAsync("chat", [(pid, "primary-flaky"), (pid, "backup-healthy")]);

        var modeVersionId = await api.ResolvePublishedModeVersionIdAsync("solo");
        var project = await api.CreateProjectAsync("failover-real-e2e", ws);
        var projectId = project.GetProperty("id").GetGuid();
        var storageId = project.GetProperty("storage_id").GetString();
        var scopedApi = api.WithStorageScope(storageId);
        var session = await scopedApi.CreateSessionAsync(projectId, "failover-session", modeVersionId);
        var sessionId = session.GetProperty("id").GetGuid();

        // Inject 429 on first 2 hits, then 500 on remaining hits in Run 1 so both failure classes occur.
        mock.RichHandler = req =>
        {
            if (req.Model == "primary-flaky")
            {
                var status = req.ModelHit <= 2 ? 429 : 500;
                return (status, new MockChatResponse(
                    RawErrorJson: """{"error":{"message":"simulated upstream failure","type":"server_error"}}"""));
            }

            if (req.AllText.Contains("Execution-layer Task Planner", StringComparison.OrdinalIgnoreCase)
                || req.AllText.Contains("task_key", StringComparison.OrdinalIgnoreCase))
            {
                return (200, new MockChatResponse(Content: "[]"));
            }

            return (200, new MockChatResponse(Content:
                $"backup-ok-phase-{currentPhase}\n"
                + "CRITERION_EVIDENCE: The goal is satisfied and the answer reports what what actually happened. || Backup served the turn.\n"
                + "TASK_OUTCOME: completed"));
        };

        // Run 1: primary returns 429 then 500 -> kernel fails over to backup-healthy -> trips SQLite cooldown.
        currentPhase = 1;
        var status1 = await SubmitRunAndWaitAsync(scopedApi, sessionId, "ping phase 1", "e2e4-r1", TimeSpan.FromSeconds(45));
        Assert.True(status1.Status == "completed", $"Run 1 expected completed, got '{status1.Status}': {status1.RawJson}");
        var primaryAfter1 = mock.HitsFor("primary-flaky");
        var backupAfter1 = mock.HitsFor("backup-healthy");
        Assert.True(primaryAfter1 >= 3, $"Expected primary-flaky to receive 429+500 hits in Run 1, got {primaryAfter1}.");
        Assert.Contains(mock.RecordedHits, h => h.Model == "primary-flaky" && h.StatusCode == 429);
        Assert.Contains(mock.RecordedHits, h => h.Model == "primary-flaky" && h.StatusCode == 500);
        Assert.True(backupAfter1 > 0, $"Expected backup-healthy to serve Run 1, got {backupAfter1}.");

        // Verify GET /api/v1/model-health (in the project storage scope where ModelInvocations live) exposes cooling state, failure count, remaining TTL, and recent_failovers.
        var healthSnap = await scopedApi.GetModelHealthAsync();
        Assert.True(healthSnap.GetProperty("enabled").GetBoolean());
        var coolingItem = healthSnap.GetProperty("items").EnumerateArray().FirstOrDefault(i =>
            i.TryGetProperty("model", out var m) && m.GetString() == "primary-flaky");
        Assert.Equal(JsonValueKind.Object, coolingItem.ValueKind);
        Assert.True(coolingItem.GetProperty("is_cooling").GetBoolean());
        // ModelHealthRegistry resets ConsecutiveFailures to 0 when opening the cooldown window (threshold=2); an in-flight failure in the same batch may advance it to 1.
        Assert.InRange(coolingItem.GetProperty("consecutive_failures").GetInt32(), 0, 1);
        Assert.True(coolingItem.GetProperty("remaining_cooldown_seconds").GetInt32() > 0);
        Assert.NotEmpty(healthSnap.GetProperty("recent_failovers").EnumerateArray().ToArray());

        // Run 2: primary-flaky is COOLING in SQLite -> kernel MUST skip primary-flaky completely!
        currentPhase = 2;
        var status2 = await SubmitRunAndWaitAsync(scopedApi, sessionId, "ping phase 2", "e2e4-r2", TimeSpan.FromSeconds(45));
        Assert.Equal("completed", status2.Status);
        var primaryAfter2 = mock.HitsFor("primary-flaky");
        var backupAfter2 = mock.HitsFor("backup-healthy");
        Assert.Equal(primaryAfter1, primaryAfter2);
        Assert.True(backupAfter2 > backupAfter1, "Expected backup-healthy to serve Run 2 directly.");

        // Run 3: primary-flaky remains COOLING -> STILL zero new HTTP requests to primary-flaky!
        currentPhase = 3;
        var status3 = await SubmitRunAndWaitAsync(scopedApi, sessionId, "ping phase 3", "e2e4-r3", TimeSpan.FromSeconds(45));
        Assert.Equal("completed", status3.Status);
        var primaryAfter3 = mock.HitsFor("primary-flaky");
        var backupAfter3 = mock.HitsFor("backup-healthy");
        Assert.Equal(primaryAfter1, primaryAfter3);
        Assert.True(backupAfter3 > backupAfter2, "Expected backup-healthy to serve Run 3 directly.");

        // Confirm real persisted model invocations record both primary failures and backup successes.
        var invocations = LiuniumApiClient.ExtractArray(await scopedApi.ListModelInvocationsAsync(limit: 50));
        if (invocations.Count == 0)
            invocations = LiuniumApiClient.ExtractArray(await api.ListModelInvocationsAsync(limit: 50));
        Assert.Contains(invocations, inv =>
            inv.TryGetProperty("model", out var m) && m.GetString() == "primary-flaky"
            && inv.TryGetProperty("status", out var s) && s.GetString() == "failed");
        Assert.Contains(invocations, inv =>
            inv.TryGetProperty("model", out var m) && m.GetString() == "backup-healthy"
            && inv.TryGetProperty("status", out var s) && s.GetString() == "succeeded");

        // Confirm real assistant messages were persisted to session history.
        var messages = LiuniumApiClient.ExtractArray(await scopedApi.ListSessionMessagesAsync(sessionId));
        Assert.NotEmpty(messages);
    }

    // ── E2E #5: Approval suspend -> REAL OS process restart -> resume -> REAL file write ─────

    [Fact]
    public async Task E2E_05_ApprovalSuspend_SurvivesRealKernelRestart_ResumesAndWritesFile()
    {
        var (data, ws) = MakeDirs("e2e5");
        const string targetFileName = "approved-after-restart.txt";
        const string expectedContent = "persisted-across-real-restart";
        var targetPath = Path.Combine(ws, targetFileName);
        var packPath = await WriteSingleWriteAgentPackAsync(data);

        var writeCallIssued = 0;
        await using var mock = new LoopbackOpenAiMockServer();
        mock.RichHandler = req =>
        {
            // Planner prompt returns a single task for writer using write_file.
            if (req.AllText.Contains("Execution-layer Task Planner", StringComparison.OrdinalIgnoreCase)
                || req.AllText.Contains("task_key", StringComparison.OrdinalIgnoreCase))
            {
                return (200, new MockChatResponse(
                    Content: """[{"task_key":"t-write","title":"Write approved file","description":"Write approved-after-restart.txt using write_file","assignee":"writer","success_criteria":["approved-after-restart.txt exists"],"dependencies":[],"required_capabilities":[],"required_tools":["write_file"],"write_scope":["approved-after-restart.txt"],"priority":1,"risk":"medium"}]"""));
            }

            // Worker turn with write_file tool available: issue write_file once, then complete after tool result arrives.
            if (req.ToolNames.Contains("write_file", StringComparer.OrdinalIgnoreCase))
            {
                if (req.AllText.Contains("\"bytes_written\"", StringComparison.OrdinalIgnoreCase)
                    || req.AllText.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase)
                    || req.AllText.Contains("\"ok\": true", StringComparison.OrdinalIgnoreCase))
                {
                    return (200, new MockChatResponse(Content: "DONE: approved-after-restart.txt written and verified."));
                }

                if (Interlocked.Increment(ref writeCallIssued) == 1)
                {
                    return (200, new MockChatResponse(ToolCalls:
                    [
                        new MockChatToolCall("call-write-restart-1", "write_file", new
                        {
                            path = targetFileName,
                            content = expectedContent
                        })
                    ]));
                }
            }

            return (200, new MockChatResponse(Content: "DONE: completed."));
        };
        mock.Start();

        Guid sessionId;
        Guid runId;
        Guid approvalId;
        string storageId;
        int host1Pid;

        // ── Host Process #1: start real run -> trigger write_file -> pause on awaiting_approval -> kill process ──
        await using (var host1 = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws,
            ExpertsPackPath = packPath
        }))
        {
            host1Pid = host1.ProcessId;
            using var api1 = host1.CreateClient();
            var pid = await SeedMockRoutesAsync(api1, mock.BaseUrl, primaryModel: "backup-healthy");
            await api1.SetRouteCandidatesAsync("chat", [(pid, "backup-healthy")]);

            var modeVersionId = await api1.ResolvePublishedModeVersionIdAsync("restart-mode");
            var project = await api1.CreateProjectAsync("restart-approval-proj", ws);
            var projectId = project.GetProperty("id").GetGuid();
            storageId = project.GetProperty("storage_id").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(storageId));

            var scopedApi1 = api1.WithStorageScope(storageId);
            var session = await scopedApi1.CreateSessionAsync(projectId, "restart-approval-session", modeVersionId);
            sessionId = session.GetProperty("id").GetGuid();

            var submitResp = await scopedApi1.SubmitInteractionAsync(
                sessionId,
                $"Write '{expectedContent}' to {targetFileName}",
                "e2e5-restart-req-1");
            runId = submitResp.GetProperty("run_id").GetGuid();

            // Wait for real pending write_file approval persisted by ToolApprovalCoordinator.
            approvalId = await WaitForPendingApprovalAsync(scopedApi1, runId, "write_file", TimeSpan.FromSeconds(45));
            Assert.NotEqual(Guid.Empty, approvalId);

            // CRITICAL: File MUST NOT exist before human approval!
            Assert.False(File.Exists(targetPath), "Target file must NOT be written before approval is granted.");
        }

        // Confirm Host Process #1 has truly exited at the OS level.
        Assert.True(IsProcessGone(host1Pid), $"Expected host1 PID {host1Pid} to exit completely before restart.");

        // ── Host Process #2: brand-new Liunium.Api.dll OS process on the exact same SQLite DB ──
        await using (var host2 = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws,
            ExpertsPackPath = packPath
        }))
        {
            using var api2 = host2.CreateClient();
            var scopedApi2 = api2.WithStorageScope(storageId);

            // Verify session & pending approval survived real OS process restart intact, and file is STILL absent.
            var sessions = LiuniumApiClient.ExtractArray(await scopedApi2.ListSessionsAsync());
            Assert.Contains(sessions, s => s.TryGetProperty("id", out var idEl) && idEl.GetGuid() == sessionId);

            var pendingAfterRestart = LiuniumApiClient.ExtractArray(await scopedApi2.ListApprovalsAsync("pending", runId));
            Assert.Contains(pendingAfterRestart, a =>
                a.TryGetProperty("id", out var idEl) && idEl.GetGuid() == approvalId
                && a.TryGetProperty("tool_id", out var tEl) && tEl.GetString() == "write_file");
            Assert.False(File.Exists(targetPath), "Target file must still NOT exist before post-restart approval.");

            // Approve on Host Process #2 -> triggers durable resumption and real ToolHost write_file execution!
            await scopedApi2.DecideApprovalAsync(approvalId, "approved", "Approved after real OS process restart");

            var finalRun = await WaitForFileAndCompletionAsync(scopedApi2, runId, targetPath, TimeSpan.FromSeconds(45));
            Assert.True(File.Exists(targetPath),
                $"Expected approved write_file to materialize '{targetPath}' after restart. FinalStatus={finalRun.Status}, Orch={finalRun.RawJson}");
            Assert.Equal(expectedContent, await File.ReadAllTextAsync(targetPath));

            var approvalAfter = await scopedApi2.GetJsonAsync($"/api/v1/approvals/{approvalId}");
            Assert.Equal("approved", approvalAfter.GetProperty("status").GetString());
        }
    }

    // ── E2E #6: Default Coding Agent is NOT wish-planner & executes real read_file tool ─────

    [Fact]
    public async Task E2E_06_DefaultCodingAgent_IsNotWishPlanner_AndExecutesReadFileTool()
    {
        var (data, ws) = MakeDirs("e2e6");
        const string marker = "Liunium coding workspace marker 2026-12-26";
        await File.WriteAllTextAsync(Path.Combine(ws, "README.md"), $"# Demo\n{marker}\n");

        var observedSystemPrompts = new List<string>();
        var readCallIssued = 0;

        await using var mock = new LoopbackOpenAiMockServer();
        mock.RichHandler = req =>
        {
            if (!string.IsNullOrWhiteSpace(req.SystemText))
            {
                lock (observedSystemPrompts) observedSystemPrompts.Add(req.SystemText);
            }

            if (req.AllText.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return (200, new MockChatResponse(Content:
                    $"I am Liunium Coding Agent. Read README.md: {marker}\n"
                    + $"CRITERION_EVIDENCE: The goal is satisfied and the answer reports what what actually happened. || Read README.md containing '{marker}'.\n"
                    + "TASK_OUTCOME: completed"));
            }

            if (req.ToolNames.Contains("read_file", StringComparer.OrdinalIgnoreCase)
                && Interlocked.Increment(ref readCallIssued) == 1)
            {
                return (200, new MockChatResponse(ToolCalls:
                [
                    new MockChatToolCall("call-read-readme-1", "read_file", new { path = "README.md" })
                ]));
            }

            return (200, new MockChatResponse(Content:
                "I am Liunium Coding Agent ready to edit code.\n"
                + "CRITERION_EVIDENCE: The goal is satisfied and the answer reports what what actually happened. || Ready.\n"
                + "TASK_OUTCOME: completed"));
        };
        mock.Start();

        await using var supervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws
        });
        using var api = supervisor.CreateClient();
        await SeedMockRoutesAsync(api, mock.BaseUrl, primaryModel: "backup-healthy");

        var soloModeVersionId = await api.ResolvePublishedModeVersionIdAsync("solo");
        var project = await api.CreateProjectAsync("coding-default-e2e", ws);
        var projectId = project.GetProperty("id").GetGuid();
        var storageId = project.GetProperty("storage_id").GetString();
        var scopedApi = api.WithStorageScope(storageId);
        var session = await scopedApi.CreateSessionAsync(projectId, "default-coding", soloModeVersionId);
        var sessionId = session.GetProperty("id").GetGuid();

        var run = await SubmitRunAndWaitAsync(scopedApi, sessionId, "Who are you and what is inside README.md?", "e2e6-1", TimeSpan.FromSeconds(45));
        Assert.True(run.Status == "completed", $"E2E_06 expected completed, got '{run.Status}': {run.RawJson}");
        Assert.True(readCallIssued >= 1, "Expected default Coding Agent to invoke real read_file tool.");

        Assert.Contains(observedSystemPrompts, s => s.Contains("Liunium Coding Agent", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(observedSystemPrompts, s => s.Contains("负责澄清结构化意图简报", StringComparison.OrdinalIgnoreCase));

        var messages = LiuniumApiClient.ExtractArray(await scopedApi.ListSessionMessagesAsync(sessionId));
        Assert.Contains(messages, m =>
            m.TryGetProperty("content", out var c)
            && c.ValueKind == JsonValueKind.String
            && (c.GetString()?.Contains(marker, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    // ── E2E #7: Legacy experts-core DB & plaintext agent.json migrate cleanly to solo/coder ──

    [Fact]
    public async Task E2E_07_LegacyDatabaseAndConfigMigration_MigratesExpertsCoreToSolo_PreservingData()
    {
        var (data, ws) = MakeDirs("e2e7");
        var legacyPackPath = await WriteLegacyWishPlannerPackAsync(data);

        var codingPackPath = AgentPaths.LocateExpertsPack();
        Assert.NotNull(codingPackPath);

        Guid existingProviderId;
        Guid existingSessionId;
        string storageId;

        // Boot #1 explicitly with legacy experts-agent-pack.json and seed a provider + project + session.
        await using (var legacyHost = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws,
            ExpertsPackPath = legacyPackPath
        }))
        {
            using var api = legacyHost.CreateClient();
            var p = await api.CreateProviderAsync("Legacy OpenAI", "http://127.0.0.1:1/v1", "gpt-4o-mini", "sk-legacy-provider-key");
            existingProviderId = p.GetProperty("id").GetGuid();

            var coreModeId = await api.ResolvePublishedModeVersionIdAsync("experts-core");
            var proj = await api.CreateProjectAsync("legacy-proj", ws);
            storageId = proj.GetProperty("storage_id").GetString()!;
            var scoped = api.WithStorageScope(storageId);
            var sess = await scoped.CreateSessionAsync(proj.GetProperty("id").GetGuid(), "legacy-session", coreModeId);
            existingSessionId = sess.GetProperty("id").GetGuid();
        }

        // Write a legacy agent.json with default_mode="experts-core" AND a plaintext api_key trap.
        const string secretTrap = "sk-legacy-plaintext-trap";
        var configPath = AgentPaths.ConfigFile(data);
        await File.WriteAllTextAsync(configPath, """
        {
          "default_mode": "experts-core",
          "providers": [
            {
              "id": "legacy-openai",
              "display_name": "Legacy OpenAI",
              "driver": "openai",
              "protocol": "openai-chat",
              "base_url": "http://127.0.0.1:1/v1",
              "model": "gpt-4o-mini",
              "api_key": "sk-legacy-plaintext-trap"
            }
          ]
        }
        """);

        // Clean legacy config artifacts -> verifies default_mode migrated & secret moved to 0600 file.
        var (configMigrated, _) = LegacyMigration.CleanLegacyConfigArtifacts(data);
        Assert.True(configMigrated);
        var scrubbedJson = await File.ReadAllTextAsync(configPath);
        Assert.Contains("\"solo\"", scrubbedJson);
        Assert.DoesNotContain(secretTrap, scrubbedJson);
        Assert.DoesNotContain("experts-core", scrubbedJson);

        var credDir = Path.Combine(data, "credentials");
        Assert.True(Directory.Exists(credDir));
        var credFiles = Directory.GetFiles(credDir, "*.key");
        Assert.NotEmpty(credFiles);
        Assert.Contains(credFiles, f => File.ReadAllText(f).Trim() == secretTrap);
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(credFiles[0]);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }

        // Boot #2 with coding-agent-pack.json and run EnsureCodingAgentDefaultAsync.
        await using (var migratedHost = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws,
            ExpertsPackPath = codingPackPath
        }))
        {
            using var api = migratedHost.CreateClient();
            var mig = await LegacyMigration.EnsureCodingAgentDefaultAsync(api, codingPackPath!);
            Assert.Equal("solo", mig.ActiveModeSlug);

            var defaults = await api.GetWorkspaceDefaultsAsync();
            var modes = LiuniumApiClient.ExtractArray(await api.ListAgentModesAsync());
            var soloId = modes.First(m => m.GetProperty("slug").GetString() == "solo").GetProperty("id").GetGuid();
            var agents = LiuniumApiClient.ExtractArray(await api.ListAgentsAsync());
            var coderId = agents.First(a => a.GetProperty("slug").GetString() == "coder").GetProperty("id").GetGuid();
            Assert.Equal(soloId, defaults.GetProperty("default_agent_mode_id").GetGuid());
            Assert.Equal(coderId, defaults.GetProperty("default_agent_definition_id").GetGuid());

            // Previously created provider & session must survive intact!
            var providers = LiuniumApiClient.ExtractArray(await api.ListProvidersAsync());
            Assert.Contains(providers, x => x.GetProperty("id").GetGuid() == existingProviderId);
            var sessions = LiuniumApiClient.ExtractArray(await api.WithStorageScope(storageId).ListSessionsAsync());
            Assert.Contains(sessions, x => x.GetProperty("id").GetGuid() == existingSessionId);
        }
    }

    // ── E2E #8: 3-protocol routing, header/param passthrough, probe, circuit breaker & cross-protocol failover ──

    [Fact]
    public async Task E2E_08_MultiProtocol_Routing_HeaderPassthrough_Probe_CircuitBreaker_AndCrossProtocolFailover()
    {
        var (data, ws) = MakeDirs("e2e8");
        var injectPrimaryFailure = true;

        await using var mock = new LoopbackMultiProtocolMockServer();
        mock.Handler = (protocol, path, modelHit, headers, toolNames, allText, body) =>
        {
            var model = body.TryGetProperty("model", out var m) ? m.GetString() ?? "" : "";
            var isProbe = allText.Contains("Connectivity probe", StringComparison.OrdinalIgnoreCase);

            if (isProbe)
                return new MultiProtocolResponse(200, "ok");

            if (model == "gpt-4o-primary")
            {
                if (injectPrimaryFailure)
                    return new MultiProtocolResponse(modelHit <= 3 ? 429 : 503);
                return new MultiProtocolResponse(200,
                    "served-by-openai-primary-recovered\n"
                    + "CRITERION_EVIDENCE: The goal is satisfied and the answer reports what what actually happened. || Primary openai-chat recovered after reset.\n"
                    + "TASK_OUTCOME: completed");
            }

            if (model == "claude-sonnet-4-5")
                return new MultiProtocolResponse(200,
                    "served-by-anthropic-backup\n"
                    + "CRITERION_EVIDENCE: The goal is satisfied and the answer reports what what actually happened. || Anthropic Messages backup served the failover turn.\n"
                    + "TASK_OUTCOME: completed");

            return new MultiProtocolResponse(200,
                $"ok:{protocol}:{model}\n"
                + "CRITERION_EVIDENCE: The goal is satisfied and the answer reports what what actually happened. || Served.\n"
                + "TASK_OUTCOME: completed");
        };
        mock.Start();

        var config = new AgentConfig
        {
            ModelHealthEnabled = true,
            ModelHealthFailureThreshold = 2,
            ModelHealthCooldownSeconds = 120
        };

        await using var supervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = data,
            WorkspaceRoot = ws,
            Config = config
        });
        using var api = supervisor.CreateClient();

        // Create 3 providers across 3 distinct HTTP protocols with custom headers, timeouts, and default_variant.
        var pChat = await api.CreateProviderAsync(
            displayName: "OpenAI Chat Primary",
            baseUrl: mock.BaseUrl,
            model: "gpt-4o-primary",
            apiKey: "mock-openai-chat-key",
            driver: "openai",
            protocol: "openai-chat",
            headers: new Dictionary<string, string> { ["X-Route-Tag"] = "chat-primary", ["X-Secret-Token"] = "top-secret-hdr" },
            timeoutSeconds: 45,
            defaultVariant: "medium");
        var pChatId = pChat.GetProperty("id").GetGuid();

        var pResp = await api.CreateProviderAsync(
            displayName: "OpenAI Responses Direct",
            baseUrl: mock.BaseUrl,
            model: "o3-responses",
            apiKey: "mock-openai-resp-key",
            driver: "openai",
            protocol: "openai-responses",
            headers: new Dictionary<string, string> { ["X-Route-Tag"] = "responses-direct" },
            timeoutSeconds: 30,
            defaultVariant: "high");
        var pRespId = pResp.GetProperty("id").GetGuid();

        var pAnth = await api.CreateProviderAsync(
            displayName: "Anthropic Messages Backup",
            baseUrl: mock.BaseUrl,
            model: "claude-sonnet-4-5",
            apiKey: "mock-anthropic-key",
            driver: "anthropic",
            protocol: "anthropic-messages",
            headers: new Dictionary<string, string> { ["X-Route-Tag"] = "claude-backup" },
            timeoutSeconds: 60,
            defaultVariant: "high");
        var pAnthId = pAnth.GetProperty("id").GetGuid();

        // Verify GET /api/v1/model-providers masks sensitive header values and preserves non-secret metadata.
        var listed = await api.ListProvidersAsync();
        Assert.DoesNotContain("top-secret-hdr", listed.GetRawText());
        Assert.Contains("openai-chat", listed.GetRawText());
        Assert.Contains("openai-responses", listed.GetRawText());
        Assert.Contains("anthropic-messages", listed.GetRawText());

        // Single-point probe ALL 3 protocols and assert exact wire paths + custom header passthrough + auth scheme.
        var probeChat = await api.ProbeProviderAsync(pChatId, "gpt-4o-primary");
        var probeResp = await api.ProbeProviderAsync(pRespId, "o3-responses");
        var probeAnth = await api.ProbeProviderAsync(pAnthId, "claude-sonnet-4-5");
        Assert.True(probeChat.GetProperty("status").GetString() == "ready", $"probeChat failed: {probeChat.GetRawText()}");
        Assert.True(probeResp.GetProperty("status").GetString() == "ready", $"probeResp failed: {probeResp.GetRawText()}");
        Assert.True(probeAnth.GetProperty("status").GetString() == "ready", $"probeAnth failed: {probeAnth.GetRawText()}");

        var chatProbeReq = mock.RecordedRequests.First(r => r.Path.EndsWith("/chat/completions") && r.Model == "gpt-4o-primary");
        Assert.Equal("chat-primary", chatProbeReq.Headers["X-Route-Tag"]);
        Assert.Equal("top-secret-hdr", chatProbeReq.Headers["X-Secret-Token"]);
        Assert.StartsWith("Bearer ", chatProbeReq.Headers["Authorization"]);

        var respProbeReq = mock.RecordedRequests.First(r => r.Path.EndsWith("/responses") && r.Model == "o3-responses");
        Assert.Equal("responses-direct", respProbeReq.Headers["X-Route-Tag"]);
        Assert.StartsWith("Bearer ", respProbeReq.Headers["Authorization"]);

        var anthProbeReq = mock.RecordedRequests.First(r => r.Path.EndsWith("/messages") && r.Model == "claude-sonnet-4-5");
        Assert.Equal("claude-backup", anthProbeReq.Headers["X-Route-Tag"]);
        Assert.Equal("mock-anthropic-key", anthProbeReq.Headers["x-api-key"]);

        // Configure cross-protocol route chain: openai-chat Primary -> anthropic-messages Backup.
        await api.SetRouteCandidatesAsync("chat", [(pChatId, "gpt-4o-primary"), (pAnthId, "claude-sonnet-4-5")]);

        var soloModeId = await api.ResolvePublishedModeVersionIdAsync("solo");
        var project = await api.CreateProjectAsync("multiprotocol-e2e", ws);
        var scopedApi = api.WithStorageScope(project.GetProperty("storage_id").GetString());
        var session = await scopedApi.CreateSessionAsync(project.GetProperty("id").GetGuid(), "multiprotocol-session", soloModeId);
        var sessionId = session.GetProperty("id").GetGuid();

        // Run 1: Primary (openai-chat) fails with 429/503 -> kernel fails over across protocols to Anthropic /v1/messages!
        var primaryBeforeRun1 = mock.HitsFor("gpt-4o-primary");
        var anthBeforeRun1 = mock.HitsFor("claude-sonnet-4-5");
        var r1 = await SubmitRunAndWaitAsync(scopedApi, sessionId, "say hello across protocols", "e2e8-r1", TimeSpan.FromSeconds(45));
        Assert.Equal("completed", r1.Status);
        var primaryAfterRun1 = mock.HitsFor("gpt-4o-primary");
        var anthAfterRun1 = mock.HitsFor("claude-sonnet-4-5");
        Assert.True(primaryAfterRun1 > primaryBeforeRun1, "Expected Primary openai-chat to be attempted in Run 1.");
        Assert.True(anthAfterRun1 > anthBeforeRun1, "Expected Backup anthropic-messages to serve Run 1.");

        // Check live ModelHealthRegistry snapshot (in the project storage scope where ModelInvocations live): Primary is cooling with remaining TTL + recent failover event.
        var health = await scopedApi.GetModelHealthAsync();
        var primaryHealth = health.GetProperty("items").EnumerateArray().First(i => i.GetProperty("model").GetString() == "gpt-4o-primary");
        Assert.True(primaryHealth.GetProperty("is_cooling").GetBoolean());
        // ModelHealthRegistry resets ConsecutiveFailures to 0 when opening the cooldown window (threshold=2); an in-flight failure in the same batch may advance it to 1.
        Assert.InRange(primaryHealth.GetProperty("consecutive_failures").GetInt32(), 0, 1);
        Assert.True(primaryHealth.GetProperty("remaining_cooldown_seconds").GetInt32() > 0);
        Assert.False(string.IsNullOrWhiteSpace(primaryHealth.GetProperty("last_category").GetString()));
        Assert.NotEmpty(health.GetProperty("recent_failovers").EnumerateArray().ToArray());

        // Run 2: Primary is COOLING -> receives ZERO new HTTP requests; Anthropic serves directly!
        var r2 = await SubmitRunAndWaitAsync(scopedApi, sessionId, "second turn while cooling", "e2e8-r2", TimeSpan.FromSeconds(45));
        Assert.Equal("completed", r2.Status);
        Assert.Equal(primaryAfterRun1, mock.HitsFor("gpt-4o-primary"));
        Assert.True(mock.HitsFor("claude-sonnet-4-5") > anthAfterRun1);

        // Reset cooldown & restore Primary -> Run 3 routes back to Primary (/v1/chat/completions)!
        await api.ResetModelHealthAsync(pChatId, "gpt-4o-primary");
        var healthAfterReset = await api.GetModelHealthAsync();
        var resetEntry = healthAfterReset.GetProperty("items").EnumerateArray().FirstOrDefault(i => i.GetProperty("model").GetString() == "gpt-4o-primary");
        if (resetEntry.ValueKind == JsonValueKind.Object)
            Assert.False(resetEntry.GetProperty("is_cooling").GetBoolean());

        injectPrimaryFailure = false;
        var primaryBeforeRun3 = mock.HitsFor("gpt-4o-primary");
        var anthBeforeRun3 = mock.HitsFor("claude-sonnet-4-5");
        var r3 = await SubmitRunAndWaitAsync(scopedApi, sessionId, "third turn after reset", "e2e8-r3", TimeSpan.FromSeconds(45));
        Assert.Equal("completed", r3.Status);
        Assert.True(mock.HitsFor("gpt-4o-primary") > primaryBeforeRun3, "Expected Primary openai-chat to recover after health reset.");
        Assert.Equal(anthBeforeRun3, mock.HitsFor("claude-sonnet-4-5"));
    }

    private static async Task<(Guid RunId, string Status, string RawJson)> SubmitRunAndWaitAsync(
        LiuniumApiClient scopedApi,
        Guid sessionId,
        string prompt,
        string clientRequestId,
        TimeSpan timeout)
    {
        var resp = await scopedApi.SubmitInteractionAsync(sessionId, prompt, clientRequestId);
        var runId = resp.GetProperty("run_id").GetGuid();

        using var streamCts = new CancellationTokenSource(timeout);
        var sseTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var ev in scopedApi.StreamRunEventsAsync(runId, ct: streamCts.Token))
                {
                    if (ev.EventType is "run.completed" or "run.failed" or "run.cancelled" or "completed" or "failed")
                        break;
                }
            }
            catch (OperationCanceledException) { }
            catch (HttpRequestException) { }
            catch (IOException) { }
        });

        var (status, raw) = await WaitForRunStatusAsync(scopedApi, runId, timeout);
        await streamCts.CancelAsync();
        try { await sseTask; } catch { }
        return (runId, status, raw);
    }

    private static async Task<(string Status, string RawJson)> WaitForRunStatusAsync(
        LiuniumApiClient scopedApi,
        Guid runId,
        TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        string lastStatus = "";
        string lastRaw = "";
        while (DateTimeOffset.UtcNow < deadline)
        {
            var doc = await scopedApi.GetRunOrchestrationAsync(runId);
            lastRaw = doc.GetRawText();
            if (doc.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String)
                lastStatus = s.GetString() ?? "";
            else if (doc.TryGetProperty("run", out var r) && r.TryGetProperty("status", out var rs) && rs.ValueKind == JsonValueKind.String)
                lastStatus = rs.GetString() ?? "";

            if (lastStatus is "completed" or "failed" or "cancelled" or "awaiting_user")
                return (lastStatus, lastRaw);

            await Task.Delay(150);
        }
        return (lastStatus, lastRaw);
    }

    private static async Task<(string Status, string RawJson)> WaitForFileAndCompletionAsync(
        LiuniumApiClient scopedApi,
        Guid runId,
        string targetPath,
        TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        string lastStatus = "";
        string lastRaw = "";
        while (DateTimeOffset.UtcNow < deadline)
        {
            var doc = await scopedApi.GetRunOrchestrationAsync(runId);
            lastRaw = doc.GetRawText();
            if (doc.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String)
                lastStatus = s.GetString() ?? "";
            else if (doc.TryGetProperty("run", out var r) && r.TryGetProperty("status", out var rs) && rs.ValueKind == JsonValueKind.String)
                lastStatus = rs.GetString() ?? "";

            if (File.Exists(targetPath) && lastStatus is "completed" or "awaiting_user")
                return (lastStatus, lastRaw);

            if (lastStatus is "failed" or "cancelled")
                return (lastStatus, lastRaw);

            await Task.Delay(150);
        }
        return (lastStatus, lastRaw);
    }

    private static async Task<Guid> WaitForPendingApprovalAsync(
        LiuniumApiClient scopedApi,
        Guid runId,
        string expectedToolId,
        TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        string lastApprovals = "";
        while (DateTimeOffset.UtcNow < deadline)
        {
            var resp = await scopedApi.ListApprovalsAsync("pending", runId);
            lastApprovals = resp.GetRawText();
            var items = LiuniumApiClient.ExtractArray(resp);
            var match = items.FirstOrDefault(x =>
                x.TryGetProperty("run_id", out var r) && r.ValueKind == JsonValueKind.String && r.GetGuid() == runId
                && x.TryGetProperty("tool_id", out var t) && string.Equals(t.GetString(), expectedToolId, StringComparison.OrdinalIgnoreCase));
            if (match.ValueKind == JsonValueKind.Object)
                return match.GetProperty("id").GetGuid();

            await Task.Delay(150);
        }
        var (status, orch) = await WaitForRunStatusAsync(scopedApi, runId, TimeSpan.FromSeconds(1));
        throw new TimeoutException(
            $"Timed out waiting for pending '{expectedToolId}' approval for run {runId}. Status={status} Approvals={lastApprovals} Orch={orch}");
    }

    private static bool IsProcessGone(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static async Task<string> WriteSingleWriteAgentPackAsync(string dir)
    {
        var path = Path.Combine(dir, "restart-pack.json");
        const string json = """
        {
          "api_version": "tinadec.io/agent-pack/v1alpha1",
          "kind": "AgentPack",
          "metadata": {
            "pack_id": "liunium.agent.e2e.restart-pack",
            "owner": "liunium.agent.tests",
            "product_id": "liunium.agent.tests",
            "name": "RestartE2EPack",
            "version": "1.0.0"
          },
          "compatibility": {
            "minimum_core_version": "0.1.0",
            "required_core_capabilities": ["agent_pack_lifecycle", "versioned_agent_configuration", "frozen_agent_version_binding", "graph_mode_packs"]
          },
          "resources": {
            "prompt_pipelines": [
              {
                "resource_key": "restart-base",
                "slug": "restart-base",
                "display_name": "Restart Base",
                "graph": { "nodes": [{ "id": "t", "type": "template" }, { "id": "a", "type": "assemble" }], "edges": [{ "source": "t", "target": "a" }] }
              }
            ],
            "agents": [
              {
                "resource_key": "lead",
                "slug": "lead",
                "display_name": "Lead",
                "layer": "operation",
                "role": "lead",
                "capabilities": ["user.respond", "task.plan", "task.dispatch"],
                "model_strategy": { "kind": "route", "route_purpose": "experts-planning" },
                "tool_scope": [],
                "system_prompt": "Plan tasks for writer.",
                "enabled": true,
                "base_prompt_pipeline_ref": "prompt:restart-base"
              },
              {
                "resource_key": "writer",
                "slug": "writer",
                "display_name": "Writer",
                "layer": "execution",
                "role": "writer",
                "capabilities": ["code.write"],
                "model_strategy": { "kind": "route", "route_purpose": "experts-coding" },
                "tool_scope": ["read_file", "write_file"],
                "system_prompt": "Write requested files.",
                "enabled": true,
                "base_prompt_pipeline_ref": "prompt:restart-base"
              }
            ],
            "modes": [
              {
                "resource_key": "restart-mode",
                "slug": "restart-mode",
                "display_name": "Restart Mode",
                "orchestration_tier": "solo",
                "default_options": { "plan_first": true, "spec_enabled": false, "multi_agent": false, "bulletin_board": false, "worktree": false },
                "nodes": [
                  {
                    "node_key": "n-lead",
                    "agent_ref": "agent:lead",
                    "layer": "operation",
                    "label": "Lead",
                    "config": { "conversation": true },
                    "relationship": { "duty": "Plan and dispatch", "inputs_outputs": "goal -> result", "allowed_dispatch_targets": ["writer"], "success_criteria": ["file written"], "agent_types": [] },
                    "position": { "x": 0, "y": 0 }
                  },
                  {
                    "node_key": "n-writer",
                    "agent_ref": "agent:writer",
                    "layer": "execution",
                    "label": "Writer",
                    "config": {},
                    "relationship": { "duty": "Write files", "inputs_outputs": "task -> file", "allowed_dispatch_targets": [], "success_criteria": ["written"], "agent_types": ["writer"] },
                    "position": { "x": 240, "y": 0 }
                  }
                ],
                "edges": [
                  { "edge_key": "e-1", "source_node_key": "n-lead", "target_node_key": "n-writer", "condition": {} },
                  { "edge_key": "e-2", "source_node_key": "n-writer", "target_node_key": "n-lead", "condition": {} }
                ],
                "bindings": [{ "agent_ref": "agent:writer" }],
                "canvas_layout": {}
              }
            ]
          },
          "activation": {
            "workspace_defaults": { "agent_ref": "agent:lead", "mode_ref": "mode:restart-mode", "prompt_pipeline_ref": "prompt:restart-base" }
          }
        }
        """;
        await File.WriteAllTextAsync(path, json);
        return path;
    }

    private static async Task<string> WriteLegacyWishPlannerPackAsync(string dir)
    {
        var path = Path.Combine(dir, "legacy-experts-pack.json");
        const string json = """
        {
          "api_version": "tinadec.io/agent-pack/v1alpha1",
          "kind": "AgentPack",
          "metadata": {
            "pack_id": "liunium.agent.e2e.legacy-experts",
            "owner": "liunium.agent.tests",
            "product_id": "liunium.agent.tests",
            "name": "LegacyExpertsPack",
            "version": "1.0.0"
          },
          "compatibility": {
            "minimum_core_version": "0.1.0",
            "required_core_capabilities": ["agent_pack_lifecycle", "versioned_agent_configuration", "frozen_agent_version_binding", "graph_mode_packs"]
          },
          "resources": {
            "prompt_pipelines": [
              {
                "resource_key": "legacy-base",
                "slug": "legacy-base",
                "display_name": "Legacy Base",
                "graph": { "nodes": [{ "id": "t", "type": "template" }, { "id": "a", "type": "assemble" }], "edges": [{ "source": "t", "target": "a" }] }
              }
            ],
            "agents": [
              {
                "resource_key": "wish-planner",
                "slug": "wish-planner",
                "display_name": "Wish Planner",
                "layer": "operation",
                "role": "intent_planner",
                "capabilities": ["user.respond", "intent.clarify"],
                "model_strategy": { "kind": "route", "route_purpose": "chat" },
                "tool_scope": [],
                "system_prompt": "I am legacy wish-planner.",
                "enabled": true,
                "base_prompt_pipeline_ref": "prompt:legacy-base"
              },
              {
                "resource_key": "wish-worker",
                "slug": "wish-worker",
                "display_name": "Wish Worker",
                "layer": "execution",
                "role": "worker",
                "capabilities": ["code.read"],
                "model_strategy": { "kind": "route", "route_purpose": "chat" },
                "tool_scope": ["read_file"],
                "system_prompt": "Legacy worker.",
                "enabled": true,
                "base_prompt_pipeline_ref": "prompt:legacy-base"
              }
            ],
            "modes": [
              {
                "resource_key": "experts-core",
                "slug": "experts-core",
                "display_name": "Experts Core (Legacy)",
                "orchestration_tier": "solo_dispatch",
                "default_options": { "plan_first": false, "spec_enabled": false, "multi_agent": false, "bulletin_board": false, "worktree": false },
                "nodes": [
                  {
                    "node_key": "n-wish",
                    "agent_ref": "agent:wish-planner",
                    "layer": "operation",
                    "label": "Wish Planner",
                    "config": { "conversation": true },
                    "position": { "x": 0, "y": 0 }
                  },
                  {
                    "node_key": "n-worker",
                    "agent_ref": "agent:wish-worker",
                    "layer": "execution",
                    "label": "Wish Worker",
                    "config": {},
                    "position": { "x": 240, "y": 0 }
                  }
                ],
                "edges": [
                  { "edge_key": "e-1", "source_node_key": "n-wish", "target_node_key": "n-worker", "condition": {} },
                  { "edge_key": "e-2", "source_node_key": "n-worker", "target_node_key": "n-wish", "condition": {} }
                ],
                "canvas_layout": {}
              }
            ]
          },
          "activation": {
            "workspace_defaults": { "agent_ref": "agent:wish-planner", "mode_ref": "mode:experts-core", "prompt_pipeline_ref": "prompt:legacy-base" }
          }
        }
        """;
        await File.WriteAllTextAsync(path, json);
        return path;
    }
}
