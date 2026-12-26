import { For, Show, createMemo, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import type { FileTreeNode } from "@liunium/client";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { truncateEnd } from "../util/layout";

export interface FileTreeProps {
  width: number;
  height?: number;
  focused: boolean;
  onAttachPath?: (relPath: string) => void;
  onClose?: () => void;
}

interface FlatRow {
  path: string;
  name: string;
  kind: "file" | "dir";
  depth: number;
  vcsStatus?: string | null;
}

export function FileTree(props: FileTreeProps) {
  const store = useStore();
  const { tokens } = useTheme();
  const [collapsedDirs, setCollapsedDirs] = createSignal<Record<string, boolean>>({});
  const [filtering, setFiltering] = createSignal(false);

  const flatRows = createMemo<FlatRow[]>(() => {
    const filter = store.state.fileTreeFilter.trim().toLowerCase();
    if (store.state.fileTreeTab === "changes") {
      return store.state.vcs.changes
        .filter((c) => !filter || c.path.toLowerCase().includes(filter))
        .map((c) => ({ path: c.path, name: c.path, kind: "file", depth: 0, vcsStatus: c.status }));
    }
    const out: FlatRow[] = [];
    const walk = (nodes: FileTreeNode[], depth: number) => {
      for (const n of nodes) {
        const matches = !filter || n.path.toLowerCase().includes(filter) || n.name.toLowerCase().includes(filter);
        if (matches) out.push({ path: n.path, name: n.name, kind: n.kind, depth, vcsStatus: n.vcs_status });
        if (n.kind === "dir" && n.children && !collapsedDirs()[n.path]) {
          walk(n.children, depth + 1);
        }
      }
    };
    walk(store.state.fileTree, 0);
    return out;
  });

  const clampedIdx = createMemo(() => {
    const len = flatRows().length;
    if (len === 0) return 0;
    return Math.min(store.state.selectedFileIdx, len - 1);
  });

  const maxVisible = createMemo(() => Math.max(4, (props.height ?? 20) - 5));
  const scrollStart = createMemo(() => (clampedIdx() < maxVisible() ? 0 : clampedIdx() - maxVisible() + 1));

  useKeyboard((evt) => {
    if (!props.focused || store.state.activeDialog) return;
    if (filtering()) {
      if (evt.name === "escape" || evt.name === "return" || evt.name === "enter") {
        setFiltering(false);
        return;
      }
      if (evt.name === "backspace") {
        store.setFileTreeFilter(store.state.fileTreeFilter.slice(0, -1));
        return;
      }
      const ch = !evt.ctrl && !evt.meta && evt.name && evt.name.length === 1 ? evt.name : "";
      if (ch) store.setFileTreeFilter(store.state.fileTreeFilter + ch);
      return;
    }
    if (evt.name === "escape") {
      props.onClose?.();
      return;
    }
    if (evt.name === "/") {
      setFiltering(true);
      return;
    }
    if (evt.name === "c") {
      store.setFileTreeTab(store.state.fileTreeTab === "files" ? "changes" : "files");
      return;
    }
    if (evt.name === "up" || evt.name === "k") {
      store.setSelectedFileIdx(Math.max(0, clampedIdx() - 1));
    } else if (evt.name === "down" || evt.name === "j") {
      store.setSelectedFileIdx(Math.min(Math.max(0, flatRows().length - 1), clampedIdx() + 1));
    } else if (evt.name === "return" || evt.name === "enter") {
      const row = flatRows()[clampedIdx()];
      if (!row) return;
      if (row.kind === "dir") {
        setCollapsedDirs((prev) => ({ ...prev, [row.path]: !prev[row.path] }));
      } else {
        void store.openFilePreview(row.path, store.state.fileTreeTab === "changes");
      }
    } else if (evt.name === "@") {
      const row = flatRows()[clampedIdx()];
      if (row) props.onAttachPath?.(row.path);
    }
  });

  const innerW = createMemo(() => Math.max(16, props.width - 4));

  return (
    <box
      flexDirection="column"
      width={props.width}
      height={props.height ?? "100%"}
      backgroundColor={tokens().bgPanel}
      border
      borderColor={props.focused ? tokens().borderActive : tokens().border}
      paddingLeft={1}
      paddingRight={1}
    >
      <box flexDirection="row" justifyContent="space-between" width="100%">
        <text fg={tokens().accent}>
          {store.state.fileTreeTab === "files" ? "[Files] Changes" : " Files [Changes]"}
        </text>
        <text fg={tokens().fgMuted}>{store.state.vcs.branch ?? ""}</text>
      </box>
      <Show when={filtering() || store.state.fileTreeFilter}>
        <text fg={tokens().info}>{truncateEnd(`/${store.state.fileTreeFilter}${filtering() ? "▏" : ""}`, innerW())}</text>
      </Show>
      <box flexDirection="column" flexGrow={1} width="100%">
        <Show when={flatRows().length > 0} fallback={<text fg={tokens().fgMuted}>(Empty)</text>}>
          <For each={flatRows().slice(scrollStart(), scrollStart() + maxVisible())}>
            {(row, i) => {
              const abs = () => scrollStart() + i();
              const isSel = () => abs() === clampedIdx();
              const icon = () => (row.kind === "dir" ? (collapsedDirs()[row.path] ? "▸ " : "▾ ") : "  ");
              const status = () => (row.vcsStatus ? ` [${row.vcsStatus}]` : "");
              return (
                <box width="100%" backgroundColor={isSel() ? tokens().bgSelected : undefined}>
                  <text fg={isSel() ? tokens().fg : row.vcsStatus ? tokens().warning : tokens().fgMuted}>
                    {truncateEnd(`${" ".repeat(Math.min(row.depth, 4))}${icon()}${row.name}${status()}`, innerW())}
                  </text>
                </box>
              );
            }}
          </For>
        </Show>
      </box>
      <text fg={tokens().fgMuted}>{truncateEnd("↑↓ Enter @ c /", innerW())}</text>
    </box>
  );
}
