import { For, Show, createMemo, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { lookupModelMetadata, resolveRouteChain, summarizeModelHealth } from "@liunium/client";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { truncateEnd } from "../util/layout";

const FULL_LOGO = [
  "██╗     ██╗██╗   ██╗███╗   ██╗██╗██╗   ██╗███╗   ███╗",
  "██║     ██║██║   ██║████╗  ██║██║██║   ██║████╗ ████║",
  "██║     ██║██║   ██║██╔██╗ ██║██║██║   ██║██╔████╔██║",
  "██║     ██║██║   ██║██║╚██╗██║██║██║   ██║██║╚██╔╝██║",
  "███████╗██║╚██████╔╝██║ ╚████║██║╚██████╔╝██║ ╚═╝ ██║",
  "╚══════╝╚═╝ ╚═════╝ ╚═╝  ╚═══╝╚═╝ ╚═════╝ ╚═╝     ╚═╝",
];

const COMPACT_LOGO = [
  "┌──────────────────────────────┐",
  "│  LIUNIUM  ·  CODING AGENT    │",
  "└──────────────────────────────┘",
];

export interface HomeRouteProps {
  width: number;
  height: number;
  active: boolean;
  onStartPrompt: () => void;
  onOpenSession: (sessionId: string) => void;
}

export function HomeRoute(props: HomeRouteProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const [selectedIdx, setSelectedIdx] = createSignal(0);

  const recentSessions = createMemo(() => store.state.sessions.slice(0, props.height < 26 ? 3 : 6));
  const activeRoute = createMemo(() =>
    resolveRouteChain("chat", store.state.routes, store.state.providers, store.state.modelCatalog),
  );
  const modelPill = createMemo(() => {
    const p = activeRoute().primary;
    if (p) {
      const meta = lookupModelMetadata(p.model);
      return `${p.provider?.display_name ?? "primary"}/${p.model} [${p.protocol}] · ${Math.round(meta.contextWindow / 1000)}k · var:${store.state.selectedVariant}`;
    }
    const first = store.state.providers[0];
    if (first?.model) return `${first.display_name ?? first.driver}/${first.model} [${first.protocol ?? "openai-chat"}]`;
    return "No model configured · Press Ctrl+M";
  });
  const health = createMemo(() => summarizeModelHealth(store.state.modelHealthSnapshot));
  const logoLines = createMemo(() => (props.width >= 96 && props.height >= 26 ? FULL_LOGO : COMPACT_LOGO));
  const gitSummary = createMemo(() => {
    const vcs = store.state.vcs;
    if (!vcs.is_git_repo) return "no-git";
    return `${vcs.branch ?? "HEAD"} (${vcs.changes.length} changed)`;
  });
  const toolSummary = createMemo(() =>
    store.state.toolReadiness ? `${store.state.toolReadiness.tool_count} tools ready` : "tools pending",
  );

  useKeyboard((evt) => {
    if (!props.active || store.state.activeDialog) return;
    if (evt.name === "up" && recentSessions().length > 0) {
      setSelectedIdx((i) => Math.max(0, i - 1));
    } else if (evt.name === "down" && recentSessions().length > 0) {
      setSelectedIdx((i) => Math.min(recentSessions().length - 1, i + 1));
    } else if ((evt.name === "return" || evt.name === "enter") && recentSessions()[selectedIdx()]) {
      const s = recentSessions()[selectedIdx()]!;
      props.onOpenSession(s.id);
    }
  });

  const innerW = createMemo(() => Math.max(40, props.width - 4));

  return (
    <box
      flexDirection="column"
      alignItems="center"
      justifyContent="center"
      width="100%"
      flexGrow={1}
      backgroundColor={tokens().bg}
      paddingLeft={2}
      paddingRight={2}
    >
      <For each={logoLines()}>
        {(line) => <text fg={tokens().accent}>{truncateEnd(line, innerW())}</text>}
      </For>
      <box height={1} />
      <text fg={tokens().fg}>
        {truncateEnd(`Workspace: ${store.state.workspace}  ·  ${gitSummary()}  ·  ${toolSummary()}`, innerW())}
      </text>
      <text fg={health().severity === "error" ? tokens().error : tokens().fgMuted}>
        {truncateEnd(`Model: ${modelPill()}  ·  Health: ${health().label}`, innerW())}
      </text>
      <box height={1} />
      <box
        flexDirection="column"
        width={Math.min(innerW(), 76)}
        backgroundColor={tokens().bgPanel}
        border
        borderColor={tokens().border}
        paddingLeft={1}
        paddingRight={1}
      >
        <box flexDirection="row" justifyContent="space-between" width="100%">
          <text fg={tokens().accent}>Recent Sessions</text>
          <text fg={tokens().fgMuted}>mode: {store.state.mode} (coding)</text>
        </box>
        <Show
          when={recentSessions().length > 0}
          fallback={
            <text fg={tokens().fgMuted}>No sessions yet — type below to start coding immediately.</text>
          }
        >
          <For each={recentSessions()}>
            {(sess, idx) => (
              <box
                width="100%"
                backgroundColor={idx() === selectedIdx() ? tokens().bgSelected : undefined}
              >
                <text fg={idx() === selectedIdx() ? tokens().fg : tokens().fgMuted}>
                  {truncateEnd(
                    `${idx() === selectedIdx() ? "▸ " : "  "}${sess.title || sess.id.slice(0, 12)}  ${(sess.updated_at ?? "").slice(0, 10)}`,
                    Math.min(innerW() - 4, 72),
                  )}
                </text>
              </box>
            )}
          </For>
        </Show>
      </box>
      <box height={1} />
      <text fg={tokens().fgMuted}>
        {truncateEnd(
          props.width >= 96
            ? "Ctrl+P Palette · Ctrl+M Model & Health · Ctrl+B Files · Ctrl+S Sidebar · Ctrl+` Shell · /wish Planner"
            : "^P Cmds · ^M Model · ^B Files · ^S Side · ^` Shell · /wish",
          innerW(),
        )}
      </text>
    </box>
  );
}
