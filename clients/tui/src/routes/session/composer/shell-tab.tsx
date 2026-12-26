import { For, Show, createMemo } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../../../context/store";
import { useTheme } from "../../../context/theme";
import { truncateEnd } from "../../../util/layout";

export function ShellTab(props: { width: number; active: boolean }) {
  const store = useStore();
  const { tokens } = useTheme();
  const activeTerm = createMemo(() => store.state.terminals.find((t) => t.info.id === store.state.activeTerminalId) ?? store.state.terminals[0] ?? null);

  useKeyboard((evt) => {
    if (!props.active) return;
    if (evt.ctrl && evt.name === "n") {
      void store.createTerminal();
    } else if (evt.ctrl && evt.name === "w" && activeTerm()) {
      void store.closeTerminal(activeTerm()!.info.id);
    } else if (evt.ctrl && evt.name === "t") {
      store.attachTerminalSnippet(20);
    }
  });

  return (
    <box flexDirection="column" width="100%" height={5} backgroundColor={tokens().bgPanel} paddingLeft={1} paddingRight={1}>
      <box flexDirection="row" justifyContent="space-between" width="100%">
        <text fg={tokens().accent}>
          {activeTerm()
            ? `PTY ${activeTerm()!.info.title} (${activeTerm()!.connected ? "live" : "closed"}) cx:${activeTerm()!.cursorX} cy:${activeTerm()!.cursorY}`
            : "PTY Shell — Press Ctrl+N to open"}
        </text>
        <text fg={tokens().fgMuted}>Tabs: {store.state.terminals.length}</text>
      </box>
      <Show when={activeTerm()} fallback={<text fg={tokens().fgMuted}>No active shell tab. ^N new · ^W close · ^T attach snippet</text>}>
        <For each={activeTerm()!.lines.slice(-3)}>
          {(line) => <text fg={tokens().fg}>{truncateEnd(line, Math.max(20, props.width - 4))}</text>}
        </For>
      </Show>
      <text fg={tokens().fgMuted}>^N new tab · ^W close · ^T attach output · ^` full terminal drawer</text>
    </box>
  );
}
