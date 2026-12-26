import { For, Show, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../../../context/store";
import { useTheme } from "../../../context/theme";
import { truncateEnd } from "../../../util/layout";

export function SubagentsTab(props: { width: number; active: boolean }) {
  const store = useStore();
  const { tokens } = useTheme();
  const [idx, setIdx] = createSignal(0);

  useKeyboard((evt) => {
    if (!props.active) return;
    const list = store.state.experts;
    if (list.length === 0) return;
    if (evt.name === "up" || evt.name === "k") setIdx((i) => Math.max(0, i - 1));
    else if (evt.name === "down" || evt.name === "j") setIdx((i) => Math.min(list.length - 1, i + 1));
    else if (evt.name === "p") {
      const cur = list[idx()];
      if (cur?.handle) void store.pauseTeammate(cur.handle);
    } else if (evt.name === "r") {
      const cur = list[idx()];
      if (cur?.handle) void store.resumeTeammate(cur.handle);
    }
  });

  return (
    <box flexDirection="column" width="100%" height={5} backgroundColor={tokens().bgPanel} paddingLeft={1} paddingRight={1}>
      <Show
        when={store.state.experts.length > 0}
        fallback={
          <text fg={tokens().fgMuted}>No active subagents. Switch to team mode (/mode team) to spawn specialists.</text>
        }
      >
        <For each={store.state.experts.slice(0, 4)}>
          {(exp, i) => (
            <text fg={i() === idx() ? tokens().accent : tokens().fgMuted}>
              {truncateEnd(
                `${i() === idx() ? "▸ " : "  "}@${exp.handle ?? exp.agent_slug} [${exp.status ?? "idle"}] ${exp.current_tool ? `tool:${exp.current_tool}` : ""} ${exp.summary ?? ""}`,
                Math.max(24, props.width - 4),
              )}
            </text>
          )}
        </For>
      </Show>
      <text fg={tokens().fgMuted}>[p] pause · [r] resume · ↑/↓ select</text>
    </box>
  );
}
