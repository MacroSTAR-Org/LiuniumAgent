using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiuniumAgent.Core;

/// <summary>
/// Non-secret launcher configuration persisted at ~/.config/liunium-agent/agent.json.
/// Secrets (host control token, provider API keys) are NEVER stored in this file.
/// </summary>
public sealed class AgentConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [JsonPropertyName("default_mode")]
    public string DefaultMode { get; set; } = "experts-core";

    [JsonPropertyName("default_workspace")]
    public string? DefaultWorkspace { get; set; }

    [JsonPropertyName("preferred_port")]
    public int PreferredPort { get; set; } = 0;

    [JsonPropertyName("kernel_dll_path")]
    public string? KernelDllPath { get; set; }

    [JsonPropertyName("experts_pack_path")]
    public string? ExpertsPackPath { get; set; }

    [JsonPropertyName("tool_host_path")]
    public string? ToolHostPath { get; set; }

    [JsonPropertyName("model_health_enabled")]
    public bool ModelHealthEnabled { get; set; } = true;

    [JsonPropertyName("model_health_failure_threshold")]
    public int ModelHealthFailureThreshold { get; set; } = 2;

    [JsonPropertyName("model_health_cooldown_seconds")]
    public int ModelHealthCooldownSeconds { get; set; } = 120;

    [JsonPropertyName("magpie")]
    public MagpieConfig? Magpie { get; set; }

    public static AgentConfig Load(string dataRoot)
    {
        var path = AgentPaths.ConfigFile(dataRoot);
        if (!File.Exists(path))
            return new AgentConfig();

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<AgentConfig>(json, JsonOptions) ?? new AgentConfig();
        }
        catch
        {
            return new AgentConfig();
        }
    }

    public void Save(string dataRoot)
    {
        Directory.CreateDirectory(dataRoot);
        var path = AgentPaths.ConfigFile(dataRoot);
        var json = JsonSerializer.Serialize(this, JsonOptions);
        File.WriteAllText(path, json + Environment.NewLine, new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { }
        }
    }

    /// <summary>
    /// Reads an existing host control token or generates a new CSPRNG 256-bit token
    /// saved with restrictive permissions (0600 on Unix/macOS). Never printed to stdout.
    /// </summary>
    public static string EnsureHostControlToken(string dataRoot)
    {
        Directory.CreateDirectory(dataRoot);
        var tokenFile = AgentPaths.HostTokenFile(dataRoot);
        if (File.Exists(tokenFile))
        {
            var existing = File.ReadAllText(tokenFile, Encoding.UTF8).Trim();
            if (existing.Length >= 32)
                return existing;
        }

        var bytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToHexString(bytes).ToLowerInvariant();
        File.WriteAllText(tokenFile, token, new UTF8Encoding(false));

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(tokenFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Best effort on filesystems that do not support POSIX mode bits.
            }
        }

        return token;
    }
}
