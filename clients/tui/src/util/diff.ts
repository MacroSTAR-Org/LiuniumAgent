export type DiffViewMode = "split" | "unified";

export const VIRTUAL_MIN_LINES = 3000;
export const VIRTUAL_CHUNK_LINES = 128;

export interface DiffHunk {
  header: string;
  oldStart: number;
  oldCount: number;
  newStart: number;
  newCount: number;
  lines: DiffLine[];
}

export interface DiffLine {
  kind: "context" | "add" | "remove";
  oldLine: number | null;
  newLine: number | null;
  text: string;
}

export interface SplitDiffRow {
  kind: "hunk" | "pair";
  header?: string;
  left?: { lineNum: number | null; kind: "context" | "remove" | "empty"; text: string };
  right?: { lineNum: number | null; kind: "context" | "add" | "empty"; text: string };
}

export interface DiffChunk {
  index: number;
  startRow: number;
  rows: SplitDiffRow[];
}

export function resolveAutoDiffView(terminalWidth: number, preference: "auto" | DiffViewMode = "auto"): DiffViewMode {
  if (preference === "split" || preference === "unified") return preference;
  return terminalWidth > 120 ? "split" : "unified";
}

export function parsePatchHunks(diff: string): DiffHunk[] {
  if (!diff || !diff.trim()) return [];
  const rawLines = diff.replace(/\r\n/g, "\n").split("\n");
  const hunks: DiffHunk[] = [];
  let current: DiffHunk | null = null;
  let oldLine = 0;
  let newLine = 0;

  for (const line of rawLines) {
    const hunkMatch = line.match(/^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@(.*)$/);
    if (hunkMatch) {
      oldLine = Number.parseInt(hunkMatch[1], 10);
      const oldCount = hunkMatch[2] !== undefined ? Number.parseInt(hunkMatch[2], 10) : 1;
      newLine = Number.parseInt(hunkMatch[3], 10);
      const newCount = hunkMatch[4] !== undefined ? Number.parseInt(hunkMatch[4], 10) : 1;
      current = {
        header: line,
        oldStart: oldLine,
        oldCount,
        newStart: newLine,
        newCount,
        lines: [],
      };
      hunks.push(current);
      continue;
    }

    if (!current) continue;
    if (line.startsWith("\\ No newline")) continue;

    if (line.startsWith("+")) {
      current.lines.push({ kind: "add", oldLine: null, newLine: newLine++, text: line.slice(1) });
    } else if (line.startsWith("-")) {
      current.lines.push({ kind: "remove", oldLine: oldLine++, newLine: null, text: line.slice(1) });
    } else if (line.startsWith(" ")) {
      current.lines.push({ kind: "context", oldLine: oldLine++, newLine: newLine++, text: line.slice(1) });
    } else if (line === "") {
      // trailing newline after EOF
    }
  }

  return hunks;
}

export function buildSplitDiffRows(hunks: readonly DiffHunk[]): SplitDiffRow[] {
  const rows: SplitDiffRow[] = [];

  for (const hunk of hunks) {
    rows.push({ kind: "hunk", header: hunk.header });

    const lines = hunk.lines;
    let i = 0;
    while (i < lines.length) {
      const line = lines[i];
      if (line.kind === "context") {
        rows.push({
          kind: "pair",
          left: { lineNum: line.oldLine, kind: "context", text: line.text },
          right: { lineNum: line.newLine, kind: "context", text: line.text },
        });
        i++;
        continue;
      }

      // Pair contiguous removed and added blocks side by side.
      const removes: DiffLine[] = [];
      const adds: DiffLine[] = [];
      while (i < lines.length && lines[i].kind === "remove") removes.push(lines[i++]);
      while (i < lines.length && lines[i].kind === "add") adds.push(lines[i++]);

      const max = Math.max(removes.length, adds.length);
      for (let k = 0; k < max; k++) {
        const rem = removes[k];
        const add = adds[k];
        rows.push({
          kind: "pair",
          left: rem
            ? { lineNum: rem.oldLine, kind: "remove", text: rem.text }
            : { lineNum: null, kind: "empty", text: "" },
          right: add
            ? { lineNum: add.newLine, kind: "add", text: add.text }
            : { lineNum: null, kind: "empty", text: "" },
        });
      }
    }
  }

  return rows;
}

export function computeGutterWidth(hunks: readonly DiffHunk[]): number {
  let maxNum = 1;
  for (const h of hunks) {
    maxNum = Math.max(maxNum, h.oldStart + h.oldCount, h.newStart + h.newCount);
  }
  return Math.max(2, String(maxNum).length);
}

/**
 * Splits oversized diffs (>3000 rows) into 128-row chunks (matching OpenCode patch-diff.tsx virtualization).
 */
export function chunkDiffRows(rows: readonly SplitDiffRow[], minLines = VIRTUAL_MIN_LINES, chunkSize = VIRTUAL_CHUNK_LINES): DiffChunk[] {
  if (rows.length <= minLines) {
    return [{ index: 0, startRow: 0, rows: [...rows] }];
  }
  const chunks: DiffChunk[] = [];
  for (let start = 0; start < rows.length; start += chunkSize) {
    chunks.push({
      index: chunks.length,
      startRow: start,
      rows: rows.slice(start, start + chunkSize),
    });
  }
  return chunks;
}

export function countDiffStats(diff: string): { additions: number; deletions: number } {
  let additions = 0;
  let deletions = 0;
  for (const line of diff.split("\n")) {
    if (line.startsWith("+") && !line.startsWith("+++")) additions++;
    else if (line.startsWith("-") && !line.startsWith("---")) deletions++;
  }
  return { additions, deletions };
}
