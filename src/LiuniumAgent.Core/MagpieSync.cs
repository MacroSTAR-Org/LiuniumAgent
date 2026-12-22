using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiuniumAgent.Core;

/// <summary>
/// Magpie local model gateway configuration written to agent.json by the
/// plugins/magpie-agent-liunium Magpie agent plugin.
/// </summary>
public sealed class MagpieConfig
{
    public const string DefaultApiKeyEnvVar = "LIUNIUM_MAGPIE_API_KEY";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("base_url")]
    public string? BaseUrl { get; set; }

    [JsonPropertyName("api_key_env")]
    public string? ApiKeyEnv { get; set; }

    /// <summary>
    /// Transient in-memory API key only. Never serialized to agent.json.
    /// Call <see cref="AgentConfig.Save"/> to persist it atomically in 0600 magpie-key instead.
    /// </summary>
    [JsonIgnore]
    public string? ApiKey { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonIgnore]
    public bool IsConfigured =>
        Enabled
        && !string.IsNullOrWhiteSpace(BaseUrl)
        && !string.IsNullOrWhiteSpace(Model);

    [JsonIgnore]
    public bool IsReady =>
        IsConfigured && !string.IsNullOrWhiteSpace(ResolveApiKey());

    public bool IsReadyFor(string dataRoot) =>
        IsConfigured && !string.IsNullOrWhiteSpace(ResolveApiKey(dataRoot));

    public string? ResolveApiKey(string? dataRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(ApiKey))
            return ApiKey.Trim();

        if (!string.IsNullOrWhiteSpace(ApiKeyEnv))
        {
            var fromConfigured = Environment.GetEnvironmentVariable(ApiKeyEnv.Trim());
            if (!string.IsNullOrWhiteSpace(fromConfigured))
                return fromConfigured.Trim();
        }

        foreach (var envName in new[] { DefaultApiKeyEnvVar, "MAGPIE_API_KEY" })
        {
            var val = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }

        if (!string.IsNullOrWhiteSpace(dataRoot))
            return AgentConfig.ReadMagpieApiKey(dataRoot);

        return null;
    }
}

/// <summary>
/// Synchronizes the Magpie gateway provider into the frozen Liunium v0.1.0 kernel's
/// model-providers and binds all 10 experts-* route purposes to the selected model.
/// </summary>
public static class MagpieSync
{
    public const string ProviderDisplayName = "Magpie Gateway";

    public static readonly string[] ExpertRoutePurposes =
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

    public static Task<Guid?> EnsureSyncedAsync(LiuniumApiClient api, MagpieConfig? magpie, CancellationToken ct = default) =>
        EnsureSyncedAsync(api, magpie, dataRoot: null, ct);

    public static async Task<Guid?> EnsureSyncedAsync(LiuniumApiClient api, MagpieConfig? magpie, string? dataRoot, CancellationToken ct = default)
    {
        if (magpie is null || !magpie.IsConfigured)
            return null;

        var apiKey = magpie.ResolveApiKey(dataRoot);
        if (string.IsNullOrWhiteSpace(apiKey))
            return null;

        var providers = LiuniumApiClient.ExtractArray(await api.ListProvidersAsync(ct).ConfigureAwait(false));
        Guid? existingId = null;

        foreach (var p in providers)
        {
            var name = p.TryGetProperty("display_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (string.Equals(name, ProviderDisplayName, StringComparison.OrdinalIgnoreCase)
                && p.TryGetProperty("id", out var idEl) && idEl.TryGetGuid(out var gid))
            {
                existingId = gid;
                break;
            }
        }

        Guid providerId;
        if (existingId.HasValue)
        {
            providerId = existingId.Value;
        }
        else
        {
            var created = await api.CreateProviderAsync(
                displayName: ProviderDisplayName,
                baseUrl: magpie.BaseUrl!.TrimEnd('/'),
                model: magpie.Model!.Trim(),
                apiKey: apiKey,
                ct: ct).ConfigureAwait(false);
            providerId = created.GetProperty("id").GetGuid();
        }

        var model = magpie.Model!.Trim();
        foreach (var purpose in ExpertRoutePurposes)
        {
            await api.SetRouteCandidatesAsync(purpose, [(providerId, model)], ct).ConfigureAwait(false);
        }

        return providerId;
    }
}
