import { For, Show, createMemo } from "solid-js";
import { theme } from "../theme";
import {
  buildSplitDiffRows,
  chunkDiffRows,
  computeGutterWidth,
  parsePatchHunks,
  resolveAutoDiffView,
  type DiffViewMode,
  type SplitDiffRow,
} from "../util/diff";

function padNum(num: number | null, width: number): string {
  if (num === null) return " ".repeat(width);
  return String(num).padStart(width, " ");
}

function fitText(text: string, maxCols: number): string {
  if (maxCols <= 0) return "";
  if (text.length <= maxCols) return text;
  return maxCols > 1 ? `${text.slice(0, maxCols - 1)}…` : text.slice(0, maxCols);
}

export interface PatchDiffProps {
  diff: string;
  view?: "auto" | DiffViewMode;
  width?: number;
  maxRows?: number;
  path?: string;
}

/**
 * Split / Unified diff viewer inspired by OpenCode's patch-diff.tsx.
 * Automatically switches between side-by-side split (>120 cols) and unified (<=120 cols),
 * aligns line-number gutters, and chunks oversized patches (>3000 rows into 128-row virtual chunks).
 */
export function PatchDiff(props: PatchDiffProps) {
  const effectiveWidth = createMemo(() => Math.max(40, props.width ?? 100));
  const mode = createMemo(() => resolveAutoDiffView(effectiveWidth(), props.view ?? "auto"));
  const hunks = createMemo(() => parsePatchHunks(props.diff));
  const gutterWidth = createMemo(() => computeGutterWidth(hunks()));
  const splitRows = createMemo(() => buildSplitDiffRows(hunks()));
  const chunks = createMemo(() => chunkDiffRows(splitRows()));
  const visibleRows = createMemo<SplitDiffRow[]>(() => {
    const cap = props.maxRows ?? 60;
    const flat = chunks().flatMap((c) => c.rows);
    return flat.slice(0, cap);
  });
  const totalRowCount = createMemo(() => splitRows().length);
  const sideTextWidth = createMemo(() => {
    const half = Math.floor((effectiveWidth() - 3) / 2);
    return Math.max(10, half - gutterWidth() - 3);
  });

  return (
    <box flexDirection="column" width="100%">
      <box flexDirection="row" justifyContent="space-between" backgroundColor={theme.raised} paddingLeft={1} paddingRight={1}>
        <text fg={theme.accent}>{props.path ? `Diff: ${props.path}` : "Diff Preview"}</text>
        <text fg={theme.textMuted}>
          {`${mode().toUpperCase()} · ${totalRowCount()} rows${chunks().length > 1 ? ` (${chunks().length} virtual chunks)` : ""} · [v] toggle`}
        </text>
      </box>

      <Show
        when={visibleRows().length > 0}
        fallback={
          <box paddingLeft={1} paddingTop={0}>
            <text fg={theme.textMuted}>(No diff hunks available)</text>
          </box>
        }
      >
        <For each={visibleRows()}>
          {(row) => (
            <Show
              when={row.kind === "pair"}
              fallback={
                <box backgroundColor={theme.diffContextBg} paddingLeft={1} width="100%">
                  <text fg={theme.diffHunkFg}>{fitText(row.header ?? "", effectiveWidth() - 2)}</text>
                </box>
              }
            >
              <Show
                when={mode() === "split"}
                fallback={
                  <UnifiedRow
                    row={row}
                    gutterWidth={gutterWidth()}
                    maxWidth={effectiveWidth() - 4}
                  />
                }
              >
                <SplitRow
                  row={row}
                  gutterWidth={gutterWidth()}
                  sideTextWidth={sideTextWidth()}
                />
              </Show>
            </Show>
          )}
        </For>
        <Show when={totalRowCount() > visibleRows().length}>
          <box paddingLeft={1}>
            <text fg={theme.textDim}>{`… ${totalRowCount() - visibleRows().length} more diff rows (virtualized)`}</text>
          </box>
        </Show>
      </Show>
    </box>
  );
}

function SplitRow(props: { row: SplitDiffRow; gutterWidth: number; sideTextWidth: number }) {
  const left = () => props.row.left;
  const right = () => props.row.right;
  const leftBg = () => (left()?.kind === "remove" ? theme.diffRemovedBg : theme.diffContextBg);
  const rightBg = () => (right()?.kind === "add" ? theme.diffAddedBg : theme.diffContextBg);
  const leftFg = () => (left()?.kind === "remove" ? theme.diffRemovedText : theme.text);
  const rightFg = () => (right()?.kind === "add" ? theme.diffAddedText : theme.text);
  const leftSign = () => (left()?.kind === "remove" ? "-" : " ");
  const rightSign = () => (right()?.kind === "add" ? "+" : " ");

  return (
    <box flexDirection="row" width="100%">
      <box flexDirection="row" width="50%" backgroundColor={leftBg()}>
        <text fg={theme.diffLineNum}>{` ${padNum(left()?.lineNum ?? null, props.gutterWidth)} `}</text>
        <text fg={leftFg()}>{`${leftSign()}${fitText(left()?.text ?? "", props.sideTextWidth)}`}</text>
      </box>
      <text fg={theme.border}>│</text>
      <box flexDirection="row" width="50%" backgroundColor={rightBg()}>
        <text fg={theme.diffLineNum}>{` ${padNum(right()?.lineNum ?? null, props.gutterWidth)} `}</text>
        <text fg={rightFg()}>{`${rightSign()}${fitText(right()?.text ?? "", props.sideTextWidth)}`}</text>
      </box>
    </box>
  );
}

function UnifiedRow(props: { row: SplitDiffRow; gutterWidth: number; maxWidth: number }) {
  const items = () => {
    const out: Array<{ oldN: number | null; newN: number | null; sign: string; bg: string; fg: string; text: string }> = [];
    const l = props.row.left;
    const r = props.row.right;
    if (l?.kind === "context" && r?.kind === "context") {
      out.push({ oldN: l.lineNum, newN: r.lineNum, sign: " ", bg: theme.diffContextBg, fg: theme.text, text: l.text });
    } else {
      if (l && l.kind === "remove") {
        out.push({ oldN: l.lineNum, newN: null, sign: "-", bg: theme.diffRemovedBg, fg: theme.diffRemovedText, text: l.text });
      }
      if (r && r.kind === "add") {
        out.push({ oldN: null, newN: r.lineNum, sign: "+", bg: theme.diffAddedBg, fg: theme.diffAddedText, text: r.text });
      }
    }
    return out;
  };

  return (
    <For each={items()}>
      {(it) => (
        <box flexDirection="row" width="100%" backgroundColor={it.bg}>
          <text fg={theme.diffLineNum}>
            {` ${padNum(it.oldN, props.gutterWidth)} ${padNum(it.newN, props.gutterWidth)} `}
          </text>
          <text fg={it.fg}>{`${it.sign} ${fitText(it.text, props.maxWidth - props.gutterWidth * 2 - 4)}`}</text>
        </box>
      )}
    </For>
  );
}
