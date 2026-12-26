import { For, Show, createMemo } from "solid-js";
import { formatFailoverReason, formatHealthEntryLine } from "@liunium/client";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { truncateEnd } from "../util/layout";

export interface SidebarProps {
  width: number;
  height?: number;
  focused?: boolean;
}

export function Sidebar(props: SidebarProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const innerW = createMemo(() => Math.max(18, props.width - 4));

  const healthEntries = createMemo(() => store.state.modelHealthSnapshot?.entries ?? []);
  const failovers = createMemo(() => store.state.modelHealthSnapshot?.recent_failovers ?? []);

  return (
    <box
      flexDirection="column"
      width={props.width}
      height={props.height ?? "100%"}
      backgroundColor={tokens().bgPanel}
      border
      borderColor={props.focused ? tokens().borderActive : tokens().border}
      paddingLeft={1}
      paddingRight={1}
    >
      <text fg={tokens().accent}>SESSION CONTEXT</text>
      <text fg={tokens().fg}>{truncateEnd(`mode: ${store.state.mode} · agent: ${store.state.activeAgentSlug}`, innerW())}</text>
      <text fg={tokens().fgMuted}>{truncateEnd(`branch: ${store.state.vcs.branch ?? "none"} (${store.state.vcs.changes.length} mod)`, innerW())}</text>
      <text fg={tokens().fgMuted}>{truncateEnd(`tools: ${store.state.toolReadiness?.tool_count ?? 0} · skills: ${store.state.skills.length} · mcp: ${store.state.mcpServers.length}`, innerW())}</text>

      <box height={1} />
      <text fg={tokens().accent}>EXPERTS / SUBAGENTS</text>
      <Show
        when={store.state.experts.length > 0}
        fallback={<text fg={tokens().fgMuted}>solo/coder active (no subagents)</text>}
      >
        <For each={store.state.experts.slice(0, 5)}>
          {(exp) => (
            <text fg={exp.status === "running" ? tokens().success : tokens().fgMuted}>
              {truncateEnd(`@${exp.handle ?? exp.agent_slug} [${exp.status ?? "idle"}]`, innerW())}
            </text>
          )}
        </For>
      </Show>

      <box height={1} />
      <text fg={tokens().accent}>MODEL HEALTH (LIVE)</text>
      <Show
        when={healthEntries().length > 0}
        fallback={<text fg={tokens().success}>● All providers healthy</text>}
      >
        <For each={healthEntries().slice(0, 5)}>
          {(entry) => (
            <box flexDirection="column" width="100%">
              <text fg={tokens().fg}>
                {truncateEnd(`${entry.model} [${entry.protocol ?? "openai-chat"}]`, innerW())}
              </text>
              <text fg={entry.is_cooling ? tokens().error : entry.status === "degraded" ? tokens().warning : tokens().success}>
                {truncateEnd(
                  entry.is_cooling
                    ? `  COOLING ${entry.remaining_cooldown_seconds}s (${entry.consecutive_failures}/${entry.failure_threshold})${entry.last_category ? ` ${entry.last_category}` : ""}`
                    : `  ${(entry.status ?? "healthy").toUpperCase()} (${entry.consecutive_failures}/${entry.failure_threshold})`,
                  innerW(),
                )}
              </text>
            </box>
          )}
        </For>
      </Show>

      <Show when={failovers().length > 0}>
        <box height={1} />
        <text fg={tokens().warning}>RECENT FAILOVERS</text>
        <For each={failovers().slice(0, 3)}>
          {(evt) => (
            <text fg={tokens().fgMuted}>{truncateEnd(formatFailoverReason(evt), innerW())}</text>
          )}
        </For>
      </Show>
    </box>
  );
}
