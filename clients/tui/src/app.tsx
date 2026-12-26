import { Show, createMemo, createSignal, onCleanup, onMount } from "solid-js";
import { useKeyboard, useRenderer, useTerminalDimensions } from "@opentui/solid";
import { summarizeModelHealth } from "@liunium/client";
import { Dialogs } from "./components/Dialogs";
import { DiffDrawer } from "./components/DiffDrawer";
import { FileTree } from "./components/FileTree";
import { Sidebar } from "./components/Sidebar";
import { StatusBar } from "./components/StatusBar";
import { TerminalDock } from "./components/TerminalDock";
import { Timeline } from "./components/Timeline";
import { KeymapProvider, useKeymap } from "./context/keymap";
import { RouteProvider, useRoute, type AppRoute } from "./context/route";
import { StoreProvider, useStore, type AppStoreController } from "./context/store";
import { ThemeProvider, useTheme, type ThemeId } from "./context/theme";
import { HomeRoute } from "./routes/home";
import { MultiTabComposer } from "./routes/session/composer";
import { FindView } from "./routes/session/find-view";
import { computeTopBarLayout, computeWorkspaceLayout, truncateEnd } from "./util/layout";

function WorkspaceShell(props: { initialRoute?: AppRoute }) {
  const store = useStore();
  const keymap = useKeymap();
  const route = useRoute();
  const dims = useTerminalDimensions();
  const renderer = useRenderer();
  const { tokens } = useTheme();
  const [composerValue, setComposerValue] = createSignal("");

  onMount(() => {
    void store.hydrate();
    onCleanup(() => store.dispose());
  });

  const layout = createMemo(() =>
    computeWorkspaceLayout({
      width: dims().width,
      height: dims().height,
      showFileTree: store.state.showFileTree,
      showSidebar: store.state.showSidebar,
      showDiff: store.state.drawer.open,
      showTerminal: store.state.showTerminal,
      activeDrawer: store.state.activeDrawer,
    }),
  );

  const healthBadge = createMemo(() => {
    const h = summarizeModelHealth(store.state.modelHealthSnapshot);
    return h.severity === "ok" ? undefined : `⚠ ${h.label}`;
  });

  const topBar = createMemo(() =>
    computeTopBarLayout({
      totalWidth: Math.max(40, dims().width - 2),
      appLabel: "LiuniumAgent",
      modeLabel: store.state.mode,
      connected: store.state.connection === "connected",
      sessionTitle: route.route() === "session" ? store.state.sessionTitle : undefined,
      coolingBadge: healthBadge(),
      rightHints: ["^P Cmds", "^M Model", "^B Files", "^S Side", "^` Term"],
    }),
  );

  const handleAction = (action: string) => {
    store.setDialog(null);
    keymap.setFocus("composer");
    switch (action) {
      case "new":
        store.newSession();
        route.openSession();
        break;
      case "home":
        route.goHome();
        break;
      case "find":
        route.openSession();
        store.setFindState({ open: !store.state.find.open });
        break;
      case "files":
        store.togglePane("filetree");
        if (store.state.showFileTree) keymap.setFocus("filetree");
        break;
      case "sidebar":
        store.togglePane("sidebar");
        break;
      case "terminal":
        store.togglePane("terminal");
        if (store.state.showTerminal) keymap.setFocus("terminal");
        break;
    }
  };

  const executeSlashCommand = (raw: string) => {
    const [cmd, ...rest] = raw.trim().split(/\s+/);
    const arg = rest.join(" ").trim();
    switch (cmd.toLowerCase()) {
      case "/help":
        store.setDialog("help");
        break;
      case "/model":
      case "/models":
        void store.refreshModels();
        store.setDialog("models");
        break;
      case "/variant":
        store.setDialog("variant");
        break;
      case "/agent":
      case "/mode":
        if (arg) void store.switchMode(arg);
        else store.setDialog("agent");
        break;
      case "/provider-add":
        store.setDialog("provider-add");
        break;
      case "/new":
        store.newSession();
        route.openSession();
        break;
      case "/sessions":
        void store.refreshSessions();
        store.setDialog("sessions");
        break;
      case "/rename":
        store.setDialog("session-rename");
        break;
      case "/delete":
        store.setDialog("session-delete");
        break;
      case "/fork":
        store.setDialog("session-fork");
        break;
      case "/timeline":
        store.setDialog("timeline-anchors");
        break;
      case "/find":
        route.openSession();
        store.setFindState({ open: true });
        break;
      case "/diff":
        if (arg) void store.openFilePreview(arg, true);
        else if (store.state.vcs.changes[0]) void store.openFilePreview(store.state.vcs.changes[0].path, true);
        store.setDialog("diff-changes");
        break;
      case "/files":
        store.togglePane("filetree");
        break;
      case "/sidebar":
        store.togglePane("sidebar");
        break;
      case "/terminal":
        store.togglePane("terminal");
        break;
      case "/mcp":
        void store.refreshSkillsAndMcp();
        store.setDialog("mcp");
        break;
      case "/skill":
      case "/skills":
        void store.refreshSkillsAndMcp();
        store.setDialog("skill");
        break;
      case "/status":
      case "/health":
        void store.refreshModelHealth();
        store.setDialog("status");
        break;
      case "/errors":
        store.setDialog("error-details");
        break;
      case "/theme":
        store.setDialog("theme");
        break;
      case "/home":
        route.goHome();
        break;
      case "/wish":
        if (arg) {
          route.openSession();
          void store.startWishFlow(arg);
        } else {
          store.setDialog("wish");
        }
        break;
      case "/clear":
        store.newSession();
        break;
      default:
        store.setStatusBanner(`Unknown command: ${cmd}. Try /help or Ctrl+P.`);
        break;
    }
  };

  useKeyboard((evt) => {
    if (evt.ctrl && evt.name === "c") {
      if (store.state.runStatus === "running") {
        void store.cancelActiveRun();
      } else {
        store.dispose();
        renderer.destroy();
      }
      return;
    }
    if (store.state.activeDialog) return;
    if (evt.ctrl && evt.name === "p") {
      evt.preventDefault?.();
      store.setDialog("palette");
    } else if (evt.ctrl && evt.name === "m") {
      evt.preventDefault?.();
      void store.refreshModels();
      store.setDialog("models");
    } else if (evt.ctrl && evt.name === "v") {
      evt.preventDefault?.();
      store.setDialog("variant");
    } else if (evt.ctrl && evt.name === "b") {
      evt.preventDefault?.();
      store.togglePane("filetree");
    } else if (evt.ctrl && evt.name === "s") {
      evt.preventDefault?.();
      store.togglePane("sidebar");
    } else if (evt.ctrl && evt.name === "f") {
      evt.preventDefault?.();
      route.openSession();
      store.setFindState({ open: !store.state.find.open });
    } else if (evt.ctrl && (evt.name === "`" || evt.sequence === "`")) {
      evt.preventDefault?.();
      store.togglePane("terminal");
    } else if (evt.name === "escape") {
      if (store.state.activeDrawer) {
        store.setActiveDrawer(null);
        store.closeDrawer();
      } else if (store.state.find.open) {
        store.setFindState({ open: false });
      }
    }
  });

  const handleSubmit = (text: string) => {
    route.openSession();
    void store.sendPrompt(text);
  };

  const composerHeight = createMemo(() => (store.state.composerTab === "prompt" ? 4 : 6));
  const timelineHeight = createMemo(() => Math.max(4, layout().centerHeight - composerHeight() - (store.state.find.open ? 2 : 0)));

  return (
    <box flexDirection="column" width={dims().width} height={dims().height} backgroundColor={tokens().bg} position="relative">
      {/* Collision-free Top Bar */}
      <box flexDirection="row" justifyContent="space-between" width="100%" height={1} backgroundColor={tokens().bgElement} paddingLeft={1} paddingRight={1}>
        <text fg={tokens().accent}>{topBar().left}</text>
        <text fg={healthBadge() ? tokens().error : store.state.connection === "connected" ? tokens().success : tokens().warning}>{topBar().right}</text>
      </box>

      {/* Main Workspace Area */}
      <box flexDirection="row" flexGrow={1} width="100%">
        <Show when={layout().fileTreeWidth > 0}>
          <FileTree
            width={layout().fileTreeWidth}
            height={dims().height - 2}
            focused={keymap.focus() === "filetree" && !store.state.activeDialog}
            onAttachPath={(p) => setComposerValue((v) => `${v}${v ? " " : ""}@${p} `)}
          />
        </Show>

        <box flexDirection="column" flexGrow={1} width={layout().centerWidth}>
          <Show
            when={route.route() === "session"}
            fallback={
              <HomeRoute
                width={layout().centerWidth}
                height={layout().centerHeight}
                active={!store.state.activeDialog && !layout().overlay}
                onStartPrompt={() => keymap.setFocus("composer")}
                onOpenSession={(id) => {
                  void store.selectSession(id);
                  route.openSession(id);
                }}
              />
            }
          >
            <FindView width={layout().centerWidth} active={store.state.find.open && !store.state.activeDialog} />
            <Timeline width={layout().centerWidth} height={timelineHeight()} active={!store.state.activeDialog && !layout().overlay && !store.state.find.open} />
          </Show>

          <Show when={store.state.statusBanner}>
            <text fg={tokens().info}>{truncateEnd(` ℹ ${store.state.statusBanner}`, Math.max(20, layout().centerWidth - 2))}</text>
          </Show>

          <MultiTabComposer
            width={layout().centerWidth}
            value={composerValue()}
            onChange={setComposerValue}
            active={!store.state.activeDialog && !layout().overlay && !store.state.find.open}
            onSubmit={handleSubmit}
            onSlashCommand={executeSlashCommand}
          />

          <Show when={layout().diffHeight > 0}>
            <DiffDrawer width={layout().centerWidth} height={layout().diffHeight} focused={keymap.focus() === "diff"} />
          </Show>
          <Show when={layout().terminalHeight > 0}>
            <TerminalDock width={layout().centerWidth} height={layout().terminalHeight} focused={keymap.focus() === "terminal"} />
          </Show>
        </box>

        <Show when={layout().sidebarWidth > 0}>
          <Sidebar width={layout().sidebarWidth} height={dims().height - 2} focused={keymap.focus() === "sidebar"} />
        </Show>
      </box>

      {/* Bottom OpenCode Status Bar */}
      <StatusBar width={dims().width} />

      {/* Narrow-Screen Floating Overlay Drawers (80x24 never collapses to width=0!) */}
      <Show when={store.state.activeDialog ? null : layout().overlay} keyed>
        {(rect) => (
          <box position="absolute" left={rect.left} top={rect.top} width={rect.width} height={rect.height}>
            <Show when={rect.kind === "files"}>
              <FileTree
                width={rect.width}
                height={rect.height}
                focused
                onAttachPath={(p) => {
                  setComposerValue((v) => `${v}${v ? " " : ""}@${p} `);
                  store.setActiveDrawer(null);
                }}
                onClose={() => store.setActiveDrawer(null)}
              />
            </Show>
            <Show when={rect.kind === "sidebar"}>
              <Sidebar width={rect.width} height={rect.height} focused />
            </Show>
            <Show when={rect.kind === "diff"}>
              <DiffDrawer width={rect.width} height={rect.height} focused />
            </Show>
            <Show when={rect.kind === "terminal"}>
              <TerminalDock width={rect.width} height={rect.height} focused />
            </Show>
          </box>
        )}
      </Show>

      {/* Centered Modal Dialog Layer */}
      <Show when={store.state.activeDialog}>
        <box position="absolute" left={2} top={1} width={Math.max(40, dims().width - 4)} height={Math.max(12, dims().height - 2)} justifyContent="center" alignItems="center">
          <Dialogs
            width={dims().width}
            height={dims().height}
            onAction={handleAction}
            onSessionOpened={() => route.openSession()}
            onClose={() => {
              store.setDialog(null);
              keymap.setFocus("composer");
            }}
          />
        </box>
      </Show>
    </box>
  );
}

export interface LiuniumTuiAppProps {
  controller: AppStoreController;
  initialRoute?: AppRoute;
  initialTheme?: ThemeId;
}

export function LiuniumTuiApp(props: LiuniumTuiAppProps) {
  return (
    <ThemeProvider initialTheme={props.initialTheme}>
      <RouteProvider initialRoute={props.initialRoute ?? (props.controller.state.timeline.length > 0 || props.controller.state.approvals.length > 0 ? "session" : "home")}>
        <KeymapProvider>
          <StoreProvider controller={props.controller}>
            <WorkspaceShell initialRoute={props.initialRoute} />
          </StoreProvider>
        </KeymapProvider>
      </RouteProvider>
    </ThemeProvider>
  );
}
