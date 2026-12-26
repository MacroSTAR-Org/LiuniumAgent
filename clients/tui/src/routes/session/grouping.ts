export interface TimelineItem {
  id: string;
  kind: "user" | "assistant" | "thinking" | "tool" | "approval" | "error" | "system";
  content: string;
  toolId?: string;
  toolStatus?: string;
  toolArgs?: string;
  toolResult?: string;
  durationMs?: number;
  model?: string;
  protocol?: string;
  failoverFrom?: string;
  tokens?: number;
  costUsd?: number;
  createdAt?: string;
  anchor?: number;
}

export type GroupedTimelineEntry =
  | { kind: "item"; item: TimelineItem }
  | {
      kind: "tool-group";
      id: string;
      tools: TimelineItem[];
      summary: string;
      hasError: boolean;
    };

export function groupTimelineItems(items: TimelineItem[]): GroupedTimelineEntry[] {
  const out: GroupedTimelineEntry[] = [];
  let buffer: TimelineItem[] = [];

  const flush = () => {
    if (buffer.length === 0) return;
    if (buffer.length === 1) {
      out.push({ kind: "item", item: buffer[0]! });
    } else {
      const counts = new Map<string, number>();
      let hasError = false;
      for (const t of buffer) {
        const name = t.toolId || "tool";
        counts.set(name, (counts.get(name) ?? 0) + 1);
        if (t.toolStatus === "error" || t.toolStatus === "failed") hasError = true;
      }
      const breakdown = [...counts.entries()].map(([k, n]) => (n > 1 ? `${k} ×${n}` : k)).join(", ");
      out.push({
        kind: "tool-group",
        id: `grp-${buffer[0]!.id}`,
        tools: [...buffer],
        summary: `${buffer.length} tool calls (${breakdown})`,
        hasError,
      });
    }
    buffer = [];
  };

  for (const item of items) {
    if (item.kind === "tool") {
      buffer.push(item);
    } else {
      flush();
      out.push({ kind: "item", item });
    }
  }
  flush();
  return out;
}
