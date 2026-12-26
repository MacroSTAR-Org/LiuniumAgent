using System.Globalization;
using System.Text.Encodings.Web;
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
        var revision = preview.TryGetProperty("revision", out var revEl) && revEl.ValueKind == JsonValueKind.Number
            ? revEl.GetInt64()
            : preview.TryGetProperty("expected_revision", out var expEl) && expEl.ValueKind == JsonValueKind.Number
                ? expEl.GetInt64()
                : (long?)null;

        await api.ApplyAgentPackAsync(packId, previewId, envelope, revision, ct).ConfigureAwait(false);
        await api.AdoptAgentPackDefaultsAsync(packId, ct).ConfigureAwait(false);

        return new MigrationResult(true, string.Join("; ", reasons), AgentConfig.DefaultCodingMode);
    }

    private static readonly JsonSerializerOptions PackJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonWriterOptions CanonicalWriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
        SkipValidation = false
    };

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
        using (var writer = new Utf8JsonWriter(stream, CanonicalWriterOptions))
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
                writer.WriteRawValue(FormatCanonicalNumber(value), skipInputValidation: true);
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

    private static string FormatCanonicalNumber(JsonElement value)
    {
        if (value.TryGetInt64(out var integer) && Math.Abs((double)integer) <= 9007199254740991d)
            return integer.ToString(CultureInfo.InvariantCulture);
        var number = value.GetDouble();
        if (!double.IsFinite(number))
            throw new InvalidOperationException("Manifest numbers must be finite IEEE-754 values.");
        if (number == 0d) return "0";
        var negative = number < 0;
        var raw = Math.Abs(number).ToString("R", CultureInfo.InvariantCulture).ToUpperInvariant();
        var exponentIndex = raw.IndexOf('E');
        var exponent = exponentIndex >= 0 ? int.Parse(raw[(exponentIndex + 1)..], CultureInfo.InvariantCulture) : 0;
        var mantissa = exponentIndex >= 0 ? raw[..exponentIndex] : raw;
        var dotIndex = mantissa.IndexOf('.');
        var fractionalDigits = dotIndex >= 0 ? mantissa.Length - dotIndex - 1 : 0;
        var significant = mantissa.Replace(".", string.Empty, StringComparison.Ordinal).TrimStart('0');
        var trailingZeros = significant.Length - significant.TrimEnd('0').Length;
        var digits = significant.TrimEnd('0');
        if (digits.Length == 0) return "0";
        var scientificExponent = exponent - fractionalDigits + trailingZeros + digits.Length - 1;
        string formatted;
        if (scientificExponent >= -6 && scientificExponent < 21)
        {
            var decimalPosition = scientificExponent + 1;
            formatted = decimalPosition <= 0
                ? "0." + new string('0', -decimalPosition) + digits
                : decimalPosition >= digits.Length
                    ? digits + new string('0', decimalPosition - digits.Length)
                    : digits[..decimalPosition] + "." + digits[decimalPosition..];
        }
        else
        {
            var coefficient = digits.Length == 1 ? digits : digits[0] + "." + digits[1..];
            formatted = coefficient + "e" + (scientificExponent >= 0 ? "+" : string.Empty) + scientificExponent.ToString(CultureInfo.InvariantCulture);
        }
        return negative ? "-" + formatted : formatted;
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
