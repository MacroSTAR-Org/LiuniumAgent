using System.Diagnostics;

namespace LiuniumAgent.ToolHost;

/// <summary>
/// Abstraction for optional OS-level command sandboxing (e.g., Linux bubblewrap, macOS sandbox-exec).
/// </summary>
public interface ISandboxBackend
{
    string Name { get; }
    bool IsAvailable { get; }
    string StatusDescription { get; }
}

public sealed record SandboxProbeResult(
    string Backend,
    bool Available,
    string Status,
    string? ExecutablePath,
    string Details);

public static class SandboxProbe
{
    public static SandboxProbeResult Probe()
    {
        if (OperatingSystem.IsLinux())
        {
            var bwrap = FindInPath("bwrap");
            if (bwrap is not null)
            {
                return new SandboxProbeResult(
                    Backend: "bubblewrap",
                    Available: true,
                    Status: "available",
                    ExecutablePath: bwrap,
                    Details: "Linux bubblewrap (bwrap) detected; host boundary enforced by PathGuard + optional bwrap wrapper.");
            }
            return new SandboxProbeResult(
                Backend: "bubblewrap",
                Available: false,
                Status: "unavailable",
                ExecutablePath: null,
                Details: "bwrap not found in PATH. Install bubblewrap for OS-level namespace isolation. PathGuard remains active.");
        }

        if (OperatingSystem.IsMacOS())
        {
            const string sandboxExec = "/usr/bin/sandbox-exec";
            if (File.Exists(sandboxExec))
            {
                return new SandboxProbeResult(
                    Backend: "sandbox-exec",
                    Available: true,
                    Status: "available",
                    ExecutablePath: sandboxExec,
                    Details: "macOS sandbox-exec detected (deprecated by Apple). PathGuard + process-tree isolation remain active.");
            }
            return new SandboxProbeResult(
                Backend: "none",
                Available: false,
                Status: "unavailable",
                ExecutablePath: null,
                Details: "No OS sandbox binary detected. PathGuard remains active.");
        }

        if (OperatingSystem.IsWindows())
        {
            return new SandboxProbeResult(
                Backend: "job-object",
                Available: false,
                Status: "planned",
                ExecutablePath: null,
                Details: "Windows Job Object / AppContainer sandbox interface reserved. PathGuard + process-tree kill remain active.");
        }

        return new SandboxProbeResult(
            Backend: "none",
            Available: false,
            Status: "unavailable",
            ExecutablePath: null,
            Details: "Unsupported OS for sandbox probing. PathGuard remains active.");
    }

    private static string? FindInPath(string binary)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, binary);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }
        return null;
    }
}
