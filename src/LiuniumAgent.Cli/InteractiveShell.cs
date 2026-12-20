using System.Text.Json;
using LiuniumAgent.Core;
using LiuniumAgent.ToolHost;

namespace LiuniumAgent.Cli;

/// <summary>
/// Interactive CLI/TUI session strictly speaking HTTP/SSE to Liunium.Api.
/// Supports streaming runs, Last-Event-ID resumption, expert visibility,
/// TinaChat wish-planning -> clarification -> handoff, and inline approval cards.
/// </summary>
public sealed class InteractiveShell
{
    private readonly LiuniumApiClient _api;
    private readonly AgentConfig _config;
    private readonly string _dataRoot;
    private string _workspace;
    private string _activeMode;
    private Guid? _projectId;
    private string? _storageId;
    private Guid? _sessionId;
    private Guid? _activeRunId;
    private long _lastEventSeq;

    private LiuniumApiClient ScopedApi => _storageId is not null ? _api.WithStorageScope(_storageId) : _api;

    public InteractiveShell(LiuniumApiClient api, AgentConfig config, string dataRoot, string workspace, string mode)
    {
        _api = api;
        _config = config;
        _dataRoot = dataRoot;
        _workspace = workspace;
        _activeMode = mode;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var toolCount = 0;
        try
        {
            var readiness = await _api.GetToolLayerReadinessAsync(ct).ConfigureAwait(false);
            if (readiness.TryGetProperty("tool_count", out var tc) && tc.ValueKind == JsonValueKind.Number)
                toolCount = tc.GetInt32();
        }
        catch { }

        var sandbox = SandboxProbe.Probe();
        ConsoleRenderer.PrintBanner(_activeMode, _workspace, _api.BaseUrl, toolCount, $"{sandbox.Backend} ({sandbox.Status})");

        // Check if there are pending approvals carried over from a previous run/restart.
        await ShowPendingApprovalsHintAsync(ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            Console.Write($"{ConsoleRenderer.Bold(ConsoleRenderer.Cyan($"[{_activeMode}]"))} > ");
            var line = Console.ReadLine();
            if (line is null) break;
            var input = line.Trim();
            if (input.Length == 0) continue;

            try
            {
                if (input.StartsWith('/'))
                {
                    var keepGoing = await HandleCommandAsync(input, ct).ConfigureAwait(false);
                    if (!keepGoing) break;
                }
                else
                {
                    await SendPromptAndStreamAsync(input, ct).ConfigureAwait(false);
                }
            }
            catch (LiuniumApiException ex)
            {
                Console.WriteLine(ConsoleRenderer.Red($"API Error ({ex.StatusCode}): {ex.ErrorCode ?? ex.Message}"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine(ConsoleRenderer.Red($"Error: {ex.Message}"));
            }
        }
    }

    private async Task<bool> HandleCommandAsync(string raw, CancellationToken ct)
    {
        var parts = raw.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var cmd = parts[0].ToLowerInvariant();
        var arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;

        switch (cmd)
        {
            case "/quit":
            case "/exit":
            case "/q":
                return false;

            case "/help":
                ConsoleRenderer.PrintHelp();
                return true;

            case "/status":
                await PrintStatusAsync(ct).ConfigureAwait(false);
                return true;

            case "/mode":
                if (string.IsNullOrWhiteSpace(arg))
                {
                    Console.WriteLine($"Active mode: {ConsoleRenderer.Green(_activeMode)}");
                    var modes = await _api.ListAgentModesAsync(ct).ConfigureAwait(false);
                    foreach (var m in LiuniumApiClient.ExtractArray(modes))
                    {
                        var slug = ConsoleRenderer.TryGetString(m, "slug") ?? "?";
                        var name = ConsoleRenderer.TryGetString(m, "display_name") ?? "";
                        Console.WriteLine($"  - {slug}  {ConsoleRenderer.Dim(name)}");
                    }
                }
                else
                {
                    _ = await _api.ResolvePublishedModeVersionIdAsync(arg, ct).ConfigureAwait(false);
                    _activeMode = arg;
                    _sessionId = null; // Force fresh session bound to the new mode version.
                    _config.DefaultMode = arg;
                    _config.Save(_dataRoot);
                    Console.WriteLine(ConsoleRenderer.Green($"Switched mode to '{_activeMode}'. Next prompt will start a session bound to it."));
                }
                return true;

            case "/workspace":
                if (string.IsNullOrWhiteSpace(arg))
                {
                    Console.WriteLine($"Current workspace: {_workspace}");
                }
                else
                {
                    var full = Path.GetFullPath(arg);
                    if (!Directory.Exists(full))
                    {
                        Console.WriteLine(ConsoleRenderer.Red($"Directory not found: {full}"));
                        return true;
                    }
                    _workspace = full;
                    _projectId = null;
                    _storageId = null;
                    _sessionId = null;
                    _config.DefaultWorkspace = full;
                    _config.Save(_dataRoot);
                    Console.WriteLine(ConsoleRenderer.Green($"Switched workspace to '{_workspace}'."));
                }
                return true;

            case "/sessions":
                var sessions = await _api.ListSessionsAsync(ct).ConfigureAwait(false);
                foreach (var s in LiuniumApiClient.ExtractArray(sessions).Take(20))
                {
                    var id = ConsoleRenderer.TryGetString(s, "id") ?? "?";
                    var title = ConsoleRenderer.TryGetString(s, "title") ?? "(untitled)";
                    Console.WriteLine($"  {ConsoleRenderer.Cyan(id)}  {title}");
                }
                return true;

            case "/models":
                await PrintModelsAsync(ct).ConfigureAwait(false);
                return true;

            case "/provider-add":
                await InteractiveAddProviderAsync(ct).ConfigureAwait(false);
                return true;

            case "/approvals":
                await ResolveApprovalsInteractiveAsync(ct).ConfigureAwait(false);
                return true;

            case "/cancel":
                if (_activeRunId.HasValue)
                {
                    await ScopedApi.CancelRunAsync(_activeRunId.Value, ct).ConfigureAwait(false);
                    Console.WriteLine(ConsoleRenderer.Yellow($"Cancelled run {_activeRunId.Value}."));
                }
                else
                {
                    Console.WriteLine(ConsoleRenderer.Dim("No active run to cancel."));
                }
                return true;

            case "/wish":
                if (string.IsNullOrWhiteSpace(arg))
                    Console.WriteLine("Usage: /wish <describe your goal>");
                else
                    await RunWishFlowAsync(arg, ct).ConfigureAwait(false);
                return true;

            default:
                Console.WriteLine(ConsoleRenderer.Yellow($"Unknown command '{cmd}'. Type /help for available commands."));
                return true;
        }
    }

    private async Task EnsureSessionAsync(CancellationToken ct)
    {
        if (_sessionId.HasValue) return;

        var modeVersionId = await _api.ResolvePublishedModeVersionIdAsync(_activeMode, ct).ConfigureAwait(false);
        if (!_projectId.HasValue)
        {
            var projectName = new DirectoryInfo(_workspace).Name;
            if (string.IsNullOrWhiteSpace(projectName)) projectName = "workspace";
            var project = await _api.CreateProjectAsync(projectName, _workspace, ct).ConfigureAwait(false);
            _projectId = project.GetProperty("id").GetGuid();
            _storageId = ConsoleRenderer.TryGetString(project, "storage_id");
        }

        var session = await ScopedApi.CreateSessionAsync(_projectId.Value, $"{_activeMode} session", modeVersionId, ct).ConfigureAwait(false);
        _sessionId = session.GetProperty("id").GetGuid();
    }

    private async Task SendPromptAndStreamAsync(string prompt, CancellationToken ct)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);
        var scoped = ScopedApi;
        var resp = await scoped.SubmitInteractionAsync(_sessionId!.Value, prompt, ct: ct).ConfigureAwait(false);

        if (resp.TryGetProperty("run_id", out var rId) && rId.ValueKind == JsonValueKind.String && rId.TryGetGuid(out var runGuid))
        {
            _activeRunId = runGuid;
            _lastEventSeq = 0;
            Console.WriteLine(ConsoleRenderer.Dim($"[run {runGuid}] streaming..."));

            await foreach (var ev in scoped.StreamRunEventsAsync(runGuid, _lastEventSeq > 0 ? _lastEventSeq : null, ct).ConfigureAwait(false))
            {
                if (long.TryParse(ev.Id, out var seq)) _lastEventSeq = seq;
                ConsoleRenderer.RenderSseEvent(ev);
                if (ev.EventType.Contains("approval", StringComparison.OrdinalIgnoreCase))
                {
                    await ResolveApprovalsInteractiveAsync(ct, runGuid).ConfigureAwait(false);
                }
            }
            Console.WriteLine();
        }
        else
        {
            Console.WriteLine(resp.GetRawText());
        }
    }

    private async Task RunWishFlowAsync(string goal, CancellationToken ct)
    {
        Console.WriteLine(ConsoleRenderer.Cyan($"[TinaChat Wish Planner] Creating planning conversation for: {goal}"));
        var human = await _api.RegisterTinaChatParticipantAsync(new
        {
            handle = $"owner-{Guid.NewGuid():N}"[..14],
            display_name = "Owner",
            kind = "human"
        }, ct).ConfigureAwait(false);
        var humanId = human.GetProperty("id").GetGuid();

        var planner = await _api.RegisterTinaChatParticipantAsync(new
        {
            handle = $"wish-planner-{Guid.NewGuid():N}"[..18],
            display_name = "Wish Planner",
            kind = "agent",
            job_title = "Wish Planner",
            receive_human_messages = true,
            can_interpret_intent = true,
            discoverable = true
        }, ct).ConfigureAwait(false);
        var plannerId = planner.GetProperty("id").GetGuid();

        var conv = await _api.CreateTinaChatConversationAsync(new
        {
            actor_id = humanId,
            title = ConsoleRenderer.Truncate(goal, 60),
            participant_ids = new[] { plannerId }
        }, ct).ConfigureAwait(false);
        var convId = conv.GetProperty("id").GetGuid();

        Console.WriteLine(ConsoleRenderer.Green($"Created TinaChat conversation: {convId}"));
        Console.WriteLine(ConsoleRenderer.Dim("When a brief has unresolved blocking_questions, Liunium blocks handoff with HTTP 409 intent_requires_clarification."));
        Console.WriteLine(ConsoleRenderer.Dim($"Once accepted with zero blocking_questions, it hands off directly to '{_activeMode}'."));
    }

    private async Task PrintStatusAsync(CancellationToken ct)
    {
        var health = await _api.GetHealthAsync(ct).ConfigureAwait(false);
        Console.WriteLine($"{ConsoleRenderer.Bold("Health:")} {health.GetRawText()}");

        var toolReadiness = await _api.GetToolLayerReadinessAsync(ct).ConfigureAwait(false);
        var status = ConsoleRenderer.TryGetString(toolReadiness, "status") ?? "unknown";
        var count = toolReadiness.TryGetProperty("tool_count", out var tc) ? tc.GetInt32() : 0;
        Console.WriteLine($"{ConsoleRenderer.Bold("Tools:")}  {status} ({count} tools registered)");

        var sandbox = SandboxProbe.Probe();
        Console.WriteLine($"{ConsoleRenderer.Bold("Sandbox:")} {sandbox.Backend} ({sandbox.Status}) — {sandbox.Details}");
    }

    private async Task PrintModelsAsync(CancellationToken ct)
    {
        Console.WriteLine(ConsoleRenderer.Bold("Providers:"));
        var providers = await _api.ListProvidersAsync(ct).ConfigureAwait(false);
        var pList = LiuniumApiClient.ExtractArray(providers);
        if (pList.Count == 0)
            Console.WriteLine(ConsoleRenderer.Dim("  (none configured — use /provider-add)"));
        foreach (var p in pList)
        {
            var id = ConsoleRenderer.TryGetString(p, "id") ?? "?";
            var name = ConsoleRenderer.TryGetString(p, "display_name") ?? "";
            var model = ConsoleRenderer.TryGetString(p, "model") ?? "";
            var baseUrl = ConsoleRenderer.TryGetString(p, "base_url") ?? "";
            Console.WriteLine($"  {ConsoleRenderer.Cyan(id)}  {name}  model={model}  url={baseUrl}");
        }

        Console.WriteLine(ConsoleRenderer.Bold("Routes:"));
        var routes = await _api.ListRoutesAsync(ct).ConfigureAwait(false);
        foreach (var r in LiuniumApiClient.ExtractArray(routes))
        {
            var purpose = ConsoleRenderer.TryGetString(r, "purpose") ?? "?";
            var cands = r.TryGetProperty("candidates", out var c) && c.ValueKind == JsonValueKind.Array ? c.GetArrayLength() : 0;
            Console.WriteLine($"  - {purpose} ({cands} candidate(s))");
        }
    }

    private async Task InteractiveAddProviderAsync(CancellationToken ct)
    {
        Console.Write("Display name: ");
        var name = Console.ReadLine()?.Trim();
        Console.Write("Base URL (e.g. https://api.openai.com/v1): ");
        var baseUrl = Console.ReadLine()?.Trim();
        Console.Write("Model name: ");
        var model = Console.ReadLine()?.Trim();
        Console.Write("API Key (env var name or literal, never echoed to logs): ");
        var key = ReadSecret();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(key))
        {
            Console.WriteLine(ConsoleRenderer.Yellow("Aborted: all fields are required."));
            return;
        }

        var created = await _api.CreateProviderAsync(name, baseUrl, model, key, ct: ct).ConfigureAwait(false);
        var pid = created.GetProperty("id").GetGuid();
        Console.WriteLine(ConsoleRenderer.Green($"Provider registered: {pid}"));

        Console.Write("Bind this provider to all 10 experts-* route purposes? [Y/n]: ");
        var bind = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(bind) || bind.StartsWith('y') || bind.StartsWith('Y'))
        {
            foreach (var purpose in DefaultExpertPurposes)
            {
                await _api.SetRouteCandidatesAsync(purpose, [(pid, model)], ct).ConfigureAwait(false);
            }
            Console.WriteLine(ConsoleRenderer.Green("Bound to all 10 experts-* route purposes."));
        }
    }

    private async Task ShowPendingApprovalsHintAsync(CancellationToken ct)
    {
        try
        {
            var resp = await _api.ListApprovalsAsync("pending", ct: ct).ConfigureAwait(false);
            var list = LiuniumApiClient.ExtractArray(resp);
            if (list.Count > 0)
            {
                Console.WriteLine(ConsoleRenderer.Yellow($"⚠ Found {list.Count} pending approval(s) persisted from a previous run. Type /approvals to review."));
            }
        }
        catch { }
    }

    private async Task ResolveApprovalsInteractiveAsync(CancellationToken ct, Guid? runFilter = null)
    {
        var resp = await _api.ListApprovalsAsync("pending", runFilter, ct).ConfigureAwait(false);
        var list = LiuniumApiClient.ExtractArray(resp);
        if (list.Count == 0)
        {
            Console.WriteLine(ConsoleRenderer.Dim("No pending approvals."));
            return;
        }

        foreach (var item in list)
        {
            ConsoleRenderer.PrintApprovalCard(item);
            if (!item.TryGetProperty("id", out var idEl) || !idEl.TryGetGuid(out var approvalId)) continue;

            Console.Write("Decision [a=approve / d=deny / s=skip]: ");
            var choice = Console.ReadLine()?.Trim().ToLowerInvariant();
            if (choice is "a" or "approve" or "y" or "yes")
            {
                await _api.DecideApprovalAsync(approvalId, "approved", "Approved via LiuniumAgent CLI", ct).ConfigureAwait(false);
                Console.WriteLine(ConsoleRenderer.Green($"Approved {approvalId}."));
            }
            else if (choice is "d" or "deny" or "n" or "no")
            {
                Console.Write("Reason (optional): ");
                var reason = Console.ReadLine()?.Trim();
                await _api.DecideApprovalAsync(approvalId, "denied", string.IsNullOrWhiteSpace(reason) ? "Denied via LiuniumAgent CLI" : reason, ct).ConfigureAwait(false);
                Console.WriteLine(ConsoleRenderer.Red($"Denied {approvalId}."));
            }
            else
            {
                Console.WriteLine(ConsoleRenderer.Dim("Skipped."));
            }
        }
    }

    private static string ReadSecret()
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine()?.Trim() ?? string.Empty;

        var buf = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); break; }
            if (key.Key == ConsoleKey.Backspace && buf.Length > 0) { buf.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) buf.Append(key.KeyChar);
        }
        return buf.ToString();
    }

    public static readonly string[] DefaultExpertPurposes =
    [
        "experts-planning",
        "experts-orchestration",
        "experts-fast-read",
        "experts-reasoning",
        "experts-vision",
        "experts-coding",
        "experts-reasoning-code",
        "experts-tools",
        "experts-review",
        "experts-docs"
    ];
}
