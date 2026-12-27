using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiuniumAgent.Core;

public sealed record ProviderWriteRequest
{
    [JsonPropertyName("driver")]
    public string? Driver { get; init; }

    [JsonPropertyName("protocol")]
    public string? Protocol { get; init; }

    [JsonPropertyName("channel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Channel { get; init; }

    [JsonPropertyName("display_name")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("connection_kind")]
    public string? ConnectionKind { get; init; }

    [JsonPropertyName("base_url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BaseUrl { get; init; }

    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }

    [JsonPropertyName("models")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Models { get; init; }

    [JsonPropertyName("api_key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ApiKey { get; init; }

    [JsonPropertyName("clear_api_key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ClearApiKey { get; init; }

    [JsonPropertyName("headers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    [JsonPropertyName("timeout_seconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TimeoutSeconds { get; init; }

    [JsonPropertyName("default_variant")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultVariant { get; init; }

    [JsonPropertyName("model_parameters")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? ModelParameters { get; init; }

    [JsonPropertyName("model_profiles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? ModelProfiles { get; init; }

    [JsonPropertyName("image_input")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? ImageInput { get; init; }

    [JsonPropertyName("capabilities")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Capabilities { get; init; }

    [JsonPropertyName("binary_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BinaryPath { get; init; }

    [JsonPropertyName("home_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HomePath { get; init; }

    [JsonPropertyName("server_url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ServerUrl { get; init; }

    [JsonPropertyName("launch_args")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LaunchArgs { get; init; }

    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }
}

/// <summary>
/// Typed HTTP + SSE client strictly communicating through Liunium v0.1.0's /api/v1 surface.
/// Never bypasses the kernel to call models or mutate workspace files directly.
/// </summary>
public sealed class LiuniumApiClient : IDisposable
{
    public const string HostControlHeader = "X-Tinadec-Host-Control";
    public const string StorageScopeHeader = "X-Tinadec-Storage-Id";

    /// <summary>Per-request timeout for non-streaming calls. Streaming calls are unbounded.</summary>
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(120);

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _baseUrl;
    private readonly string? _hostToken;
    private readonly string? _defaultStorageId;

    public string BaseUrl => _baseUrl;

    public LiuniumApiClient(string baseUrl, string? hostControlToken = null, HttpClient? httpClient = null, string? defaultStorageId = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _hostToken = hostControlToken;
        // The timeout is applied per non-streaming request instead of on HttpClient itself, because
        // HttpClient.Timeout also runs while response content is being streamed and would silently
        // terminate long-lived SSE run streams.
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _defaultStorageId = defaultStorageId;
    }

    public LiuniumApiClient WithStorageScope(string? storageId) =>
        new(_baseUrl, _hostToken, _http, storageId);

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, object? body = null, string? ifMatch = null, string? storageId = null, string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(method, $"{_baseUrl}{path}");
        if (!string.IsNullOrEmpty(_hostToken))
            req.Headers.TryAddWithoutValidation(HostControlHeader, _hostToken);
        var scope = storageId ?? _defaultStorageId;
        if (!string.IsNullOrEmpty(scope))
            req.Headers.TryAddWithoutValidation(StorageScopeHeader, scope);
        if (!string.IsNullOrEmpty(ifMatch))
            req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (!string.IsNullOrEmpty(idempotencyKey))
            req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (body is not null)
            req.Content = JsonContent.Create(body);
        return req;
    }

    private async Task<HttpResponseMessage> SendBoundedAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultRequestTimeout);
        return await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
    }

    public async Task<JsonElement> GetJsonAsync(string path, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, path);
        using var resp = await SendBoundedAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonOrThrowAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> PostJsonAsync(string path, object? body = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, path, body);
        using var resp = await SendBoundedAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonOrThrowAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> PutJsonAsync(string path, object? body = null, string? ifMatch = null, CancellationToken ct = default, string? idempotencyKey = null)
    {
        using var req = CreateRequest(HttpMethod.Put, path, body, ifMatch, idempotencyKey: idempotencyKey);
        using var resp = await SendBoundedAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonOrThrowAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> PatchJsonAsync(string path, object? body = null, string? ifMatch = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Patch, path, body, ifMatch);
        using var resp = await SendBoundedAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonOrThrowAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string path, string? ifMatch = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Delete, path, ifMatch: ifMatch);
        using var resp = await SendBoundedAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new LiuniumApiException((int)resp.StatusCode, raw);
        }
    }

    // ── Health & Readiness ─────────────────────────────────────────────────────

    public Task<JsonElement> GetHealthAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/health", ct);

    public Task<JsonElement> GetReadinessAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/readiness", ct);

    public Task<JsonElement> GetToolLayerReadinessAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/tool-layer-readiness", ct);

    // ── Models, Providers, Protocols, Harnesses, Routes & Health ───────────────

    public Task<JsonElement> GetProviderTemplatesAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/model-provider-templates", ct);

    public Task<JsonElement> ListProvidersAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/model-providers", ct);

    public Task<JsonElement> CreateProviderAsync(ProviderWriteRequest request, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/model-providers", request, ct);

    public Task<JsonElement> CreateProviderAsync(
        string displayName,
        string baseUrl,
        string model,
        string apiKey,
        string driver = "openai",
        string protocol = "openai-chat",
        IReadOnlyDictionary<string, string>? headers = null,
        int? timeoutSeconds = null,
        string? defaultVariant = null,
        CancellationToken ct = default) =>
        CreateProviderAsync(new ProviderWriteRequest
        {
            Driver = driver,
            Protocol = protocol,
            DisplayName = displayName,
            ConnectionKind = "api-key",
            BaseUrl = baseUrl,
            Model = model,
            ApiKey = apiKey,
            Headers = headers,
            TimeoutSeconds = timeoutSeconds,
            DefaultVariant = defaultVariant,
            Enabled = true
        }, ct);

    public async Task<JsonElement> UpdateProviderAsync(
        Guid id,
        ProviderWriteRequest request,
        string? ifMatch = null,
        bool force = false,
        CancellationToken ct = default)
    {
        var path = $"/api/v1/model-providers/{id}" + (force ? "?force=true" : string.Empty);
        var rev = ifMatch;
        if (string.IsNullOrEmpty(rev))
            rev = await FetchProviderRevisionAsync(id, ct).ConfigureAwait(false);
        try
        {
            return await PutJsonAsync(path, request, rev, ct).ConfigureAwait(false);
        }
        catch (LiuniumApiException ex) when (ex.StatusCode is 412 or 428)
        {
            rev = await FetchProviderRevisionAsync(id, ct).ConfigureAwait(false);
            return await PutJsonAsync(path, request, rev, ct).ConfigureAwait(false);
        }
    }

    public async Task DeleteProviderAsync(Guid id, string? ifMatch = null, bool force = false, CancellationToken ct = default)
    {
        var path = $"/api/v1/model-providers/{id}" + (force ? "?force=true" : string.Empty);
        var rev = ifMatch;
        if (string.IsNullOrEmpty(rev))
            rev = await FetchProviderRevisionAsync(id, ct).ConfigureAwait(false);
        try
        {
            await DeleteAsync(path, rev, ct).ConfigureAwait(false);
        }
        catch (LiuniumApiException ex) when (ex.StatusCode is 412 or 428)
        {
            rev = await FetchProviderRevisionAsync(id, ct).ConfigureAwait(false);
            await DeleteAsync(path, rev, ct).ConfigureAwait(false);
        }
    }

    public Task<JsonElement> ProbeProviderAsync(Guid id, string? model = null, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/model-providers/{id}/probe", model is null ? new { } : new { model }, ct);

    public Task<JsonElement> RefreshProviderModelsAsync(Guid id, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/model-providers/{id}/models/refresh", new { }, ct);

    public Task<JsonElement> DiscoverHarnessesAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/model-providers/harnesses/discover", ct);

    public Task<JsonElement> ConnectHarnessAsync(object payload, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/model-providers/harnesses/connect", payload, ct);

    public Task<JsonElement> ListRoutesAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/model-routes", ct);

    public async Task<JsonElement> SetRouteCandidatesAsync(string purpose, IEnumerable<(Guid ProviderId, string Model)> candidates, CancellationToken ct = default)
    {
        var payload = new
        {
            candidates = candidates.Select((c, i) => new { provider_instance_id = c.ProviderId, model = c.Model, position = i }).ToArray()
        };
        var path = $"/api/v1/model-routes/{Uri.EscapeDataString(purpose)}";
        try
        {
            return await PutJsonAsync(path, payload, ct: ct).ConfigureAwait(false);
        }
        catch (LiuniumApiException ex) when (ex.StatusCode is 412 or 428)
        {
            var routes = ExtractArray(await ListRoutesAsync(ct).ConfigureAwait(false));
            var existing = routes.FirstOrDefault(r =>
                r.TryGetProperty("purpose", out var p) && string.Equals(p.GetString(), purpose, StringComparison.OrdinalIgnoreCase));
            var rev = existing.ValueKind == JsonValueKind.Object && existing.TryGetProperty("revision", out var revEl)
                ? revEl.ToString()
                : "0";
            return await PutJsonAsync(path, payload, ifMatch: rev, ct: ct).ConfigureAwait(false);
        }
    }

    public Task<JsonElement> PreviewModelResolutionAsync(string routePurpose, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/model-resolution/preview", new
        {
            strategy = new { kind = "route", route_purpose = routePurpose }
        }, ct);

    public Task<JsonElement> ListModelInvocationsAsync(int limit = 20, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/model-invocations?limit={limit}", ct);

    public Task<JsonElement> GetModelHealthAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/model-health", ct);

    public Task<JsonElement> ResetModelHealthAsync(Guid? providerInstanceId = null, string? model = null, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/model-health/reset", new { provider_instance_id = providerInstanceId, model }, ct);

    public Task<JsonElement> GetModelCatalogAsync(bool includeDisabled = false, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/model-catalog?include_disabled={(includeDisabled ? "true" : "false")}", ct);

    // ── Agent Packs, Workspace Defaults, Modes, Projects & Sessions ───────────

    public Task<JsonElement> ListAgentsAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/agents", ct);

    public Task<JsonElement> GetWorkspaceDefaultsAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/workspace-defaults", ct);

    public Task<JsonElement> PreviewAgentPackAsync(object envelope, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/agent-packs/install-preview", envelope, ct);

    public Task<JsonElement> ApplyAgentPackAsync(string packId, string previewId, object envelope, long? expectedRevision = null, CancellationToken ct = default, string? idempotencyKey = null) =>
        PutJsonAsync($"/api/v1/agent-packs/{Uri.EscapeDataString(packId)}", new
        {
            preview_id = previewId,
            envelope
        }, ifMatch: expectedRevision?.ToString(), ct: ct, idempotencyKey: idempotencyKey ?? $"pack-apply-{packId}-{previewId}");

    public Task<JsonElement> AdoptAgentPackDefaultsAsync(string packId, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/agent-packs/{Uri.EscapeDataString(packId)}/adopt-defaults", new { }, ct);

    public Task<JsonElement> ListAgentModesAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/agent-modes", ct);

    public Task<JsonElement> GetAgentModeVersionsAsync(Guid modeId, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/agent-modes/{modeId}/versions", ct);

    public async Task<Guid> ResolvePublishedModeVersionIdAsync(string modeSlug, CancellationToken ct = default)
    {
        var modes = await ListAgentModesAsync(ct).ConfigureAwait(false);
        var list = ExtractArray(modes);
        foreach (var m in list)
        {
            var slug = m.TryGetProperty("slug", out var s) ? s.GetString() : null;
            if (!string.Equals(slug, modeSlug, StringComparison.OrdinalIgnoreCase)) continue;

            if (m.TryGetProperty("latest_published_mode_version_id", out var lpv) && lpv.ValueKind == JsonValueKind.String && lpv.TryGetGuid(out var lpvg))
                return lpvg;

            if (m.TryGetProperty("published_version_id", out var pv) && pv.ValueKind == JsonValueKind.String && pv.TryGetGuid(out var pvg))
                return pvg;

            if (m.TryGetProperty("id", out var idEl) && idEl.TryGetGuid(out var modeId))
            {
                var versions = await GetAgentModeVersionsAsync(modeId, ct).ConfigureAwait(false);
                var published = ExtractArray(versions)
                    .Where(v => v.TryGetProperty("status", out var st) && st.GetString() == "published")
                    .OrderByDescending(v => v.TryGetProperty("version", out var vn) && vn.ValueKind == JsonValueKind.Number ? vn.GetInt32() : 0)
                    .FirstOrDefault();
                if (published.ValueKind == JsonValueKind.Object && published.TryGetProperty("id", out var vid) && vid.TryGetGuid(out var vidg))
                    return vidg;
            }
        }
        throw new InvalidOperationException($"Published mode '{modeSlug}' not found. Ensure coding-agent-pack.json is installed.");
    }

    public Task<JsonElement> CreateProjectAsync(string name, string workspacePath, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/projects", new { name, path = AgentPaths.CanonicalizePath(workspacePath) }, ct);

    public Task<JsonElement> ListProjectsAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/projects", ct);

    public Task<JsonElement> CreateSessionAsync(Guid projectId, string title, Guid modeVersionId, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/sessions", new { project_id = projectId, title, mode_version_id = modeVersionId }, ct);

    public Task<JsonElement> ListSessionsAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/sessions", ct);

    public Task<JsonElement> UpdateSessionAsync(Guid sessionId, object patch, CancellationToken ct = default) =>
        PatchJsonAsync($"/api/v1/sessions/{sessionId}", patch, ct: ct);

    public Task<JsonElement> ArchiveSessionAsync(Guid sessionId, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/sessions/{sessionId}/archive", new { }, ct);

    public Task<JsonElement> TrashSessionAsync(Guid sessionId, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/sessions/{sessionId}/trash", new { }, ct);

    public Task<JsonElement> ListSessionMessagesAsync(Guid sessionId, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/sessions/{sessionId}/messages", ct);

    // ── Interactions, Runs & SSE Stream ────────────────────────────────────────

    public Task<JsonElement> SubmitInteractionAsync(Guid sessionId, string text, string? clientRequestId = null, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/sessions/{sessionId}/interactions", new
        {
            content = text,
            client_request_id = clientRequestId ?? $"cli-{Guid.NewGuid():N}"
        }, ct);

    public Task<JsonElement> GetRunOrchestrationAsync(Guid runId, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/runs/{runId}/orchestration", ct);

    public Task<JsonElement> GetRunTeammatesAsync(Guid runId, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/runs/{runId}/teammates", ct);

    public Task<JsonElement> GetRunReplayAsync(Guid runId, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/runs/{runId}/replay", ct);

    public Task<JsonElement> CancelRunAsync(Guid runId, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/runs/{runId}/control", new { action = "cancel" }, ct);

    public async IAsyncEnumerable<SseEvent> StreamRunEventsAsync(
        Guid runId,
        long? afterSeq = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var query = afterSeq.HasValue ? $"?after_seq={afterSeq.Value}" : string.Empty;
        using var req = CreateRequest(HttpMethod.Get, $"/api/v1/runs/{runId}/stream{query}");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (afterSeq.HasValue)
            req.Headers.TryAddWithoutValidation("Last-Event-ID", afterSeq.Value.ToString());

        // No client-side request timeout here: an SSE run stream legitimately lives for the whole run.
        // Cancellation (run end, user abort) is driven by the caller's token.
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new LiuniumApiException((int)resp.StatusCode, err);
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await foreach (var ev in SseEventParser.ParseAsync(stream, ct).ConfigureAwait(false))
        {
            yield return ev;
        }
    }

    // ── Approvals ──────────────────────────────────────────────────────────────

    public Task<JsonElement> ListApprovalsAsync(string? status = "pending", Guid? runId = null, CancellationToken ct = default)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(status)) qs.Add($"status={Uri.EscapeDataString(status)}");
        if (runId.HasValue) qs.Add($"run_id={runId.Value}");
        var query = qs.Count > 0 ? "?" + string.Join('&', qs) : string.Empty;
        return GetJsonAsync($"/api/v1/approvals{query}", ct);
    }

    public Task<JsonElement> DecideApprovalAsync(Guid approvalId, string decision, string? reason = null, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/approvals/{approvalId}/decision", new { decision, reason }, ct);

    // ── TinaChat (Explicit /wish Planning -> Intent Handoff) ──────────────────

    public Task<JsonElement> RegisterTinaChatParticipantAsync(object payload, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/tina-chat/participants", payload, ct);

    public Task<JsonElement> CreateTinaChatConversationAsync(object payload, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/tina-chat/conversations", payload, ct);

    public Task<JsonElement> ProposeTinaChatIntentAsync(Guid conversationId, object payload, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/tina-chat/conversations/{conversationId}/intents", payload, ct);

    public Task<JsonElement> DecideTinaChatIntentAsync(Guid conversationId, Guid intentId, object payload, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/tina-chat/conversations/{conversationId}/intents/{intentId}/decision", payload, ct);

    public Task<JsonElement> ExecuteTinaChatIntentAsync(Guid conversationId, Guid intentId, object payload, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/tina-chat/conversations/{conversationId}/intents/{intentId}/execute", payload, ct);

    // ── MCP & Skills ───────────────────────────────────────────────────────────

    public Task<JsonElement> ListMcpServersAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/mcp/servers", ct);

    public Task<JsonElement> ListToolMcpServersAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/tools/mcp/servers", ct);

    public Task<JsonElement> TestMcpServerAsync(Guid resourceId, CancellationToken ct = default) =>
        PostJsonAsync($"/api/v1/tools/mcp/servers/{resourceId}/test", new { }, ct);

    public Task<JsonElement> SetMcpServerEnabledAsync(Guid resourceId, bool enabled, string? ifMatch = null, CancellationToken ct = default) =>
        PatchJsonAsync($"/api/v1/tools/mcp/servers/{resourceId}/enabled", new { enabled }, ifMatch, ct);

    public Task<JsonElement> ListSkillsAsync(bool includeBuiltins = true, CancellationToken ct = default) =>
        GetJsonAsync($"/api/v1/tools/skills?include_builtins={(includeBuiltins ? "true" : "false")}", ct);

    // ── Helpers ────────────────────────────────────────────────────────────────

    private async Task<string> FetchProviderRevisionAsync(Guid id, CancellationToken ct)
    {
        var providers = ExtractArray(await ListProvidersAsync(ct).ConfigureAwait(false));
        var existing = providers.FirstOrDefault(p =>
            p.TryGetProperty("id", out var pid) && pid.TryGetGuid(out var gid) && gid == id);
        return existing.ValueKind == JsonValueKind.Object && existing.TryGetProperty("revision", out var revEl)
            ? revEl.ToString()
            : "0";
    }

    public static IReadOnlyList<JsonElement> ExtractArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root.EnumerateArray().ToList();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            return items.EnumerateArray().ToList();
        return [];
    }

    private static async Task<JsonElement> ReadJsonOrThrowAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new LiuniumApiException((int)resp.StatusCode, raw);

        if (string.IsNullOrWhiteSpace(raw))
        {
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }

        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    public void Dispose()
    {
        // Only dispose the transport when this instance created it: injected clients and
        // WithStorageScope siblings share one HttpClient and must stay usable after a sibling is disposed.
        if (_ownsHttpClient)
            _http.Dispose();
    }
}

public sealed class LiuniumApiException : Exception
{
    public int StatusCode { get; }
    public string ResponseBody { get; }
    public string? ErrorCode { get; }

    public LiuniumApiException(int statusCode, string responseBody)
        : base($"Liunium API returned HTTP {statusCode}: {responseBody}")
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("code", out var c)
                && c.ValueKind == JsonValueKind.String)
            {
                ErrorCode = c.GetString();
            }
        }
        catch { }
    }
}
