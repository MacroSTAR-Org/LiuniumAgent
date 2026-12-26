import { Show, createMemo } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../../context/store";
import { useTheme } from "../../context/theme";
import { truncateEnd } from "../../util/layout";

export interface FindViewProps {
  width: number;
  active: boolean;
  onJump?: (itemId: string) => void;
}

export function FindView(props: FindViewProps) {
  const store = useStore();
  const { tokens } = useTheme();

  const matches = createMemo(() => {
    const q = store.state.find.query.trim().toLowerCase();
    if (!q) return [];
    return store.state.timeline.filter((item) => item.text.toLowerCase().includes(q) || (item.title ?? "").toLowerCase().includes(q));
  });

  const currentIdx = createMemo(() => {
    const total = matches().length;
    if (total === 0) return 0;
    return ((store.state.find.matchIndex % total) + total) % total;
  });

  useKeyboard((evt) => {
    if (!props.active || !store.state.find.open) return;
    if (evt.name === "escape") {
      store.setFindState({ open: false });
      return;
    }
    if (evt.name === "return" || evt.name === "enter") {
      const total = matches().length;
      if (total > 0) {
        const delta = evt.shift ? -1 : 1;
        const nextIdx = (currentIdx() + delta + total) % total;
        store.setFindState({ matchIndex: nextIdx });
        props.onJump?.(matches()[nextIdx]!.id);
      }
      return;
    }
    if (evt.name === "backspace") {
      store.setFindState({ query: store.state.find.query.slice(0, -1), matchIndex: 0 });
      return;
    }
    const ch = !evt.ctrl && !evt.meta && evt.name && evt.name.length === 1 ? evt.name : "";
    if (ch) store.setFindState({ query: store.state.find.query + ch, matchIndex: 0 });
  });

  const snippet = createMemo(() => {
    const cur = matches()[currentIdx()];
    if (!cur) return "";
    return cur.text.replace(/\s+/g, " ").trim().slice(0, 48);
  });

  return (
    <Show when={store.state.find.open}>
      <box
        flexDirection="row"
        justifyContent="space-between"
        width="100%"
        backgroundColor={tokens().bgElement}
        border
        borderColor={tokens().borderActive}
        paddingLeft={1}
        paddingRight={1}
      >
        <text fg={tokens().fg}>
          {truncateEnd(
            `Find: ${store.state.find.query || "…"}▏  (${matches().length === 0 ? "0/0" : `${currentIdx() + 1}/${matches().length}`})${snippet() ? `  ${snippet()}` : ""}`,
            Math.max(20, props.width - 18),
          )}
        </text>
        <text fg={tokens().fgMuted}>Enter/Shift+Enter · Esc</text>
      </box>
    </Show>
  );
}
