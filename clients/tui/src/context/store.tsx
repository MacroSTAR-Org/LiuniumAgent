import { createContext, useContext, type JSX } from "solid-js";
import { createStore } from "solid-js/store";
import {
  LiuniumClient,
  type AgentTemplate,
  type ApprovalRequest,
  type ExpertInstance,
  type FileTreeNode,
  type HarnessCandidate,
  type McpServer,
  type ModelCatalogEntry,
  type ModelHealthSnapshot,
  type ModelInvocation,
  type ModelProvider,
  type ModelRoute,
  type ModelRouteCandidate,
  type ProviderProbeResult,
  type ProviderWriteInput,
  type PtySessionInfo,
  type ReadinessReceipt,
  type ReasoningVariant,
  type SessionInfo,
  type SkillResource,
  type SseEvent,
  type SymbolSearchMatch,
  type TaskNodeRecord,
  type TeamPlanStep,
  type ToolExecutionRecord,
  type ToolLayerReadiness,
  type VcsStatusResponse,
} from "@liunium/client";
import { FrecencyTracker, PromptStash, extractFileMentions } from "../prompt/mentions";
import { countDiffStats, type DiffViewMode } from "../util/diff";
import { TerminalEmulator } from "../util/terminal-emulator";
import type { DrawerKind } from "../util/layout";
import type { ComposerTabId } from "../routes/session/composer/tabs";

export type TimelineItemKind =
  | "user"
  | "assistant"
  | "reasoning"
  | "team_spawn"
  | "team_message"
  | "team_plan"
  | "tool"
  | "approval"
  | "system"
  | "error";

export interface TimelineItem {
  id: string;
  kind: TimelineItemKind;
  timestamp: string;
  author?: string;
  target?: string;
  title?: string;
  text: string;
  writeScope?: string;
  status?: string;
  diff?: string;
  model?: string;
  protocol?: string;
  failoverFrom?: string;
  durationMs?: number;
  tokens?: number;
  costUsd?: number;
  meta?: Record<string, unknown>;
}

export interface DrawerState {
  open: boolean;
  mode: "diff" | "file";
  path: string;
  language: string;
  content: string;
  diff: string;
  additions: number;
  deletions: number;
  scrollOffset: number;
}

export interface TerminalTabState {
  info: PtySessionInfo;
  lines: string[];
  cursorX: number;
  cursorY: number;
  connected: boolean;
  exitCode: number | null;
}

export interface ModelHealthHint {
  model: string;
  status: "healthy" | "cooling" | "failed";
  lastCategory?: string;
}

export interface FindState {
  open: boolean;
  query: string;
  matchIndex: number;
}

export type DialogKind =
  | null
  | "palette"
  | "models"
  | "provider-add"
  | "route-chain"
  | "variant"
  | "agent"
  | "sessions"
  | "session-rename"
  | "session-delete"
  | "session-fork"
  | "timeline-anchors"
  | "message-actions"
  | "diff-changes"
  | "mcp"
  | "skill"
  | "status"
  | "error-details"
  | "theme"
  | "mode"
  | "wish"
  | "help";

export interface AppState {
  workspace: string;
  mode: string;
  activeAgentSlug: string;
  selectedVariant: ReasoningVariant;
  projectId: string | null;
  storageId: string | null;
  sessionId: string | null;
  sessionTitle: string;
  activeRunId: string | null;
  lastEventSeq: number;
  runStatus: "idle" | "running" | "awaiting_approval" | "completed" | "failed" | "cancelled";
  connection: "connected" | "reconnecting" | "offline";
  readiness: ReadinessReceipt | null;
  toolReadiness: ToolLayerReadiness | null;
  mcpServers: McpServer[];
  skills: SkillResource[];
  availableModes: Array<{ slug: string; display_name?: string; description?: string }>;
  availableAgents: AgentTemplate[];
  sessions: SessionInfo[];
  providers: ModelProvider[];
  routes: ModelRoute[];
  modelCatalog: ModelCatalogEntry[];
  modelHealthSnapshot: ModelHealthSnapshot | null;
  modelHealth: ModelHealthHint[];
  probeResults: Record<string, ProviderProbeResult>;
  harnessCandidates: HarnessCandidate[];
  usageInputTokens: number;
  usageOutputTokens: number;
  estimatedCostUsd: number;
  timeline: TimelineItem[];
  toolExecutions: ToolExecutionRecord[];
  taskNodes: TaskNodeRecord[];
  experts: ExpertInstance[];
  selectedExpertHandle: string | null;
  teamPlan: TeamPlanStep[];
  approvals: ApprovalRequest[];
  selectedApprovalIdx: number;
  approvalPreviews: Record<string, { diff: string; additions: number; deletions: number }>;
  fileTree: FileTreeNode[];
  symbolCache: SymbolSearchMatch[];
  fileTreeTab: "files" | "changes";
  fileTreeFilter: string;
  selectedFileIdx: number;
  vcs: VcsStatusResponse;
  drawer: DrawerState;
  activeDrawer: DrawerKind;
  diffPreference: "auto" | DiffViewMode;
  showFileTree: boolean;
  showSidebar: boolean;
  showTerminal: boolean;
  terminalHeight: number;
  terminals: TerminalTabState[];
  activeTerminalId: string | null;
  composerTab: ComposerTabId;
  composerAttachments: string[];
  activeDialog: DialogKind;
  editingProviderId: string | null;
  selectedMessageId: string | null;
  activeAnchorId: string | null;
  find: FindState;
  lastError: { title: string; message: string; category?: string; timestamp: string } | null;
  statusBanner: string | null;
}

export interface AppStoreController {
  state: AppState;
  client: LiuniumClient;
  frecency: FrecencyTracker;
  stash: PromptStash;
  hydrate: () => Promise<void>;
  refreshWorkspace: () => Promise<void>;
  refreshApprovals: () => Promise<void>;
  refreshModels: () => Promise<void>;
  refreshModelHealth: () => Promise<void>;
  resetModelHealth: (target?: { provider_instance_id?: string; model?: string }) => Promise<void>;
  probeProvider: (providerId: string, model?: string) => Promise<ProviderProbeResult | null>;
  discoverHarnesses: () => Promise<HarnessCandidate[]>;
  connectHarness: (input: { driver: string; binary_path?: string; protocol: string; display_name?: string; model?: string }) => Promise<void>;
  saveRouteCandidates: (purpose: string, candidates: ModelRouteCandidate[]) => Promise<void>;
  refreshSessions: () => Promise<void>;
  refreshSkillsAndMcp: () => Promise<void>;
  toggleSkill: (skillId: string, enabled: boolean) => Promise<void>;
  toggleMcp: (serverId: string, enabled: boolean) => Promise<void>;
  testMcp: (serverId: string) => Promise<void>;
  searchSymbols: (query: string) => Promise<SymbolSearchMatch[]>;
  switchMode: (slug: string) => Promise<void>;
  setActiveAgentSlug: (slug: string) => void;
  setVariant: (variant: ReasoningVariant) => void;
  selectSession: (sessionId: string) => Promise<void>;
  newSession: () => void;
  renameSession: (sessionId: string, title: string) => Promise<void>;
  trashSession: (sessionId: string) => Promise<void>;
  forkSession: (messageId?: string) => Promise<void>;
  sendPrompt: (text: string) => Promise<void>;
  cancelActiveRun: () => Promise<void>;
  retryActiveRun: () => Promise<void>;
  steerTeammate: (handle: string, message: string) => Promise<void>;
  pauseTeammate: (handle: string) => Promise<void>;
  resumeTeammate: (handle: string) => Promise<void>;
  decideApproval: (approvalId: string, decision: "approved" | "denied", reason?: string) => Promise<void>;
  setSelectedApprovalIdx: (idx: number) => void;
  openFilePreview: (relPath: string, asDiff?: boolean) => Promise<void>;
  closeDrawer: () => void;
  setActiveDrawer: (kind: DrawerKind) => void;
  toggleDiffView: () => void;
  setFileTreeTab: (tab: "files" | "changes") => void;
  setFileTreeFilter: (query: string) => void;
  setSelectedFileIdx: (idx: number) => void;
  selectExpert: (handle: string | null) => void;
  createTerminal: () => Promise<void>;
  selectTerminal: (id: string) => void;
  sendTerminalInput: (data: string) => void;
  resizeActiveTerminal: (cols: number, rows: number) => void;
  closeTerminal: (id: string) => Promise<void>;
  attachTerminalSnippet: (maxLines?: number) => void;
  setComposerTab: (tab: ComposerTabId) => void;
  addAttachment: (label: string) => void;
  removeAttachment: (index: number) => void;
  setDialog: (dialog: DialogKind) => void;
  setEditingProviderId: (id: string | null) => void;
  setSelectedMessageId: (id: string | null) => void;
  setActiveAnchorId: (id: string | null) => void;
  setFindState: (patch: Partial<FindState>) => void;
  setStatusBanner: (msg: string | null) => void;
  togglePane: (pane: "filetree" | "sidebar" | "terminal" | "diff") => void;
  addProvider: (input: {
    display_name: string;
    driver?: string;
    protocol?: string;
    base_url: string;
    model: string;
    models?: string[];
    api_key?: string;
    headers?: Record<string, string>;
    timeout_seconds?: number;
    default_variant?: ReasoningVariant;
    bindAll: boolean;
  }) => Promise<void>;
  updateProvider: (providerId: string, input: Partial<ProviderWriteInput>) => Promise<void>;
  deleteProvider: (providerId: string) => Promise<void>;
  startWishFlow: (goal: string) => Promise<void>;
  applySseEvent: (ev: SseEvent) => void;
  dispose: () => void;
}

export function createInitialState(workspace: string, mode = "solo"): AppState {
  const safeMode = mode === "experts-core" || mode === "experts-full" ? "solo" : mode;
  return {
    workspace,
    mode: safeMode,
    activeAgentSlug: safeMode === "solo" ? "coder" : safeMode,
    selectedVariant: "medium",
    projectId: null,
    storageId: null,
    sessionId: null,
    sessionTitle: "New Session",
    activeRunId: null,
    lastEventSeq: 0,
    runStatus: "idle",
    connection: "connected",
    readiness: null,
    toolReadiness: null,
    mcpServers: [],
    skills: [],
    availableModes: [],
    availableAgents: [],
    sessions: [],
    providers: [],
    routes: [],
    modelCatalog: [],
    modelHealthSnapshot: null,
    modelHealth: [],
    probeResults: {},
    harnessCandidates: [],
    usageInputTokens: 0,
    usageOutputTokens: 0,
    estimatedCostUsd: 0,
    timeline: [],
    toolExecutions: [],
    taskNodes: [],
    experts: [],
    selectedExpertHandle: null,
    teamPlan: [],
    approvals: [],
    selectedApprovalIdx: 0,
    approvalPreviews: {},
    fileTree: [],
    symbolCache: [],
    fileTreeTab: "files",
    fileTreeFilter: "",
    selectedFileIdx: 0,
    vcs: { is_git_repo: false, branch: null, ahead: 0, behind: 0, changes: [] },
    drawer: { open: false, mode: "file", path: "", language: "text", content: "", diff: "", additions: 0, deletions: 0, scrollOffset: 0 },
    activeDrawer: null,
    diffPreference: "auto",
    showFileTree: true,
    showSidebar: true,
    showTerminal: false,
    terminalHeight: 10,
    terminals: [],
    activeTerminalId: null,
    composerTab: "prompt",
    composerAttachments: [],
    activeDialog: null,
    editingProviderId: null,
    selectedMessageId: null,
    activeAnchorId: null,
    find: { open: false, query: "", matchIndex: 0 },
    lastError: null,
    statusBanner: null,
  };
}

function tryParseJson(raw: string): Record<string, unknown> | null {
  try {
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === "object" ? (parsed as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

function pickStr(obj: Record<string, unknown> | null, ...keys: string[]): string | undefined {
  if (!obj) return undefined;
  for (const k of keys) {
    const v = obj[k];
    if (typeof v === "string" && v.length > 0) return v;
  }
  return undefined;
}

function pickNum(obj: Record<string, unknown> | null, ...keys: string[]): number | undefined {
  if (!obj) return undefined;
  for (const k of keys) {
    const v = obj[k];
    if (typeof v === "number" && Number.isFinite(v)) return v;
  }
  return undefined;
}

/** Kept strictly for backward test compatibility; live UI reads real GET /api/v1/model-health. */
export function deriveModelHealth(invocations: ModelInvocation[]): ModelHealthHint[] {
  const byModel = new Map<string, { fails: number; ok: number; lastStatus: string; lastCat?: string }>();
  for (const inv of invocations) {
    const model = inv.model;
    if (!model) continue;
    const prev = byModel.get(model) ?? { fails: 0, ok: 0, lastStatus: "healthy" };
    if (inv.status === "succeeded") {
      prev.ok++;
      prev.lastStatus = "healthy";
    } else if (inv.status === "failed") {
      prev.fails++;
      prev.lastStatus = prev.fails >= 2 ? "cooling" : "failed";
      prev.lastCat = inv.error_category;
    }
    byModel.set(model, prev);
  }
  return [...byModel.entries()].map(([model, s]) => ({
    model,
    status: s.lastStatus === "cooling" ? "cooling" : s.lastStatus === "failed" ? "failed" : "healthy",
    lastCategory: s.lastCat,
  }));
}

function snapshotToHints(snapshot: ModelHealthSnapshot | null): ModelHealthHint[] {
  if (!snapshot?.entries) return [];
  return snapshot.entries.map((e) => ({
    model: e.model,
    status: e.is_cooling || e.status === "cooling" ? "cooling" : e.status === "degraded" ? "failed" : "healthy",
    lastCategory: e.last_category ?? undefined,
  }));
}

export function createAppStore(client: LiuniumClient, workspace: string, initialMode = "solo"): AppStoreController {
  const [state, setState] = createStore<AppState>(createInitialState(workspace, initialMode));
  const frecency = new FrecencyTracker();
  const stash = new PromptStash();
  const ptySockets = new Map<string, WebSocket>();
  const ptyEmulators = new Map<string, TerminalEmulator>();
  let streamAbort: AbortController | null = null;
  let pollTimer: ReturnType<typeof setInterval> | null = null;
  let lastPromptSent = "";
  let selectToken = 0;

  const scopedClient = () => (state.storageId ? client.withStorageScope(state.storageId) : client);

  const pushTimeline = (item: Omit<TimelineItem, "id" | "timestamp"> & { id?: string }) => {
    setState("timeline", (list) => [
      ...list,
      {
        id: item.id ?? `t-${Date.now()}-${Math.random().toString(36).slice(2, 7)}`,
        timestamp: new Date().toISOString().slice(11, 19),
        ...item,
      },
    ]);
  };

  const upsertExpert = (patch: Partial<ExpertInstance> & { handle: string }) => {
    setState("experts", (list) => {
      const idx = list.findIndex((e) => (e.handle ?? e.agent_slug) === patch.handle);
      if (idx < 0) return [...list, { status: "running", generation_depth: 1, ...patch }];
      const next = [...list];
      next[idx] = { ...next[idx], ...patch };
      return next;
    });
  };

  const applySseEvent = (ev: SseEvent) => {
    if (ev.id) {
      const parsed = Number.parseInt(ev.id, 10);
      if (Number.isFinite(parsed) && parsed > state.lastEventSeq) {
        setState("lastEventSeq", parsed);
      }
    }

    const type = ev.event;
    const payload = tryParseJson(ev.data);

    const usage = payload && typeof payload.usage === "object" && payload.usage !== null
      ? (payload.usage as Record<string, unknown>)
      : null;
    const inputTokens = pickNum(payload, "input_tokens", "inputTokens") ?? pickNum(usage, "input_tokens", "inputTokens");
    const outputTokens = pickNum(payload, "output_tokens", "outputTokens") ?? pickNum(usage, "output_tokens", "outputTokens");
    if (inputTokens !== undefined) {
      setState("usageInputTokens", (v) => v + inputTokens);
    }
    if (outputTokens !== undefined) {
      setState("usageOutputTokens", (v) => v + outputTokens);
    }

    if (type.includes("delta")) {
      const text = pickStr(payload, "text", "delta", "content");
      if (!text) return;
      const author = pickStr(payload, "handle", "agent_slug") ?? state.activeAgentSlug ?? "coder";
      setState("timeline", (list) => {
        const last = list[list.length - 1];
        if (last && last.kind === "assistant" && last.author === author && last.status === "streaming") {
          const next = [...list];
          next[next.length - 1] = { ...last, text: last.text + text };
          return next;
        }
        return [
          ...list,
          {
            id: `msg-${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
            kind: "assistant",
            timestamp: new Date().toISOString().slice(11, 19),
            author,
            text,
            status: "streaming",
            model: pickStr(payload, "model"),
            protocol: pickStr(payload, "protocol"),
          },
        ];
      });
      return;
    }

    if (type.includes("reasoning")) {
      const text = pickStr(payload, "text", "summary");
      if (text) pushTimeline({ kind: "reasoning", author: pickStr(payload, "handle") ?? state.activeAgentSlug, text });
      return;
    }

    if (type.includes("failover")) {
      void refreshModelHealth();
      pushTimeline({
        kind: "system",
        title: "model_failover",
        text: `Failover: ${pickStr(payload, "model") ?? "primary"} → ${pickStr(payload, "fallback_model") ?? "backup"} (${pickStr(payload, "category", "reason") ?? "health"})`,
        failoverFrom: pickStr(payload, "model"),
      });
      return;
    }

    if (type.includes("team_spawn") || type === "worker.assigned") {
      const handle = pickStr(payload, "handle", "agent_slug") ?? "specialist";
      const scopeRaw = payload?.write_scope;
      const writeScope = Array.isArray(scopeRaw) ? scopeRaw.join(", ") : typeof scopeRaw === "string" ? scopeRaw : undefined;
      upsertExpert({
        handle,
        agent_slug: pickStr(payload, "agent_slug") ?? handle,
        role: pickStr(payload, "role", "title"),
        status: "running",
        write_scope: writeScope,
      });
      pushTimeline({
        kind: "team_spawn",
        author: handle,
        writeScope,
        text: `Spawned @${handle}${writeScope ? ` [write_scope: ${writeScope}]` : ""}`,
      });
      return;
    }

    if (type.includes("team_message")) {
      const kind = pickStr(payload, "kind") ?? "update";
      const from = pickStr(payload, "from", "sender") ?? "?";
      const target = pickStr(payload, "target") ?? "all";
      const content = pickStr(payload, "content") ?? "";
      upsertExpert({ handle: from, summary: content.slice(0, 60) });
      pushTimeline({ kind: "team_message", author: from, target, title: kind, text: content });
      return;
    }

    if (type.includes("team_plan") && payload) {
      const rawTasks = (payload.tasks ?? payload.steps ?? payload.items) as unknown;
      if (Array.isArray(rawTasks)) setState("teamPlan", rawTasks as TeamPlanStep[]);
      pushTimeline({ kind: "team_plan", title: "plan", text: JSON.stringify(payload).slice(0, 200) });
      return;
    }

    if (type.includes("tool")) {
      const toolId = pickStr(payload, "tool_id", "tool") ?? type;
      const status = pickStr(payload, "status") ?? "running";
      const handle = pickStr(payload, "handle", "agent_slug");
      if (handle) upsertExpert({ handle, current_tool: status === "completed" ? undefined : toolId });
      pushTimeline({
        kind: "tool",
        author: handle,
        title: toolId,
        status,
        durationMs: typeof payload?.duration_ms === "number" ? payload.duration_ms : undefined,
        text: `${toolId} ${status}`.trim(),
      });
      return;
    }

    if (type.includes("approval")) {
      setState("runStatus", "awaiting_approval");
      pushTimeline({ kind: "approval", title: "awaiting_approval", text: "Run paused pending human approval." });
      void refreshApprovals();
      return;
    }

    if (type.includes("error") || type.includes("failed")) {
      setState("runStatus", "failed");
      const msg = pickStr(payload, "message", "error", "safe_error_message") ?? ev.data.slice(0, 400);
      const cat = pickStr(payload, "category", "code", "error_category");
      setState("lastError", { title: type, message: msg, category: cat, timestamp: new Date().toISOString() });
      pushTimeline({ kind: "error", title: type, text: msg, meta: payload ?? undefined });
      void refreshModelHealth();
      return;
    }

    if (type === "answer.completed") {
      setState("timeline", (list) => list.map((item) => (item.status === "streaming" ? { ...item, status: "done" } : item)));
      return;
    }

    if (type === "run.completed" || type === "completed" || type === "turn.completed" || type === "done") {
      const finishReason = pickStr(payload, "finish_reason");
      setState("runStatus", finishReason === "cancelled" ? "cancelled" : "completed");
      setState("timeline", (list) => list.map((item) => (item.status === "streaming" ? { ...item, status: "done" } : item)));
      setState("experts", (list) => list.map((e) => (e.status === "running" ? { ...e, status: "done" } : e)));
      void refreshWorkspace();
      void refreshModelHealth();
      return;
    }
  };

  const hydrateApprovalPreview = async (approval: ApprovalRequest) => {
    const toolId = (approval.tool_id ?? approval.tool ?? "").toLowerCase();
    if (toolId !== "write_file" && toolId !== "edit_file" && toolId !== "replace_lines") return;
    if (state.approvalPreviews[approval.id]) return;
    const rawArgs = approval.parameters_json ?? approval.parameters_preview;
    if (!rawArgs) return;
    const parsed = tryParseJson(rawArgs);
    const path = pickStr(parsed, "path", "filepath");
    if (!path) return;
    try {
      const preview = await client.previewDiff({
        tool_id: toolId,
        path,
        content: typeof parsed?.content === "string" ? parsed.content : undefined,
        target: typeof parsed?.target === "string" ? parsed.target : undefined,
        replacement: typeof parsed?.replacement === "string" ? parsed.replacement : undefined,
      });
      setState("approvalPreviews", approval.id, { diff: preview.diff, additions: preview.additions, deletions: preview.deletions });
    } catch {
      // non-fatal
    }
  };

  const refreshApprovals = async () => {
    try {
      const pending = await scopedClient().listApprovals("pending", state.activeRunId ?? undefined);
      setState("approvals", pending);
      if (state.selectedApprovalIdx >= pending.length) setState("selectedApprovalIdx", Math.max(0, pending.length - 1));
      if (pending.length > 0 && state.runStatus === "running") setState("runStatus", "awaiting_approval");
      for (const a of pending.slice(0, 5)) void hydrateApprovalPreview(a);
    } catch {
      // ignore offline
    }
  };

  const refreshWorkspace = async () => {
    try {
      const [tree, vcs] = await Promise.all([client.getFileTree(".", 3, false), client.getVcsStatus()]);
      setState("fileTree", tree.entries);
      setState("vcs", vcs);
    } catch {
      // ignore offline
    }
  };

  const refreshModelHealth = async () => {
    try {
      const snapshot = await client.getModelHealth();
      setState("modelHealthSnapshot", snapshot);
      setState("modelHealth", snapshotToHints(snapshot));
    } catch {
      // Keep last snapshot cleanly without fabricating fake health.
    }
  };

  const refreshModels = async () => {
    try {
      const [providers, routes, catalog] = await Promise.all([
        client.listProviders().catch(() => state.providers),
        client.listRoutes().catch(() => state.routes),
        client.getModelCatalog().catch(() => null),
      ]);
      setState("providers", providers);
      setState("routes", routes);
      if (catalog?.models) setState("modelCatalog", catalog.models);
      if (catalog?.health) {
        setState("modelHealthSnapshot", catalog.health);
        setState("modelHealth", snapshotToHints(catalog.health));
      } else {
        await refreshModelHealth();
      }
    } catch {
      // ignore
    }
  };

  const resetModelHealth = async (target?: { provider_instance_id?: string; model?: string }) => {
    await client.resetModelHealth(target);
    await refreshModelHealth();
    setState("statusBanner", "Reset ModelHealthRegistry cooldowns.");
  };

  const probeProvider = async (providerId: string, model?: string) => {
    try {
      const result = await client.probeProvider(providerId, model);
      setState("probeResults", providerId, result);
      await refreshModelHealth();
      setState(
        "statusBanner",
        result.status === "ok"
          ? `Probe OK (${result.protocol ?? "auto"} ${result.latency_ms ?? 0}ms)`
          : `Probe FAILED: ${result.error ?? "unknown"}`,
      );
      return result;
    } catch (err) {
      const fallback: ProviderProbeResult = { status: "failed", provider_instance_id: providerId, error: String(err) };
      setState("probeResults", providerId, fallback);
      setState("lastError", { title: "probe_failed", message: String(err), timestamp: new Date().toISOString() });
      return fallback;
    }
  };

  const discoverHarnesses = async () => {
    const list = await client.discoverHarnesses().catch(() => []);
    setState("harnessCandidates", list);
    return list;
  };

  const connectHarness = async (input: { driver: string; binary_path?: string; protocol: string; display_name?: string; model?: string }) => {
    await client.connectHarness(input);
    await refreshModels();
    setState("statusBanner", `Connected harness ${input.driver} (${input.protocol}).`);
  };

  const saveRouteCandidates = async (purpose: string, candidates: ModelRouteCandidate[]) => {
    await client.setRouteCandidates(purpose, candidates);
    await refreshModels();
    setState("statusBanner", `Updated route '${purpose}' (${candidates.length} candidate(s)).`);
  };

  const refreshSessions = async () => {
    try {
      const sessions = await scopedClient().listSessions();
      setState("sessions", sessions);
    } catch {
      // ignore
    }
  };

  const refreshSkillsAndMcp = async () => {
    const [skills, mcp] = await Promise.all([
      client.listSkills().catch(() => state.skills),
      client.listMcpServers().catch(() => state.mcpServers),
    ]);
    setState("skills", skills);
    setState("mcpServers", mcp);
  };

  const toggleSkill = async (skillId: string, enabled: boolean) => {
    await client.setSkillEnabled(skillId, enabled);
    await refreshSkillsAndMcp();
  };

  const toggleMcp = async (serverId: string, enabled: boolean) => {
    await client.setMcpServerEnabled(serverId, enabled);
    await refreshSkillsAndMcp();
  };

  const testMcp = async (serverId: string) => {
    const res = await client.testMcpServer(serverId);
    setState("statusBanner", `MCP test ${serverId}: ${JSON.stringify(res).slice(0, 80)}`);
    await refreshSkillsAndMcp();
  };

  const searchSymbols = async (query: string) => {
    try {
      const res = await client.searchSymbols(query, 30);
      setState("symbolCache", res.symbols);
      return res.symbols;
    } catch {
      return [];
    }
  };

  const hydrate = async () => {
    try {
      const [readiness, fullReadiness, modes, agents] = await Promise.all([
        client.getToolLayerReadiness().catch(() => null),
        client.getReadiness().catch(() => null),
        client.listAgentModes().catch(() => []),
        client.listAgents().catch(() => []),
      ]);
      if (readiness) setState("toolReadiness", readiness);
      if (fullReadiness) setState("readiness", fullReadiness);
      setState("availableModes", modes.map((m) => ({ slug: m.slug, display_name: m.display_name, description: m.description })));
      setState("availableAgents", agents);
      setState("connection", "connected");
    } catch {
      setState("connection", "offline");
    }

    await Promise.all([refreshWorkspace(), refreshApprovals(), refreshModels(), refreshSessions(), refreshSkillsAndMcp()]);

    pollTimer = setInterval(() => {
      void refreshModelHealth();
      void refreshApprovals();
      if (state.sessionId) {
        void scopedClient().getSessionToolExecutions(state.sessionId).then((rows) => setState("toolExecutions", rows)).catch(() => {});
        void scopedClient().getSessionTaskNodes(state.sessionId).then((rows) => setState("taskNodes", rows)).catch(() => {});
      }
      if (state.activeRunId && (state.runStatus === "running" || state.runStatus === "awaiting_approval")) {
        void scopedClient()
          .getRunOrchestration(state.activeRunId)
          .then((orch) => {
            if (Array.isArray(orch.agent_instances) && orch.agent_instances.length > 0) setState("experts", orch.agent_instances);
            if (Array.isArray(orch.tasks) && orch.tasks.length > 0) setState("teamPlan", orch.tasks);
          })
          .catch(() => {});
      }
    }, 5000);
  };

  const ensureSession = async (): Promise<string> => {
    if (state.sessionId) return state.sessionId;
    const modeVersionId = await client.resolvePublishedModeVersionId(state.mode);
    let projectId = state.projectId;
    let storageId = state.storageId;
    if (!projectId) {
      const name = workspace.split(/[\\/]/).filter(Boolean).pop() ?? "workspace";
      const proj = await client.createProject(name, workspace);
      projectId = proj.id;
      storageId = proj.storage_id ?? null;
      setState("projectId", projectId);
      setState("storageId", storageId);
    }
    const scoped = storageId ? client.withStorageScope(storageId) : client;
    const session = await scoped.createSession(projectId, `${state.mode} session`, modeVersionId);
    setState("sessionId", session.id);
    setState("sessionTitle", session.title ?? `${state.mode} session`);
    await refreshSessions();
    return session.id;
  };

  const streamRun = async (runId: string, afterSeq?: number) => {
    streamAbort?.abort();
    const ac = new AbortController();
    streamAbort = ac;
    try {
      for await (const ev of scopedClient().streamRunEvents(runId, afterSeq, ac.signal)) {
        applySseEvent(ev);
      }
    } catch (err) {
      if (!ac.signal.aborted) {
        setState("connection", "reconnecting");
        setState("lastError", { title: "stream_error", message: String(err), timestamp: new Date().toISOString() });
        pushTimeline({ kind: "error", title: "stream_error", text: String(err) });
      }
    }
  };

  const switchMode = async (slug: string) => {
    newSession();
    setState("mode", slug);
    setState("activeAgentSlug", slug === "solo" ? "coder" : slug);
    setState("statusBanner", `Mode switched to '${slug}'.`);
  };

  const selectSession = async (sessionId: string) => {
    streamAbort?.abort();
    streamAbort = null;
    setState("sessionId", sessionId);
    setState("activeRunId", null);
    setState("runStatus", "idle");
    const meta = state.sessions.find((s) => s.id === sessionId);
    if (meta?.title) setState("sessionTitle", meta.title);
    const token = ++selectToken;
    try {
      const [msgs, execs, nodes] = await Promise.all([
        scopedClient().listSessionMessages(sessionId),
        scopedClient().getSessionToolExecutions(sessionId).catch(() => []),
        scopedClient().getSessionTaskNodes(sessionId).catch(() => []),
      ]);
      if (token !== selectToken || state.sessionId !== sessionId) return;
      setState("toolExecutions", execs);
      setState("taskNodes", nodes);
      setState(
        "timeline",
        msgs.map((m, idx) => ({
          id: m.id ?? `m-${idx}`,
          kind: m.role === "user" ? "user" : m.role === "system" ? "system" : "assistant",
          timestamp: (m.created_at ?? "").slice(11, 19) || "--:--:--",
          author: m.role === "user" ? "you" : state.activeAgentSlug,
          text: m.content ?? "",
        })),
      );
    } catch (err) {
      if (token !== selectToken) return;
      setState("lastError", { title: "load_session_failed", message: String(err), timestamp: new Date().toISOString() });
    }
  };

  const newSession = () => {
    streamAbort?.abort();
    setState("sessionId", null);
    setState("sessionTitle", "New Session");
    setState("activeRunId", null);
    setState("runStatus", "idle");
    setState("timeline", []);
    setState("experts", []);
    setState("teamPlan", []);
  };

  const renameSession = async (sessionId: string, title: string) => {
    await scopedClient().renameSession(sessionId, title);
    if (state.sessionId === sessionId) setState("sessionTitle", title);
    await refreshSessions();
  };

  const trashSession = async (sessionId: string) => {
    await scopedClient().trashSession(sessionId);
    if (state.sessionId === sessionId) newSession();
    await refreshSessions();
  };

  const forkSession = async (messageId?: string) => {
    if (!state.sessionId) return;
    const forked = await scopedClient().forkSession(state.sessionId, messageId);
    await refreshSessions();
    await selectSession(forked.id);
    setState("statusBanner", `Forked session → ${forked.title ?? forked.id.slice(0, 8)}`);
  };

  const sendPrompt = async (rawText: string) => {
    const trimmed = rawText.trim();
    if (!trimmed) return;
    lastPromptSent = trimmed;
    stash.pushHistory(trimmed);
    const refs = extractFileMentions(trimmed);
    for (const ref of refs) frecency.record(ref.path);

    const attachmentBlock =
      state.composerAttachments.length > 0 ? `\n\n[Attached Context]\n${state.composerAttachments.join("\n---\n")}` : "";
    pushTimeline({ kind: "user", author: "you", text: trimmed });
    setState("composerAttachments", []);
    setState("runStatus", "running");

    try {
      const sessionId = await ensureSession();
      const resp = await scopedClient().submitInteraction(sessionId, trimmed + attachmentBlock);
      if (resp.run_id) {
        setState("activeRunId", resp.run_id);
        setState("lastEventSeq", 0);
        void streamRun(resp.run_id);
      }
    } catch (err) {
      setState("runStatus", "failed");
      setState("lastError", { title: "submit_failed", message: String(err), timestamp: new Date().toISOString() });
      pushTimeline({ kind: "error", title: "submit_failed", text: String(err) });
    }
  };

  const cancelActiveRun = async () => {
    if (!state.activeRunId) return;
    streamAbort?.abort();
    try {
      await scopedClient().cancelRun(state.activeRunId);
      setState("runStatus", "cancelled");
      pushTimeline({ kind: "system", text: `Cancelled run ${state.activeRunId}` });
    } catch (err) {
      pushTimeline({ kind: "error", text: `Cancel failed: ${String(err)}` });
    }
  };

  const retryActiveRun = async () => {
    if (state.activeRunId) {
      try {
        const resp = await scopedClient().retryRun(state.activeRunId);
        if (resp.run_id) {
          setState("activeRunId", resp.run_id);
          setState("runStatus", "running");
          void streamRun(resp.run_id);
          return;
        }
      } catch {
        // Fall through to resending last prompt
      }
    }
    if (lastPromptSent) await sendPrompt(lastPromptSent);
  };

  const steerTeammate = async (handle: string, message: string) => {
    if (!state.activeRunId) return;
    await scopedClient().steerTeammate(state.activeRunId, handle, message);
    setState("statusBanner", `Steered @${handle}.`);
  };

  const pauseTeammate = async (handle: string) => {
    if (!state.activeRunId) return;
    await scopedClient().pauseTeammate(state.activeRunId, handle);
    upsertExpert({ handle, status: "paused" });
  };

  const resumeTeammate = async (handle: string) => {
    if (!state.activeRunId) return;
    await scopedClient().resumeTeammate(state.activeRunId, handle);
    upsertExpert({ handle, status: "running" });
  };

  const decideApproval = async (approvalId: string, decision: "approved" | "denied", reason?: string) => {
    try {
      await scopedClient().decideApproval(approvalId, decision, reason);
      pushTimeline({
        kind: "approval",
        title: decision,
        text: `${decision.toUpperCase()} approval ${approvalId.slice(0, 8)}${reason ? ` (${reason})` : ""}`,
      });
      await refreshApprovals();
      if (state.approvals.length === 0 && state.runStatus === "awaiting_approval") setState("runStatus", "running");
      await refreshWorkspace();
    } catch (err) {
      setState("lastError", { title: "approval_failed", message: String(err), timestamp: new Date().toISOString() });
      pushTimeline({ kind: "error", text: `Approval decision failed: ${String(err)}` });
    }
  };

  const openFilePreview = async (relPath: string, asDiff = false) => {
    frecency.record(relPath);
    try {
      if (asDiff) {
        const diffRes = await client.getVcsDiff(relPath);
        setState("drawer", {
          open: true,
          mode: "diff",
          path: relPath,
          language: "diff",
          content: "",
          diff: diffRes.diff,
          additions: diffRes.additions,
          deletions: diffRes.deletions,
          scrollOffset: 0,
        });
        setState("activeDrawer", "diff");
      } else {
        const fileRes = await client.readFile(relPath);
        const stats = countDiffStats("");
        setState("drawer", {
          open: true,
          mode: "file",
          path: relPath,
          language: fileRes.language,
          content: fileRes.content,
          diff: "",
          additions: stats.additions,
          deletions: stats.deletions,
          scrollOffset: 0,
        });
        setState("activeDrawer", "diff");
      }
    } catch (err) {
      setState("lastError", { title: "preview_failed", message: String(err), timestamp: new Date().toISOString() });
    }
  };

  const createTerminal = async () => {
    try {
      const info = await client.createPty({ session_id: state.sessionId ?? undefined, cwd: workspace, cols: 80, rows: 16 });
      const emu = new TerminalEmulator(info.cols, info.rows);
      ptyEmulators.set(info.id, emu);
      setState("terminals", (list) => [
        ...list,
        { info, lines: [`$ started ${info.title} (pid ${info.pid})`], cursorX: 0, cursorY: 0, connected: false, exitCode: null },
      ]);
      setState("activeTerminalId", info.id);
      const ws = new WebSocket(client.ptyWebSocketUrl(info.id));
      ptySockets.set(info.id, ws);
      ws.onopen = () => {
        setState("terminals", (t) => t.info.id === info.id, "connected", true);
      };
      ws.onmessage = (evt) => {
        const data = typeof evt.data === "string" ? evt.data : "";
        emu.write(data);
        const snap = emu.snapshot();
        setState("terminals", (t) => t.info.id === info.id, {
          lines: snap.lines,
          cursorX: snap.cursorX,
          cursorY: snap.cursorY,
        });
      };
      ws.onclose = () => {
        setState("terminals", (t) => t.info.id === info.id, "connected", false);
      };
    } catch (err) {
      setState("statusBanner", `Terminal unavailable: ${String(err)}`);
    }
  };

  const sendTerminalInput = (data: string) => {
    const id = state.activeTerminalId;
    if (!id) return;
    const ws = ptySockets.get(id);
    if (ws && ws.readyState === WebSocket.OPEN) ws.send(data);
  };

  const resizeActiveTerminal = (cols: number, rows: number) => {
    const id = state.activeTerminalId;
    if (!id) return;
    ptyEmulators.get(id)?.resize(cols, rows);
    void client.resizePty(id, cols, rows).catch(() => {});
  };

  const closeTerminal = async (id: string) => {
    const ws = ptySockets.get(id);
    if (ws) {
      try { ws.close(); } catch {}
      ptySockets.delete(id);
    }
    const emu = ptyEmulators.get(id);
    if (emu) {
      emu.dispose();
      ptyEmulators.delete(id);
    }
    try { await client.closePty(id); } catch {}
    setState("terminals", (list) => {
      const next = list.filter((t) => t.info.id !== id);
      if (state.activeTerminalId === id) setState("activeTerminalId", next[next.length - 1]?.info.id ?? null);
      return next;
    });
  };

  const attachTerminalSnippet = (maxLines = 30) => {
    const id = state.activeTerminalId;
    if (!id) return;
    const snippet = ptyEmulators.get(id)?.getRecentOutput(maxLines);
    if (!snippet) return;
    setState("composerAttachments", (list) => [...list, `[Terminal ${id}]\n${snippet}`]);
    setState("statusBanner", `Attached ${snippet.split("\n").length} terminal line(s).`);
  };

  const addProvider: AppStoreController["addProvider"] = async (input) => {
    const created = await client.createProvider({
      display_name: input.display_name,
      driver: input.driver ?? "openai",
      protocol: input.protocol ?? "openai-chat",
      base_url: input.base_url,
      model: input.model,
      models: input.models ?? (input.model ? [input.model] : []),
      api_key: input.api_key || undefined,
      headers: input.headers,
      timeout_seconds: input.timeout_seconds,
      default_variant: input.default_variant,
    });
    if (input.bindAll && input.model) {
      for (const purpose of ["chat", "coding", "planning", "review", "fast"]) {
        await client.setRouteCandidates(purpose, [{ provider_instance_id: created.id, model: input.model }]).catch(() => {});
      }
    }
    await refreshModels();
    pushTimeline({ kind: "system", text: `Added provider '${input.display_name}' [${input.protocol ?? "openai-chat"}] (${input.model}).` });
  };

  const updateProvider: AppStoreController["updateProvider"] = async (providerId, input) => {
    await client.updateProvider(providerId, input);
    await refreshModels();
    setState("statusBanner", `Updated provider ${providerId}.`);
  };

  const deleteProvider = async (providerId: string) => {
    await client.deleteProvider(providerId, true);
    await refreshModels();
    setState("statusBanner", `Deleted provider ${providerId}.`);
  };

  const startWishFlow = async (goal: string) => {
    const human = await client.registerTinaChatParticipant({ handle: `owner-${crypto.randomUUID().slice(0, 8)}`, display_name: "Owner", kind: "human" });
    const planner = await client.registerTinaChatParticipant({
      handle: `wish-planner-${crypto.randomUUID().slice(0, 6)}`,
      display_name: "Wish Planner",
      kind: "agent",
      job_title: "Wish Planner",
      receive_human_messages: true,
      can_interpret_intent: true,
      discoverable: true,
    });
    const conv = await client.createTinaChatConversation({ actor_id: human.id, title: goal.slice(0, 60), participant_ids: [planner.id] });
    pushTimeline({
      kind: "team_message",
      author: "wish-planner",
      title: "tina-chat (/wish)",
      text: `Created wish-planning conversation ${String(conv.id ?? "")} for: "${goal}". Explicit /wish keeps wish-planner isolated from default coding mode.`,
    });
  };

  const dispose = () => {
    streamAbort?.abort();
    if (pollTimer) clearInterval(pollTimer);
    for (const ws of ptySockets.values()) {
      try { ws.close(); } catch {}
    }
    for (const emu of ptyEmulators.values()) emu.dispose();
    ptySockets.clear();
    ptyEmulators.clear();
  };

  return {
    state,
    client,
    frecency,
    stash,
    hydrate,
    refreshWorkspace,
    refreshApprovals,
    refreshModels,
    refreshModelHealth,
    resetModelHealth,
    probeProvider,
    discoverHarnesses,
    connectHarness,
    saveRouteCandidates,
    refreshSessions,
    refreshSkillsAndMcp,
    toggleSkill,
    toggleMcp,
    testMcp,
    searchSymbols,
    switchMode,
    setActiveAgentSlug: (slug) => setState("activeAgentSlug", slug),
    setVariant: (variant) => setState("selectedVariant", variant),
    selectSession,
    newSession,
    renameSession,
    trashSession,
    forkSession,
    sendPrompt,
    cancelActiveRun,
    retryActiveRun,
    steerTeammate,
    pauseTeammate,
    resumeTeammate,
    decideApproval,
    setSelectedApprovalIdx: (idx) => setState("selectedApprovalIdx", idx),
    openFilePreview,
    closeDrawer: () => {
      setState("drawer", "open", false);
      setState("activeDrawer", null);
    },
    setActiveDrawer: (kind) => setState("activeDrawer", kind),
    toggleDiffView: () => setState("diffPreference", (cur) => (cur === "split" ? "unified" : cur === "unified" ? "auto" : "split")),
    setFileTreeTab: (tab) => {
      setState("fileTreeTab", tab);
      setState("selectedFileIdx", 0);
    },
    setFileTreeFilter: (q) => {
      setState("fileTreeFilter", q);
      setState("selectedFileIdx", 0);
    },
    setSelectedFileIdx: (idx) => setState("selectedFileIdx", idx),
    selectExpert: (handle) => setState("selectedExpertHandle", handle),
    createTerminal,
    selectTerminal: (id) => setState("activeTerminalId", id),
    sendTerminalInput,
    resizeActiveTerminal,
    closeTerminal,
    attachTerminalSnippet,
    setComposerTab: (tab) => setState("composerTab", tab),
    addAttachment: (label) => setState("composerAttachments", (list) => [...list, label]),
    removeAttachment: (idx) => setState("composerAttachments", (list) => list.filter((_, i) => i !== idx)),
    setDialog: (d) => setState("activeDialog", d),
    setEditingProviderId: (id) => setState("editingProviderId", id),
    setSelectedMessageId: (id) => setState("selectedMessageId", id),
    setActiveAnchorId: (id) => setState("activeAnchorId", id),
    setFindState: (patch) => setState("find", (cur) => ({ ...cur, ...patch })),
    setStatusBanner: (msg) => setState("statusBanner", msg),
    togglePane: (pane) => {
      if (pane === "filetree") {
        const next = !state.showFileTree;
        setState("showFileTree", next);
        setState("activeDrawer", next ? "files" : state.activeDrawer === "files" ? null : state.activeDrawer);
      } else if (pane === "sidebar") {
        const next = !state.showSidebar;
        setState("showSidebar", next);
        setState("activeDrawer", next ? "sidebar" : state.activeDrawer === "sidebar" ? null : state.activeDrawer);
      } else if (pane === "diff") {
        const next = !state.drawer.open;
        setState("drawer", "open", next);
        setState("activeDrawer", next ? "diff" : null);
      } else if (pane === "terminal") {
        const next = !state.showTerminal;
        setState("showTerminal", next);
        setState("activeDrawer", next ? "terminal" : state.activeDrawer === "terminal" ? null : state.activeDrawer);
        if (next && state.terminals.length === 0) void createTerminal();
      }
    },
    addProvider,
    updateProvider,
    deleteProvider,
    startWishFlow,
    applySseEvent,
    dispose,
  };
}

const StoreContext = createContext<AppStoreController>();

export function StoreProvider(props: { controller: AppStoreController; children: JSX.Element }) {
  return <StoreContext.Provider value={props.controller}>{props.children}</StoreContext.Provider>;
}

export function useStore(): AppStoreController {
  const ctx = useContext(StoreContext);
  if (!ctx) throw new Error("useStore must be used within StoreProvider");
  return ctx;
}
