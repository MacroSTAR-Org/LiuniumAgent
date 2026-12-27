import { createMemo, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import {
  NATIVE_GEMINI_GAP_NOTE,
  REASONING_VARIANTS,
  formatFailoverReason,
  formatHealthEntryLine,
  summarizeModelHealth,
  type ReasoningVariant,
} from "@liunium/client";
import { useStore } from "../../context/store";
import { useTheme, type ThemeId } from "../../context/theme";
import { extractAnchors } from "../../routes/session/anchors";
import { DialogSelect, type DialogSelectOption } from "../../ui/DialogSelect";
import { truncateEnd } from "../../util/layout";

export function DialogVariant(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const options: DialogSelectOption<ReasoningVariant>[] = REASONING_VARIANTS.map((v) => ({
    id: v,
    label: v === store.state.selectedVariant ? `${v} (active)` : v,
    description: v === "none" ? "Disable reasoning effort" : `Set reasoning effort = ${v}`,
    value: v,
  }));
  return (
    <DialogSelect
      title="Reasoning Variant"
      options={options}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        store.setVariant(opt.value);
        store.setStatusBanner(`Reasoning variant set to '${opt.value}'.`);
        props.onClose();
      }}
    />
  );
}

export function DialogAgent(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const options = createMemo<DialogSelectOption<string>[]>(() => {
    const defaults = [
      { id: "solo", label: "solo (coder)", description: "Default direct coding agent (read/edit/shell/git)", value: "solo" },
      { id: "team", label: "team", description: "Multi-agent coordinator + researcher/engineer/reviewer", value: "team" },
      { id: "plan", label: "plan", description: "Read-only architecture & implementation planning", value: "plan" },
      { id: "review", label: "review", description: "Code review & diagnostics specialist", value: "review" },
    ];
    for (const m of store.state.availableModes) {
      if (m.slug === "wish-planner" || defaults.some((d) => d.value === m.slug)) continue;
      defaults.push({ id: m.slug, label: m.display_name ? `${m.slug} (${m.display_name})` : m.slug, description: m.description ?? "Published mode", value: m.slug });
    }
    return defaults;
  });
  return (
    <DialogSelect
      title="Switch Mode / Coding Agent"
      footerHint="Note: wish-planner is strictly isolated behind /wish"
      options={options()}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        void store.switchMode(opt.value);
        props.onClose();
      }}
    />
  );
}

export function DialogRouteChain(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const options = createMemo<DialogSelectOption<string>[]>(() =>
    ["chat", "coding", "planning", "review", "fast"].map((purpose) => {
      const route = store.state.routes.find((r) => r.purpose === purpose);
      const chain = (route?.candidates ?? []).map((c) => {
        const p = store.state.providers.find((x) => x.id === c.provider_instance_id);
        return `${p?.display_name ?? c.provider_instance_id.slice(0, 6)}/${c.model}[${p?.protocol ?? "?"}]`;
      }).join(" → ");
      return { id: purpose, label: purpose, description: chain || "(unbound)", value: purpose };
    }),
  );
  return (
    <DialogSelect
      title="Route Primary/Backup Chains"
      footerHint="Enter to cycle primary model · [x] reset cooldown"
      options={options()}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        const providers = store.state.providers.filter((p) => p.model);
        if (providers.length === 0) return;
        const candidates = providers.map((p) => ({ provider_instance_id: p.id, model: p.model! }));
        void store.saveRouteCandidates(opt.value, candidates);
        props.onClose();
      }}
      onExtraKey={(k) => {
        if (k === "x") {
          void store.resetModelHealth();
          return true;
        }
        return false;
      }}
    />
  );
}

export function DialogSessionList(props: { width: number; height: number; onClose: () => void; onOpened: () => void }) {
  const store = useStore();
  const options = createMemo<DialogSelectOption<string>[]>(() =>
    store.state.sessions.map((s) => ({
      id: s.id,
      label: s.title || s.id.slice(0, 12),
      description: `${s.mode_slug ?? "solo"} · ${(s.updated_at ?? "").slice(0, 10)}`,
      value: s.id,
    })),
  );
  return (
    <DialogSelect
      title="Sessions"
      footerHint="Enter open · [r] rename · [f] fork · [d] trash"
      options={options()}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        void store.selectSession(opt.value);
        props.onOpened();
        props.onClose();
      }}
      onExtraKey={(k, cur) => {
        if (!cur) return false;
        if (k === "r") {
          store.setDialog("session-rename");
          return true;
        }
        if (k === "d") {
          void store.trashSession(cur.value);
          return true;
        }
        if (k === "f") {
          void store.selectSession(cur.value).then(() => store.forkSession());
          props.onClose();
          return true;
        }
        return false;
      }}
    />
  );
}

export function DialogTextInput(props: {
  title: string;
  initial: string;
  placeholder: string;
  width: number;
  height: number;
  onSubmit: (value: string) => void;
  onClose: () => void;
}) {
  const { tokens } = useTheme();
  const [val, setVal] = createSignal(props.initial);
  useKeyboard((evt) => {
    if (evt.name === "escape") props.onClose();
    else if (evt.name === "return" || evt.name === "enter") {
      props.onSubmit(val().trim());
      props.onClose();
    } else if (evt.name === "backspace") setVal((v) => v.slice(0, -1));
    else if (evt.name === "space") setVal((v) => v + " ");
    else if (!evt.ctrl && !evt.meta && evt.name && evt.name.length === 1) setVal((v) => v + evt.name);
  });
  return (
    <box flexDirection="column" width={props.width} height={Math.min(8, props.height)} backgroundColor={tokens().bgPanel} border borderColor={tokens().borderActive} paddingLeft={1} paddingRight={1}>
      <text fg={tokens().accent}>{props.title}</text>
      <box backgroundColor={tokens().bgElement} paddingLeft={1} width="100%">
        <text fg={tokens().fg}>{val() ? `${val()}▏` : `${props.placeholder}▏`}</text>
      </box>
      <text fg={tokens().fgMuted}>Enter confirm · Esc cancel</text>
    </box>
  );
}

export function DialogTimeline(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const anchors = createMemo(() =>
    extractAnchors(
      store.state.timeline.map((t) => ({
        id: t.id,
        kind: t.kind === "user" ? "user" : t.kind === "assistant" ? "assistant" : "system",
        content: t.text,
      })),
    ),
  );
  const options = createMemo<DialogSelectOption<string>[]>(() =>
    anchors().map((a) => ({
      id: a.itemId,
      label: `#${a.anchor} ${a.role}`,
      description: `${a.preview}${a.toolCount > 0 ? ` (${a.toolCount} tools)` : ""}`,
      value: a.itemId,
    })),
  );
  return (
    <DialogSelect
      title="Timeline Anchors"
      options={options()}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        store.setActiveAnchorId(opt.value);
        props.onClose();
      }}
    />
  );
}

export function DialogMessage(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const msg = () => store.state.timeline.find((m) => m.id === store.state.selectedMessageId) ?? store.state.timeline[store.state.timeline.length - 1];
  const options: DialogSelectOption<string>[] = [
    { id: "copy", label: "Copy Message Text", description: "Put message into composer attachment", value: "copy" },
    { id: "resend", label: "Resend Prompt", description: "Re-submit text to active agent", value: "resend" },
    { id: "fork", label: "Fork Session From Here", description: "POST /api/v1/sessions/:id/fork", value: "fork" },
  ];
  return (
    <DialogSelect
      title="Message Actions"
      options={options}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        const m = msg();
        if (opt.value === "copy" && m) store.addAttachment(m.text.slice(0, 200));
        else if (opt.value === "resend" && m) void store.sendPrompt(m.text);
        else if (opt.value === "fork") void store.forkSession(m?.id);
        props.onClose();
      }}
    />
  );
}

export function DialogMcp(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const options = createMemo<DialogSelectOption<string>[]>(() =>
    store.state.mcpServers.map((s) => ({
      id: s.id,
      label: s.name ?? s.id,
      badge: `${s.transport ?? "stdio"} · ${s.enabled === false ? "off" : s.status ?? "ready"}`,
      description: s.url ?? s.command ?? "",
      value: s.id,
    })),
  );
  return (
    <DialogSelect
      title="MCP Servers"
      footerHint="Enter toggle enable/disable · [t] test server · Esc"
      options={options()}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        const srv = store.state.mcpServers.find((x) => x.id === opt.value);
        void store.toggleMcp(opt.value, srv?.enabled === false);
      }}
      onExtraKey={(k, cur) => {
        if (k === "t" && cur) {
          void store.testMcp(cur.value);
          return true;
        }
        return false;
      }}
    />
  );
}

export function DialogSkill(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const options = createMemo<DialogSelectOption<string>[]>(() =>
    store.state.skills.map((sk) => ({
      id: String(sk.resource_id ?? sk.id ?? sk.name),
      label: sk.name ?? sk.slug ?? String(sk.resource_id ?? sk.id),
      badge: `${sk.scope ?? "builtin"} r:${sk.rank ?? 900}${sk.shadowed_by ? ` shadowed:${sk.shadowed_by}` : ""}`,
      description: sk.description ?? "",
      value: String(sk.resource_id ?? sk.id ?? sk.name),
    })),
  );
  return (
    <DialogSelect
      title="Skills Catalog (Layered)"
      footerHint="Enter toggle enable/disable · Esc close"
      options={options()}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        const sk = store.state.skills.find((x) => String(x.resource_id ?? x.id ?? x.name) === opt.value);
        void store.toggleSkill(opt.value, sk?.enabled === false);
      }}
    />
  );
}

export function DialogThemeList(props: { width: number; height: number; onClose: () => void }) {
  const { themes, themeId, setTheme } = useTheme();
  const options = createMemo<DialogSelectOption<ThemeId>[]>(() =>
    themes.map((th) => ({
      id: th.id,
      label: th.id === themeId() ? `${th.name} (active)` : th.name,
      description: `bg:${th.bg} accent:${th.accent}`,
      value: th.id,
    })),
  );
  return (
    <DialogSelect
      title="Color Themes (Live Preview)"
      footerHint="Enter apply & persist to tui-prefs.json · Esc"
      options={options()}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        setTheme(opt.value, true);
        props.onClose();
      }}
    />
  );
}

export function DialogStatus(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const { tokens } = useTheme();
  useKeyboard((evt) => {
    if (evt.name === "escape" || evt.name === "return") props.onClose();
    else if (evt.name === "x") void store.resetModelHealth();
  });
  const innerW = Math.max(28, props.width - 4);
  const summary = () => summarizeModelHealth(store.state.modelHealthSnapshot);
  const entries = () => store.state.modelHealthSnapshot?.entries ?? [];
  const failovers = () => store.state.modelHealthSnapshot?.recent_failovers ?? [];

  return (
    <box flexDirection="column" width={props.width} height={props.height} backgroundColor={tokens().bgPanel} border borderColor={tokens().borderActive} paddingLeft={1} paddingRight={1}>
      <text fg={tokens().accent}>System Status &amp; ModelHealthRegistry</text>
      <text fg={tokens().fg}>{truncateEnd(`Connection: ${store.state.connection} · Mode: ${store.state.mode}/${store.state.activeAgentSlug} · Tools: ${store.state.toolReadiness?.tool_count ?? 0}`, innerW)}</text>
      <text fg={tokens().fgMuted}>{truncateEnd(`Workspace: ${store.state.workspace} (${store.state.vcs.branch ?? "no-git"})`, innerW)}</text>
      <text fg={summary().severity === "error" ? tokens().error : tokens().success}>
        {truncateEnd(`Health: ${summary().label} · Providers: ${store.state.providers.length} · Routes: ${store.state.routes.length}`, innerW)}
      </text>
      {entries().slice(0, 4).map((e) => (
        <text fg={e.is_cooling ? tokens().error : tokens().fgMuted}>{truncateEnd(`  ${formatHealthEntryLine(e)}`, innerW)}</text>
      ))}
      {failovers().slice(0, 2).map((f) => (
        <text fg={tokens().warning}>{truncateEnd(`  ${formatFailoverReason(f)}`, innerW)}</text>
      ))}
      <text fg={tokens().warning}>{truncateEnd(`Gemini Gap: ${NATIVE_GEMINI_GAP_NOTE}`, innerW)}</text>
      <text fg={tokens().fgMuted}>[x] reset cooldowns · Enter/Esc close</text>
    </box>
  );
}

export function DialogErrorDetails(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const { tokens } = useTheme();
  useKeyboard((evt) => {
    if (evt.name === "escape" || evt.name === "return") props.onClose();
    else if (evt.name === "r") {
      void store.retryActiveRun();
      props.onClose();
    }
  });
  const err = () => store.state.lastError;
  const innerW = Math.max(28, props.width - 4);
  return (
    <box flexDirection="column" width={props.width} height={Math.min(14, props.height)} backgroundColor={tokens().bgPanel} border borderColor={tokens().error} paddingLeft={1} paddingRight={1}>
      <text fg={tokens().error}>Error &amp; Failover Details</text>
      <text fg={tokens().fg}>{truncateEnd(err() ? `${err()!.title}${err()!.category ? ` [${err()!.category}]` : ""}` : "No recent errors recorded.", innerW)}</text>
      <text fg={tokens().fgMuted}>{truncateEnd(err()?.message ?? "All operations completed cleanly.", innerW)}</text>
      <text fg={tokens().fgMuted}>[r] retry active run · Esc close</text>
    </box>
  );
}
