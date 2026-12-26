using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiuniumAgent.Core;

/// <summary>
/// Non-secret provider profile persisted in ~/.config/liunium-agent/agent.json.
/// Secrets are NEVER persisted inside agent.json; they live strictly in env vars
/// or atomic 0600 files under ~/.config/liunium-agent/credentials/.
/// </summary>
public sealed class ProviderProfileConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("driver")]
    public string Driver { get; set; } = "openai";

    [JsonPropertyName("protocol")]
    public string Protocol { get; set; } = "openai-chat";

    [JsonPropertyName("channel")]
    public string? Channel { get; set; }

    [JsonPropertyName("connection_kind")]
    public string ConnectionKind { get; set; } = "api-key";

    [JsonPropertyName("base_url")]
    public string? BaseUrl { get; set; }

    [JsonPropertyName("headers")]
    public Dictionary<string, string>? Headers { get; set; }

    [JsonPropertyName("timeout_seconds")]
    public int? TimeoutSeconds { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("models")]
    public List<string>? Models { get; set; }

    [JsonPropertyName("default_variant")]
    public string? DefaultVariant { get; set; }

    [JsonPropertyName("api_key_env")]
    public string? ApiKeyEnv { get; set; }

    [JsonPropertyName("credential_ref")]
    public string? CredentialRef { get; set; }

    [JsonPropertyName("binary_path")]
    public string? BinaryPath { get; set; }

    [JsonPropertyName("home_path")]
    public string? HomePath { get; set; }

    [JsonPropertyName("server_url")]
    public string? ServerUrl { get; set; }

    [JsonPropertyName("launch_args")]
    public string? LaunchArgs { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>Transient in-memory API key only. Never serialized to agent.json.</summary>
    [JsonIgnore]
    public string? ApiKey { get; set; }
}

/// <summary>
/// Non-secret launcher configuration persisted at ~/.config/liunium-agent/agent.json.
/// Secrets (host control token, provider API keys) are NEVER stored in this file.
/// </summary>
public sealed class AgentConfig
{
    public const string DefaultCodingMode = "solo";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [JsonPropertyName("default_mode")]
    public string DefaultMode { get; set; } = DefaultCodingMode;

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

    [JsonPropertyName("providers")]
    public List<ProviderProfileConfig> Providers { get; set; } = [];

    [JsonPropertyName("magpie")]
    public MagpieConfig? Magpie { get; set; }

    public static bool IsLegacyWishPlannerMode(string? mode) =>
        string.Equals(mode, "experts-core", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, "experts-full", StringComparison.OrdinalIgnoreCase);

    public static AgentConfig Load(string dataRoot)
    {
        var path = AgentPaths.ConfigFile(dataRoot);
        if (!File.Exists(path))
            return new AgentConfig();

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var config = JsonSerializer.Deserialize<AgentConfig>(json, JsonOptions) ?? new AgentConfig();
            config.Providers ??= [];
            var dirty = false;

            if (IsLegacyWishPlannerMode(config.DefaultMode))
            {
                config.DefaultMode = DefaultCodingMode;
                dirty = true;
            }

            // Migrate legacy plaintext magpie.api_key and any providers[*].api_key into 0600 secret files and scrub agent.json.
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("magpie", out var magpieEl)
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
                    dirty = true;
                }

                if (doc.RootElement.TryGetProperty("providers", out var providersEl)
                    && providersEl.ValueKind == JsonValueKind.Array)
                {
                    var idx = 0;
                    foreach (var pEl in providersEl.EnumerateArray())
                    {
                        if (pEl.ValueKind == JsonValueKind.Object && pEl.TryGetProperty("api_key", out var pKeyEl))
                        {
                            if (idx < config.Providers.Count && pKeyEl.ValueKind == JsonValueKind.String)
                            {
                                var secret = pKeyEl.GetString()?.Trim();
                                if (!string.IsNullOrWhiteSpace(secret))
                                {
                                    var target = config.Providers[idx];
                                    var credRef = EnsureSafeCredentialRef(target.CredentialRef, target.Id, target.DisplayName);
                                    SaveProviderSecret(dataRoot, credRef, secret);
                                    target.CredentialRef = credRef;
                                }
                            }
                            dirty = true;
                        }
                        idx++;
                    }
                }
            }

            if (dirty)
                config.Save(dataRoot);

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

        // Persist any transient in-memory provider API keys only into 0600 credential files.
        foreach (var provider in Providers)
        {
            if (!string.IsNullOrWhiteSpace(provider.ApiKey))
            {
                var credRef = EnsureSafeCredentialRef(provider.CredentialRef, provider.Id, provider.DisplayName);
                SaveProviderSecret(dataRoot, credRef, provider.ApiKey.Trim());
                provider.CredentialRef = credRef;
                provider.ApiKey = null;
            }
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

    public static string ProviderSecretPath(string dataRoot, string credentialRef)
    {
        var safe = SanitizeCredentialRef(credentialRef);
        return Path.Combine(AgentPaths.CredentialsDirectory(dataRoot), $"{safe}.key");
    }

    public static void SaveProviderSecret(string dataRoot, string credentialRef, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("API key must not be empty.", nameof(apiKey));

        var credDir = AgentPaths.CredentialsDirectory(dataRoot);
        Directory.CreateDirectory(credDir);
        EnsureRestrictiveDirPermissions(credDir);
        WriteFileAtomic0600(ProviderSecretPath(dataRoot, credentialRef), apiKey.Trim());
    }

    public static string? ReadProviderSecret(string dataRoot, string credentialRef)
    {
        if (string.IsNullOrWhiteSpace(credentialRef)) return null;
        var path = ProviderSecretPath(dataRoot, credentialRef);
        if (!File.Exists(path)) return null;
        try
        {
            var val = File.ReadAllText(path, Encoding.UTF8).Trim();
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }
        catch
        {
            return null;
        }
    }

    public static void DeleteProviderSecret(string dataRoot, string credentialRef)
    {
        if (string.IsNullOrWhiteSpace(credentialRef)) return;
        var path = ProviderSecretPath(dataRoot, credentialRef);
        if (File.Exists(path))
            File.Delete(path);
    }

    public static string? ResolveProviderApiKey(string dataRoot, ProviderProfileConfig provider)
    {
        if (!string.IsNullOrWhiteSpace(provider.ApiKey))
            return provider.ApiKey.Trim();

        if (!string.IsNullOrWhiteSpace(provider.ApiKeyEnv))
        {
            var envVal = Environment.GetEnvironmentVariable(provider.ApiKeyEnv.Trim());
            if (!string.IsNullOrWhiteSpace(envVal))
                return envVal.Trim();
        }

        if (!string.IsNullOrWhiteSpace(provider.CredentialRef))
            return ReadProviderSecret(dataRoot, provider.CredentialRef);

        return null;
    }

    private static string EnsureSafeCredentialRef(string? current, string? id, string? displayName)
    {
        if (!string.IsNullOrWhiteSpace(current))
            return SanitizeCredentialRef(current);
        var basis = !string.IsNullOrWhiteSpace(id) ? id : !string.IsNullOrWhiteSpace(displayName) ? displayName : Guid.NewGuid().ToString("N");
        return SanitizeCredentialRef(basis);
    }

    private static string SanitizeCredentialRef(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }
        var result = sb.ToString().Trim('-');
        return result.Length == 0 ? Guid.NewGuid().ToString("N") : result;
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

    private static void EnsureRestrictiveDirPermissions(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch { }
    }
}
