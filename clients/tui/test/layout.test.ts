import { describe, expect, test } from "bun:test";
import { computeTopBarLayout, computeWorkspaceLayout, displayWidth } from "../src/util/layout";
import { groupTimelineItems } from "../src/routes/session/grouping";
import { highlightThinking } from "../src/routes/session/thinking-syntax";
import { buildActivitySummary, formatActivitySummary } from "../src/routes/session/activity-summary";
import { extractAnchors, stepAnchor } from "../src/routes/session/anchors";

describe("TUI responsive layout & narrow-screen drawer invariants", () => {
  test("top bar never produces \\S● collision and maintains >=2 space gap at 80, 96, 120, 140 cols", () => {
    for (const width of [80, 96, 120, 140]) {
      const res = computeTopBarLayout({
        totalWidth: width - 2,
        appLabel: "LiuniumAgent",
        modeLabel: "solo",
        connected: true,
        sessionTitle: "Fix multi-protocol health circuit breaker",
        coolingBadge: "⚠ 1 cooling 84s",
        rightHints: ["^P Cmds", "^M Model", "^B Files", "^S Side", "^` Term"],
      });
      expect(res.gap).toBeGreaterThanOrEqual(2);
      expect(res.line).not.toMatch(/\S●/);
      expect(displayWidth(res.line)).toBeLessThanOrEqual(width - 2);
    }
  });

  test("80x24 narrow screen opens FileTree, Sidebar, Diff, and Terminal as non-zero overlay drawers", () => {
    for (const kind of ["files", "sidebar", "diff", "terminal"] as const) {
      const layout = computeWorkspaceLayout({
        width: 80,
        height: 24,
        showFileTree: kind === "files",
        showSidebar: kind === "sidebar",
        showDiff: kind === "diff",
        showTerminal: kind === "terminal",
        activeDrawer: kind,
      });
      expect(layout.tier).toBe("narrow");
      expect(layout.overlay).not.toBeNull();
      expect(layout.overlay!.kind).toBe(kind);
      expect(layout.overlay!.width).toBeGreaterThanOrEqual(36);
      expect(layout.overlay!.height).toBeGreaterThanOrEqual(10);
    }
  });

  test("wide >=120 col screen docks FileTree and Sidebar simultaneously", () => {
    const layout = computeWorkspaceLayout({
      width: 132,
      height: 38,
      showFileTree: true,
      showSidebar: true,
      showDiff: false,
      showTerminal: true,
      activeDrawer: null,
    });
    expect(layout.tier).toBe("wide");
    expect(layout.fileTreeWidth).toBe(26);
    expect(layout.sidebarWidth).toBe(30);
    expect(layout.terminalHeight).toBeGreaterThanOrEqual(6);
    expect(layout.overlay).toBeNull();
  });
});

describe("Timeline grouping, thinking syntax, activity summary, and anchors", () => {
  test("groups consecutive tool calls, highlights thinking, builds summary, and jumps anchors", () => {
    const items = [
      { id: "u1", kind: "user" as const, content: "Inspect PathGuard.cs" },
      { id: "th1", kind: "thinking" as const, content: "Step 1: check src/PathGuard.cs\n```cs\nreturn false;\n```" },
      { id: "t1", kind: "tool" as const, content: "ok", toolId: "read_file", toolStatus: "completed", durationMs: 12 },
      { id: "t2", kind: "tool" as const, content: "ok", toolId: "read_file", toolStatus: "completed", durationMs: 8 },
      { id: "t3", kind: "tool" as const, content: "ok", toolId: "search_text", toolStatus: "completed", durationMs: 15 },
      { id: "a1", kind: "assistant" as const, content: "Found no escape issues.", model: "claude-sonnet-4-6", protocol: "anthropic-messages", failoverFrom: "gpt-4.1", tokens: 420, costUsd: 0.0042 },
    ];
    const grouped = groupTimelineItems(items);
    const toolGroup = grouped.find((g) => g.kind === "tool-group");
    expect(toolGroup?.kind).toBe("tool-group");
    if (toolGroup?.kind === "tool-group") {
      expect(toolGroup.summary).toBe("3 tool calls (read_file ×2, search_text)");
    }

    const segs = highlightThinking(items[1]!.content);
    expect(segs.some((s) => s.kind === "heading")).toBe(true);
    expect(segs.some((s) => s.kind === "code")).toBe(true);

    const summary = formatActivitySummary(buildActivitySummary(items)!);
    expect(summary).toContain("claude-sonnet-4-6 (anthropic-messages)");
    expect(summary).toContain("failover←gpt-4.1");
    expect(summary).toContain("3 tools");

    const anchors = extractAnchors(items);
    expect(anchors).toHaveLength(2);
    expect(stepAnchor(anchors, "u1", 1)?.itemId).toBe("a1");
    expect(stepAnchor(anchors, "a1", -1)?.itemId).toBe("u1");
  });
});
