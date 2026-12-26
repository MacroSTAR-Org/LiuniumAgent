import { Show, createMemo } from "solid-js";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { PatchDiff } from "./PatchDiff";
import { truncateEnd } from "../util/layout";

export interface DiffDrawerProps {
  width: number;
  height: number;
  focused: boolean;
}

export function DiffDrawer(props: DiffDrawerProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const innerW = createMemo(() => Math.max(28, props.width - 4));
  const bodyRows = createMemo(() => Math.max(4, props.height - 4));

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
        <text fg={tokens().accent}>{truncateEnd(`Diff Drawer: ${store.state.drawer.path || "(workspace)"}`, innerW() - 12)}</text>
        <text fg={tokens().fgMuted}>[v] · [Esc]</text>
      </box>
      <Show
        when={store.state.drawer.mode === "diff" || Boolean(store.state.drawer.diff)}
        fallback={
          <box flexDirection="column" flexGrow={1}>
            {(store.state.drawer.content || "(empty file)").split(/\r?\n/).slice(0, bodyRows()).map((line, i) => (
              <text fg={tokens().fg}>{truncateEnd(`${String(i + 1).padStart(3, " ")} ${line}`, innerW())}</text>
            ))}
          </box>
        }
      >
        <PatchDiff
          diff={store.state.drawer.diff}
          path={store.state.drawer.path}
          view={store.state.diffPreference}
          width={innerW()}
          maxRows={bodyRows()}
          scrollOffset={store.state.drawer.scrollOffset}
        />
      </Show>
    </box>
  );
}
