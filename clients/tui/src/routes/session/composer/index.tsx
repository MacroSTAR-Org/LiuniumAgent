import { For, Show, createMemo, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../../../context/store";
import { useTheme } from "../../../context/theme";
import { truncateEnd } from "../../../util/layout";
import { buildComposerTabs, type ComposerTabId } from "./tabs";
import { SubagentsTab } from "./subagents-tab";
import { JobsTab } from "./jobs-tab";
import { ShellTab } from "./shell-tab";

export const SLASH_COMMANDS: Array<{ cmd: string; desc: string }> = [
  { cmd: "/model", desc: "Model switcher, probe & health" },
  { cmd: "/variant", desc: "Reasoning variant (none..xhigh)" },
  { cmd: "/agent", desc: "Switch coding mode / agent" },
  { cmd: "/new", desc: "Start a new coding session" },
  { cmd: "/sessions", desc: "List / switch sessions" },
  { cmd: "/rename", desc: "Rename current session" },
  { cmd: "/delete", desc: "Trash current session" },
  { cmd: "/fork", desc: "Fork current session" },
  { cmd: "/timeline", desc: "Jump to turn anchor #1..#N" },
  { cmd: "/find", desc: "Find text inside session" },
  { cmd: "/diff", desc: "Workspace file changes (Split/Unified)" },
  { cmd: "/files", desc: "Toggle FileTree drawer" },
  { cmd: "/sidebar", desc: "Toggle Sidebar drawer" },
  { cmd: "/terminal", desc: "Toggle PTY terminal drawer" },
  { cmd: "/mcp", desc: "MCP servers status & test" },
  { cmd: "/skill", desc: "Layered skills & shadow info" },
  { cmd: "/status", desc: "Kernel, tools, health & Gemini gap" },
  { cmd: "/errors", desc: "Last error & failover details" },
  { cmd: "/theme", desc: "Switch color theme (6 themes)" },
  { cmd: "/wish", desc: "Explicit TinaChat wish-planner" },
  { cmd: "/help", desc: "Keyboard shortcuts & help" },
];

export interface MultiTabComposerProps {
  width: number;
  value: string;
  onChange: (next: string) => void;
  active: boolean;
  onSubmit: (text: string) => void;
  onSlashCommand: (raw: string) => void;
}

export function MultiTabComposer(props: MultiTabComposerProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const [acIdx, setAcIdx] = createSignal(0);

  const tabs = createMemo(() =>
    buildComposerTabs({
      subagents: store.state.experts.length,
      jobs: (store.state.activeRunId ? 1 : 0) + store.state.teamPlan.length + store.state.taskNodes.length,
      shells: store.state.terminals.length,
    }),
  );

  const slashMatch = createMemo(() => {
    const val = props.value;
    if (!val.startsWith("/") || val.includes("\n")) return null;
    const q = val.slice(1).toLowerCase();
    return SLASH_COMMANDS.filter((c) => c.cmd.slice(1).toLowerCase().includes(q) || c.desc.toLowerCase().includes(q)).slice(0, 6);
  });

  const mentionMatch = createMemo(() => {
    const m = props.value.match(/(?:^|\s)@([^\s]*)$/);
    if (!m) return null;
    const q = (m[1] ?? "").toLowerCase();
    const files: Array<{ label: string; insert: string; kind: string }> = [];
    const walk = (nodes: typeof store.state.fileTree) => {
      for (const n of nodes) {
        if (n.kind === "file" && n.path.toLowerCase().includes(q)) files.push({ label: n.path, insert: n.path, kind: "file" });
        if (n.children) walk(n.children);
      }
    };
    walk(store.state.fileTree);
    const syms = store.state.symbolCache
      .filter((s) => s.name.toLowerCase().includes(q))
      .map((s) => ({ label: `${s.name} (${s.path}:${s.line})`, insert: `${s.path}#L${s.line}`, kind: s.kind }));
    const agents = store.state.experts
      .filter((e) => (e.handle ?? "").toLowerCase().includes(q))
      .map((e) => ({ label: `@${e.handle} (${e.status ?? "idle"})`, insert: e.handle ?? "", kind: "agent" }));
    return [...agents, ...syms, ...files].slice(0, 6);
  });

  const popupItems = createMemo(() => {
    if (store.state.composerTab !== "prompt") return [];
    const s = slashMatch();
    if (s && s.length > 0) return s.map((c) => ({ kind: "slash" as const, label: `${c.cmd}  ${c.desc}`, value: c.cmd }));
    const m = mentionMatch();
    if (m && m.length > 0) return m.map((x) => ({ kind: "mention" as const, label: `[${x.kind}] ${x.label}`, value: x.insert }));
    return [];
  });

  const applyPopupItem = (item: { kind: "slash" | "mention"; value: string }) => {
    if (item.kind === "slash") {
      props.onChange(`${item.value} `);
    } else {
      props.onChange(props.value.replace(/@([^\s]*)$/, `@${item.value} `));
    }
    setAcIdx(0);
  };

  useKeyboard((evt) => {
    if (!props.active || store.state.activeDialog || store.state.find.open) return;

    if (evt.meta && evt.name && ["1", "2", "3", "4"].includes(evt.name)) {
      const order: ComposerTabId[] = ["prompt", "subagents", "jobs", "shell"];
      store.setComposerTab(order[Number(evt.name) - 1]!);
      return;
    }

    if (store.state.composerTab !== "prompt") return;

    const popup = popupItems();
    if (popup.length > 0) {
      if (evt.name === "up") {
        evt.preventDefault?.();
        setAcIdx((i) => Math.max(0, i - 1));
        return;
      }
      if (evt.name === "down") {
        evt.preventDefault?.();
        setAcIdx((i) => Math.min(popup.length - 1, i + 1));
        return;
      }
      if (evt.name === "tab") {
        evt.preventDefault?.();
        const cur = popup[Math.min(acIdx(), popup.length - 1)];
        if (cur) applyPopupItem(cur);
        return;
      }
    }

    if ((evt.name === "return" || evt.name === "enter") && evt.shift) {
      evt.preventDefault?.();
      props.onChange(props.value + "\n");
      return;
    }
    if (evt.ctrl && evt.name === "j") {
      evt.preventDefault?.();
      props.onChange(props.value + "\n");
      return;
    }
    if (evt.name === "return" || evt.name === "enter") {
      evt.preventDefault?.();
      const raw = props.value.trim();
      if (!raw) return;
      if (raw.startsWith("/")) {
        props.onChange("");
        props.onSlashCommand(raw);
      } else {
        props.onChange("");
        props.onSubmit(raw);
      }
      return;
    }
    if (evt.name === "backspace") {
      evt.preventDefault?.();
      props.onChange(props.value.slice(0, -1));
      return;
    }
    if (evt.name === "space") {
      props.onChange(props.value + " ");
      return;
    }
    if (!evt.ctrl && !evt.meta) {
      const ch = evt.sequence && evt.sequence.length === 1 ? evt.sequence : evt.name && evt.name.length === 1 ? evt.name : "";
      if (ch) {
        props.onChange(props.value + ch);
        if (ch === "@" || props.value.includes("@")) {
          const m = (props.value + ch).match(/@([^\s]*)$/);
          if (m && m[1] && m[1].length >= 2) void store.searchSymbols(m[1]);
        }
      }
    }
  });

  const displayLines = createMemo(() => {
    const raw = props.value;
    if (!raw) return ["Ask the coding agent, @file/symbol#L1-L20, or /command…"];
    const lines = raw.split("\n");
    return lines.slice(-3);
  });

  return (
    <box flexDirection="column" width="100%" backgroundColor={tokens().bgPanel} border borderColor={props.active ? tokens().borderActive : tokens().border}>
      <Show when={popupItems().length > 0}>
        <box flexDirection="column" backgroundColor={tokens().bgElement} paddingLeft={1} paddingRight={1} width="100%">
          <For each={popupItems()}>
            {(item, i) => (
              <box backgroundColor={i() === acIdx() ? tokens().bgSelected : undefined} width="100%">
                <text fg={i() === acIdx() ? tokens().fg : tokens().fgMuted}>
                  {truncateEnd(`${i() === acIdx() ? "▸ " : "  "}${item.label}`, Math.max(20, props.width - 4))}
                </text>
              </box>
            )}
          </For>
        </box>
      </Show>

      <box flexDirection="row" justifyContent="space-between" paddingLeft={1} paddingRight={1} width="100%" backgroundColor={tokens().bgElement}>
        <text fg={tokens().fg}>
          {tabs()
            .map((t) => {
              const mark = store.state.composerTab === t.id ? `[${t.label}${t.count != null ? `:${t.count}` : ""}]` : ` ${t.label}${t.count != null ? `:${t.count}` : ""} `;
              return mark;
            })
            .join(" ")}
        </text>
        <text fg={tokens().fgMuted}>
          {props.width >= 96 ? "Enter send · Ctrl+J newline · Alt+1..4 tabs" : "Enter · ^J · Alt+1..4"}
        </text>
      </box>

      <Show when={store.state.composerTab === "prompt"}>
        <box flexDirection="column" paddingLeft={1} paddingRight={1} minHeight={2} width="100%">
          <Show when={store.state.composerAttachments.length > 0}>
            <text fg={tokens().info}>
              {`Attachments: ${store.state.composerAttachments.length} (terminal/file context attached)`}
            </text>
          </Show>
          <For each={displayLines()}>
            {(line, idx) => (
              <text fg={props.value ? tokens().fg : tokens().fgMuted}>
                {truncateEnd(
                  `${idx() === 0 ? "› " : "  "}${line}${props.value && idx() === displayLines().length - 1 ? "▏" : ""}`,
                  Math.max(20, props.width - 4),
                )}
              </text>
            )}
          </For>
        </box>
      </Show>
      <Show when={store.state.composerTab === "subagents"}>
        <SubagentsTab width={props.width} active={props.active && store.state.composerTab === "subagents"} />
      </Show>
      <Show when={store.state.composerTab === "jobs"}>
        <JobsTab width={props.width} active={props.active && store.state.composerTab === "jobs"} />
      </Show>
      <Show when={store.state.composerTab === "shell"}>
        <ShellTab width={props.width} active={props.active && store.state.composerTab === "shell"} />
      </Show>
    </box>
  );
}
