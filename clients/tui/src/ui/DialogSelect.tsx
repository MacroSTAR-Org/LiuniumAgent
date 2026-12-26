import { For, Show, createMemo, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { useTheme } from "../context/theme";
import { truncateEnd } from "../util/layout";

export interface DialogSelectOption<T = string> {
  id: string;
  label: string;
  description?: string;
  badge?: string;
  badgeColor?: string;
  group?: string;
  value: T;
  shortcut?: string;
}

export interface DialogSelectProps<T = string> {
  title: string;
  options: DialogSelectOption<T>[];
  placeholder?: string;
  footerHint?: string;
  width: number;
  height: number;
  active?: boolean;
  onSelect: (option: DialogSelectOption<T>) => void;
  onClose: () => void;
  onExtraKey?: (key: string, current: DialogSelectOption<T> | undefined) => boolean;
}

export function DialogSelect<T = string>(props: DialogSelectProps<T>) {
  const { tokens } = useTheme();
  const [query, setQuery] = createSignal("");
  const [selectedIdx, setSelectedIdx] = createSignal(0);

  const filtered = createMemo(() => {
    const q = query().trim().toLowerCase();
    if (!q) return props.options;
    return props.options.filter(
      (opt) =>
        opt.label.toLowerCase().includes(q)
        || (opt.description ?? "").toLowerCase().includes(q)
        || (opt.group ?? "").toLowerCase().includes(q)
        || (opt.badge ?? "").toLowerCase().includes(q),
    );
  });

  const clampedIdx = createMemo(() => {
    const len = filtered().length;
    if (len === 0) return 0;
    return Math.min(selectedIdx(), len - 1);
  });

  const maxRows = createMemo(() => Math.max(4, props.height - 6));
  const scrollStart = createMemo(() => {
    const idx = clampedIdx();
    const cap = maxRows();
    if (idx < cap) return 0;
    return idx - cap + 1;
  });
  const visible = createMemo(() => filtered().slice(scrollStart(), scrollStart() + maxRows()));

  useKeyboard((evt) => {
    if (props.active === false) return;
    if (evt.name === "escape") {
      evt.preventDefault?.();
      props.onClose();
      return;
    }
    if (evt.name === "up" || (evt.ctrl && evt.name === "p")) {
      evt.preventDefault?.();
      setSelectedIdx((i) => Math.max(0, i - 1));
      return;
    }
    if (evt.name === "down" || (evt.ctrl && evt.name === "n")) {
      evt.preventDefault?.();
      setSelectedIdx((i) => Math.min(Math.max(0, filtered().length - 1), i + 1));
      return;
    }
    if (evt.name === "return" || evt.name === "enter") {
      evt.preventDefault?.();
      const item = filtered()[clampedIdx()];
      if (item) props.onSelect(item);
      return;
    }
    if (evt.name === "backspace") {
      evt.preventDefault?.();
      setQuery((q) => q.slice(0, -1));
      setSelectedIdx(0);
      return;
    }
    const keyChar = !evt.ctrl && !evt.meta && evt.name && evt.name.length === 1 ? evt.name : evt.sequence && evt.sequence.length === 1 && !evt.ctrl && !evt.meta ? evt.sequence : "";
    if (keyChar) {
      if (props.onExtraKey && props.onExtraKey(keyChar, filtered()[clampedIdx()])) {
        evt.preventDefault?.();
        return;
      }
      setQuery((q) => q + keyChar);
      setSelectedIdx(0);
    }
  });

  const innerW = createMemo(() => Math.max(28, props.width - 4));

  return (
    <box
      flexDirection="column"
      width={props.width}
      height={props.height}
      backgroundColor={tokens().bgPanel}
      border
      borderColor={tokens().borderActive}
      paddingLeft={1}
      paddingRight={1}
    >
      <box flexDirection="row" justifyContent="space-between" width="100%">
        <text fg={tokens().accent}>{truncateEnd(props.title, Math.max(12, innerW() - 10))}</text>
        <text fg={tokens().fgMuted}>[Esc] close</text>
      </box>
      <box flexDirection="row" backgroundColor={tokens().bgElement} paddingLeft={1} paddingRight={1} width="100%">
        <text fg={tokens().fg}>
          {query() ? `> ${query()}▏` : `> ${props.placeholder ?? "Type to filter…"}`}
        </text>
      </box>
      <box flexDirection="column" flexGrow={1} width="100%">
        <Show
          when={visible().length > 0}
          fallback={
            <text fg={tokens().fgMuted}>(No matching items)</text>
          }
        >
          <For each={visible()}>
            {(opt, idx) => {
              const absIdx = () => scrollStart() + idx();
              const isSel = () => absIdx() === clampedIdx();
              const badgeStr = () => (opt.badge ? ` [${opt.badge}]` : "");
              const shortcutStr = () => (opt.shortcut ? ` ${opt.shortcut}` : "");
              const descStr = () => (opt.description ? `  ${opt.description}` : "");
              const mainText = () =>
                truncateEnd(
                  `${isSel() ? "▸ " : "  "}${opt.label}${badgeStr()}${descStr()}`,
                  Math.max(12, innerW() - shortcutStr().length),
                );
              return (
                <box
                  flexDirection="row"
                  justifyContent="space-between"
                  width="100%"
                  backgroundColor={isSel() ? tokens().bgSelected : undefined}
                >
                  <text fg={isSel() ? tokens().fg : tokens().fgMuted}>{mainText()}</text>
                  <Show when={opt.shortcut}>
                    <text fg={tokens().accent}>{opt.shortcut}</text>
                  </Show>
                </box>
              );
            }}
          </For>
        </Show>
      </box>
      <box flexDirection="row" justifyContent="space-between" width="100%">
        <text fg={tokens().fgMuted}>{truncateEnd(props.footerHint ?? "↑/↓ move · Enter select · Esc close", innerW())}</text>
      </box>
    </box>
  );
}
