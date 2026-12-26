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

    [JsonPropertyName("driver")]
    public string? Driver { get; set; }

    [JsonPropertyName("protocol")]
    public string? Protocol { get; set; }

    [JsonPropertyName("api_key_env")]
    public string? ApiKeyEnv { get; set; }

    [JsonPropertyName("headers")]
    public Dictionary<string, string>? Headers { get; set; }

    [JsonPropertyName("timeout_seconds")]
    public int? TimeoutSeconds { get; set; }

    /// <summary>
    /// Transient in-memory API key only. Never serialized to agent.json.
    /// Call <see cref="AgentConfig.Save"/> to persist it atomically in 0600 magpie-key instead.
    /// </summary>
    [JsonIgnore]
    public string? ApiKey { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    /// <summary>
    /// Optional ordered list of additional Magpie models (exposed in the provider catalog
    /// and appended as failover candidates after <see cref="Model"/>).
    /// </summary>
    [JsonPropertyName("models")]
    public List<string>? Models { get; set; }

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
/// Synchronizes the Magpie gateway provider into the Liunium kernel's model-providers
/// (supporting configurable driver/protocol/headers/timeout) and binds the coding routes.
/// </summary>
public static class MagpieSync
{
    public const string ProviderDisplayName = "Magpie Gateway";

    public static readonly string[] DefaultRoutePurposes =
    [
        "chat",
        "coding",
        "planning",
        "review",
        "fast"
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

        var driver = string.IsNullOrWhiteSpace(magpie.Driver) ? "openai" : magpie.Driver.Trim();
        var protocol = string.IsNullOrWhiteSpace(magpie.Protocol) ? "openai-chat" : magpie.Protocol.Trim();
        var baseUrl = magpie.BaseUrl!.TrimEnd('/');
        var model = magpie.Model!.Trim();
        var modelList = new List<string> { model };
        if (magpie.Models is { Count: > 0 })
        {
            foreach (var extra in magpie.Models)
            {
                var trimmed = extra?.Trim();
                if (!string.IsNullOrEmpty(trimmed) && !modelList.Contains(trimmed, StringComparer.Ordinal))
                    modelList.Add(trimmed);
            }
        }

        var providers = LiuniumApiClient.ExtractArray(await api.ListProvidersAsync(ct).ConfigureAwait(false));
        JsonElement existing = default;

        foreach (var p in providers)
        {
            var name = p.TryGetProperty("display_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (string.Equals(name, ProviderDisplayName, StringComparison.OrdinalIgnoreCase))
            {
                existing = p;
                break;
            }
        }

        var writeReq = new ProviderWriteRequest
        {
            Driver = driver,
            Protocol = protocol,
            DisplayName = ProviderDisplayName,
            ConnectionKind = "api-key",
            BaseUrl = baseUrl,
            Model = model,
            Models = modelList,
            ApiKey = apiKey,
            Headers = magpie.Headers,
            TimeoutSeconds = magpie.TimeoutSeconds,
            Enabled = true
        };

        Guid providerId;
        if (existing.ValueKind == JsonValueKind.Object && existing.TryGetProperty("id", out var idEl) && idEl.TryGetGuid(out var existingId))
        {
            providerId = existingId;
            var rev = existing.TryGetProperty("revision", out var revEl) ? revEl.ToString() : null;
            var currentUrl = existing.TryGetProperty("base_url", out var uEl) ? uEl.GetString() : null;
            var currentModel = existing.TryGetProperty("model", out var mEl) ? mEl.GetString() : null;
            var currentProto = existing.TryGetProperty("protocol", out var pEl) ? pEl.GetString() : null;
            var currentModels = existing.TryGetProperty("models", out var msEl) && msEl.ValueKind == JsonValueKind.Array
                ? msEl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                : [];
            var modelsChanged = !currentModels.SequenceEqual(modelList, StringComparer.Ordinal);
            if (!string.Equals(currentUrl, baseUrl, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(currentModel, model, StringComparison.Ordinal)
                || !string.Equals(currentProto, protocol, StringComparison.OrdinalIgnoreCase)
                || modelsChanged)
            {
                await api.UpdateProviderAsync(providerId, writeReq, rev, ct: ct).ConfigureAwait(false);
            }
        }
        else
        {
            var created = await api.CreateProviderAsync(writeReq, ct).ConfigureAwait(false);
            providerId = created.GetProperty("id").GetGuid();
        }

        var candidates = modelList.Select(m => (providerId, m)).ToArray();
        foreach (var purpose in DefaultRoutePurposes)
        {
            await api.SetRouteCandidatesAsync(purpose, candidates, ct).ConfigureAwait(false);
        }

        return providerId;
    }
}
