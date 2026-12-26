import { For, Show, createMemo } from "solid-js";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { truncateEnd } from "../util/layout";

export interface TerminalDockProps {
  width: number;
  height: number;
  focused: boolean;
}

export function TerminalDock(props: TerminalDockProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const active = createMemo(() => store.state.terminals.find((t) => t.info.id === store.state.activeTerminalId) ?? store.state.terminals[0] ?? null);
  const innerW = createMemo(() => Math.max(24, props.width - 4));
  const bodyRows = createMemo(() => Math.max(3, props.height - 3));

  return (
    <box
      flexDirection="column"
      width={props.width}
      height={props.height}
      backgroundColor={tokens().bgPanel}
      border
      borderColor={props.focused ? tokens().borderActive : tokens().border}
      paddingLeft={1}
      paddingRight={1}
    >
      <box flexDirection="row" justifyContent="space-between" width="100%">
        <text fg={tokens().accent}>
          {truncateEnd(
            active()
              ? `TERMINAL · ${active()!.info.title} (${active()!.connected ? "live" : "closed"}) [${active()!.cursorX},${active()!.cursorY}]`
              : "TERMINAL (PTY)",
            innerW() - 18,
          )}
        </text>
        <text fg={tokens().fgMuted}>^N new · ^T attach · Esc</text>
      </box>
      <box flexDirection="column" flexGrow={1} width="100%">
        <Show
          when={active()}
          fallback={<text fg={tokens().fgMuted}>No PTY terminal open yet. Press Ctrl+N or run a shell command.</text>}
        >
          <For each={active()!.lines.slice(-bodyRows())}>
            {(line) => <text fg={tokens().fg}>{truncateEnd(line, innerW())}</text>}
          </For>
        </Show>
      </box>
    </box>
  );
}
