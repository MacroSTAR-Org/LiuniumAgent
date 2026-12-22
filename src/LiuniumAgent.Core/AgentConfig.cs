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
            var config = JsonSerializer.Deserialize<AgentConfig>(json, JsonOptions) ?? new AgentConfig();

            // Migrate legacy plaintext magpie.api_key into the 0600 secret file and scrub agent.json immediately.
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("magpie", out var magpieEl)
                && magpieEl.ValueKind == JsonValueKind.Object
                && magpieEl.TryGetProperty("api_key", out var keyEl))
            {
                if (keyEl.ValueKind == JsonValueKind.String)
                {
                    var legacyKey = keyEl.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(legacyKey))
                    {
                        SaveMagpieApiKey(dataRoot, legacyKey);
                        config.Magpie ??= new MagpieConfig();
                        if (string.IsNullOrWhiteSpace(config.Magpie.ApiKeyEnv))
                            config.Magpie.ApiKeyEnv = MagpieConfig.DefaultApiKeyEnvVar;
                    }
                }

                // Scrub the api_key field from agent.json even if it was empty or null.
                config.Save(dataRoot);
            }

            return config;
        }
        catch
        {
            return new AgentConfig();
        }
    }

    public void Save(string dataRoot)
    {
        Directory.CreateDirectory(dataRoot);

        // Persist any transient in-memory Magpie API key only into the 0600 secret file.
        if (!string.IsNullOrWhiteSpace(Magpie?.ApiKey))
        {
            SaveMagpieApiKey(dataRoot, Magpie.ApiKey.Trim());
            Magpie.ApiKey = null;
            if (string.IsNullOrWhiteSpace(Magpie.ApiKeyEnv))
                Magpie.ApiKeyEnv = MagpieConfig.DefaultApiKeyEnvVar;
        }

        var path = AgentPaths.ConfigFile(dataRoot);
        var json = JsonSerializer.Serialize(this, JsonOptions) + Environment.NewLine;
        WriteFileAtomic0600(path, json);
    }

    /// <summary>
    /// Reads an existing host control token or generates a new CSPRNG 256-bit token
    /// saved atomically with restrictive permissions (0600 on Unix/macOS). Never printed to stdout.
    /// </summary>
    public static string EnsureHostControlToken(string dataRoot)
    {
        Directory.CreateDirectory(dataRoot);
        var tokenFile = AgentPaths.HostTokenFile(dataRoot);
        if (File.Exists(tokenFile))
        {
            var existing = File.ReadAllText(tokenFile, Encoding.UTF8).Trim();
            if (existing.Length >= 32)
            {
                EnsureRestrictivePermissions(tokenFile);
                return existing;
            }
        }

        var bytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToHexString(bytes).ToLowerInvariant();
        WriteFileAtomic0600(tokenFile, token);
        return token;
    }

    public static string? ReadMagpieApiKey(string dataRoot)
    {
        var keyFile = AgentPaths.MagpieKeyFile(dataRoot);
        if (!File.Exists(keyFile))
            return null;

        try
        {
            var val = File.ReadAllText(keyFile, Encoding.UTF8).Trim();
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveMagpieApiKey(string dataRoot, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("API key must not be empty.", nameof(apiKey));

        Directory.CreateDirectory(dataRoot);
        WriteFileAtomic0600(AgentPaths.MagpieKeyFile(dataRoot), apiKey.Trim());
    }

    private static void WriteFileAtomic0600(string targetPath, string content)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        var bytes = new UTF8Encoding(false).GetBytes(content);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            else
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                };
                using var fs = new FileStream(tempPath, options);
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            EnsureRestrictivePermissions(targetPath);
        }
        catch
        {
            try { File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static void EnsureRestrictivePermissions(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
            // Best effort on filesystems that do not support POSIX mode bits.
        }
    }
}
