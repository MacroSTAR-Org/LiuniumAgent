import { For, Show, createMemo } from "solid-js";
import { useStore } from "../context/store";
import { theme } from "../theme";

/**
 * Multi-tab embedded real OS PTY terminal dock (modeled after OpenCode terminals-tab.tsx + crates/terminal).
 * Renders @xterm/headless virtual screen state streamed over /client/v1/pty/{id}/ws.
 */
export function TerminalDock(props: { focused?: boolean }) {
  const store = useStore();
  const s = () => store.state;
  const activeTab = createMemo(() => s().terminals.find((t) => t.info.id === s().activeTerminalId));

  return (
    <Show when={s().showTerminal}>
      <box
        flexDirection="column"
        width="100%"
        height={s().terminalHeight}
        border={["top"]}
        borderColor={props.focused ? theme.borderFocused : theme.border}
        backgroundColor="#0a0d12"
      >
        {/* Terminal Tab Bar */}
        <box flexDirection="row" justifyContent="space-between" backgroundColor={theme.raised} paddingLeft={1} paddingRight={1}>
          <box flexDirection="row" gap={1}>
            <text fg={props.focused ? theme.accent : theme.textMuted}>
              <b>PTY</b>
            </text>
            <For each={s().terminals}>
              {(tab) => {
                const isCur = () => tab.info.id === s().activeTerminalId;
                return (
                  <box
                    backgroundColor={isCur() ? theme.accentBg : undefined}
                    onMouseUp={() => store.selectTerminal(tab.info.id)}
                  >
                    <text fg={isCur() ? theme.text : theme.textMuted}>
                      {` ${tab.info.title}#${tab.info.id.slice(-3)}${tab.exitCode !== null ? `(${tab.exitCode})` : ""} `}
                    </text>
                  </box>
                );
              }}
            </For>
            <text fg={theme.green} onMouseUp={() => void store.createTerminal()}>
              {" +New "}
            </text>
          </box>
          <text fg={theme.textDim}>
            {props.focused ? "[RAW PTY] [Ctrl+`] exit focus · [Ctrl+T] attach" : "[Ctrl+`] focus/hide"}
          </text>
        </box>

        {/* Live Virtual Screen Grid */}
        <box flexDirection="column" flexGrow={1} paddingLeft={1} paddingRight={1}>
          <Show
            when={activeTab()}
            fallback={
              <text fg={theme.textDim}>{"No active terminal. Press [+] or Ctrl+N to spawn a real OS PTY shell."}</text>
            }
          >
            {(tab) => (
              <For each={tab().lines}>
                {(line, rowIdx) => {
                  const isCursorRow = () => props.focused && rowIdx() === tab().cursorY;
                  return (
                    <text fg={tab().connected ? theme.text : theme.textMuted}>
                      {isCursorRow() ? `${line}▌` : line}
                    </text>
                  );
                }}
              </For>
            )}
          </Show>
        </box>
      </box>
    </Show>
  );
}
