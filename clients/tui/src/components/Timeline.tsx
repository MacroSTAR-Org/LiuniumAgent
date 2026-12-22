import { For, Show, createMemo } from "solid-js";
import { useStore, type TimelineItem } from "../context/store";
import { theme } from "../theme";

function itemColor(kind: TimelineItem["kind"]): string {
  switch (kind) {
    case "user":
      return theme.accent;
    case "assistant":
      return theme.text;
    case "reasoning":
      return theme.textDim;
    case "team_spawn":
      return theme.magenta;
    case "team_message":
      return theme.cyan;
    case "team_plan":
      return theme.green;
    case "tool":
      return theme.textMuted;
    case "approval":
      return theme.yellow;
    case "error":
      return theme.red;
    default:
      return theme.textMuted;
  }
}

/**
 * Virtualized/scrollable session timeline showing streaming deltas, reasoning summaries,
 * multi-agent team_spawn / team_message / team_plan events, tool activity, and specialist drill-down.
 */
export function Timeline(props: { focused?: boolean }) {
  const store = useStore();
  const s = () => store.state;

  const filtered = createMemo(() => {
    const handle = s().selectedExpertHandle;
    if (!handle) return s().timeline;
    return s().timeline.filter(
      (item) =>
        item.kind === "user" ||
        item.kind === "system" ||
        item.author === handle ||
        item.target === handle ||
        item.text.includes(`@${handle}`),
    );
  });

  return (
    <box
      flexDirection="column"
      flexGrow={1}
      width="100%"
      paddingLeft={1}
      paddingRight={1}
      paddingTop={0}
      backgroundColor={theme.bg}
    >
      <Show when={s().selectedExpertHandle}>
        <box backgroundColor={theme.raised} paddingLeft={1} paddingRight={1} marginBottom={0}>
          <text fg={theme.magenta}>
            <b>{`Coordinator › @${s().selectedExpertHandle}`}</b>
            <span style={{ fg: theme.textDim }}>{"   ([Esc] back to full team stream)"}</span>
          </text>
        </box>
      </Show>

      <scrollbox flexGrow={1} stickyScroll={true} stickyStart="bottom">
        <Show
          when={filtered().length > 0}
          fallback={
            <box flexDirection="column" paddingTop={1} gap={0}>
              <text fg={theme.accent}>
                <b>LiuniumAgent · OpenCode-grade Workspace</b>
              </text>
              <text fg={theme.textMuted}>
                {`Mode: ${s().mode} · Kernel connected · ${s().toolReadiness?.tool_count ?? 0} tools ready`}
              </text>
              <text fg={theme.textDim}>
                {"Type @ to mention files/experts, / for commands, Ctrl+P palette, Ctrl+B files, Ctrl+S sidebar, Ctrl+` PTY terminal."}
              </text>
            </box>
          }
        >
          <For each={filtered()}>
            {(item) => (
              <box flexDirection="column" marginBottom={1}>
                <Show when={item.kind === "user"}>
                  <box backgroundColor={theme.accentBg} paddingLeft={1} paddingRight={1}>
                    <text fg={theme.accent}>
                      <b>{`› you `}</b>
                      <span style={{ fg: theme.textDim }}>{item.timestamp}</span>
                    </text>
                  </box>
                  <box paddingLeft={1}>
                    <text fg={theme.text}>{item.text}</text>
                  </box>
                </Show>

                <Show when={item.kind === "assistant"}>
                  <text fg={theme.green}>
                    <b>{`◆ ${item.author ?? "assistant"} `}</b>
                    <span style={{ fg: theme.textDim }}>{item.timestamp}{item.status === "streaming" ? " ●" : ""}</span>
                  </text>
                  <box paddingLeft={2}>
                    <text fg={theme.text}>{item.text}</text>
                  </box>
                </Show>

                <Show when={item.kind === "team_message"}>
                  <text fg={theme.cyan}>
                    {`  [${item.title ?? "msg"}] `}
                    <b>{item.author ?? "?"}</b>
                    {` → `}
                    <b>{item.target ?? "all"}</b>
                    {`: `}
                    <span style={{ fg: theme.textMuted }}>{item.text.slice(0, 260)}</span>
                  </text>
                </Show>

                <Show when={item.kind === "team_spawn"}>
                  <text fg={theme.magenta}>{`  ⊕ ${item.text}`}</text>
                </Show>

                <Show when={item.kind === "reasoning"}>
                  <text fg={theme.textDim}>{`  [thinking] ${item.text.slice(0, 220)}`}</text>
                </Show>

                <Show when={item.kind === "team_plan"}>
                  <text fg={theme.green}>{`  [plan] ${item.text.slice(0, 220)}`}</text>
                </Show>

                <Show when={item.kind === "tool"}>
                  <text fg={theme.textMuted}>{`  ⚙ [${item.author ?? "tool"}] ${item.text}`}</text>
                </Show>

                <Show when={item.kind === "approval" || item.kind === "error" || item.kind === "system"}>
                  <text fg={itemColor(item.kind)}>{`  [${item.title ?? item.kind}] ${item.text}`}</text>
                </Show>
              </box>
            )}
          </For>
        </Show>
      </scrollbox>
    </box>
  );
}
