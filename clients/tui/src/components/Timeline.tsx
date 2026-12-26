import { For, Show, createMemo, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { groupTimelineItems, type TimelineItem as GroupableItem } from "../routes/session/grouping";
import { highlightThinking } from "../routes/session/thinking-syntax";
import { buildActivitySummary, formatActivitySummary } from "../routes/session/activity-summary";
import { extractAnchors, stepAnchor } from "../routes/session/anchors";
import { truncateEnd } from "../util/layout";
import { ApprovalDock } from "./ApprovalDock";

export interface TimelineProps {
  width: number;
  height: number;
  active: boolean;
}

export function Timeline(props: TimelineProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const [expandedGroups, setExpandedGroups] = createSignal<Record<string, boolean>>({});
  const [expandedThinking, setExpandedThinking] = createSignal<Record<string, boolean>>({});

  const groupableItems = createMemo<GroupableItem[]>(() =>
    store.state.timeline.map((it) => ({
      id: it.id,
      kind:
        it.kind === "reasoning"
          ? "thinking"
          : it.kind === "tool"
            ? "tool"
            : it.kind === "approval"
              ? "approval"
              : it.kind === "error"
                ? "error"
                : it.kind === "user"
                  ? "user"
                  : it.kind === "assistant"
                    ? "assistant"
                    : "system",
      content: it.text,
      toolId: it.title,
      toolStatus: it.status,
      durationMs: it.durationMs,
      model: it.model,
      protocol: it.protocol,
      failoverFrom: it.failoverFrom,
      tokens: it.tokens,
      costUsd: it.costUsd,
      createdAt: it.timestamp,
    })),
  );

  const grouped = createMemo(() => groupTimelineItems(groupableItems()));
  const anchors = createMemo(() => extractAnchors(groupableItems()));
  const anchorById = createMemo(() => new Map(anchors().map((a) => [a.itemId, a.anchor])));
  const summary = createMemo(() => {
    const s = buildActivitySummary(groupableItems());
    return s ? formatActivitySummary(s) : "";
  });

  useKeyboard((evt) => {
    if (!props.active || store.state.activeDialog) return;
    if (evt.name === "[") {
      const target = stepAnchor(anchors(), store.state.activeAnchorId, -1);
      if (target) store.setActiveAnchorId(target.itemId);
    } else if (evt.name === "]") {
      const target = stepAnchor(anchors(), store.state.activeAnchorId, 1);
      if (target) store.setActiveAnchorId(target.itemId);
    } else if (evt.name === "r" && store.state.runStatus === "failed") {
      void store.retryActiveRun();
    } else if (evt.name === "e" && store.state.lastError) {
      store.setDialog("error-details");
    } else if (evt.name === "g") {
      const firstGroup = grouped().find((g) => g.kind === "tool-group");
      if (firstGroup && firstGroup.kind === "tool-group") {
        setExpandedGroups((prev) => ({ ...prev, [firstGroup.id]: !prev[firstGroup.id] }));
      }
    } else if (evt.name === "t") {
      const firstThink = groupableItems().find((i) => i.kind === "thinking");
      if (firstThink) {
        setExpandedThinking((prev) => ({ ...prev, [firstThink.id]: !prev[firstThink.id] }));
      }
    }
  });

  const innerW = createMemo(() => Math.max(24, props.width - 4));
  const findQ = createMemo(() => store.state.find.query.trim().toLowerCase());

  return (
    <box flexDirection="column" width="100%" flexGrow={1} backgroundColor={tokens().bg} paddingLeft={1} paddingRight={1}>
      <Show
        when={grouped().length > 0 || store.state.approvals.length > 0}
        fallback={
          <text fg={tokens().fgMuted}>Ready. Ask the coding agent to read files, patch code, or run commands.</text>
        }
      >
        <For each={grouped().slice(-Math.max(6, props.height - 2))}>
          {(entry) => {
            if (entry.kind === "tool-group") {
              const isOpen = () => Boolean(expandedGroups()[entry.id]);
              return (
                <box flexDirection="column" width="100%">
                  <text fg={entry.hasError ? tokens().error : tokens().info}>
                    {truncateEnd(`${isOpen() ? "▼" : "▶"} ${entry.summary}  [g] toggle`, innerW())}
                  </text>
                  <Show when={isOpen()}>
                    <For each={entry.tools}>
                      {(t) => (
                        <text fg={tokens().fgMuted}>
                          {truncateEnd(`   • ${t.toolId ?? "tool"} [${t.toolStatus ?? "done"}] ${t.content}`, innerW())}
                        </text>
                      )}
                    </For>
                  </Show>
                </box>
              );
            }

            const item = entry.item;
            const isFindHit = () => Boolean(findQ() && item.content.toLowerCase().includes(findQ()));
            const anchorNo = () => anchorById().get(item.id);
            const isActiveAnchor = () => store.state.activeAnchorId === item.id;

            if (item.kind === "thinking") {
              const isOpen = () => Boolean(expandedThinking()[item.id]);
              const segs = highlightThinking(item.content);
              return (
                <box flexDirection="column" width="100%" backgroundColor={tokens().bgPanel}>
                  <text fg={tokens().thinking}>
                    {truncateEnd(`${isOpen() ? "▼" : "▶"} thinking (${segs.length} lines)  [t] toggle`, innerW())}
                  </text>
                  <Show when={isOpen()}>
                    <For each={segs.slice(0, 6)}>
                      {(seg) => (
                        <text fg={seg.kind === "code" ? tokens().info : seg.kind === "heading" ? tokens().accent : seg.kind === "path" ? tokens().success : tokens().fgMuted}>
                          {truncateEnd(`  ${seg.text}`, innerW())}
                        </text>
                      )}
                    </For>
                  </Show>
                </box>
              );
            }

            if (item.kind === "error") {
              return (
                <box flexDirection="column" width="100%" backgroundColor={tokens().diffDelBg} border borderColor={tokens().error} paddingLeft={1} paddingRight={1}>
                  <text fg={tokens().error}>{truncateEnd(`✖ ${item.toolId ?? "Error"}: ${item.content}`, innerW() - 2)}</text>
                  <text fg={tokens().fgMuted}>[r] retry  ·  [e] error details</text>
                </box>
              );
            }

            const prefix = item.kind === "user"
              ? `${anchorNo() ? `#${anchorNo()} ` : ""}You: `
              : item.kind === "assistant"
                ? `${anchorNo() ? `#${anchorNo()} ` : ""}${store.state.activeAgentSlug}: `
                : item.kind === "tool"
                  ? `• ${item.toolId ?? "tool"}: `
                  : "· ";

            const fg = isFindHit()
              ? tokens().warning
              : item.kind === "user"
                ? tokens().accent
                : item.kind === "assistant"
                  ? tokens().fg
                  : item.kind === "tool"
                    ? tokens().info
                    : tokens().fgMuted;

            const lines = item.content.split(/\r?\n/).slice(0, props.height < 26 ? 3 : 6);
            return (
              <box
                flexDirection="column"
                width="100%"
                backgroundColor={isActiveAnchor() ? tokens().bgSelected : undefined}
              >
                <For each={lines}>
                  {(line, li) => (
                    <text fg={fg}>
                      {truncateEnd(`${li() === 0 ? prefix : "  "}${line}`, innerW())}
                    </text>
                  )}
                </For>
              </box>
            );
          }}
        </For>
      </Show>

      <Show when={store.state.approvals.length > 0}>
        <ApprovalDock width={Math.max(40, props.width - 2)} focused={props.active} />
      </Show>

      <Show when={summary()}>
        <text fg={tokens().fgMuted}>{truncateEnd(`Summary: ${summary()}`, innerW())}</text>
      </Show>
    </box>
  );
}
