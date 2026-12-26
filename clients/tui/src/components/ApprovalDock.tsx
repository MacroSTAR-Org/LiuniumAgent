import { Show, createMemo } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { PatchDiff } from "./PatchDiff";
import { truncateEnd } from "../util/layout";

export interface ApprovalDockProps {
  width: number;
  focused: boolean;
}

export function ApprovalDock(props: ApprovalDockProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const current = createMemo(() => store.state.approvals[store.state.selectedApprovalIdx] ?? store.state.approvals[0] ?? null);
  const preview = createMemo(() => (current() ? store.state.approvalPreviews[current()!.id] : undefined));

  useKeyboard((evt) => {
    if (!props.focused || !current() || store.state.activeDialog) return;
    if (evt.name === "y") {
      void store.decideApproval(current()!.id, "approved");
    } else if (evt.name === "n") {
      void store.decideApproval(current()!.id, "denied", "Denied via TUI");
    } else if (evt.name === "v") {
      store.toggleDiffView();
    }
  });

  const innerW = createMemo(() => Math.max(28, props.width - 4));

  return (
    <Show when={current()}>
      {(appr) => (
        <box
          flexDirection="column"
          width="100%"
          backgroundColor={tokens().bgPanel}
          border
          borderColor={tokens().warning}
          paddingLeft={1}
          paddingRight={1}
        >
          <box flexDirection="row" justifyContent="space-between" width="100%">
            <text fg={tokens().warning}>
              {truncateEnd(`⚠ APPROVAL REQUIRED (${store.state.approvals.length}) · ${appr().tool_id ?? appr().tool ?? "tool"} [${appr().risk ?? "medium"}]`, innerW() - 16)}
            </text>
            <text fg={tokens().fgMuted}>[y] OK · [n] No</text>
          </box>
          <text fg={tokens().fg}>{truncateEnd(appr().summary ?? appr().parameters_preview ?? "", innerW())}</text>
          <Show when={preview()?.diff}>
            <PatchDiff
              diff={preview()!.diff}
              view={store.state.diffPreference}
              width={innerW()}
              maxRows={props.width < 96 ? 4 : 6}
            />
          </Show>
        </box>
      )}
    </Show>
  );
}
