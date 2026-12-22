import { For, Show, createMemo } from "solid-js";
import type { FileTreeNode } from "@liunium/client";
import { useStore } from "../context/store";
import { theme } from "../theme";

interface FlatTreeRow {
  path: string;
  label: string;
  kind: "file" | "dir";
  depth: number;
  vcsStatus?: string | null;
  stats?: string;
  inWriteScope?: boolean;
}

function flattenTree(nodes: readonly FileTreeNode[], depth: number, out: FlatTreeRow[], scopeSet: Set<string>) {
  for (const node of nodes) {
    const inScope = [...scopeSet].some((sc) => node.path === sc || node.path.startsWith(sc + "/"));
    out.push({
      path: node.path,
      label: node.name,
      kind: node.kind,
      depth,
      vcsStatus: node.vcs_status,
      inWriteScope: inScope,
    });
    if (node.kind === "dir" && node.children && node.children.length > 0) {
      flattenTree(node.children, depth + 1, out, scopeSet);
    }
  }
}

function statusColor(st?: string | null): string {
  if (!st) return theme.textDim;
  if (st === "A" || st === "?") return theme.green;
  if (st === "D") return theme.red;
  if (st === "M" || st === "R") return theme.yellow;
  return theme.textMuted;
}

/**
 * Collapsible workspace File Tree & VCS Changes browser (modeled on OpenCode desktop files + dialog-workspace-file-changes).
 * Supports [Files] and [Changes] dual tabs, fuzzy filtering, VCS +/- badges, and expert write_scope hints.
 */
export function FileTree(props: { focused?: boolean; width?: number; onInsertMention?: (path: string) => void }) {
  const store = useStore();
  const s = () => store.state;
  const width = createMemo(() => props.width ?? 30);

  const writeScopes = createMemo(() => {
    const set = new Set<string>();
    for (const e of s().experts) {
      if (!e.write_scope) continue;
      const list = Array.isArray(e.write_scope) ? e.write_scope : String(e.write_scope).split(",");
      for (const item of list) {
        const clean = item.trim();
        if (clean) set.add(clean);
      }
    }
    return set;
  });

  const rows = createMemo<FlatTreeRow[]>(() => {
    const q = s().fileTreeFilter.trim().toLowerCase();
    if (s().fileTreeTab === "changes") {
      return s()
        .vcs.changes.filter((c) => !q || c.path.toLowerCase().includes(q))
        .map((c) => ({
          path: c.path,
          label: c.path,
          kind: "file" as const,
          depth: 0,
          vcsStatus: c.status,
          stats: c.additions || c.deletions ? `+${c.additions} -${c.deletions}` : "",
          inWriteScope: [...writeScopes()].some((sc) => c.path === sc || c.path.startsWith(sc + "/")),
        }));
    }

    const flat: FlatTreeRow[] = [];
    flattenTree(s().fileTree, 0, flat, writeScopes());
    return q ? flat.filter((r) => r.path.toLowerCase().includes(q)) : flat;
  });

  return (
    <box
      flexDirection="column"
      width={width()}
      height="100%"
      backgroundColor={theme.surface}
      border={["right"]}
      borderColor={props.focused ? theme.borderFocused : theme.border}
      paddingTop={1}
      paddingLeft={1}
      paddingRight={1}
    >
      {/* Dual Tabs Header */}
      <box flexDirection="row" justifyContent="space-between" marginBottom={1}>
        <text
          fg={s().fileTreeTab === "files" ? theme.accent : theme.textMuted}
          onMouseUp={() => store.setFileTreeTab("files")}
        >
          {s().fileTreeTab === "files" ? <b>[Files]</b> : " Files "}
        </text>
        <text
          fg={s().fileTreeTab === "changes" ? theme.yellow : theme.textMuted}
          onMouseUp={() => store.setFileTreeTab("changes")}
        >
          {s().fileTreeTab === "changes"
            ? <b>{`[Changes:${s().vcs.changes.length}]`}</b>
            : ` Changes:${s().vcs.changes.length} `}
        </text>
      </box>

      <Show when={s().fileTreeFilter}>
        <text fg={theme.cyan}>{`Filter: /${s().fileTreeFilter}`}</text>
      </Show>

      <scrollbox flexGrow={1}>
        <Show
          when={rows().length > 0}
          fallback={
            <text fg={theme.textDim}>
              {s().fileTreeTab === "changes" ? "(clean working tree)" : "(empty workspace)"}
            </text>
          }
        >
          <For each={rows().slice(0, 200)}>
            {(row, idx) => {
              const selected = () => idx() === s().selectedFileIdx;
              const indent = () => "  ".repeat(Math.min(row.depth, 5));
              const icon = () => (row.kind === "dir" ? "▸ " : "  ");
              const badge = () => (row.vcsStatus ? ` ${row.vcsStatus}` : "");
              const scopeMark = () => (row.inWriteScope ? " *" : "");
              const maxLabel = Math.max(8, width() - 6 - indent().length - badge().length);
              return (
                <box
                  flexDirection="row"
                  justifyContent="space-between"
                  backgroundColor={selected() && props.focused ? theme.accentBg : undefined}
                  onMouseUp={() => {
                    if (row.kind === "file") {
                      void store.openFilePreview(row.path, s().fileTreeTab === "changes" || Boolean(row.vcsStatus));
                    }
                  }}
                >
                  <text fg={row.kind === "dir" ? theme.accent : selected() ? theme.text : theme.textMuted}>
                    {`${indent()}${icon()}${row.label.slice(0, maxLabel)}`}
                    <span style={{ fg: theme.magenta }}>{scopeMark()}</span>
                  </text>
                  <Show when={row.vcsStatus || row.stats}>
                    <text fg={statusColor(row.vcsStatus)}>
                      {row.stats ? `${row.vcsStatus ?? ""} ${row.stats}` : row.vcsStatus ?? ""}
                    </text>
                  </Show>
                </box>
              );
            }}
          </For>
        </Show>
      </scrollbox>

      <box border={["top"]} borderColor={theme.border} paddingTop={0}>
        <text fg={theme.textDim}>{"[Enter] open  [@] chip  [c] tab"}</text>
      </box>
    </box>
  );
}
