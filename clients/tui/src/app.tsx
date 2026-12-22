import { Show, createMemo, createSignal, onCleanup, onMount } from "solid-js";
import { useKeyboard, useRenderer, useTerminalDimensions } from "@opentui/solid";
import type { KeyEvent } from "@opentui/core";
import { ApprovalDock } from "./components/ApprovalDock";
import { Composer } from "./components/Composer";
import { Dialogs } from "./components/Dialogs";
import { DiffDrawer } from "./components/DiffDrawer";
import { FileTree } from "./components/FileTree";
import { Sidebar } from "./components/Sidebar";
import { TerminalDock } from "./components/TerminalDock";
import { Timeline } from "./components/Timeline";
import { KeymapProvider, useKeymap } from "./context/keymap";
import { StoreProvider, useStore, type AppStoreController } from "./context/store";
import { theme } from "./theme";

function keyEventToPtyBytes(evt: KeyEvent): string | null {
  if (evt.ctrl && evt.name && evt.name.length === 1) {
    const code = evt.name.toLowerCase().charCodeAt(0) - 96;
    if (code >= 1 && code <= 26) return String.fromCharCode(code);
  }
  switch (evt.name) {
    case "return":
    case "enter":
      return "\r";
    case "backspace":
      return "\x7f";
    case "tab":
      return "\t";
    case "escape":
      return "\x1b";
    case "up":
      return "\x1b[A";
    case "down":
      return "\x1b[B";
    case "right":
      return "\x1b[C";
    case "left":
      return "\x1b[D";
    case "home":
      return "\x1b[H";
    case "end":
      return "\x1b[F";
    case "delete":
      return "\x1b[3~";
    case "space":
      return " ";
    default:
      if (evt.sequence) return evt.sequence;
      if (evt.name && evt.name.length === 1) return evt.name;
      return null;
  }
}

function WorkspaceShell() {
  const store = useStore();
  const keymap = useKeymap();
  const dims = useTerminalDimensions();
  const renderer = useRenderer();
  const [composerValue, setComposerValue] = createSignal("");

  const fileTreeWidth = createMemo(() => (store.state.showFileTree && dims().width >= 90 ? 28 : 0));
  const sidebarWidth = createMemo(() => (store.state.showSidebar && dims().width >= 100 ? 34 : 0));
  const centerWidth = createMemo(() => Math.max(40, dims().width - fileTreeWidth() - sidebarWidth() - 2));

  onMount(() => {
    void store.hydrate();
    onCleanup(() => store.dispose());
  });

  const executeSlashCommand = (raw: string) => {
    const [cmd, ...rest] = raw.trim().split(/\s+/);
    const arg = rest.join(" ").trim();
    switch (cmd.toLowerCase()) {
      case "/help":
        store.setDialog("help");
        keymap.setFocus("dialog");
        break;
      case "/models":
        void store.refreshModels();
        store.setDialog("models");
        keymap.setFocus("dialog");
        break;
      case "/provider-add":
        store.setDialog("provider-add");
        keymap.setFocus("dialog");
        break;
      case "/sessions":
        void store.refreshSessions();
        store.setDialog("sessions");
        keymap.setFocus("dialog");
        break;
      case "/mode":
        if (arg) {
          void store.switchMode(arg);
        } else {
          store.setDialog("mode");
          keymap.setFocus("dialog");
        }
        break;
      case "/wish":
        if (arg) {
          void store.startWishFlow(arg);
        } else {
          store.setDialog("wish");
          keymap.setFocus("dialog");
        }
        break;
      case "/approvals":
        void store.refreshApprovals();
        if (store.state.approvals.length > 0) keymap.setFocus("approval");
        break;
      case "/diff":
        if (arg) {
          void store.openFilePreview(arg, true);
          keymap.setFocus("diff");
        } else if (store.state.vcs.changes[0]) {
          void store.openFilePreview(store.state.vcs.changes[0].path, true);
          keymap.setFocus("diff");
        }
        break;
      case "/files":
        store.togglePane("filetree");
        break;
      case "/terminal":
        store.togglePane("terminal");
        if (store.state.showTerminal) keymap.setFocus("terminal");
        break;
      case "/cancel":
        void store.cancelActiveRun();
        break;
      case "/quit":
      case "/exit":
      case "/q":
        store.dispose();
        renderer.destroy();
        process.exit(0);
    }
  };

  useKeyboard((evt: KeyEvent) => {
    const focus = keymap.focus();

    // Escape key exits PTY raw focus ONLY via Ctrl+` or Ctrl+G so vim/less/shell keep Esc!
    if (focus === "terminal") {
      if (evt.ctrl && (evt.name === "`" || evt.name === "grave" || evt.name === "g")) {
        keymap.setFocus("composer");
        return;
      }
      if (evt.ctrl && evt.name === "t") {
        store.attachTerminalSnippet(30);
        keymap.setFocus("composer");
        return;
      }
      const bytes = keyEventToPtyBytes(evt);
      if (bytes !== null) store.sendTerminalInput(bytes);
      return;
    }

    // Global chord bindings (non-terminal scopes)
    if (evt.ctrl && evt.name === "p") {
      store.setDialog("palette");
      keymap.setFocus("dialog");
      return;
    }
    if (evt.ctrl && evt.name === "b") {
      store.togglePane("filetree");
      return;
    }
    if (evt.ctrl && evt.name === "s") {
      store.togglePane("sidebar");
      return;
    }
    if (evt.ctrl && (evt.name === "`" || evt.name === "grave")) {
      store.togglePane("terminal");
      keymap.setFocus(store.state.showTerminal ? "terminal" : "composer");
      return;
    }
    if (evt.ctrl && evt.name === "a" && store.state.approvals.length > 0) {
      keymap.setFocus("approval");
      return;
    }
    if (evt.ctrl && evt.name === "c") {
      if (store.state.runStatus === "running") {
        void store.cancelActiveRun();
      } else {
        store.dispose();
        renderer.destroy();
        process.exit(0);
      }
      return;
    }

    if (evt.name === "escape") {
      if (store.state.activeDialog) {
        store.setDialog(null);
        keymap.restoreFocus();
      } else if (store.state.drawer.open) {
        store.closeDrawer();
        keymap.setFocus("composer");
      } else if (store.state.selectedExpertHandle) {
        store.selectExpert(null);
      } else {
        keymap.setFocus("composer");
      }
      return;
    }

    if (focus === "approval") {
      const current = store.state.approvals[store.state.selectedApprovalIdx];
      if (!current) {
        keymap.setFocus("composer");
        return;
      }
      if (evt.name === "a") {
        void store.decideApproval(current.id, "approved", "Approved in LiuniumAgent TUI");
      } else if (evt.name === "d") {
        void store.decideApproval(current.id, "denied", "Denied in LiuniumAgent TUI");
      } else if (evt.name === "v") {
        store.toggleDiffView();
      } else if (evt.name === "tab") {
        const len = store.state.approvals.length;
        if (len > 1) {
          store.setSelectedApprovalIdx((store.state.selectedApprovalIdx + 1) % len);
        }
      }
      return;
    }

    if (focus === "diff" && evt.name === "v") {
      store.toggleDiffView();
      return;
    }
  });

  return (
    <box flexDirection="column" width="100%" height="100%" backgroundColor={theme.bg}>
      {/* Top Status Chrome */}
      <box
        flexDirection="row"
        justifyContent="space-between"
        width="100%"
        height={1}
        backgroundColor={theme.raised}
        paddingLeft={1}
        paddingRight={1}
      >
        <text fg={theme.accent}>
          <b>LiuniumAgent</b>
          <span style={{ fg: theme.textMuted }}>
            {` · ${store.state.mode} · ${store.state.workspace.split("/").filter(Boolean).pop() ?? store.state.workspace}`}
          </span>
        </text>
        <text fg={store.state.connection === "connected" ? theme.green : theme.yellow}>
          {`${store.state.connection === "connected" ? "●" : "◐"} ${store.state.connection}`}
          <span style={{ fg: theme.textDim }}>
            {`  |  [Ctrl+B] Files  [Ctrl+S] Experts  [Ctrl+\`] PTY  [Ctrl+P] Cmds`}
          </span>
        </text>
      </box>

      {/* Main Three-Pane Responsive Workbench */}
      <box flexDirection="row" flexGrow={1} width="100%">
        <Show when={fileTreeWidth() > 0}>
          <FileTree
            focused={keymap.focus() === "filetree"}
            width={fileTreeWidth()}
            onInsertMention={(p) => {
              setComposerValue((v) => `${v}${v && !v.endsWith(" ") ? " " : ""}@${p} `);
              keymap.setFocus("composer");
            }}
          />
        </Show>

        {/* Center Pane: Timeline / DiffDrawer + ApprovalDock + Composer + TerminalDock */}
        <box flexDirection="column" flexGrow={1} height="100%">
          <Show when={store.state.drawer.open} fallback={<Timeline focused={keymap.focus() === "timeline"} />}>
            <DiffDrawer focused={keymap.focus() === "diff"} width={centerWidth()} />
          </Show>

          <ApprovalDock focused={keymap.focus() === "approval"} width={centerWidth()} />

          <Composer
            focused={keymap.focus() === "composer"}
            value={composerValue()}
            onValueChange={setComposerValue}
            onSubmitPrompt={(text) => void store.sendPrompt(text)}
            onSlashCommand={executeSlashCommand}
          />

          <TerminalDock focused={keymap.focus() === "terminal"} />
        </box>

        <Show when={sidebarWidth() > 0}>
          <Sidebar focused={keymap.focus() === "sidebar"} width={sidebarWidth()} />
        </Show>
      </box>

      <Dialogs
        onExecuteCommand={executeSlashCommand}
        onClose={() => {
          store.setDialog(null);
          keymap.restoreFocus();
        }}
      />
    </box>
  );
}

export function LiuniumTuiApp(props: { controller: AppStoreController }) {
  return (
    <StoreProvider controller={props.controller}>
      <KeymapProvider>
        <WorkspaceShell />
      </KeymapProvider>
    </StoreProvider>
  );
}
