import { describe, expect, test } from "bun:test";
import {
  VIRTUAL_CHUNK_LINES,
  buildSplitDiffRows,
  chunkDiffRows,
  computeGutterWidth,
  countDiffStats,
  parsePatchHunks,
  resolveAutoDiffView,
} from "../src/util/diff";

describe("PatchDiff engine", () => {
  const sampleDiff = [
    "diff --git a/demo.ts b/demo.ts",
    "--- a/demo.ts",
    "+++ b/demo.ts",
    "@@ -1,3 +1,4 @@",
    " const a = 1;",
    "-const b = 2;",
    "+const b = 20;",
    "+const c = 30;",
    " export { a, b };",
  ].join("\n");

  test("parses hunks, pairs split rows, and counts +/- stats", () => {
    const hunks = parsePatchHunks(sampleDiff);
    expect(hunks).toHaveLength(1);
    const rows = buildSplitDiffRows(hunks);
    expect(rows[0].kind).toBe("hunk");
    expect(rows[2].left?.kind).toBe("remove");
    expect(rows[2].right?.kind).toBe("add");
    expect(rows[3].left?.kind).toBe("empty");
    expect(rows[3].right?.kind).toBe("add");
    expect(computeGutterWidth(hunks)).toBeGreaterThanOrEqual(2);
    expect(countDiffStats(sampleDiff)).toEqual({ additions: 2, deletions: 1 });
  });

  test("auto-switches split (>120 cols) vs unified (<=120 cols)", () => {
    expect(resolveAutoDiffView(140, "auto")).toBe("split");
    expect(resolveAutoDiffView(100, "auto")).toBe("unified");
    expect(resolveAutoDiffView(90, "split")).toBe("split");
    expect(resolveAutoDiffView(160, "unified")).toBe("unified");
  });

  test("chunks oversized patches (>3000 rows) into 128-row virtual chunks", () => {
    const bigLines = Array.from({ length: 3200 }, (_, i) => `+line ${i}`);
    const bigDiff = `@@ -0,0 +1,3200 @@\n${bigLines.join("\n")}`;
    const rows = buildSplitDiffRows(parsePatchHunks(bigDiff));
    const chunks = chunkDiffRows(rows);
    expect(chunks.length).toBe(Math.ceil(rows.length / VIRTUAL_CHUNK_LINES));
    expect(chunks[0].rows.length).toBe(VIRTUAL_CHUNK_LINES);
  });
});
