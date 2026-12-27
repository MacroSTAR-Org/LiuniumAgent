namespace LiuniumAgent.Core;

/// <summary>
/// Resolves persistent data/config paths for LiuniumAgent (default ~/.config/liunium-agent/)
/// and locates the frozen Liunium v0.1.0 kernel binaries & expert pack.
/// </summary>
public static class AgentPaths
{
    public const string HomeEnvVar = "LIUNIUM_AGENT_HOME";
    public const string KernelDllEnvVar = "LIUNIUM_KERNEL_DLL";
    public const string AgentPackEnvVar = "LIUNIUM_AGENT_PACK";
    public const string ExpertPackEnvVar = "LIUNIUM_EXPERTS_PACK";
    public const string ToolHostEnvVar = "LIUNIUM_TOOLHOST_PATH";

    public static string ResolveDataRoot(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Path.GetFullPath(overridePath);

        var env = Environment.GetEnvironmentVariable(HomeEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
            return Path.GetFullPath(env);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
            userProfile = Environment.CurrentDirectory;

        return Path.Combine(userProfile, ".config", "liunium-agent");
    }

    public static string CanonicalizePath(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        if (OperatingSystem.IsMacOS())
        {
            if (full == "/var") return "/private/var";
            if (full.StartsWith("/var/", StringComparison.Ordinal)) return "/private" + full;
            if (full == "/tmp") return "/private/tmp";
            if (full.StartsWith("/tmp/", StringComparison.Ordinal)) return "/private" + full;
        }

        // Never trim the filesystem root itself: "C:\" -> "C:" and "/" -> "" are not valid
        // canonical spellings (a bare drive letter resolves against the current directory).
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.Ordinal))
            return full;

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string ConfigFile(string dataRoot) => Path.Combine(dataRoot, "agent.json");
    public static string McpConfigFile(string dataRoot) => Path.Combine(dataRoot, "mcp.json");
    public static string HostTokenFile(string dataRoot) => Path.Combine(dataRoot, "host-token");
    public static string MagpieKeyFile(string dataRoot) => Path.Combine(dataRoot, "magpie-key");
    public static string CredentialsDirectory(string dataRoot) => Path.Combine(dataRoot, "credentials");
    public static string TuiPrefsFile(string dataRoot) => Path.Combine(dataRoot, "tui-prefs.json");
    public static string DatabaseFile(string dataRoot) => Path.Combine(dataRoot, "liunium.db");
    public static string LogsDirectory(string dataRoot) => Path.Combine(dataRoot, "logs");

    /// <summary>
    /// Locates the frozen Liunium.Api kernel — preferring a bundled self-contained
    /// executable (<c>kernel/Liunium.Api[.exe]</c>) for end-user releases, then falling
    /// back to <c>Liunium.Api.dll</c> in sibling dev builds.
    /// </summary>
    public static string? LocateKernelDll(string? configuredPath = null)
    {
        var exeName = OperatingSystem.IsWindows() ? "Liunium.Api.exe" : "Liunium.Api";
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredPath)) candidates.Add(configuredPath);
        var env = Environment.GetEnvironmentVariable(KernelDllEnvVar);
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env);

        // Bundled self-contained layout (next to bin/, or directly under AppContext.BaseDirectory).
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "kernel", exeName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "kernel", "Liunium.Api.dll"));
        var parent = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent is not null)
        {
            candidates.Add(Path.Combine(parent.FullName, "kernel", exeName));
            candidates.Add(Path.Combine(parent.FullName, "kernel", "Liunium.Api.dll"));
        }

        // Dev layout: sibling Liunium repo.
        candidates.AddRange(EnumerateCandidates(null, null,
            Path.Combine("Api", "bin", "Release", "net11.0", "Liunium.Api.dll"),
            Path.Combine("Api", "bin", "Debug", "net11.0", "Liunium.Api.dll")));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        return null;
    }

    /// <summary>
    /// Locates the coding-first default agent pack (config/coding-agent-pack.json),
    /// falling back to LIUNIUM_AGENT_PACK / LIUNIUM_EXPERTS_PACK overrides.
    /// </summary>
    public static string? LocateDefaultAgentPack(string? configuredPath = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredPath)) candidates.Add(configuredPath);
        var packEnv = Environment.GetEnvironmentVariable(AgentPackEnvVar);
        if (!string.IsNullOrWhiteSpace(packEnv)) candidates.Add(packEnv);
        var legacyEnv = Environment.GetEnvironmentVariable(ExpertPackEnvVar);
        if (!string.IsNullOrWhiteSpace(legacyEnv)) candidates.Add(legacyEnv);

        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                candidates.Add(Path.Combine(dir.FullName, "config", "coding-agent-pack.json"));
                var agentSibling = Path.Combine(dir.FullName, "LiuniumAgent", "config", "coding-agent-pack.json");
                candidates.Add(agentSibling);
            }
        }

        return candidates.FirstOrDefault(File.Exists) is { } found ? Path.GetFullPath(found) : null;
    }

    /// <summary>Backward-compatible alias for locating the active bootstrap agent pack.</summary>
    public static string? LocateExpertsPack(string? configuredPath = null) =>
        LocateDefaultAgentPack(configuredPath);

    /// <summary>
    /// Locates the compiled LiuniumAgent.ToolHost apphost executable.
    /// </summary>
    public static string? LocateToolHostExecutable(string? configuredPath = null)
    {
        var exeName = OperatingSystem.IsWindows() ? "LiuniumAgent.ToolHost.exe" : "LiuniumAgent.ToolHost";
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredPath)) candidates.Add(configuredPath);
        var env = Environment.GetEnvironmentVariable(ToolHostEnvVar);
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env);

        // Next to the running CLI / Core binary, or in bundled toolhost/ directory.
        candidates.Add(Path.Combine(AppContext.BaseDirectory, exeName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "toolhost", exeName));
        var parent = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent is not null)
            candidates.Add(Path.Combine(parent.FullName, "toolhost", exeName));

        // Walk up to find src/LiuniumAgent.ToolHost/bin/{Release|Debug}/net11.0/
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var projDir = Path.Combine(dir.FullName, "src", "LiuniumAgent.ToolHost");
            if (Directory.Exists(projDir))
            {
                candidates.Add(Path.Combine(projDir, "bin", "Release", "net11.0", exeName));
                candidates.Add(Path.Combine(projDir, "bin", "Debug", "net11.0", exeName));
            }
        }

        return candidates.FirstOrDefault(File.Exists) is { } found ? Path.GetFullPath(found) : null;
    }

    private static IEnumerable<string> EnumerateCandidates(string? configured, string? env, params string[] relativeUnderLiunium)
    {
        if (!string.IsNullOrWhiteSpace(configured)) yield return configured;
        if (!string.IsNullOrWhiteSpace(env)) yield return env;

        // Walk upward from AppContext.BaseDirectory and CurrentDirectory looking for sibling "Liunium".
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var liuniumSibling = Path.Combine(dir.FullName, "Liunium");
                if (Directory.Exists(liuniumSibling))
                {
                    foreach (var rel in relativeUnderLiunium)
                        yield return Path.Combine(liuniumSibling, rel);
                }
            }
        }
    }
}
