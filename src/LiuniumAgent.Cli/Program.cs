using System.Text.Json;
using LiuniumAgent.Core;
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

        var dataRoot = GetOption(args, "--data-root") ?? AgentPaths.ResolveDataRoot();
        var config = AgentConfig.Load(dataRoot);
        var workspace = Path.GetFullPath(GetOption(args, "--workspace") ?? config.DefaultWorkspace ?? Environment.CurrentDirectory);
        var mode = GetOption(args, "--mode") ?? config.DefaultMode;
        var portOpt = int.TryParse(GetOption(args, "--port"), out var p) ? p : (int?)null;

        var command = GetPositional(args, 0)?.ToLowerInvariant() ?? "chat";

        if (command is "help" or "-h" or "--help")
        {
            PrintUsage();
            return 0;
        }

        if (command == "doctor")
        {
            return RunDoctor(dataRoot, workspace, config);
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

        // Auto-sync Magpie local gateway configuration if connected via magpie-agent-liunium plugin.
        if (config.Magpie?.IsReadyFor(dataRoot) == true)
        {
            try
            {
                var syncedId = await MagpieSync.EnsureSyncedAsync(api, config.Magpie, dataRoot, cts.Token).ConfigureAwait(false);
                if (syncedId.HasValue && command is "chat" or "run")
                {
                    Console.WriteLine(ConsoleRenderer.Dim($"[magpie] synced gateway {config.Magpie.BaseUrl} -> model '{config.Magpie.Model}' (10 experts-* routes)"));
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
            {
                var shell = new InteractiveShell(api, config, dataRoot, workspace, mode);
                await shell.RunAsync(cts.Token).ConfigureAwait(false);
                return 0;
            }
            case "status":
            {
                var health = await api.GetHealthAsync(cts.Token).ConfigureAwait(false);
                var tools = await api.GetToolLayerReadinessAsync(cts.Token).ConfigureAwait(false);
                var sandbox = SandboxProbe.Probe();
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    base_url = supervisor.BaseUrl,
                    health,
                    tool_layer = tools,
                    sandbox
                }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "models":
            {
                var providers = await api.ListProvidersAsync(cts.Token).ConfigureAwait(false);
                var routes = await api.ListRoutesAsync(cts.Token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new { providers, routes }, new JsonSerializerOptions { WriteIndented = true }));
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

    private static int RunDoctor(string dataRoot, string workspace, AgentConfig config)
    {
        var kernelDll = AgentPaths.LocateKernelDll(config.KernelDllPath);
        var packPath = AgentPaths.LocateExpertsPack(config.ExpertsPackPath);
        var toolHost = AgentPaths.LocateToolHostExecutable(config.ToolHostPath);
        var sandbox = SandboxProbe.Probe();

        Console.WriteLine("LiuniumAgent Doctor:");
        Console.WriteLine($"  data_root:    {dataRoot}");
        Console.WriteLine($"  workspace:    {workspace}");
        Console.WriteLine($"  kernel_dll:   {kernelDll ?? "MISSING"}");
        Console.WriteLine($"  experts_pack: {packPath ?? "MISSING"}");
        Console.WriteLine($"  tool_host:    {toolHost ?? "MISSING"}");
        Console.WriteLine($"  sandbox:      {sandbox.Backend} ({sandbox.Status}) - {sandbox.Details}");

        return kernelDll is not null && packPath is not null && toolHost is not null ? 0 : 1;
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
        var count = 0;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith('-')) { i++; continue; }
            if (count == index) return args[i];
            count++;
        }
        return null;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
        LiuniumAgent v0.1.0 — Runnable Agent built on frozen Liunium v0.1.0

        Usage:
          liunium-agent [command] [options]

        Commands:
          chat                 Start interactive CLI/TUI session (default)
          run --prompt "..."   One-shot non-interactive execution
          status               Print kernel health, tool-layer readiness & sandbox probe
          doctor               Verify kernel DLL, experts pack, tool host & sandbox
          models               List configured model providers and routes
          mode [slug]          List modes or set default (experts-core | experts-full)
          approvals            List pending approvals persisted in SQLite
          sessions             List sessions

        Options:
          --workspace <path>   Workspace root directory (default: cwd)
          --data-root <path>   Persistent data directory (default: ~/.config/liunium-agent)
          --mode <slug>        Agent mode (experts-core | experts-full)
          --port <number>      Preferred loopback port (default: auto)
        """);
    }
}
