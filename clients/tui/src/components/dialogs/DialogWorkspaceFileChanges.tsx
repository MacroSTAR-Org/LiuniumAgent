import { For, Show, createMemo, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../../context/store";
import { useTheme } from "../../context/theme";
import { PatchDiff } from "../PatchDiff";
import { truncateEnd } from "../../util/layout";

export function DialogWorkspaceFileChanges(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const { tokens } = useTheme();
  const [fileIdx, setFileIdx] = createSignal(0);
  const [scrollOffset, setScrollOffset] = createSignal(0);

  const changes = createMemo(() => store.state.vcs.changes);
  const selected = createMemo(() => changes()[Math.min(fileIdx(), Math.max(0, changes().length - 1))]);

  useKeyboard((evt) => {
    if (evt.name === "escape") {
      props.onClose();
      return;
    }
    if (evt.name === "s") {
      store.toggleDiffView();
    } else if (evt.name === "u") {
      store.toggleDiffView();
    } else if (evt.name === "j" || evt.name === "down") {
      setScrollOffset((o) => o + 1);
    } else if (evt.name === "k" || evt.name === "up") {
      setScrollOffset((o) => Math.max(0, o - 1));
    } else if (evt.name === "pagedown") {
      setScrollOffset((o) => o + 8);
    } else if (evt.name === "pageup") {
      setScrollOffset((o) => Math.max(0, o - 8));
    } else if (evt.name === "n") {
      const next = Math.min(Math.max(0, changes().length - 1), fileIdx() + 1);
      setFileIdx(next);
      setScrollOffset(0);
      const ch = changes()[next];
      if (ch) void store.openFilePreview(ch.path, true);
    } else if (evt.name === "p") {
      const prev = Math.max(0, fileIdx() - 1);
      setFileIdx(prev);
      setScrollOffset(0);
      const ch = changes()[prev];
      if (ch) void store.openFilePreview(ch.path, true);
    }
  });

  const innerW = Math.max(32, props.width - 4);
  const diffRows = Math.max(6, props.height - 6);

  return (
    <box flexDirection="column" width={props.width} height={props.height} backgroundColor={tokens().bgPanel} border borderColor={tokens().borderActive} paddingLeft={1} paddingRight={1}>
      <box flexDirection="row" justifyContent="space-between" width="100%">
        <text fg={tokens().accent}>
          {truncateEnd(`Workspace File Changes (${changes().length})`, innerW - 14)}
        </text>
        <text fg={tokens().fgMuted}>[s]/[u] mode</text>
      </box>
      <Show when={changes().length > 0}>
        <text fg={tokens().fgMuted}>
          {truncateEnd(
            changes().slice(0, 4).map((c, i) => `${i === fileIdx() ? "▸" : " "}${c.path}(+${c.additions}/-${c.deletions})`).join("  "),
            innerW,
          )}
        </text>
      </Show>
      <box flexGrow={1} width="100%">
        <PatchDiff
          diff={store.state.drawer.diff}
          path={store.state.drawer.path || selected()?.path}
          view={store.state.diffPreference}
          width={innerW}
          maxRows={diffRows}
          scrollOffset={scrollOffset()}
        />
      </box>
      <text fg={tokens().fgMuted}>j/k scroll · PgUp/PgDn · n/p file · s/u split/unified · Esc</text>
    </box>
  );
}
