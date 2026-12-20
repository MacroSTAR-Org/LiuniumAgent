using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace LiuniumAgent.Core;

/// <summary>
/// Typed HTTP + SSE client strictly communicating through Liunium v0.1.0's /api/v1 surface.
/// Never bypasses the kernel to call models or mutate workspace files directly.
/// </summary>
public sealed class LiuniumApiClient : IDisposable
{
    public const string HostControlHeader = "X-Tinadec-Host-Control";
    public const string StorageScopeHeader = "X-Tinadec-Storage-Id";

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string? _hostToken;
    private readonly string? _defaultStorageId;

    public string BaseUrl => _baseUrl;

    public LiuniumApiClient(string baseUrl, string? hostControlToken = null, HttpClient? httpClient = null, string? defaultStorageId = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _hostToken = hostControlToken;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        _defaultStorageId = defaultStorageId;
    }

    public LiuniumApiClient WithStorageScope(string? storageId) =>
        new(_baseUrl, _hostToken, _http, storageId);

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, object? body = null, string? ifMatch = null, string? storageId = null)
    {
        var req = new HttpRequestMessage(method, $"{_baseUrl}{path}");
        if (!string.IsNullOrEmpty(_hostToken))
            req.Headers.TryAddWithoutValidation(HostControlHeader, _hostToken);
        var scope = storageId ?? _defaultStorageId;
        if (!string.IsNullOrEmpty(scope))
            req.Headers.TryAddWithoutValidation(StorageScopeHeader, scope);
        if (!string.IsNullOrEmpty(ifMatch))
            req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (body is not null)
            req.Content = JsonContent.Create(body);
        return req;
    }

    public async Task<JsonElement> GetJsonAsync(string path, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, path);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonOrThrowAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> PostJsonAsync(string path, object? body = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, path, body);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonOrThrowAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<JsonElement> PutJsonAsync(string path, object? body = null, string? ifMatch = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Put, path, body, ifMatch);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return await ReadJsonOrThrowAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string path, string? ifMatch = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Delete, path, ifMatch: ifMatch);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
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

    // ── Models, Providers & Routes ─────────────────────────────────────────────

    public Task<JsonElement> ListProvidersAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/model-providers", ct);

    public Task<JsonElement> CreateProviderAsync(
        string displayName,
        string baseUrl,
        string model,
        string apiKey,
        string driver = "openai",
        string protocol = "openai-chat",
        CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/model-providers", new
        {
            driver,
            protocol,
            display_name = displayName,
            connection_kind = "api-key",
            base_url = baseUrl,
            model,
            api_key = apiKey,
            enabled = true
        }, ct);

    public Task<JsonElement> ListRoutesAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/model-routes", ct);

    public async Task<JsonElement> SetRouteCandidatesAsync(string purpose, IEnumerable<(Guid ProviderId, string Model)> candidates, CancellationToken ct = default)
    {
        var payload = new
        {
            candidates = candidates.Select(c => new { provider_instance_id = c.ProviderId, model = c.Model }).ToArray()
        };
        var path = $"/api/v1/model-routes/{Uri.EscapeDataString(purpose)}";
        try
        {
            return await PutJsonAsync(path, payload, ct: ct).ConfigureAwait(false);
        }
        catch (LiuniumApiException ex) when (ex.StatusCode == 428)
        {
            // Fetch current numeric revision for If-Match and retry once.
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

    // ── Modes, Projects & Sessions ─────────────────────────────────────────────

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
        throw new InvalidOperationException($"Published mode '{modeSlug}' not found. Ensure experts-agent-pack.json is loaded.");
    }

    public Task<JsonElement> CreateProjectAsync(string name, string workspacePath, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/projects", new { name, path = AgentPaths.CanonicalizePath(workspacePath) }, ct);

    public Task<JsonElement> ListProjectsAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/projects", ct);

    public Task<JsonElement> CreateSessionAsync(Guid projectId, string title, Guid modeVersionId, CancellationToken ct = default) =>
        PostJsonAsync("/api/v1/sessions", new { project_id = projectId, title, mode_version_id = modeVersionId }, ct);

    public Task<JsonElement> ListSessionsAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/sessions", ct);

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

    // ── TinaChat (Wish Planning -> Intent Handoff) ─────────────────────────────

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

    // ── MCP ────────────────────────────────────────────────────────────────────

    public Task<JsonElement> ListMcpServersAsync(CancellationToken ct = default) =>
        GetJsonAsync("/api/v1/mcp/servers", ct);

    // ── Helpers ────────────────────────────────────────────────────────────────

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

    public void Dispose() => _http.Dispose();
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
