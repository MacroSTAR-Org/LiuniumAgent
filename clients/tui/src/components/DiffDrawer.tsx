import { For, Show, createMemo } from "solid-js";
import { useStore } from "../context/store";
import { theme } from "../theme";
import { PatchDiff } from "./PatchDiff";

/**
 * Center-pane preview drawer for inspecting workspace files or Split/Unified Git diffs.
 */
export function DiffDrawer(props: { focused?: boolean; width?: number }) {
  const store = useStore();
  const drawer = () => store.state.drawer;
  const lines = createMemo(() => drawer().content.split("\n"));

  return (
    <Show when={drawer().open}>
      <box
        flexDirection="column"
        width="100%"
        flexGrow={1}
        border={true}
        borderColor={props.focused ? theme.borderFocused : theme.border}
        backgroundColor={theme.bg}
      >
        <box flexDirection="row" justifyContent="space-between" backgroundColor={theme.raised} paddingLeft={1} paddingRight={1}>
          <text fg={theme.accent}>
            <b>{drawer().mode === "diff" ? `DIFF  ${drawer().path}` : `FILE  ${drawer().path}`}</b>
            <Show when={drawer().mode === "diff"}>
              <span style={{ fg: theme.green }}>{`  +${drawer().additions}`}</span>
              <span style={{ fg: theme.red }}>{` -${drawer().deletions}`}</span>
            </Show>
          </text>
          <text fg={theme.textDim}>{"[v] split/unified  [Esc] close"}</text>
        </box>

        <scrollbox flexGrow={1}>
          <Show
            when={drawer().mode === "diff"}
            fallback={
              <box flexDirection="column" paddingLeft={1} paddingRight={1}>
                <For each={lines().slice(0, 200)}>
                  {(line, idx) => (
                    <text fg={theme.text}>
                      <span style={{ fg: theme.diffLineNum }}>{`${String(idx() + 1).padStart(4, " ")} │ `}</span>
                      {line}
                    </text>
                  )}
                </For>
                <Show when={lines().length > 200}>
                  <text fg={theme.textDim}>{`… ${lines().length - 200} more lines`}</text>
                </Show>
              </box>
            }
          >
            <PatchDiff
              diff={drawer().diff}
              view={store.state.diffPreference}
              width={(props.width ?? 100) - 4}
              maxRows={120}
              path={drawer().path}
            />
          </Show>
        </scrollbox>
      </box>
    </Show>
  );
}
