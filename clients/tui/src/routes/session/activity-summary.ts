import type { TimelineItem } from "./grouping";

export interface TurnActivitySummary {
  toolCount: number;
  errorCount: number;
  durationMs: number;
  tokens: number;
  costUsd: number;
  model?: string;
  protocol?: string;
  failoverFrom?: string;
}

export function buildActivitySummary(items: TimelineItem[]): TurnActivitySummary | null {
  if (items.length === 0) return null;
  let toolCount = 0;
  let errorCount = 0;
  let durationMs = 0;
  let tokens = 0;
  let costUsd = 0;
  let model: string | undefined;
  let protocol: string | undefined;
  let failoverFrom: string | undefined;

  for (const item of items) {
    if (item.kind === "tool") {
      toolCount++;
      if (item.toolStatus === "error" || item.toolStatus === "failed") errorCount++;
    }
    durationMs += item.durationMs ?? 0;
    tokens += item.tokens ?? 0;
    costUsd += item.costUsd ?? 0;
    if (item.model) model = item.model;
    if (item.protocol) protocol = item.protocol;
    if (item.failoverFrom) failoverFrom = item.failoverFrom;
  }

  return { toolCount, errorCount, durationMs, tokens, costUsd, model, protocol, failoverFrom };
}

export function formatActivitySummary(summary: TurnActivitySummary): string {
  const parts: string[] = [];
  if (summary.model) parts.push(summary.protocol ? `${summary.model} (${summary.protocol})` : summary.model);
  if (summary.failoverFrom) parts.push(`failover←${summary.failoverFrom}`);
  if (summary.toolCount > 0) parts.push(`${summary.toolCount} tool${summary.toolCount === 1 ? "" : "s"}`);
  if (summary.errorCount > 0) parts.push(`${summary.errorCount} err`);
  if (summary.durationMs > 0) parts.push(`${(summary.durationMs / 1000).toFixed(1)}s`);
  if (summary.tokens > 0) parts.push(`${summary.tokens} tok`);
  if (summary.costUsd > 0) parts.push(`$${summary.costUsd.toFixed(4)}`);
  return parts.join(" · ");
}
