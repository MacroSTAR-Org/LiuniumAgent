import { For, Show, createMemo } from "solid-js";
import type { ExpertInstance } from "@liunium/client";
import { useStore } from "../context/store";
import { theme } from "../theme";

function statusIcon(status?: string): { glyph: string; color: string } {
  const s = (status ?? "idle").toLowerCase();
  if (s.includes("running") || s.includes("active")) return { glyph: "●", color: theme.cyan };
  if (s.includes("approval") || s.includes("await")) return { glyph: "⏳", color: theme.yellow };
  if (s.includes("done") || s.includes("completed") || s.includes("settled")) return { glyph: "✓", color: theme.green };
  if (s.includes("fail") || s.includes("error")) return { glyph: "✕", color: theme.red };
  return { glyph: "○", color: theme.textDim };
}

/**
 * OpenCode-inspired slot sidebar displaying Session/Mode header, Experts & Subagents live state,
 * Team Plan progress, Model Route health/cooldown status, MCP & Sandbox readiness, and Approvals badge.
 */
export function Sidebar(props: { focused?: boolean; width?: number }) {
  const store = useStore();
  const s = () => store.state;
  const width = createMemo(() => props.width ?? 34);

  const defaultRoster = createMemo(() =>
    s().mode === "experts-full"
      ? ["wish-planner", "coordinator", "researcher", "architect", "designer", "coder", "refactorer", "integrator", "reviewer", "doc-writer"]
      : ["wish-planner", "coordinator", "designer", "coder", "reviewer"],
  );

  const expertRows = createMemo<ExpertInstance[]>(() => {
    const active = s().experts;
    if (active.length > 0) return active;
    return defaultRoster().map((slug) => ({
      handle: slug,
      agent_slug: slug,
      status: "idle",
      generation_depth: slug === "coordinator" || slug === "wish-planner" ? 0 : 1,
    }));
  });

  const planDone = createMemo(() =>
    s().teamPlan.filter((t) => (t.status ?? "").toLowerCase() === "completed" || (t.status ?? "").toLowerCase() === "done").length,
  );

  return (
    <box
      flexDirection="column"
      width={width()}
      height="100%"
      backgroundColor={theme.surface}
      border={["left"]}
      borderColor={props.focused ? theme.borderFocused : theme.border}
      paddingLeft={1}
      paddingRight={1}
      paddingTop={1}
      gap={1}
    >
      {/* Slot: Session & Mode Header */}
      <box flexDirection="column">
        <text fg={theme.text}>
          <b>{s().mode}</b>
        </text>
        <text fg={theme.textMuted}>
          {`Run: ${s().runStatus}${s().vcs.branch ? ` · ⎇ ${s().vcs.branch}` : ""}`}
        </text>
        <Show when={s().selectedExpertHandle}>
          <text fg={theme.magenta}>{`Filter: @${s().selectedExpertHandle} ([Esc] clear)`}</text>
        </Show>
      </box>

      {/* Slot: Experts & Subagents Live Tree */}
      <box flexDirection="column" flexGrow={1}>
        <text fg={theme.accent}>
          <b>{`EXPERTS / SUBAGENTS (${expertRows().length})`}</b>
        </text>
        <scrollbox flexGrow={1}>
          <For each={expertRows()}>
            {(exp) => {
              const handle = () => exp.handle ?? exp.agent_slug ?? "expert";
              const icon = createMemo(() => statusIcon(exp.status));
              const selected = () => s().selectedExpertHandle === handle();
              const indent = () => ((exp.generation_depth ?? 0) > 0 ? "  " : "");
              const scopeText = () => {
                if (!exp.write_scope) return "";
                return Array.isArray(exp.write_scope) ? exp.write_scope.join(",") : String(exp.write_scope);
              };
              return (
                <box
                  flexDirection="column"
                  backgroundColor={selected() ? theme.accentBg : undefined}
                  onMouseUp={() => store.selectExpert(selected() ? null : handle())}
                >
                  <text fg={selected() ? theme.text : icon().color}>
                    {`${indent()}${icon().glyph} @${handle()} `}
                    <span style={{ fg: theme.textDim }}>{exp.status ?? "idle"}</span>
                  </text>
                  <Show when={exp.current_tool || scopeText()}>
                    <text fg={theme.textDim}>
                      {`${indent()}  ${exp.current_tool ? `tool:${exp.current_tool}` : ""}${scopeText() ? ` [${scopeText()}]` : ""}`.slice(0, width() - 4)}
                    </text>
                  </Show>
                </box>
              );
            }}
          </For>
        </scrollbox>
      </box>

      {/* Slot: Team Plan Progress */}
      <Show when={s().teamPlan.length > 0}>
        <box flexDirection="column">
          <text fg={theme.green}>
            <b>{`PLAN (${planDone()}/${s().teamPlan.length})`}</b>
          </text>
          <For each={s().teamPlan.slice(0, 6)}>
            {(step) => {
              const done = () => {
                const st = (step.status ?? "").toLowerCase();
                return st === "completed" || st === "done";
              };
              return (
                <text fg={done() ? theme.green : theme.textMuted}>
                  {`${done() ? "✓" : "·"} ${(step.title ?? step.task_key ?? "task").slice(0, width() - 6)}`}
                </text>
              );
            }}
          </For>
        </box>
      </Show>

      {/* Slot: Model Health & Failover Status */}
      <box flexDirection="column">
        <text fg={theme.yellow}>
          <b>MODELS & HEALTH</b>
        </text>
        <Show
          when={s().modelHealth.length > 0}
          fallback={
            <text fg={theme.textDim}>
              {`${s().providers.length} provider(s) · ${s().routes.length} route(s)`}
            </text>
          }
        >
          <For each={s().modelHealth.slice(0, 4)}>
            {(h) => (
              <text fg={h.status === "cooling" ? theme.red : h.status === "failed" ? theme.yellow : theme.green}>
                {`${h.status === "cooling" ? "❄" : h.status === "failed" ? "!" : "●"} ${h.model} [${h.status.toUpperCase()}]`}
              </text>
            )}
          </For>
        </Show>
      </box>

      {/* Slot: Pending Approvals, MCP & ToolHost */}
      <box flexDirection="column" border={["top"]} borderColor={theme.border} paddingTop={0}>
        <text fg={s().approvals.length > 0 ? theme.yellow : theme.textMuted}>
          {`Approvals: ${s().approvals.length} pending`}
        </text>
        <text fg={theme.textDim}>
          {`Tools: ${s().toolReadiness?.tool_count ?? 0} (${s().toolReadiness?.status ?? "?"}) · MCP: ${s().mcpServers.length}`}
        </text>
      </box>
    </box>
  );
}
