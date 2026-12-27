import { parseSseStream } from "./sse";
import type {
  AgentMode,
  AgentTemplate,
  ApprovalRequest,
  FileReadResponse,
  FileSearchResponse,
  FileTreeResponse,
  HarnessCandidate,
  InteractionResponse,
  KernelHealth,
  McpServer,
  ModelCatalogResponse,
  ModelHealthSnapshot,
  ModelInvocation,
  ModelProvider,
  ModelRoute,
  ModelRouteCandidate,
  PreviewDiffRequest,
  ProjectInfo,
  ProviderProbeResult,
  ProviderWriteInput,
  PtySessionInfo,
  ReadinessReceipt,
  RunOrchestration,
  SessionInfo,
  SessionMessage,
  SkillResource,
  SseEvent,
  SymbolSearchResponse,
  TaskNodeRecord,
  ToolExecutionRecord,
  ToolLayerReadiness,
  VcsDiffResponse,
  VcsStatusResponse,
} from "./types";

export const HOST_CONTROL_HEADER = "X-Tinadec-Host-Control";
export const STORAGE_SCOPE_HEADER = "X-Tinadec-Storage-Id";

export class LiuniumApiError extends Error {
  readonly status: number;
  readonly body: string;
  readonly code?: string;

  constructor(status: number, body: string) {
    super(`Liunium API returned HTTP ${status}: ${body}`);
    this.name = "LiuniumApiError";
    this.status = status;
    this.body = body;
    try {
      const parsed = JSON.parse(body);
      if (parsed && typeof parsed.code === "string") {
        this.code = parsed.code;
      }
    } catch {
      // non-JSON body
    }
  }
}

export type FetchLike = (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>;

export interface LiuniumClientOptions {
  baseUrl: string;
  hostControlToken?: string;
  storageId?: string;
  fetchImpl?: FetchLike;
}

export function extractArray<T>(root: unknown): T[] {
  if (Array.isArray(root)) return root as T[];
  if (root && typeof root === "object") {
    for (const key of ["items", "entries", "servers", "skills", "agents", "modes", "runs"]) {
      const val = (root as Record<string, unknown>)[key];
      if (Array.isArray(val)) return val as T[];
    }
  }
  return [];
}

export class LiuniumClient {
  readonly baseUrl: string;
  private readonly hostControlToken?: string;
  private readonly storageId?: string;
  private readonly fetchImpl: FetchLike;

  constructor(options: LiuniumClientOptions) {
    this.baseUrl = options.baseUrl.replace(/\/+$/, "");
    this.hostControlToken = options.hostControlToken;
    this.storageId = options.storageId;
    this.fetchImpl = options.fetchImpl ?? fetch;
  }

  withStorageScope(storageId?: string): LiuniumClient {
    return new LiuniumClient({
      baseUrl: this.baseUrl,
      hostControlToken: this.hostControlToken,
      storageId,
      fetchImpl: this.fetchImpl,
    });
  }

  private headers(extra?: Record<string, string>): Record<string, string> {
    const h: Record<string, string> = { ...(extra ?? {}) };
    if (this.hostControlToken) h[HOST_CONTROL_HEADER] = this.hostControlToken;
    if (this.storageId) h[STORAGE_SCOPE_HEADER] = this.storageId;
    return h;
  }

  async requestJson<T>(
    method: string,
    path: string,
    body?: unknown,
    extraHeaders?: Record<string, string>,
    signal?: AbortSignal,
  ): Promise<T> {
    const hdrs = this.headers(
      body !== undefined
        ? { "Content-Type": "application/json", ...(extraHeaders ?? {}) }
        : extraHeaders,
    );
    const resp = await this.fetchImpl(`${this.baseUrl}${path}`, {
      method,
      headers: hdrs,
      body: body !== undefined ? JSON.stringify(body) : undefined,
      signal,
    });
    const raw = await resp.text();
    if (!resp.ok) {
      throw new LiuniumApiError(resp.status, raw);
    }
    if (!raw.trim()) return {} as T;
    return JSON.parse(raw) as T;
  }

  // ── Kernel Health & Readiness ─────────────────────────────────────────────

  getHealth(signal?: AbortSignal) {
    return this.requestJson<KernelHealth>("GET", "/api/v1/health", undefined, undefined, signal);
  }

  getReadiness(signal?: AbortSignal) {
    return this.requestJson<ReadinessReceipt>("GET", "/api/v1/readiness", undefined, undefined, signal);
  }

  getToolLayerReadiness(signal?: AbortSignal) {
    return this.requestJson<ToolLayerReadiness>("GET", "/api/v1/tool-layer-readiness", undefined, undefined, signal);
  }

  // ── Modes, Agents, Projects & Sessions ────────────────────────────────────

  async listAgentModes(signal?: AbortSignal): Promise<AgentMode[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/agent-modes", undefined, undefined, signal);
    return extractArray<AgentMode>(res);
  }

  async listAgents(signal?: AbortSignal): Promise<AgentTemplate[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/agents", undefined, undefined, signal);
    return extractArray<AgentTemplate>(res);
  }

  async resolvePublishedModeVersionId(slug: string, signal?: AbortSignal): Promise<string> {
    const modes = await this.listAgentModes(signal);
    const mode = modes.find((m) => m.slug.toLowerCase() === slug.toLowerCase());
    if (!mode) throw new Error(`Published mode '${slug}' not found.`);
    if (mode.latest_published_mode_version_id) return mode.latest_published_mode_version_id;
    if (mode.published_version_id) return mode.published_version_id;
    const versionsRaw = await this.requestJson<unknown>(
      "GET",
      `/api/v1/agent-modes/${mode.id}/versions`,
      undefined,
      undefined,
      signal,
    );
    const published = extractArray<{ id: string; status: string; version: number }>(versionsRaw)
      .filter((v) => v.status === "published")
      .sort((a, b) => (b.version ?? 0) - (a.version ?? 0))[0];
    if (!published) throw new Error(`No published version for mode '${slug}'.`);
    return published.id;
  }

  createProject(name: string, path: string, signal?: AbortSignal) {
    return this.requestJson<ProjectInfo>("POST", "/api/v1/projects", { name, path }, undefined, signal);
  }

  async listProjects(signal?: AbortSignal): Promise<ProjectInfo[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/projects", undefined, undefined, signal);
    return extractArray<ProjectInfo>(res);
  }

  createSession(projectId: string, title: string, modeVersionId: string, signal?: AbortSignal) {
    return this.requestJson<SessionInfo>(
      "POST",
      "/api/v1/sessions",
      { project_id: projectId, title, mode_version_id: modeVersionId },
      undefined,
      signal,
    );
  }

  async listSessions(signal?: AbortSignal): Promise<SessionInfo[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/sessions", undefined, undefined, signal);
    return extractArray<SessionInfo>(res);
  }

  getSession(sessionId: string, signal?: AbortSignal) {
    return this.requestJson<SessionInfo>("GET", `/api/v1/sessions/${encodeURIComponent(sessionId)}`, undefined, undefined, signal);
  }

  renameSession(sessionId: string, title: string, signal?: AbortSignal) {
    return this.requestJson<SessionInfo>(
      "PATCH",
      `/api/v1/sessions/${encodeURIComponent(sessionId)}`,
      { title },
      undefined,
      signal,
    );
  }

  trashSession(sessionId: string, signal?: AbortSignal) {
    return this.requestJson<unknown>("POST", `/api/v1/sessions/${encodeURIComponent(sessionId)}/trash`, {}, undefined, signal);
  }

  archiveSession(sessionId: string, signal?: AbortSignal) {
    return this.requestJson<unknown>("POST", `/api/v1/sessions/${encodeURIComponent(sessionId)}/archive`, {}, undefined, signal);
  }

  forkSession(sessionId: string, messageId?: string, title?: string, signal?: AbortSignal) {
    return this.requestJson<SessionInfo>(
      "POST",
      `/api/v1/sessions/${encodeURIComponent(sessionId)}/fork`,
      { ...(messageId ? { message_id: messageId } : {}), ...(title ? { title } : {}) },
      undefined,
      signal,
    );
  }

  async listSessionMessages(sessionId: string, signal?: AbortSignal): Promise<SessionMessage[]> {
    const res = await this.requestJson<unknown>("GET", `/api/v1/sessions/${encodeURIComponent(sessionId)}/messages`, undefined, undefined, signal);
    return extractArray<SessionMessage>(res);
  }

  async getSessionToolExecutions(sessionId: string, signal?: AbortSignal): Promise<ToolExecutionRecord[]> {
    const res = await this.requestJson<unknown>("GET", `/api/v1/sessions/${encodeURIComponent(sessionId)}/tool-executions`, undefined, undefined, signal);
    return extractArray<ToolExecutionRecord>(res);
  }

  async getSessionTaskNodes(sessionId: string, signal?: AbortSignal): Promise<TaskNodeRecord[]> {
    const res = await this.requestJson<unknown>("GET", `/api/v1/sessions/${encodeURIComponent(sessionId)}/task-nodes`, undefined, undefined, signal);
    return extractArray<TaskNodeRecord>(res);
  }

  // ── Interactions, Runs, Teammates & SSE ───────────────────────────────────

  submitInteraction(sessionId: string, content: string, clientRequestId?: string, signal?: AbortSignal) {
    return this.requestJson<InteractionResponse>(
      "POST",
      `/api/v1/sessions/${encodeURIComponent(sessionId)}/interactions`,
      { content, client_request_id: clientRequestId ?? `tui-${crypto.randomUUID()}` },
      undefined,
      signal,
    );
  }

  getRunOrchestration(runId: string, signal?: AbortSignal) {
    return this.requestJson<RunOrchestration>("GET", `/api/v1/runs/${encodeURIComponent(runId)}/orchestration`, undefined, undefined, signal);
  }

  getRunTeammates(runId: string, signal?: AbortSignal) {
    return this.requestJson<unknown>("GET", `/api/v1/runs/${encodeURIComponent(runId)}/teammates`, undefined, undefined, signal);
  }

  steerTeammate(runId: string, handle: string, message: string, signal?: AbortSignal) {
    return this.requestJson<unknown>(
      "POST",
      `/api/v1/runs/${encodeURIComponent(runId)}/teammates/${encodeURIComponent(handle)}/steer`,
      { message },
      undefined,
      signal,
    );
  }

  pauseTeammate(runId: string, handle: string, signal?: AbortSignal) {
    return this.requestJson<unknown>(
      "POST",
      `/api/v1/runs/${encodeURIComponent(runId)}/teammates/${encodeURIComponent(handle)}/pause`,
      {},
      undefined,
      signal,
    );
  }

  resumeTeammate(runId: string, handle: string, signal?: AbortSignal) {
    return this.requestJson<unknown>(
      "POST",
      `/api/v1/runs/${encodeURIComponent(runId)}/teammates/${encodeURIComponent(handle)}/resume`,
      {},
      undefined,
      signal,
    );
  }

  cancelRun(runId: string, signal?: AbortSignal) {
    return this.requestJson<unknown>("POST", `/api/v1/runs/${encodeURIComponent(runId)}/control`, { action: "cancel" }, undefined, signal);
  }

  retryRun(runId: string, signal?: AbortSignal) {
    return this.requestJson<InteractionResponse>("POST", `/api/v1/runs/${encodeURIComponent(runId)}/control`, { action: "retry" }, undefined, signal);
  }

  async *streamRunEvents(
    runId: string,
    afterSeq?: number,
    signal?: AbortSignal,
  ): AsyncGenerator<SseEvent, void, unknown> {
    const query = afterSeq && afterSeq > 0 ? `?after_seq=${afterSeq}` : "";
    const extra: Record<string, string> = { Accept: "text/event-stream" };
    if (afterSeq && afterSeq > 0) extra["Last-Event-ID"] = String(afterSeq);

    const resp = await this.fetchImpl(`${this.baseUrl}/api/v1/runs/${encodeURIComponent(runId)}/stream${query}`, {
      method: "GET",
      headers: this.headers(extra),
      signal,
    });
    if (!resp.ok) {
      throw new LiuniumApiError(resp.status, await resp.text());
    }
    if (!resp.body) throw new Error("SSE response had no body.");
    yield* parseSseStream(resp.body, signal);
  }

  // ── Approvals ─────────────────────────────────────────────────────────────

  async listApprovals(status = "pending", runId?: string, signal?: AbortSignal): Promise<ApprovalRequest[]> {
    const qs = new URLSearchParams();
    if (status) qs.set("status", status);
    if (runId) qs.set("run_id", runId);
    const suffix = qs.toString() ? `?${qs.toString()}` : "";
    const res = await this.requestJson<unknown>("GET", `/api/v1/approvals${suffix}`, undefined, undefined, signal);
    return extractArray<ApprovalRequest>(res);
  }

  decideApproval(
    approvalId: string,
    decision: "approved" | "denied",
    reason?: string,
    rememberRule?: Record<string, unknown>,
    signal?: AbortSignal,
  ) {
    return this.requestJson<ApprovalRequest>(
      "POST",
      `/api/v1/approvals/${encodeURIComponent(approvalId)}/decision`,
      { decision, reason, ...(rememberRule ? { remember_rule: rememberRule } : {}) },
      undefined,
      signal,
    );
  }

  // ── Models, Providers, Health, Probe & Harnesses ──────────────────────────

  async listProviders(signal?: AbortSignal): Promise<ModelProvider[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/model-providers", undefined, undefined, signal);
    return extractArray<ModelProvider>(res);
  }

  createProvider(input: ProviderWriteInput, signal?: AbortSignal) {
    return this.requestJson<ModelProvider>(
      "POST",
      "/api/v1/model-providers",
      {
        driver: input.driver ?? "openai",
        protocol: input.protocol ?? "openai-chat",
        connection_kind: input.connection_kind ?? "api-key",
        enabled: input.enabled ?? true,
        ...input,
      },
      undefined,
      signal,
    );
  }

  async updateProvider(providerId: string, input: Partial<ProviderWriteInput>, expectedRevision?: number, signal?: AbortSignal): Promise<ModelProvider> {
    const path = `/api/v1/model-providers/${encodeURIComponent(providerId)}`;
    const extraHeaders = expectedRevision !== undefined ? { "If-Match": `"${expectedRevision}"` } : undefined;
    try {
      return await this.requestJson<ModelProvider>("PUT", path, input, extraHeaders, signal);
    } catch (err) {
      if (err instanceof LiuniumApiError && (err.status === 412 || err.status === 428)) {
        const providers = await this.listProviders(signal);
        const existing = providers.find((p) => p.id === providerId);
        return this.requestJson<ModelProvider>(
          "PUT",
          path,
          input,
          { "If-Match": `"${existing?.revision ?? 0}"` },
          signal,
        );
      }
      throw err;
    }
  }

  async deleteProvider(providerId: string, force = true, signal?: AbortSignal): Promise<unknown> {
    const path = `/api/v1/model-providers/${encodeURIComponent(providerId)}${force ? "?force=true" : ""}`;
    try {
      return await this.requestJson<unknown>("DELETE", path, undefined, undefined, signal);
    } catch (err) {
      if (err instanceof LiuniumApiError && (err.status === 412 || err.status === 428)) {
        const providers = await this.listProviders(signal);
        const existing = providers.find((p) => p.id === providerId);
        return this.requestJson<unknown>("DELETE", path, undefined, { "If-Match": `"${existing?.revision ?? 0}"` }, signal);
      }
      throw err;
    }
  }

  probeProvider(providerId: string, model?: string, signal?: AbortSignal) {
    return this.requestJson<ProviderProbeResult>(
      "POST",
      `/api/v1/model-providers/${encodeURIComponent(providerId)}/probe`,
      model ? { model } : {},
      undefined,
      signal,
    );
  }

  refreshProviderModels(providerId: string, signal?: AbortSignal) {
    return this.requestJson<{ models?: Array<{ id: string; display_name?: string }> }>(
      "POST",
      `/api/v1/model-providers/${encodeURIComponent(providerId)}/models/refresh`,
      {},
      undefined,
      signal,
    );
  }

  async discoverHarnesses(signal?: AbortSignal): Promise<HarnessCandidate[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/model-providers/harnesses/discover", undefined, undefined, signal);
    if (res && typeof res === "object" && "candidates" in res && Array.isArray((res as { candidates?: unknown }).candidates)) {
      return (res as { candidates: HarnessCandidate[] }).candidates;
    }
    return extractArray<HarnessCandidate>(res);
  }

  connectHarness(input: {
    driver: string;
    binary_path?: string;
    channel?: string | null;
    protocol: string;
    display_name?: string;
    home_path?: string;
    launch_args?: string;
    model?: string;
    models?: string[];
  }, signal?: AbortSignal) {
    return this.requestJson<ModelProvider>("POST", "/api/v1/model-providers/harnesses/connect", input, undefined, signal);
  }

  getModelHealth(signal?: AbortSignal) {
    return this.requestJson<ModelHealthSnapshot>("GET", "/api/v1/model-health", undefined, undefined, signal);
  }

  resetModelHealth(target?: { provider_instance_id?: string; model?: string }, signal?: AbortSignal) {
    return this.requestJson<{ reset_count?: number }>("POST", "/api/v1/model-health/reset", target ?? {}, undefined, signal);
  }

  getModelCatalog(signal?: AbortSignal) {
    return this.requestJson<ModelCatalogResponse>("GET", "/api/v1/model-catalog", undefined, undefined, signal);
  }

  previewModelResolution(input: { purpose: string; session_id?: string; agent_slug?: string }, signal?: AbortSignal) {
    return this.requestJson<Record<string, unknown>>(
      "POST",
      "/api/v1/model-resolution/preview",
      { strategy: { kind: "route", route_purpose: input.purpose } },
      undefined,
      signal,
    );
  }

  async listRoutes(signal?: AbortSignal): Promise<ModelRoute[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/model-routes", undefined, undefined, signal);
    return extractArray<ModelRoute>(res);
  }

  async setRouteCandidates(purpose: string, candidates: ModelRouteCandidate[], signal?: AbortSignal): Promise<ModelRoute> {
    const path = `/api/v1/model-routes/${encodeURIComponent(purpose)}`;
    try {
      return await this.requestJson<ModelRoute>("PUT", path, { candidates }, undefined, signal);
    } catch (err) {
      if (err instanceof LiuniumApiError && (err.status === 412 || err.status === 428)) {
        const routes = await this.listRoutes(signal);
        const existing = routes.find((r) => r.purpose.toLowerCase() === purpose.toLowerCase());
        const rev = String(existing?.revision ?? 0);
        return this.requestJson<ModelRoute>("PUT", path, { candidates }, { "If-Match": `"${rev}"` }, signal);
      }
      throw err;
    }
  }

  async listModelInvocations(limit = 30, signal?: AbortSignal): Promise<ModelInvocation[]> {
    const res = await this.requestJson<unknown>("GET", `/api/v1/model-invocations?limit=${limit}`, undefined, undefined, signal);
    return extractArray<ModelInvocation>(res);
  }

  // ── Skills & MCP ──────────────────────────────────────────────────────────

  async listSkills(signal?: AbortSignal): Promise<SkillResource[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/tools/skills", undefined, undefined, signal);
    return extractArray<SkillResource>(res);
  }

  setSkillEnabled(skillId: string, enabled: boolean, signal?: AbortSignal) {
    return this.requestJson<unknown>(
      "PATCH",
      `/api/v1/tools/skills/${encodeURIComponent(skillId)}/enabled`,
      { enabled },
      undefined,
      signal,
    );
  }

  async listMcpServers(signal?: AbortSignal): Promise<McpServer[]> {
    const res = await this.requestJson<unknown>("GET", "/api/v1/mcp/servers", undefined, undefined, signal);
    return extractArray<McpServer>(res);
  }

  setMcpServerEnabled(serverId: string, enabled: boolean, signal?: AbortSignal) {
    return this.requestJson<unknown>("PUT", `/api/v1/mcp/servers/${encodeURIComponent(serverId)}`, { enabled }, undefined, signal);
  }

  testMcpServer(serverId: string, signal?: AbortSignal) {
    return this.requestJson<Record<string, unknown>>("POST", `/api/v1/mcp/servers/${encodeURIComponent(serverId)}/test`, {}, undefined, signal);
  }

  // ── TinaChat Wish Planning (Explicit /wish only) ──────────────────────────

  registerTinaChatParticipant(payload: Record<string, unknown>, signal?: AbortSignal) {
    return this.requestJson<Record<string, unknown>>("POST", "/api/v1/tina-chat/participants", payload, undefined, signal);
  }

  createTinaChatConversation(payload: Record<string, unknown>, signal?: AbortSignal) {
    return this.requestJson<Record<string, unknown>>("POST", "/api/v1/tina-chat/conversations", payload, undefined, signal);
  }

  sendTinaChatMessage(conversationId: string, content: string, signal?: AbortSignal) {
    return this.requestJson<Record<string, unknown>>(
      "POST",
      `/api/v1/tina-chat/conversations/${encodeURIComponent(conversationId)}/messages`,
      { content },
      undefined,
      signal,
    );
  }

  handoffTinaChat(conversationId: string, signal?: AbortSignal) {
    return this.requestJson<Record<string, unknown>>(
      "POST",
      `/api/v1/tina-chat/conversations/${encodeURIComponent(conversationId)}/handoff`,
      {},
      undefined,
      signal,
    );
  }

  // ── Gateway: Filesystem Tree, File Search, Symbol Search & Read ──────────

  getFileTree(path = ".", depth = 2, includeHidden = false, signal?: AbortSignal) {
    const qs = new URLSearchParams({ path, depth: String(depth), include_hidden: String(includeHidden) });
    return this.requestJson<FileTreeResponse>("GET", `/client/v1/fs/tree?${qs}`, undefined, undefined, signal);
  }

  searchFiles(query: string, limit = 50, signal?: AbortSignal) {
    const qs = new URLSearchParams({ q: query, limit: String(limit) });
    return this.requestJson<FileSearchResponse>("GET", `/client/v1/fs/search?${qs}`, undefined, undefined, signal);
  }

  searchSymbols(query: string, limit = 50, signal?: AbortSignal) {
    const qs = new URLSearchParams({ q: query, limit: String(limit) });
    return this.requestJson<SymbolSearchResponse>("GET", `/client/v1/fs/symbols?${qs}`, undefined, undefined, signal);
  }

  readFile(path: string, startLine?: number, endLine?: number, maxBytes = 65536, signal?: AbortSignal) {
    const qs = new URLSearchParams({ path, max_bytes: String(maxBytes) });
    if (startLine !== undefined) qs.set("start_line", String(startLine));
    if (endLine !== undefined) qs.set("end_line", String(endLine));
    return this.requestJson<FileReadResponse>("GET", `/client/v1/fs/read?${qs}`, undefined, undefined, signal);
  }

  // ── Gateway: VCS Status & Diffs ───────────────────────────────────────────

  getVcsStatus(signal?: AbortSignal) {
    return this.requestJson<VcsStatusResponse>("GET", "/client/v1/vcs/status", undefined, undefined, signal);
  }

  getVcsDiff(path: string, staged = false, signal?: AbortSignal) {
    const qs = new URLSearchParams({ path, staged: String(staged) });
    return this.requestJson<VcsDiffResponse>("GET", `/client/v1/vcs/diff?${qs}`, undefined, undefined, signal);
  }

  previewDiff(req: PreviewDiffRequest, signal?: AbortSignal) {
    return this.requestJson<VcsDiffResponse>("POST", "/client/v1/vcs/preview-diff", req, undefined, signal);
  }

  // ── Gateway: Persistent Interactive OS PTY ────────────────────────────────

  createPty(options?: { session_id?: string; cwd?: string; cols?: number; rows?: number; shell?: string }, signal?: AbortSignal) {
    return this.requestJson<PtySessionInfo>("POST", "/client/v1/pty", options ?? {}, undefined, signal);
  }

  listPtys(sessionId?: string, signal?: AbortSignal) {
    const suffix = sessionId ? `?session_id=${encodeURIComponent(sessionId)}` : "";
    return this.requestJson<PtySessionInfo[]>("GET", `/client/v1/pty${suffix}`, undefined, undefined, signal);
  }

  resizePty(ptyId: string, cols: number, rows: number, signal?: AbortSignal) {
    return this.requestJson<{ ok: boolean }>("POST", `/client/v1/pty/${encodeURIComponent(ptyId)}/resize`, { cols, rows }, undefined, signal);
  }

  closePty(ptyId: string, signal?: AbortSignal) {
    return this.requestJson<{ ok: boolean }>("DELETE", `/client/v1/pty/${encodeURIComponent(ptyId)}`, undefined, undefined, signal);
  }

  ptyWebSocketUrl(ptyId: string): string {
    const wsBase = this.baseUrl.replace(/^http:/i, "ws:").replace(/^https:/i, "wss:");
    const qs = this.hostControlToken ? `?token=${encodeURIComponent(this.hostControlToken)}` : "";
    return `${wsBase}/client/v1/pty/${encodeURIComponent(ptyId)}/ws${qs}`;
  }
}
