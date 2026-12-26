import { For, Show } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../../../context/store";
import { useTheme } from "../../../context/theme";
import { truncateEnd } from "../../../util/layout";

export function JobsTab(props: { width: number; active: boolean }) {
  const store = useStore();
  const { tokens } = useTheme();

  useKeyboard((evt) => {
    if (!props.active) return;
    if (evt.name === "c" && store.state.activeRunId) {
      void store.cancelActiveRun();
    } else if (evt.name === "r") {
      void store.retryActiveRun();
    }
  });

  const rows = () => {
    const items: string[] = [];
    if (store.state.activeRunId) items.push(`RUN ${store.state.activeRunId.slice(0, 8)} [${store.state.runStatus}]`);
    for (const t of store.state.teamPlan.slice(0, 2)) items.push(`PLAN ${t.task_key ?? t.id ?? "?"}: ${t.title ?? ""} [${t.status ?? ""}]`);
    for (const x of store.state.toolExecutions.slice(-2)) items.push(`TOOL ${x.tool_id ?? x.tool ?? "?"} [${x.status ?? ""}] ${x.duration_ms ? `${x.duration_ms}ms` : ""}`);
    for (const n of store.state.taskNodes.slice(-2)) items.push(`NODE ${n.task_key ?? n.id ?? "?"}: ${n.title ?? ""} [${n.status ?? ""}]`);
    return items.slice(0, 4);
  };

  return (
    <box flexDirection="column" width="100%" height={5} backgroundColor={tokens().bgPanel} paddingLeft={1} paddingRight={1}>
      <Show
        when={rows().length > 0}
        fallback={<text fg={tokens().fgMuted}>No active runs, tool executions, or task nodes.</text>}
      >
        <For each={rows()}>
          {(line) => <text fg={tokens().fg}>{truncateEnd(line, Math.max(24, props.width - 4))}</text>}
        </For>
      </Show>
      <text fg={tokens().fgMuted}>[c] cancel run · [r] retry run</text>
    </box>
  );
}
