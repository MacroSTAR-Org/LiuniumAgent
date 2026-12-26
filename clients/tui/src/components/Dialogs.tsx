import { Match, Switch, createMemo } from "solid-js";
import { useStore } from "../context/store";
import { CommandPalette } from "./dialogs/CommandPalette";
import { DialogModel } from "./dialogs/DialogModel";
import { DialogProviderEditor } from "./dialogs/DialogProviderEditor";
import { DialogWorkspaceFileChanges } from "./dialogs/DialogWorkspaceFileChanges";
import {
  DialogAgent,
  DialogErrorDetails,
  DialogMcp,
  DialogMessage,
  DialogRouteChain,
  DialogSessionList,
  DialogSkill,
  DialogStatus,
  DialogTextInput,
  DialogThemeList,
  DialogTimeline,
  DialogVariant,
} from "./dialogs/BasicDialogs";

export interface DialogsProps {
  width: number;
  height: number;
  onAction: (action: string) => void;
  onSessionOpened: () => void;
  onClose: () => void;
}

export function Dialogs(props: DialogsProps) {
  const store = useStore();
  const modalW = createMemo(() => Math.max(40, Math.min(props.width - 4, 86)));
  const modalH = createMemo(() => Math.max(12, Math.min(props.height - 4, 20)));

  return (
    <Switch>
      <Match when={store.state.activeDialog === "palette"}>
        <CommandPalette width={modalW()} height={modalH()} onAction={props.onAction} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "models"}>
        <DialogModel width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "provider-add"}>
        <DialogProviderEditor width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "route-chain"}>
        <DialogRouteChain width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "variant"}>
        <DialogVariant width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "agent" || store.state.activeDialog === "mode"}>
        <DialogAgent width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "sessions"}>
        <DialogSessionList width={modalW()} height={modalH()} onClose={props.onClose} onOpened={props.onSessionOpened} />
      </Match>
      <Match when={store.state.activeDialog === "session-rename"}>
        <DialogTextInput
          title="Rename Current Session"
          initial={store.state.sessionTitle}
          placeholder="New session title"
          width={modalW()}
          height={modalH()}
          onClose={props.onClose}
          onSubmit={(title) => {
            if (store.state.sessionId && title) void store.renameSession(store.state.sessionId, title);
          }}
        />
      </Match>
      <Match when={store.state.activeDialog === "session-delete"}>
        <DialogTextInput
          title="Confirm Trash Session (type YES)"
          initial=""
          placeholder="YES"
          width={modalW()}
          height={modalH()}
          onClose={props.onClose}
          onSubmit={(val) => {
            if (val.toUpperCase() === "YES" && store.state.sessionId) void store.trashSession(store.state.sessionId);
          }}
        />
      </Match>
      <Match when={store.state.activeDialog === "session-fork"}>
        <DialogTextInput
          title="Fork Session (optional note)"
          initial=""
          placeholder="Press Enter to fork"
          width={modalW()}
          height={modalH()}
          onClose={props.onClose}
          onSubmit={() => void store.forkSession()}
        />
      </Match>
      <Match when={store.state.activeDialog === "timeline-anchors"}>
        <DialogTimeline width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "message-actions"}>
        <DialogMessage width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "diff-changes"}>
        <DialogWorkspaceFileChanges width={Math.max(40, props.width - 4)} height={Math.max(12, props.height - 4)} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "mcp"}>
        <DialogMcp width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "skill"}>
        <DialogSkill width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "status"}>
        <DialogStatus width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "error-details"}>
        <DialogErrorDetails width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "theme"}>
        <DialogThemeList width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
      <Match when={store.state.activeDialog === "wish"}>
        <DialogTextInput
          title="Wish Planner (/wish — TinaChat)"
          initial=""
          placeholder="Describe your high-level goal…"
          width={modalW()}
          height={modalH()}
          onClose={props.onClose}
          onSubmit={(goal) => {
            if (goal) void store.startWishFlow(goal);
          }}
        />
      </Match>
      <Match when={store.state.activeDialog === "help"}>
        <DialogStatus width={modalW()} height={modalH()} onClose={props.onClose} />
      </Match>
    </Switch>
  );
}
