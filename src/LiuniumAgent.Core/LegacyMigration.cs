using System.Text.Json;

namespace LiuniumAgent.Core;

/// <summary>
/// Migrates legacy databases/configs whose default mode or workspace_defaults still point to
/// wish-planner / experts-core / experts-full onto the coding-first default pack (solo / coder).
/// Never wipes user sessions, messages, or configured model providers.
/// </summary>
public static class LegacyMigration
{
    public sealed record MigrationResult(bool Migrated, string Reason, string ActiveModeSlug);

    public static async Task<MigrationResult> EnsureCodingAgentDefaultAsync(
        LiuniumApiClient api,
        string packPath,
        CancellationToken ct = default)
    {
        if (!File.Exists(packPath))
            return new MigrationResult(false, $"Coding pack not found at {packPath}.", AgentConfig.DefaultCodingMode);

        var needsInstall = false;
        var needsAdopt = false;
        var reasons = new List<string>();

        Guid? soloModeId = null;
        try
        {
            var modes = LiuniumApiClient.ExtractArray(await api.ListAgentModesAsync(ct).ConfigureAwait(false));
            var solo = modes.FirstOrDefault(m =>
                m.TryGetProperty("slug", out var s) && string.Equals(s.GetString(), "solo", StringComparison.OrdinalIgnoreCase));
            if (solo.ValueKind == JsonValueKind.Object && solo.TryGetProperty("id", out var idEl) && idEl.TryGetGuid(out var gid))
                soloModeId = gid;
            else
            {
                needsInstall = true;
                reasons.Add("missing 'solo' mode");
            }
        }
        catch
        {
            needsInstall = true;
            reasons.Add("failed to list agent modes");
        }

        Guid? coderAgentId = null;
        try
        {
            var agents = LiuniumApiClient.ExtractArray(await api.ListAgentsAsync(ct).ConfigureAwait(false));
            var coder = agents.FirstOrDefault(a =>
                a.TryGetProperty("slug", out var s) && string.Equals(s.GetString(), "coder", StringComparison.OrdinalIgnoreCase));
            if (coder.ValueKind == JsonValueKind.Object && coder.TryGetProperty("id", out var idEl) && idEl.TryGetGuid(out var gid))
                coderAgentId = gid;
            else
            {
                needsInstall = true;
                reasons.Add("missing 'coder' agent");
            }

            var defaults = await api.GetWorkspaceDefaultsAsync(ct).ConfigureAwait(false);
            var defaultModeId = defaults.TryGetProperty("default_agent_mode_id", out var dm) && dm.ValueKind == JsonValueKind.String && dm.TryGetGuid(out var dmg) ? dmg : (Guid?)null;
            var defaultAgentId = defaults.TryGetProperty("default_agent_definition_id", out var da) && da.ValueKind == JsonValueKind.String && da.TryGetGuid(out var dag) ? dag : (Guid?)null;

            if (defaultModeId is null || (soloModeId.HasValue && defaultModeId != soloModeId))
            {
                needsAdopt = true;
                reasons.Add("workspace default mode is not 'solo'");
            }
            if (defaultAgentId is null || (coderAgentId.HasValue && defaultAgentId != coderAgentId))
            {
                needsAdopt = true;
                reasons.Add("workspace default agent is not 'coder'");
            }
        }
        catch
        {
            needsAdopt = true;
            reasons.Add("workspace defaults missing or legacy");
        }

        if (!needsInstall && !needsAdopt)
            return new MigrationResult(false, "Already using coding-first solo/coder default.", AgentConfig.DefaultCodingMode);

        // Install or update coding-agent-pack.json via the official preview/apply/adopt-defaults pipeline.
        var manifestJson = await File.ReadAllTextAsync(packPath, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(manifestJson);
        var manifest = doc.RootElement.Clone();
        var envelope = CreatePackEnvelope(manifest);

        var preview = await api.PreviewAgentPackAsync(envelope, ct).ConfigureAwait(false);
        var packId = preview.GetProperty("pack_id").GetString() ?? "liunium.coding.pack";
        var previewId = preview.GetProperty("preview_id").GetString() ?? string.Empty;
        var revision = preview.TryGetProperty("expected_revision", out var revEl) && revEl.ValueKind == JsonValueKind.Number
            ? revEl.GetInt64()
            : (long?)null;

        await api.ApplyAgentPackAsync(packId, previewId, envelope, revision, ct).ConfigureAwait(false);
        await api.AdoptAgentPackDefaultsAsync(packId, ct).ConfigureAwait(false);

        return new MigrationResult(true, string.Join("; ", reasons), AgentConfig.DefaultCodingMode);
    }

    private static readonly JsonSerializerOptions PackJsonOptions = new(JsonSerializerDefaults.Web);

    public static object CreatePackEnvelope(JsonElement manifest)
    {
        var dto = JsonSerializer.Deserialize<Liunium.Contracts.Dtos.AgentPackManifestDto>(manifest.GetRawText(), PackJsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize AgentPackManifestDto.");
        var normalized = JsonSerializer.SerializeToElement(dto, PackJsonOptions);
        var canonicalBytes = CanonicalizeJson(normalized);
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(canonicalBytes)).ToLowerInvariant();
        return new
        {
            manifest = normalized,
            integrity = new
            {
                algorithm = "sha256",
                digest
            }
        };
    }

    private static byte[] CanonicalizeJson(JsonElement value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, SkipValidation = false }))
            WriteCanonical(writer, value);
        return stream.ToArray();
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteCanonical(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                    WriteCanonical(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(value.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(value.GetRawText(), skipInputValidation: true);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
        }
    }

    /// <summary>
    /// Cleans stale wish-planner/experts-core entries in agent.json and reports whether legacy TOML projection files exist.
    /// </summary>
    public static (bool ConfigMigrated, bool HadLegacyToml) CleanLegacyConfigArtifacts(string dataRoot)
    {
        var before = File.Exists(AgentPaths.ConfigFile(dataRoot))
            ? File.ReadAllText(AgentPaths.ConfigFile(dataRoot))
            : string.Empty;
        var cfg = AgentConfig.Load(dataRoot);
        var configMigrated = AgentConfig.IsLegacyWishPlannerMode(cfg.DefaultMode)
            || before.Contains("experts-core", StringComparison.OrdinalIgnoreCase)
            || before.Contains("experts-full", StringComparison.OrdinalIgnoreCase);

        if (AgentConfig.IsLegacyWishPlannerMode(cfg.DefaultMode))
        {
            cfg.DefaultMode = AgentConfig.DefaultCodingMode;
            cfg.Save(dataRoot);
            configMigrated = true;
        }

        var agentsToml = Path.Combine(dataRoot, "config", "agents.toml");
        var hadLegacyToml = false;
        if (File.Exists(agentsToml))
        {
            var toml = File.ReadAllText(agentsToml);
            if (toml.Contains("wish-planner", StringComparison.OrdinalIgnoreCase)
                && toml.Contains("experts-core", StringComparison.OrdinalIgnoreCase))
            {
                hadLegacyToml = true;
            }
        }

        return (configMigrated, hadLegacyToml);
    }
}
