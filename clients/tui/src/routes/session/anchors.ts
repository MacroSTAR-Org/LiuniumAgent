import type { TimelineItem } from "./grouping";

export interface TimelineAnchor {
  anchor: number;
  itemId: string;
  role: string;
  preview: string;
  toolCount: number;
}

export function extractAnchors(items: TimelineItem[]): TimelineAnchor[] {
  const out: TimelineAnchor[] = [];
  let seq = 0;
  for (let i = 0; i < items.length; i++) {
    const item = items[i]!;
    if (item.kind === "user" || item.kind === "assistant") {
      seq++;
      let toolCount = 0;
      for (let j = i + 1; j < items.length; j++) {
        const next = items[j]!;
        if (next.kind === "user" || next.kind === "assistant") break;
        if (next.kind === "tool") toolCount++;
      }
      out.push({
        anchor: item.anchor ?? seq,
        itemId: item.id,
        role: item.kind,
        preview: item.content.replace(/\s+/g, " ").trim().slice(0, 64),
        toolCount,
      });
    }
  }
  return out;
}

export function stepAnchor(anchors: TimelineAnchor[], currentId: string | null, delta: 1 | -1): TimelineAnchor | null {
  if (anchors.length === 0) return null;
  if (!currentId) return delta > 0 ? anchors[0]! : anchors[anchors.length - 1]!;
  const idx = anchors.findIndex((a) => a.itemId === currentId);
  if (idx < 0) return anchors[0]!;
  const next = (idx + delta + anchors.length) % anchors.length;
  return anchors[next]!;
}
