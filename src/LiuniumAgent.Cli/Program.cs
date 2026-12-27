using System.Diagnostics;
using System.Text.Json;
using LiuniumAgent.Core;
using LiuniumAgent.Gateway;
using LiuniumAgent.ToolHost;

namespace LiuniumAgent.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        // Handle top-level help flags before parsing options so -h / --help never launches chat.
        if (args.Any(a => a is "-h" or "--help") || string.Equals(GetPositional(args, 0), "help", StringComparison.OrdinalIgnoreCase))
        {
            PrintUsage();
            return 0;
        }

        var dataRoot = GetOption(args, "--data-root") ?? AgentPaths.ResolveDataRoot();
        var config = AgentConfig.Load(dataRoot);
        var workspace = Path.GetFullPath(GetOption(args, "--workspace") ?? config.DefaultWorkspace ?? Environment.CurrentDirectory);
        var mode = GetOption(args, "--mode") ?? config.DefaultMode;
        var portOpt = int.TryParse(GetOption(args, "--port"), out var p) ? p : (int?)null;

        var command = GetPositional(args, 0)?.ToLowerInvariant() ?? "chat";

        if (command == "doctor")
        {
            return RunDoctor(dataRoot, workspace, config);
        }

        if (command == "migrate")
        {
            var (cfgMigrated, hadLegacyToml) = LegacyMigration.CleanLegacyConfigArtifacts(dataRoot);
            if (!Directory.Exists(workspace))
            {
                Console.WriteLine(JsonSerializer.Serialize(new { config_migrated = cfgMigrated, had_legacy_toml = hadLegacyToml, default_mode = AgentConfig.Load(dataRoot).DefaultMode }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            await using var migSupervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
            {
                DataRoot = dataRoot,
                WorkspaceRoot = workspace,
                Config = AgentConfig.Load(dataRoot),
                Port = portOpt
            }, cts.Token).ConfigureAwait(false);
            using var migApi = migSupervisor.CreateClient();
            var dbMig = await LegacyMigration.EnsureCodingAgentDefaultAsync(migApi, migSupervisor.ExpertsPackPath, cts.Token).ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                config_migrated = cfgMigrated,
                had_legacy_toml = hadLegacyToml,
                db_migrated = dbMig.Migrated,
                reason = dbMig.Reason,
                active_mode = dbMig.ActiveModeSlug
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        if (!Directory.Exists(workspace))
        {
            Console.Error.WriteLine(ConsoleRenderer.Red($"Workspace directory does not exist: {workspace}"));
            Console.Error.WriteLine($"Pass a real directory with --workspace <path>, or omit it to use current directory ({Environment.CurrentDirectory}).");
            return 1;
        }

        await using var supervisor = await KernelSupervisor.StartAsync(new KernelLaunchOptions
        {
            DataRoot = dataRoot,
            WorkspaceRoot = workspace,
            Config = config,
            Port = portOpt
        }, cts.Token).ConfigureAwait(false);

        using var api = supervisor.CreateClient();

        // Automatically migrate legacy wish-planner/experts-core defaults to coding-first solo/coder.
        try
        {
            var mig = await LegacyMigration.EnsureCodingAgentDefaultAsync(api, supervisor.ExpertsPackPath, cts.Token).ConfigureAwait(false);
            if (mig.Migrated && command is "chat" or "run" or "gateway" or "desktop")
            {
                Console.Error.WriteLine(ConsoleRenderer.Dim($"[migration] switched workspace default -> '{mig.ActiveModeSlug}' ({mig.Reason})"));
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ConsoleRenderer.Yellow($"[migration] warning: {ex.Message}"));
        }

        // Auto-sync Magpie local gateway configuration if connected via magpie-agent-liunium plugin.
        if (config.Magpie?.IsReadyFor(dataRoot) == true)
        {
            try
            {
                var syncedId = await MagpieSync.EnsureSyncedAsync(api, config.Magpie, dataRoot, cts.Token).ConfigureAwait(false);
                if (syncedId.HasValue && command is "chat" or "run" or "gateway" or "desktop")
                {
                    Console.Error.WriteLine(ConsoleRenderer.Dim($"[magpie] synced gateway {config.Magpie.BaseUrl} -> model '{config.Magpie.Model}' ({config.Magpie.Protocol ?? "openai-chat"})"));
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ConsoleRenderer.Yellow($"[magpie] sync warning: {ex.Message}"));
            }
        }

        switch (command)
        {
            case "chat":
            case "start":
            {
                var bunPath = ResolveBunExecutable();
                var tuiEntry = LocateTuiEntry();
                if (bunPath is not null && tuiEntry is not null)
                {
                    await using var gateway = await GatewayHost.StartAsync(new GatewayOptions
                    {
                        KernelBaseUrl = supervisor.BaseUrl,
                        HostControlToken = supervisor.HostControlToken,
                        WorkspaceRoot = workspace
                    }, cts.Token).ConfigureAwait(false);

                    return await LaunchTuiAsync(bunPath, tuiEntry, gateway.BaseUrl, supervisor.HostControlToken, workspace, mode, cts.Token).ConfigureAwait(false);
                }

                // Self-contained release bundle without Bun/TUI: fall back cleanly to loopback gateway mode.
                if (command == "start")
                {
                    await using var gateway = await GatewayHost.StartAsync(new GatewayOptions
                    {
                        KernelBaseUrl = supervisor.BaseUrl,
                        HostControlToken = supervisor.HostControlToken,
                        WorkspaceRoot = workspace
                    }, cts.Token).ConfigureAwait(false);

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kernel_url = supervisor.BaseUrl,
                        gateway_url = gateway.BaseUrl,
                        workspace,
                        mode,
                        note = "Started headless loopback gateway (install Bun for the interactive TUI)."
                    }, new JsonSerializerOptions { WriteIndented = true }));

                    try { await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    return 0;
                }

                Console.Error.WriteLine(ConsoleRenderer.Red("Cannot start OpenTUI client: missing 'bun' or 'clients/tui/src/index.tsx'."));
                Console.Error.WriteLine("Use 'liunium-agent start' or 'liunium-agent gateway' for headless mode, or run 'liunium-agent doctor'.");
                return 1;
            }
            case "desktop":
            {
                var bunPath = ResolveBunExecutable();
                var repoRoot = LocateRepoRoot();
                if (bunPath is null || repoRoot is null || !Directory.Exists(Path.Combine(repoRoot, "apps", "desktop")))
                {
                    Console.Error.WriteLine(ConsoleRenderer.Red("Cannot start Desktop client: missing 'bun' or 'apps/desktop'."));
                    return 1;
                }
                return await LaunchDesktopAsync(bunPath, repoRoot, supervisor.BaseUrl, supervisor.HostControlToken, workspace, cts.Token).ConfigureAwait(false);
            }
            case "gateway":
            {
                await using var gateway = await GatewayHost.StartAsync(new GatewayOptions
                {
                    KernelBaseUrl = supervisor.BaseUrl,
                    HostControlToken = supervisor.HostControlToken,
                    WorkspaceRoot = workspace
                }, cts.Token).ConfigureAwait(false);

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kernel_url = supervisor.BaseUrl,
                    gateway_url = gateway.BaseUrl,
                    workspace,
                    mode
                }, new JsonSerializerOptions { WriteIndented = true }));

                try { await Task.Delay(Timeout.Infinite, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                return 0;
            }
            case "status":
            {
                var health = await api.GetHealthAsync(cts.Token).ConfigureAwait(false);
                var readiness = await api.GetReadinessAsync(cts.Token).ConfigureAwait(false);
                var modelHealth = await api.GetModelHealthAsync(cts.Token).ConfigureAwait(false);
                var tools = await api.GetToolLayerReadinessAsync(cts.Token).ConfigureAwait(false);
                var sandbox = SandboxProbe.Probe();
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    base_url = supervisor.BaseUrl,
                    health,
                    readiness,
                    model_health = modelHealth,
                    tool_layer = tools,
                    sandbox
                }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "health":
            {
                var readiness = await api.GetReadinessAsync(cts.Token).ConfigureAwait(false);
                var modelHealth = await api.GetModelHealthAsync(cts.Token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new { readiness, model_health = modelHealth }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "models":
            case "providers":
            {
                var providers = await api.ListProvidersAsync(cts.Token).ConfigureAwait(false);
                var routes = await api.ListRoutesAsync(cts.Token).ConfigureAwait(false);
                var templates = await api.GetProviderTemplatesAsync(cts.Token).ConfigureAwait(false);
                var modelHealth = await api.GetModelHealthAsync(cts.Token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new { templates, providers, routes, model_health = modelHealth }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "approvals":
            {
                var approvals = await api.ListApprovalsAsync("pending", ct: cts.Token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(approvals, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "mode":
            {
                var target = GetPositional(args, 1);
                if (!string.IsNullOrWhiteSpace(target))
                {
                    _ = await api.ResolvePublishedModeVersionIdAsync(target, cts.Token).ConfigureAwait(false);
                    config.DefaultMode = target;
                    config.Save(dataRoot);
                    Console.WriteLine($"Default mode updated to '{target}'.");
                }
                else
                {
                    var modes = await api.ListAgentModesAsync(cts.Token).ConfigureAwait(false);
                    Console.WriteLine(JsonSerializer.Serialize(modes, new JsonSerializerOptions { WriteIndented = true }));
                }
                return 0;
            }
            case "run":
            {
                var prompt = GetOption(args, "--prompt") ?? GetPositional(args, 1);
                if (string.IsNullOrWhiteSpace(prompt))
                {
                    Console.Error.WriteLine("Usage: liunium-agent run --prompt \"<text>\"");
                    return 1;
                }
                var modeVersionId = await api.ResolvePublishedModeVersionIdAsync(mode, cts.Token).ConfigureAwait(false);
                var project = await api.CreateProjectAsync(new DirectoryInfo(workspace).Name, workspace, cts.Token).ConfigureAwait(false);
                var storageId = ConsoleRenderer.TryGetString(project, "storage_id");
                var scoped = storageId is not null ? api.WithStorageScope(storageId) : api;
                var session = await scoped.CreateSessionAsync(project.GetProperty("id").GetGuid(), $"run-{mode}", modeVersionId, cts.Token).ConfigureAwait(false);
                var resp = await scoped.SubmitInteractionAsync(session.GetProperty("id").GetGuid(), prompt, ct: cts.Token).ConfigureAwait(false);
                if (resp.TryGetProperty("run_id", out var rId) && rId.TryGetGuid(out var runGuid))
                {
                    await foreach (var ev in scoped.StreamRunEventsAsync(runGuid, ct: cts.Token).ConfigureAwait(false))
                    {
                        ConsoleRenderer.RenderSseEvent(ev);
                    }
                    Console.WriteLine();
                }
                else
                {
                    Console.WriteLine(resp.GetRawText());
                }
                return 0;
            }
            case "sessions":
            {
                var sessions = await api.ListSessionsAsync(cts.Token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(sessions, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            default:
                Console.Error.WriteLine($"Unknown command '{command}'. Run 'liunium-agent help'.");
                return 1;
        }
    }

    private static async Task<int> LaunchTuiAsync(
        string bunPath,
        string tuiEntry,
        string gatewayUrl,
        string hostToken,
        string workspace,
        string mode,
        CancellationToken ct)
    {
        var tuiDir = Path.GetDirectoryName(Path.GetDirectoryName(tuiEntry))!;
        var psi = new ProcessStartInfo(bunPath)
        {
            WorkingDirectory = tuiDir,
            UseShellExecute = false,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add(tuiEntry);

        // Pass credentials strictly via environment variables (never CLI arguments).
        psi.Environment["LIUNIUM_GATEWAY_URL"] = gatewayUrl;
        psi.Environment["LIUNIUM_GATEWAY_TOKEN"] = hostToken;
        psi.Environment["LIUNIUM_WORKSPACE"] = workspace;
        psi.Environment["LIUNIUM_MODE"] = mode;

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch OpenTUI client process.");
        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return 0;
        }
    }

    private static async Task<int> LaunchDesktopAsync(
        string bunPath,
        string repoRoot,
        string kernelUrl,
        string hostToken,
        string workspace,
        CancellationToken ct)
    {
        const string gatewayPort = "48730";
        var gatewayUrl = $"http://127.0.0.1:{gatewayPort}";
        // Electron verifies both Core and Gateway by requesting /api/v1/host-challenge and checking
        // an HMAC proof keyed by the shared startup credential, and it only accepts endpoints on
        // declared managed ports. The dev kernel listens on an allocated loopback port, so the
        // desktop process must be told the real Core URL and both ports together.
        var managedPorts = new List<string> { gatewayPort };
        if (Uri.TryCreate(kernelUrl, UriKind.Absolute, out var kernelUri) && kernelUri.Port > 0)
        {
            var corePort = kernelUri.Port.ToString();
            if (!managedPorts.Contains(corePort))
                managedPorts.Add(corePort);
        }
        var managedPortsValue = string.Join(",", managedPorts);

        var gwDir = Path.Combine(repoRoot, "TinadecGateway");
        var desktopDir = Path.Combine(repoRoot, "apps", "desktop");
        var gwPsi = new ProcessStartInfo(bunPath)
        {
            WorkingDirectory = gwDir,
            UseShellExecute = false
        };
        gwPsi.ArgumentList.Add("run");
        gwPsi.ArgumentList.Add("src/index.ts");
        gwPsi.Environment["TINADEC_CORE_URL"] = kernelUrl;
        gwPsi.Environment["TINADEC_GATEWAY_PORT"] = gatewayPort;
        gwPsi.Environment["TINADEC_GATEWAY_MODE"] = "local";
        gwPsi.Environment["TINADEC_HOST_CONTROL_TOKEN"] = hostToken;

        using var gwProc = Process.Start(gwPsi) ?? throw new InvalidOperationException("Failed to start TinadecGateway.");
        try
        {
            // Give the Gateway a bounded chance to answer its public health probe so Electron's
            // first host verification does not race Bun's module loading. Falling through after
            // the deadline still lets the desktop retry loop handle a slow cold start.
            using (var probeHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(1) })
            {
                var gwDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
                while (DateTimeOffset.UtcNow < gwDeadline)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var resp = await probeHttp.GetAsync($"{gatewayUrl}/api/v1/health", ct).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode) break;
                    }
                    catch (HttpRequestException) { }
                    catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
                    if (gwProc.HasExited)
                        throw new InvalidOperationException($"TinadecGateway exited before becoming ready (code {gwProc.ExitCode}).");
                    await Task.Delay(150, ct).ConfigureAwait(false);
                }
            }

            var deskPsi = new ProcessStartInfo(bunPath)
            {
                WorkingDirectory = desktopDir,
                UseShellExecute = false
            };
            deskPsi.ArgumentList.Add("run");
            deskPsi.ArgumentList.Add("dev");
            deskPsi.Environment["TINADEC_GATEWAY_URL"] = gatewayUrl;
            // Electron needs the same credential the Gateway and Core were started with to verify
            // their HMAC identity. Without it the desktop generates a fresh token of its own and
            // every proof is rejected. It also needs the allocated Core URL and managed port set.
            deskPsi.Environment["TINADEC_HOST_CONTROL_TOKEN"] = hostToken;
            deskPsi.Environment["TINADEC_CORE_URL"] = kernelUrl;
            deskPsi.Environment["TINADEC_MANAGED_API_PORTS"] = managedPortsValue;
            deskPsi.Environment["LIUNIUM_WORKSPACE"] = workspace;
            using var deskProc = Process.Start(deskPsi) ?? throw new InvalidOperationException("Failed to start Electron desktop.");
            await deskProc.WaitForExitAsync(ct).ConfigureAwait(false);
            return deskProc.ExitCode;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        finally
        {
            try { if (!gwProc.HasExited) gwProc.Kill(entireProcessTree: true); } catch { }
        }
    }

    private static int RunDoctor(string dataRoot, string workspace, AgentConfig config)
    {
        var kernelDll = AgentPaths.LocateKernelDll(config.KernelDllPath);
        var packPath = AgentPaths.LocateDefaultAgentPack(config.ExpertsPackPath);
        var toolHost = AgentPaths.LocateToolHostExecutable(config.ToolHostPath);
        var bunPath = ResolveBunExecutable();
        var tuiEntry = LocateTuiEntry();
        var sandbox = SandboxProbe.Probe();

        Console.WriteLine("LiuniumAgent Doctor:");
        Console.WriteLine($"  data_root:    {dataRoot}");
        Console.WriteLine($"  workspace:    {workspace}");
        Console.WriteLine($"  default_mode: {config.DefaultMode}");
        Console.WriteLine($"  kernel_dll:   {kernelDll ?? "MISSING"}");
        Console.WriteLine($"  agent_pack:   {packPath ?? "MISSING"}");
        Console.WriteLine($"  tool_host:    {toolHost ?? "MISSING"}");
        Console.WriteLine($"  bun_runtime:  {bunPath ?? "OPTIONAL (not installed; needed only for TUI)"}");
        Console.WriteLine($"  tui_client:   {tuiEntry ?? "OPTIONAL (not bundled in CLI release)"}");
        Console.WriteLine($"  sandbox:      {sandbox.Backend} (available={sandbox.Available}) - {sandbox.Details}");

        return (kernelDll is not null && packPath is not null && toolHost is not null) ? 0 : 1;
    }

    private static string? ResolveBunExecutable()
    {
        var envBun = Environment.GetEnvironmentVariable("BUN_BIN");
        if (!string.IsNullOrWhiteSpace(envBun) && File.Exists(envBun))
            return envBun;

        var isWindows = OperatingSystem.IsWindows();
        var exeName = isWindows ? "bun.exe" : "bun";

        foreach (var candidate in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".bun", "bin", exeName),
            "/usr/local/bun/bin/bun",
            "/opt/homebrew/bin/bun",
            "/usr/local/bin/bun",
            "/usr/bin/bun"
        })
        {
            if (File.Exists(candidate)) return candidate;
        }

        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawDir in pathDirs)
        {
            var dir = rawDir.Trim().Trim('"');
            if (dir.Length == 0) continue;

            var direct = Path.Combine(dir, exeName);
            if (File.Exists(direct)) return direct;

            if (isWindows)
            {
                var npmBun = Path.Combine(dir, "node_modules", "bun", "bin", "bun.exe");
                if (File.Exists(npmBun)) return npmBun;
            }
        }

        if (isWindows)
        {
            var appDataNpmBun = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "npm", "node_modules", "bun", "bin", "bun.exe");
            if (File.Exists(appDataNpmBun)) return appDataNpmBun;
        }

        return null;
    }

    private static string? LocateRepoRoot()
    {
        var envRepo = Environment.GetEnvironmentVariable("LIUNIUM_AGENT_REPO");
        if (!string.IsNullOrWhiteSpace(envRepo))
        {
            try
            {
                var repo = Path.GetFullPath(envRepo.Trim().Trim('"'));
                if (LooksLikeRepoRoot(repo)) return repo;
            }
            catch
            {
            }
        }

        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (LooksLikeRepoRoot(dir.FullName))
                    return dir.FullName;
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            foreach (var candidate in new[]
            {
                Path.Combine(userProfile, "Documents", "LiuniumAgent"),
                Path.Combine(userProfile, "source", "repos", "LiuniumAgent"),
                Path.Combine(userProfile, "LiuniumAgent")
            })
            {
                if (LooksLikeRepoRoot(candidate)) return candidate;
            }
        }

        return null;
    }

    private static bool LooksLikeRepoRoot(string path) =>
        Directory.Exists(path)
        && (File.Exists(Path.Combine(path, "LiuniumAgent.slnx"))
            || File.Exists(Path.Combine(path, "clients", "tui", "src", "index.tsx"))
            || Directory.Exists(Path.Combine(path, "apps", "desktop")));

    private static string? LocateTuiEntry()
    {
        var envTui = Environment.GetEnvironmentVariable("LIUNIUM_TUI_ENTRY");
        if (!string.IsNullOrWhiteSpace(envTui) && File.Exists(envTui))
            return Path.GetFullPath(envTui);

        var root = LocateRepoRoot();
        if (root is not null)
        {
            var p = Path.Combine(root, "clients", "tui", "src", "index.tsx");
            if (File.Exists(p)) return Path.GetFullPath(p);
        }
        return null;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static string? GetPositional(string[] args, int index)
    {
        var seen = 0;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith('-'))
            {
                // Only skip the next token for known value-taking options.
                if (arg is "--data-root" or "--workspace" or "--mode" or "--port" or "--prompt")
                    i++;
                continue;
            }
            if (seen == index) return arg;
            seen++;
        }
        return null;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            LiuniumAgent — Coding Agent Workbench (Desktop + OpenCode-grade TUI)

            Usage:
              liunium-agent [command] [options]

            Commands:
              start           One-click start (TUI if Bun is available, else loopback gateway)
              chat            Launch kernel + loopback gateway + OpenCode-grade TUI (default)
              desktop         Launch kernel + TinadecGateway + Electron desktop app
              gateway         Launch kernel + loopback gateway (headless JSON output)
              run --prompt X  Run a single headless interaction and stream SSE events
              status          Show health, readiness, model health, tool-layer & sandbox status
              health          Show readiness receipt and ModelHealthRegistry circuit-breaker state
              models          List provider templates, providers, routes & cooling health
              providers       Alias of models
              approvals       List pending approval requests
              mode [slug]     List modes or set default mode (solo|team|plan|review)
              sessions        List persisted sessions
              migrate         Migrate legacy wish-planner/experts-core defaults to solo/coder
              doctor          Verify kernel DLL, coding pack, tool host, bun, TUI & sandbox
              help (-h)       Show this help message

            Options:
              --workspace <dir>   Workspace root directory (default: current directory)
              --data-root <dir>   Persistent data root (default: ~/.config/liunium-agent)
              --mode <slug>       Mode slug override (solo|team|plan|review)
              --port <n>          Preferred loopback kernel port

            Environment:
              BUN_BIN                  Override path to the bun executable
              LIUNIUM_AGENT_REPO       Override path to the LiuniumAgent source checkout
              LIUNIUM_TUI_ENTRY        Override path to clients/tui/src/index.tsx
            """);
    }
}
