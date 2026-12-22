import { createContext, useContext, type JSX } from "solid-js";
import { createStore } from "solid-js/store";
import {
  LiuniumClient,
  type ApprovalRequest,
  type ExpertInstance,
  type FileTreeNode,
  type ModelInvocation,
  type ModelProvider,
  type ModelRoute,
  type PtySessionInfo,
  type SessionInfo,
  type SseEvent,
  type TeamPlanStep,
  type ToolLayerReadiness,
  type VcsFileChange,
  type VcsStatusResponse,
} from "@liunium/client";
import { FrecencyTracker, PromptStash, extractFileMentions } from "../prompt/mentions";
import { countDiffStats, type DiffViewMode } from "../util/diff";
import { TerminalEmulator } from "../util/terminal-emulator";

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

export type DialogKind = null | "palette" | "models" | "provider-add" | "sessions" | "mode" | "wish" | "help";

export interface AppState {
  workspace: string;
  mode: string;
  projectId: string | null;
  storageId: string | null;
  sessionId: string | null;
  activeRunId: string | null;
  lastEventSeq: number;
  runStatus: "idle" | "running" | "awaiting_approval" | "completed" | "failed" | "cancelled";
  connection: "connected" | "reconnecting" | "offline";
  toolReadiness: ToolLayerReadiness | null;
  mcpServers: Array<Record<string, unknown>>;
  availableModes: Array<{ slug: string; display_name?: string }>;
  sessions: SessionInfo[];
  providers: ModelProvider[];
  routes: ModelRoute[];
  modelHealth: ModelHealthHint[];
  timeline: TimelineItem[];
  experts: ExpertInstance[];
  selectedExpertHandle: string | null;
  teamPlan: TeamPlanStep[];
  approvals: ApprovalRequest[];
  selectedApprovalIdx: number;
  approvalPreviews: Record<string, { diff: string; additions: number; deletions: number }>;
  fileTree: FileTreeNode[];
  fileTreeTab: "files" | "changes";
  fileTreeFilter: string;
  selectedFileIdx: number;
  vcs: VcsStatusResponse;
  drawer: DrawerState;
  diffPreference: "auto" | DiffViewMode;
  showFileTree: boolean;
  showSidebar: boolean;
  showTerminal: boolean;
  terminalHeight: number;
  terminals: TerminalTabState[];
  activeTerminalId: string | null;
  composerAttachments: string[];
  activeDialog: DialogKind;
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
  refreshSessions: () => Promise<void>;
  switchMode: (slug: string) => Promise<void>;
  selectSession: (sessionId: string) => Promise<void>;
  sendPrompt: (text: string) => Promise<void>;
  cancelActiveRun: () => Promise<void>;
  decideApproval: (approvalId: string, decision: "approved" | "denied", reason?: string) => Promise<void>;
  setSelectedApprovalIdx: (idx: number) => void;
  openFilePreview: (relPath: string, asDiff?: boolean) => Promise<void>;
  closeDrawer: () => void;
  toggleDiffView: () => void;
  setFileTreeTab: (tab: "files" | "changes") => void;
  setFileTreeFilter: (query: string) => void;
  selectExpert: (handle: string | null) => void;
  createTerminal: () => Promise<void>;
  selectTerminal: (id: string) => void;
  sendTerminalInput: (data: string) => void;
  resizeActiveTerminal: (cols: number, rows: number) => void;
  closeTerminal: (id: string) => Promise<void>;
  attachTerminalSnippet: (maxLines?: number) => void;
  addAttachment: (label: string) => void;
  removeAttachment: (index: number) => void;
  setDialog: (dialog: DialogKind) => void;
  togglePane: (pane: "filetree" | "sidebar" | "terminal") => void;
  addProvider: (input: { display_name: string; base_url: string; model: string; api_key: string; bindAll: boolean }) => Promise<void>;
  startWishFlow: (goal: string) => Promise<void>;
  applySseEvent: (ev: SseEvent) => void;
  dispose: () => void;
}

export function createInitialState(workspace: string, mode: string): AppState {
  return {
    workspace,
    mode,
    projectId: null,
    storageId: null,
    sessionId: null,
    activeRunId: null,
    lastEventSeq: 0,
    runStatus: "idle",
    connection: "connected",
    toolReadiness: null,
    mcpServers: [],
    availableModes: [],
    sessions: [],
    providers: [],
    routes: [],
    modelHealth: [],
    timeline: [],
    experts: [],
    selectedExpertHandle: null,
    teamPlan: [],
    approvals: [],
    selectedApprovalIdx: 0,
    approvalPreviews: {},
    fileTree: [],
    fileTreeTab: "files",
    fileTreeFilter: "",
    selectedFileIdx: 0,
    vcs: { is_git_repo: false, branch: null, ahead: 0, behind: 0, changes: [] },
    drawer: { open: false, mode: "file", path: "", language: "text", content: "", diff: "", additions: 0, deletions: 0, scrollOffset: 0 },
    diffPreference: "auto",
    showFileTree: true,
    showSidebar: true,
    showTerminal: false,
    terminalHeight: 12,
    terminals: [],
    activeTerminalId: null,
    composerAttachments: [],
    activeDialog: null,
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

export function createAppStore(client: LiuniumClient, workspace: string, initialMode: string): AppStoreController {
  const [state, setState] = createStore<AppState>(createInitialState(workspace, initialMode));
  const frecency = new FrecencyTracker();
  const stash = new PromptStash();
  const ptySockets = new Map<string, WebSocket>();
  const ptyEmulators = new Map<string, TerminalEmulator>();
  let streamAbort: AbortController | null = null;
  let pollTimer: ReturnType<typeof setInterval> | null = null;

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
      if (idx < 0) {
        return [...list, { status: "running", generation_depth: 1, ...patch }];
      }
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

    if (type.includes("delta")) {
      const text = pickStr(payload, "text", "delta", "content");
      if (!text) return;
      const author = pickStr(payload, "handle", "agent_slug") ?? "assistant";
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
          },
        ];
      });
      return;
    }

    if (type.includes("reasoning")) {
      const text = pickStr(payload, "text", "summary");
      if (text) pushTimeline({ kind: "reasoning", author: pickStr(payload, "handle") ?? "assistant", text });
      return;
    }

    if (type.includes("team_spawn")) {
      const handle = pickStr(payload, "handle", "agent_slug") ?? "specialist";
      const scopeRaw = payload?.write_scope;
      const writeScope = Array.isArray(scopeRaw) ? scopeRaw.join(", ") : typeof scopeRaw === "string" ? scopeRaw : undefined;
      upsertExpert({
        handle,
        agent_slug: pickStr(payload, "agent_slug") ?? handle,
        role: pickStr(payload, "role"),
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
      if (Array.isArray(rawTasks)) {
        setState("teamPlan", rawTasks as TeamPlanStep[]);
      }
      pushTimeline({ kind: "team_plan", title: "plan", text: JSON.stringify(payload).slice(0, 200) });
      return;
    }

    if (type.includes("tool")) {
      const toolId = pickStr(payload, "tool_id", "tool") ?? type;
      const status = pickStr(payload, "status") ?? "";
      const handle = pickStr(payload, "handle", "agent_slug");
      if (handle) upsertExpert({ handle, current_tool: status === "completed" ? undefined : toolId });
      pushTimeline({ kind: "tool", author: handle, title: toolId, status, text: `${toolId} ${status}`.trim() });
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
      pushTimeline({ kind: "error", title: type, text: ev.data.slice(0, 400) });
      return;
    }

    if (type === "run.completed" || type === "completed" || type === "turn.completed") {
      setState("runStatus", "completed");
      setState("timeline", (list) =>
        list.map((item) => (item.status === "streaming" ? { ...item, status: "done" } : item)),
      );
      setState("experts", (list) => list.map((e) => (e.status === "running" ? { ...e, status: "done" } : e)));
      void refreshWorkspace();
    }
  };

  const hydrateApprovalPreview = async (approval: ApprovalRequest) => {
    const toolId = (approval.tool_id ?? approval.tool ?? "").toLowerCase();
    if (toolId !== "write_file" && toolId !== "edit_file") return;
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
      setState("approvalPreviews", approval.id, {
        diff: preview.diff,
        additions: preview.additions,
        deletions: preview.deletions,
      });
    } catch {
      // non-fatal preview error
    }
  };

  const refreshApprovals = async () => {
    try {
      const list = await scopedClient().listApprovals("pending");
      setState("approvals", list);
      if (state.selectedApprovalIdx >= list.length) {
        setState("selectedApprovalIdx", Math.max(0, list.length - 1));
      }
      if (list.length > 0 && state.runStatus === "idle") {
        setState("runStatus", "awaiting_approval");
      }
      for (const item of list) {
        void hydrateApprovalPreview(item);
      }
    } catch {
      // ignore transient error
    }
  };

  const refreshWorkspace = async () => {
    try {
      const [tree, vcs] = await Promise.all([
        client.getFileTree(".", 3, false),
        client.getVcsStatus(),
      ]);
      setState("fileTree", tree.entries);
      setState("vcs", vcs);
      setState("connection", "connected");
    } catch {
      setState("connection", "reconnecting");
    }
  };

  const refreshModels = async () => {
    try {
      const [providers, routes, invocations] = await Promise.all([
        client.listProviders(),
        client.listRoutes(),
        client.listModelInvocations(30),
      ]);
      setState("providers", providers);
      setState("routes", routes);
      setState("modelHealth", deriveModelHealth(invocations));
    } catch {
      // ignore
    }
  };

  const refreshSessions = async () => {
    try {
      const sessions = await scopedClient().listSessions();
      setState("sessions", sessions);
    } catch {
      // ignore
    }
  };

  const hydrate = async () => {
    try {
      const [readiness, modes, mcp] = await Promise.all([
        client.getToolLayerReadiness().catch(() => null),
        client.listAgentModes().catch(() => []),
        client.listMcpServers().catch(() => []),
      ]);
      if (readiness) setState("toolReadiness", readiness);
      setState(
        "availableModes",
        modes.map((m) => ({ slug: m.slug, display_name: m.display_name })),
      );
      setState("mcpServers", mcp);
      setState("connection", "connected");
    } catch {
      setState("connection", "offline");
    }

    await Promise.all([refreshWorkspace(), refreshApprovals(), refreshModels(), refreshSessions()]);

    pollTimer = setInterval(() => {
      void refreshWorkspace();
      void refreshApprovals();
      if (state.activeRunId && (state.runStatus === "running" || state.runStatus === "awaiting_approval")) {
        void scopedClient()
          .getRunOrchestration(state.activeRunId)
          .then((orch) => {
            if (Array.isArray(orch.agent_instances) && orch.agent_instances.length > 0) {
              setState("experts", orch.agent_instances);
            }
            if (Array.isArray(orch.tasks) && orch.tasks.length > 0) {
              setState("teamPlan", orch.tasks);
            }
          })
          .catch(() => {});
      }
    }, 3000);
  };

  const ensureSession = async (): Promise<string> => {
    if (state.sessionId) return state.sessionId;
    const modeVersionId = await client.resolvePublishedModeVersionId(state.mode);
    let projectId = state.projectId;
    let storageId = state.storageId;
    if (!projectId) {
      const name = workspace.split("/").filter(Boolean).pop() ?? "workspace";
      const proj = await client.createProject(name, workspace);
      projectId = proj.id;
      storageId = proj.storage_id ?? null;
      setState("projectId", projectId);
      setState("storageId", storageId);
    }
    const scoped = storageId ? client.withStorageScope(storageId) : client;
    const session = await scoped.createSession(projectId, `${state.mode} session`, modeVersionId);
    setState("sessionId", session.id);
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
        pushTimeline({ kind: "error", title: "stream_error", text: String(err) });
      }
    }
  };

  const sendPrompt = async (rawText: string) => {
    const trimmed = rawText.trim();
    if (!trimmed) return;

    stash.pushHistory(trimmed);
    const refs = extractFileMentions(trimmed);
    for (const ref of refs) frecency.record(ref.path);

    // Expand attached terminal snippets / file context notes cleanly.
    const attachmentBlock =
      state.composerAttachments.length > 0
        ? `\n\n[Attached Context]\n${state.composerAttachments.join("\n---\n")}`
        : "";
    const fullContent = trimmed + attachmentBlock;

    pushTimeline({ kind: "user", author: "you", text: trimmed });
    setState("composerAttachments", []);
    setState("runStatus", "running");

    try {
      const sessionId = await ensureSession();
      const resp = await scopedClient().submitInteraction(sessionId, fullContent);
      if (resp.run_id) {
        setState("activeRunId", resp.run_id);
        setState("lastEventSeq", 0);
        void streamRun(resp.run_id);
      }
    } catch (err) {
      setState("runStatus", "failed");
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

  const decideApproval = async (approvalId: string, decision: "approved" | "denied", reason?: string) => {
    try {
      await scopedClient().decideApproval(approvalId, decision, reason);
      pushTimeline({
        kind: "approval",
        title: decision,
        text: `${decision.toUpperCase()} approval ${approvalId.slice(0, 8)}${reason ? ` (${reason})` : ""}`,
      });
      await refreshApprovals();
      if (state.approvals.length === 0 && state.runStatus === "awaiting_approval") {
        setState("runStatus", "running");
      }
      await refreshWorkspace();
    } catch (err) {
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
          path: diffRes.path,
          language: relPath.split(".").pop() ?? "text",
          content: "",
          diff: diffRes.diff,
          additions: diffRes.additions,
          deletions: diffRes.deletions,
          scrollOffset: 0,
        });
      } else {
        const file = await client.readFile(relPath);
        setState("drawer", {
          open: true,
          mode: "file",
          path: file.path,
          language: file.language,
          content: file.content,
          diff: "",
          additions: 0,
          deletions: 0,
          scrollOffset: 0,
        });
      }
    } catch (err) {
      pushTimeline({ kind: "error", text: `Failed to open ${relPath}: ${String(err)}` });
    }
  };

  const switchMode = async (slug: string) => {
    await client.resolvePublishedModeVersionId(slug);
    setState("mode", slug);
    setState("sessionId", null);
    setState("statusBanner", `Mode switched to ${slug}. Next prompt starts a new session.`);
    pushTimeline({ kind: "system", text: `Switched expert mode to '${slug}'.` });
  };

  const selectSession = async (sessionId: string) => {
    setState("sessionId", sessionId);
    try {
      const messages = await scopedClient().listSessionMessages(sessionId);
      setState(
        "timeline",
        messages.map((m, idx) => ({
          id: m.id ?? `hist-${idx}`,
          kind: m.role === "user" ? "user" : "assistant",
          timestamp: (m.created_at ?? "").slice(11, 19),
          author: m.role ?? "assistant",
          text: typeof m.content === "string" ? m.content : JSON.stringify(m.content ?? ""),
        })),
      );
    } catch (err) {
      pushTimeline({ kind: "error", text: `Failed to load session: ${String(err)}` });
    }
  };

  const createTerminal = async () => {
    try {
      const info = await client.createPty({
        session_id: state.sessionId ?? undefined,
        cols: 100,
        rows: Math.max(8, state.terminalHeight - 2),
      });
      const emu = new TerminalEmulator(info.cols, info.rows);
      ptyEmulators.set(info.id, emu);

      setState("terminals", (list) => [
        ...list,
        { info, lines: emu.snapshot().lines, cursorX: 0, cursorY: 0, connected: false, exitCode: null },
      ]);
      setState("activeTerminalId", info.id);
      setState("showTerminal", true);

      const ws = new WebSocket(client.ptyWebSocketUrl(info.id));
      ws.binaryType = "arraybuffer";
      ptySockets.set(info.id, ws);

      ws.onopen = () => {
        setState("terminals", (t) => t.info.id === info.id, "connected", true);
      };

      ws.onmessage = async (event) => {
        if (typeof event.data === "string") {
          const ctrl = tryParseJson(event.data);
          if (ctrl?.type === "exit") {
            setState("terminals", (t) => t.info.id === info.id, "exitCode", Number(ctrl.code ?? 0));
            return;
          }
          await emu.write(event.data);
        } else {
          await emu.write(new Uint8Array(event.data as ArrayBuffer));
        }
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
      pushTimeline({ kind: "error", text: `Failed to start PTY terminal: ${String(err)}` });
    }
  };

  const sendTerminalInput = (data: string) => {
    const id = state.activeTerminalId;
    if (!id) return;
    const ws = ptySockets.get(id);
    if (ws && ws.readyState === WebSocket.OPEN) {
      ws.send(new TextEncoder().encode(data));
    }
  };

  const resizeActiveTerminal = (cols: number, rows: number) => {
    const id = state.activeTerminalId;
    if (!id) return;
    const emu = ptyEmulators.get(id);
    emu?.resize(cols, rows);
    const ws = ptySockets.get(id);
    if (ws && ws.readyState === WebSocket.OPEN) {
      ws.send(JSON.stringify({ type: "resize", cols, rows }));
    }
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
      if (state.activeTerminalId === id) {
        setState("activeTerminalId", next[next.length - 1]?.info.id ?? null);
      }
      return next;
    });
  };

  const attachTerminalSnippet = (maxLines = 30) => {
    const id = state.activeTerminalId;
    if (!id) return;
    const emu = ptyEmulators.get(id);
    if (!emu) return;
    const snippet = emu.getRecentOutput(maxLines);
    if (!snippet) return;
    setState("composerAttachments", (list) => [...list, `[Terminal ${id}]\n${snippet}`]);
    setState("statusBanner", `Attached last ${Math.min(maxLines, snippet.split("\n").length)} terminal line(s) to composer.`);
  };

  const addProvider = async (input: {
    display_name: string;
    base_url: string;
    model: string;
    api_key: string;
    bindAll: boolean;
  }) => {
    const created = await client.createProvider({
      display_name: input.display_name,
      base_url: input.base_url,
      model: input.model,
      api_key: input.api_key,
    });
    if (input.bindAll) {
      const purposes = [
        "experts-planning",
        "experts-orchestration",
        "experts-fast-read",
        "experts-reasoning",
        "experts-vision",
        "experts-coding",
        "experts-reasoning-code",
        "experts-tools",
        "experts-review",
        "experts-docs",
      ];
      for (const purpose of purposes) {
        await client.setRouteCandidates(purpose, [{ provider_instance_id: created.id, model: input.model }]);
      }
    }
    await refreshModels();
    pushTimeline({ kind: "system", text: `Added provider '${input.display_name}' (${input.model}) securely to kernel.` });
  };

  const startWishFlow = async (goal: string) => {
    const human = await client.registerTinaChatParticipant({
      handle: `owner-${crypto.randomUUID().slice(0, 8)}`,
      display_name: "Owner",
      kind: "human",
    });
    const planner = await client.registerTinaChatParticipant({
      handle: `wish-planner-${crypto.randomUUID().slice(0, 6)}`,
      display_name: "Wish Planner",
      kind: "agent",
      job_title: "Wish Planner",
      receive_human_messages: true,
      can_interpret_intent: true,
      discoverable: true,
    });
    const conv = await client.createTinaChatConversation({
      actor_id: human.id,
      title: goal.slice(0, 60),
      participant_ids: [planner.id],
    });
    pushTimeline({
      kind: "team_message",
      author: "wish-planner",
      title: "tina-chat",
      text: `Created wish-planning conversation ${String(conv.id ?? "")} for: "${goal}". Unresolved blocking_questions block execution with HTTP 409 intent_requires_clarification.`,
    });
  };

  const dispose = () => {
    streamAbort?.abort();
    if (pollTimer) clearInterval(pollTimer);
    for (const ws of ptySockets.values()) {
      try { ws.close(); } catch {}
    }
    for (const emu of ptyEmulators.values()) {
      emu.dispose();
    }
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
    refreshSessions,
    switchMode,
    selectSession,
    sendPrompt,
    cancelActiveRun,
    decideApproval,
    setSelectedApprovalIdx: (idx) => setState("selectedApprovalIdx", idx),
    openFilePreview,
    closeDrawer: () => setState("drawer", "open", false),
    toggleDiffView: () =>
      setState("diffPreference", (cur) => (cur === "split" ? "unified" : cur === "unified" ? "auto" : "split")),
    setFileTreeTab: (tab) => {
      setState("fileTreeTab", tab);
      setState("selectedFileIdx", 0);
    },
    setFileTreeFilter: (q) => {
      setState("fileTreeFilter", q);
      setState("selectedFileIdx", 0);
    },
    selectExpert: (handle) => setState("selectedExpertHandle", handle),
    createTerminal,
    selectTerminal: (id) => setState("activeTerminalId", id),
    sendTerminalInput,
    resizeActiveTerminal,
    closeTerminal,
    attachTerminalSnippet,
    addAttachment: (label) => setState("composerAttachments", (list) => [...list, label]),
    removeAttachment: (idx) => setState("composerAttachments", (list) => list.filter((_, i) => i !== idx)),
    setDialog: (d) => setState("activeDialog", d),
    togglePane: (pane) => {
      if (pane === "filetree") setState("showFileTree", (v) => !v);
      else if (pane === "sidebar") setState("showSidebar", (v) => !v);
      else if (pane === "terminal") {
        const next = !state.showTerminal;
        setState("showTerminal", next);
        if (next && state.terminals.length === 0) void createTerminal();
      }
    },
    addProvider,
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
