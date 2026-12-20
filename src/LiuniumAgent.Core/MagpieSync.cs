using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiuniumAgent.Core;

/// <summary>
/// Magpie local model gateway configuration written to agent.json by the
/// plugins/magpie-agent-liunium Magpie agent plugin.
/// </summary>
public sealed class MagpieConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("base_url")]
    public string? BaseUrl { get; set; }

    [JsonPropertyName("api_key")]
    public string? ApiKey { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    public bool IsReady =>
        Enabled
        && !string.IsNullOrWhiteSpace(BaseUrl)
        && !string.IsNullOrWhiteSpace(ApiKey)
        && !string.IsNullOrWhiteSpace(Model);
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

    public static async Task<Guid?> EnsureSyncedAsync(LiuniumApiClient api, MagpieConfig? magpie, CancellationToken ct = default)
    {
        if (magpie is null || !magpie.IsReady)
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
                apiKey: magpie.ApiKey!,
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
