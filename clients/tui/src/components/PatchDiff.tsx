import { For, Show, createMemo } from "solid-js";
import { useTheme } from "../context/theme";
import {
  buildSplitDiffRows,
  chunkDiffRows,
  computeGutterWidth,
  parsePatchHunks,
  resolveAutoDiffView,
  type DiffViewMode,
  type SplitDiffRow,
} from "../util/diff";
import { truncateEnd } from "../util/layout";

function padNum(num: number | null, width: number): string {
  if (num === null) return " ".repeat(width);
  return String(num).padStart(width, " ");
}

export interface PatchDiffProps {
  diff: string;
  view?: "auto" | DiffViewMode;
  width?: number;
  maxRows?: number;
  scrollOffset?: number;
  path?: string;
}

/**
 * Scrollable Split / Unified diff viewer with line-number gutters and virtual chunking.
 * Removes the old hardcoded 60/120/200-line truncation cap via scrollOffset windowing.
 */
export function PatchDiff(props: PatchDiffProps) {
  const { tokens } = useTheme();
  const effectiveWidth = createMemo(() => Math.max(36, props.width ?? 100));
  const mode = createMemo(() => resolveAutoDiffView(effectiveWidth(), props.view ?? "auto"));
  const hunks = createMemo(() => parsePatchHunks(props.diff));
  const gutterWidth = createMemo(() => computeGutterWidth(hunks()));
  const splitRows = createMemo(() => buildSplitDiffRows(hunks()));
  const chunks = createMemo(() => chunkDiffRows(splitRows()));
  const allRows = createMemo<SplitDiffRow[]>(() => chunks().flatMap((c) => c.rows));
  const totalRowCount = createMemo(() => allRows().length);
  const windowSize = createMemo(() => Math.max(4, props.maxRows ?? 24));
  const offset = createMemo(() => Math.max(0, Math.min(props.scrollOffset ?? 0, Math.max(0, totalRowCount() - windowSize()))));
  const visibleRows = createMemo<SplitDiffRow[]>(() => allRows().slice(offset(), offset() + windowSize()));

  const sideTextWidth = createMemo(() => {
    const half = Math.floor((effectiveWidth() - 3) / 2);
    return Math.max(8, half - gutterWidth() - 3);
  });

  return (
    <box flexDirection="column" width="100%">
      <box flexDirection="row" justifyContent="space-between" backgroundColor={tokens().bgElement} paddingLeft={1} paddingRight={1}>
        <text fg={tokens().accent}>{truncateEnd(props.path ? `Diff: ${props.path}` : "Diff Preview", Math.max(12, effectiveWidth() - 32))}</text>
        <text fg={tokens().fgMuted}>
          {`${mode().toUpperCase()} · ${totalRowCount() > 0 ? `${offset() + 1}-${Math.min(totalRowCount(), offset() + windowSize())}/${totalRowCount()}` : "0"}`}
        </text>
      </box>
      <Show
        when={visibleRows().length > 0}
        fallback={<text fg={tokens().fgMuted}> (No diff hunks available)</text>}
      >
        <For each={visibleRows()}>
          {(row) => (
            <Show
              when={row.kind === "pair"}
              fallback={
                <box backgroundColor={tokens().bgPanel} paddingLeft={1} width="100%">
                  <text fg={tokens().info}>{truncateEnd(row.header ?? "", effectiveWidth() - 2)}</text>
                </box>
              }
            >
              <Show
                when={mode() === "split"}
                fallback={
                  <box
                    width="100%"
                    backgroundColor={
                      row.right?.kind === "add"
                        ? tokens().diffAddBg
                        : row.left?.kind === "remove"
                          ? tokens().diffDelBg
                          : undefined
                    }
                  >
                    <text
                      fg={
                        row.right?.kind === "add"
                          ? tokens().diffAdd
                          : row.left?.kind === "remove"
                            ? tokens().diffDel
                            : tokens().fgMuted
                      }
                    >
                      {truncateEnd(
                        row.right?.kind === "add"
                          ? `${padNum(row.right.lineNum, gutterWidth())} + ${row.right.text}`
                          : row.left?.kind === "remove"
                            ? `${padNum(row.left.lineNum, gutterWidth())} - ${row.left.text}`
                            : `${padNum(row.left?.lineNum ?? row.right?.lineNum ?? null, gutterWidth())}   ${row.right?.text ?? row.left?.text ?? ""}`,
                        effectiveWidth() - 1,
                      )}
                    </text>
                  </box>
                }
              >
                <box flexDirection="row" width="100%">
                  <box backgroundColor={row.left?.kind === "remove" ? tokens().diffDelBg : undefined}>
                    <text fg={row.left?.kind === "remove" ? tokens().diffDel : tokens().fgMuted}>
                      {truncateEnd(
                        row.left
                          ? `${padNum(row.left.lineNum, gutterWidth())}${row.left.kind === "remove" ? "-" : " "}${row.left.text}`
                          : "",
                        sideTextWidth() + gutterWidth() + 2,
                      ).padEnd(sideTextWidth() + gutterWidth() + 2, " ")}
                    </text>
                  </box>
                  <text fg={tokens().border}> │ </text>
                  <box backgroundColor={row.right?.kind === "add" ? tokens().diffAddBg : undefined}>
                    <text fg={row.right?.kind === "add" ? tokens().diffAdd : tokens().fgMuted}>
                      {truncateEnd(
                        row.right
                          ? `${padNum(row.right.lineNum, gutterWidth())}${row.right.kind === "add" ? "+" : " "}${row.right.text}`
                          : "",
                        sideTextWidth() + gutterWidth() + 2,
                      )}
                    </text>
                  </box>
                </box>
              </Show>
            </Show>
          )}
        </For>
      </Show>
    </box>
  );
}
