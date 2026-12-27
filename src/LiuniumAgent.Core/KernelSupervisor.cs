using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LiuniumAgent.Core;

public sealed class KernelLaunchOptions
{
    public required string DataRoot { get; init; }
    public required string WorkspaceRoot { get; init; }
    public AgentConfig? Config { get; init; }
    public string? KernelDllPath { get; init; }
    public string? ExpertsPackPath { get; init; }
    public string? ToolHostPath { get; init; }
    public string? McpConfigPath { get; init; }
    public int? Port { get; init; }
    public bool EnableStorageScopes { get; init; } = true;
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(90);
    public IDictionary<string, string>? ExtraEnv { get; init; }
}

/// <summary>
/// Supervises a local frozen Liunium.Api process + its managed LiuniumAgent.ToolHost child.
/// Handles free port allocation, host-control token provisioning, readiness polling,
/// and deterministic process-tree cleanup on exit/SIGINT/SIGTERM.
/// </summary>
public sealed class KernelSupervisor : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StreamWriter? _logWriter;
    private readonly object _logLock = new();
    private bool _disposed;

    public string BaseUrl { get; }
    public string HostControlToken { get; }
    public string DataRoot { get; }
    public string WorkspaceRoot { get; }
    public string KernelDllPath { get; }
    public string ToolHostPath { get; }
    public string ExpertsPackPath { get; }
    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;

    private KernelSupervisor(
        Process process,
        StreamWriter? logWriter,
        string baseUrl,
        string hostControlToken,
        string dataRoot,
        string workspaceRoot,
        string kernelDllPath,
        string toolHostPath,
        string expertsPackPath)
    {
        _process = process;
        _logWriter = logWriter;
        BaseUrl = baseUrl;
        HostControlToken = hostControlToken;
        DataRoot = dataRoot;
        WorkspaceRoot = workspaceRoot;
        KernelDllPath = kernelDllPath;
        ToolHostPath = toolHostPath;
        ExpertsPackPath = expertsPackPath;
    }

    public static async Task<KernelSupervisor> StartAsync(KernelLaunchOptions options, CancellationToken ct = default)
    {
        var config = options.Config ?? AgentConfig.Load(options.DataRoot);
        Directory.CreateDirectory(options.DataRoot);
        Directory.CreateDirectory(options.WorkspaceRoot);
        var logsDir = AgentPaths.LogsDirectory(options.DataRoot);
        Directory.CreateDirectory(logsDir);

        var kernelDll = AgentPaths.LocateKernelDll(options.KernelDllPath ?? config.KernelDllPath)
            ?? throw new FileNotFoundException(
                "Could not locate Liunium.Api.dll. Build Liunium or set LIUNIUM_KERNEL_DLL.");

        var expertsPack = AgentPaths.LocateExpertsPack(options.ExpertsPackPath ?? config.ExpertsPackPath)
            ?? throw new FileNotFoundException(
                "Could not locate experts-agent-pack.json. Set LIUNIUM_EXPERTS_PACK.");

        var toolHost = AgentPaths.LocateToolHostExecutable(options.ToolHostPath ?? config.ToolHostPath)
            ?? throw new FileNotFoundException(
                "Could not locate LiuniumAgent.ToolHost executable. Build LiuniumAgent or set LIUNIUM_TOOLHOST_PATH.");

        var hostToken = AgentConfig.EnsureHostControlToken(options.DataRoot);
        var port = options.Port is > 0 ? options.Port.Value
            : config.PreferredPort > 0 ? config.PreferredPort
            : AllocateFreeLoopbackPort();

        var baseUrl = $"http://127.0.0.1:{port}";
        var dbPath = AgentPaths.DatabaseFile(options.DataRoot);
        var mcpConfig = options.McpConfigPath ?? AgentPaths.McpConfigFile(options.DataRoot);

        var isDll = kernelDll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        ProcessStartInfo psi;
        if (isDll)
        {
            var dotnetHost = ResolveDotnetExecutable();
            psi = new ProcessStartInfo(dotnetHost)
            {
                WorkingDirectory = options.WorkspaceRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(kernelDll);

            // Ensure framework-dependent apphosts spawned by the kernel (e.g. LiuniumAgent.ToolHost)
            // can locate user-local .NET installs such as ~/.dotnet even when DOTNET_ROOT is unset.
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_ROOT")))
            {
                var dotnetDir = ResolveDotnetRoot(dotnetHost);
                if (!string.IsNullOrWhiteSpace(dotnetDir))
                    psi.Environment["DOTNET_ROOT"] = dotnetDir;
            }
        }
        else
        {
            // Self-contained bundled native executable — no host .NET runtime required.
            psi = new ProcessStartInfo(kernelDll)
            {
                WorkingDirectory = options.WorkspaceRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
        }

        psi.Environment["ASPNETCORE_URLS"] = baseUrl;
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["TINADEC_HOST_CONTROL_TOKEN"] = hostToken;
        psi.Environment["TinadecPersistence__Enabled"] = "true";
        psi.Environment["TinadecPersistence__Provider"] = "Sqlite";
        psi.Environment["TinadecPersistence__DataRoot"] = options.DataRoot;
        psi.Environment["TinadecPersistence__Sqlite__DatabasePath"] = dbPath;
        psi.Environment["TinadecStorage__Enabled"] = options.EnableStorageScopes ? "true" : "false";
        psi.Environment["TinadecStorage__UserRoot"] = options.DataRoot;
        psi.Environment["TinadecAgent__BootstrapPackPath"] = expertsPack;
        psi.Environment["TinadecTools__ExecutablePath"] = toolHost;
        psi.Environment["TinadecTools__DefaultWorkspaceRoot"] = options.WorkspaceRoot;
        psi.Environment["TinadecModelHealth__Enabled"] = config.ModelHealthEnabled ? "true" : "false";
        psi.Environment["TinadecModelHealth__FailureThreshold"] = config.ModelHealthFailureThreshold.ToString();
        psi.Environment["TinadecModelHealth__CooldownSeconds"] = config.ModelHealthCooldownSeconds.ToString();
        psi.Environment["LIUNIUM_AGENT_MCP_CONFIG"] = mcpConfig;

        if (options.ExtraEnv is not null)
        {
            foreach (var (k, v) in options.ExtraEnv)
                psi.Environment[k] = v;
        }

        var logPath = Path.Combine(logsDir, "kernel.log");
        var logWriter = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false))
        {
            AutoFlush = true
        };

        var process = new Process { StartInfo = psi };
        var supervisor = new KernelSupervisor(process, logWriter, baseUrl, hostToken, options.DataRoot, options.WorkspaceRoot, kernelDll, toolHost, expertsPack);

        process.OutputDataReceived += (_, e) => supervisor.WriteLog("OUT", e.Data);
        process.ErrorDataReceived += (_, e) => supervisor.WriteLog("ERR", e.Data);

        supervisor.WriteLog("SYS", $"Starting Liunium.Api on {baseUrl} (workspace={options.WorkspaceRoot})");
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Failed to start Liunium.Api process.");
        }
        catch
        {
            // Process.Start can throw (missing dotnet host, permission denied). Do not leave the
            // kernel.log StreamWriter (an exclusive file handle on Windows) or Process behind.
            try { process.Dispose(); } catch { }
            logWriter.Dispose();
            throw;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await WaitForHealthAsync(baseUrl, process, options.StartupTimeout, ct).ConfigureAwait(false);
        }
        catch
        {
            await supervisor.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return supervisor;
    }

    public LiuniumApiClient CreateClient() => new(BaseUrl, HostControlToken);

    private void WriteLog(string stream, string? line)
    {
        if (line is null || _logWriter is null) return;
        // Never leak the host control token into logs.
        if (!string.IsNullOrEmpty(HostControlToken) && line.Contains(HostControlToken, StringComparison.Ordinal))
            line = line.Replace(HostControlToken, "[REDACTED]", StringComparison.Ordinal);

        lock (_logLock)
        {
            try
            {
                _logWriter.WriteLine($"{DateTimeOffset.UtcNow:O} [{stream}] {line}");
            }
            catch { }
        }
    }

    private static async Task WaitForHealthAsync(string baseUrl, Process process, TimeSpan timeout, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new InvalidOperationException($"Liunium.Api exited prematurely with code {process.ExitCode}. Check logs/kernel.log.");

            try
            {
                using var resp = await http.GetAsync($"{baseUrl}/api/v1/health", ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting for Liunium.Api health endpoint at {baseUrl}/api/v1/health after {timeout.TotalSeconds:0}s.");
    }

    private static int AllocateFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string ResolveDotnetExecutable()
    {
        var envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            var candidate = Path.Combine(envRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            if (File.Exists(candidate)) return candidate;
        }

        var userDotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (File.Exists(userDotnet)) return userDotnet;

        return "dotnet";
    }

    private static string? ResolveDotnetRoot(string dotnetHost)
    {
        try
        {
            if (Path.IsPathRooted(dotnetHost) && File.Exists(dotnetHost))
            {
                var info = new FileInfo(dotnetHost);
                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                var dir = Path.GetDirectoryName(target?.FullName ?? info.FullName);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(Path.Combine(dir, "shared")))
                    return dir;
            }
        }
        catch { }

        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet");
        return Directory.Exists(Path.Combine(fallback, "shared")) ? fallback : null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (!_process.HasExited)
            {
                WriteLog("SYS", "Stopping Liunium.Api gracefully...");
                if (!OperatingSystem.IsWindows())
                {
                    try
                    {
                        // Send SIGTERM first so ASP.NET Core runs graceful host shutdown & ToolHost cleanup.
                        using var killProc = Process.Start(new ProcessStartInfo("kill", ["-TERM", _process.Id.ToString()])
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        });
                        killProc?.WaitForExit(1000);
                    }
                    catch { }
                }

                using var graceCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await _process.WaitForExitAsync(graceCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    try { _process.Kill(entireProcessTree: true); } catch { }
                    try { await _process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token).ConfigureAwait(false); } catch { }
                }
            }
        }
        catch { }
        finally
        {
            _process.Dispose();
            lock (_logLock)
            {
                try { _logWriter?.Dispose(); } catch { }
            }
        }
    }
}
