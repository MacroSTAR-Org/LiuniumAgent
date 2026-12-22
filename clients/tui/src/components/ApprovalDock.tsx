import { Show, createMemo } from "solid-js";
import { useStore } from "../context/store";
import { theme } from "../theme";
import { PatchDiff } from "./PatchDiff";

function riskColor(risk?: string): string {
  const r = (risk ?? "").toLowerCase();
  if (r === "high") return theme.red;
  if (r === "medium") return theme.yellow;
  return theme.green;
}

/**
 * Inline Approval Card Dock (modeled after OpenCode routes/session/permission.tsx).
 * Displays pending approvals persisted across restarts, embeds live before/after Split Diff
 * previews for write_file / edit_file, and offers single-key [a] Approve / [d] Deny / [v] Toggle Diff.
 */
export function ApprovalDock(props: { focused?: boolean; width?: number }) {
  const store = useStore();
  const approvals = () => store.state.approvals;
  const active = createMemo(() => approvals()[store.state.selectedApprovalIdx]);
  const preview = createMemo(() => {
    const a = active();
    return a ? store.state.approvalPreviews[a.id] : undefined;
  });

  return (
    <Show when={active()}>
      {(item) => {
        const toolName = () => item().tool_id ?? item().tool ?? "unknown";
        const risk = () => (item().risk ?? "medium").toUpperCase();
        const summary = () => item().summary ?? item().parameters_preview ?? "";
        return (
          <box
            flexDirection="column"
            width="100%"
            border={true}
            borderColor={props.focused ? theme.yellow : theme.red}
            backgroundColor={theme.raised}
            paddingLeft={1}
            paddingRight={1}
          >
            <box flexDirection="row" justifyContent="space-between">
              <text fg={theme.yellow}>
                <b>{`⚠ APPROVAL REQUIRED (${store.state.selectedApprovalIdx + 1}/${approvals().length})`}</b>
                <span style={{ fg: theme.textMuted }}>{`  tool: ${toolName()}  `}</span>
                <span style={{ fg: riskColor(item().risk) }}>{`[${risk()}]`}</span>
              </text>
              <text fg={theme.textDim}>{`id:${item().id.slice(0, 8)}`}</text>
            </box>

            <Show when={preview()?.diff}>
              <box marginTop={0} marginBottom={0}>
                <PatchDiff
                  diff={preview()!.diff}
                  view={store.state.diffPreference}
                  width={(props.width ?? 100) - 4}
                  maxRows={14}
                  path={toolName()}
                />
              </box>
            </Show>

            <Show when={!preview()?.diff && summary()}>
              <text fg={theme.textMuted}>{summary().slice(0, 220)}</text>
            </Show>

            <box flexDirection="row" justifyContent="space-between" marginTop={0}>
              <text fg={theme.green}>
                <b>[a] Approve</b>
                <span style={{ fg: theme.red }}>{"   [d] Deny"}</span>
                <span style={{ fg: theme.accent }}>{"   [v] Split/Unified"}</span>
                <span style={{ fg: theme.textMuted }}>{"   [Tab] Next"}</span>
              </text>
              <text fg={theme.textDim}>{"(SQLite durable — survives restart)"}</text>
            </box>
          </box>
        );
      }}
    </Show>
  );
}
