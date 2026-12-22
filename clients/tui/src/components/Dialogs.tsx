import { For, Show, createSignal } from "solid-js";
import { useStore } from "../context/store";
import { theme } from "../theme";
import { SLASH_COMMANDS } from "./Composer";

/**
 * Global modal dialogs modeled after OpenCode's command-palette, dialog-model, dialog-session-list, and dialog-help.
 */
export function Dialogs(props: { onExecuteCommand: (cmd: string) => void; onClose: () => void }) {
  const store = useStore();
  const dialog = () => store.state.activeDialog;

  const [paletteQuery, setPaletteQuery] = createSignal("");
  const [provName, setProvName] = createSignal("");
  const [provUrl, setProvUrl] = createSignal("https://api.openai.com/v1");
  const [provModel, setProvModel] = createSignal("");
  const [provKey, setProvKey] = createSignal("");
  const [provError, setProvError] = createSignal<string | null>(null);
  const [wishGoal, setWishGoal] = createSignal("");

  return (
    <Show when={dialog()}>
      <box
        position="absolute"
        top={2}
        left={6}
        width="80%"
        border={true}
        borderColor={theme.borderFocused}
        backgroundColor={theme.raised}
        padding={1}
        flexDirection="column"
        gap={1}
      >
        <Show when={dialog() === "palette"}>
          <text fg={theme.accent}><b>Command Palette (Ctrl+P)</b></text>
          <input
            value={paletteQuery()}
            focused={true}
            placeholder="Search commands…"
            onInput={(v: string) => setPaletteQuery(v)}
            onSubmit={() => {
              const q = paletteQuery().trim().toLowerCase();
              const hit = SLASH_COMMANDS.find(
                (c) => c.name.toLowerCase().includes(q) || c.description.toLowerCase().includes(q),
              );
              setPaletteQuery("");
              props.onClose();
              if (hit) props.onExecuteCommand(hit.name);
            }}
          />
          <For each={SLASH_COMMANDS.filter((c) => !paletteQuery() || c.name.includes(paletteQuery()) || c.description.toLowerCase().includes(paletteQuery().toLowerCase()))}>
            {(cmd) => (
              <box
                flexDirection="row"
                justifyContent="space-between"
                onMouseUp={() => {
                  props.onClose();
                  props.onExecuteCommand(cmd.name);
                }}
              >
                <text fg={theme.cyan}>{cmd.usage}</text>
                <text fg={theme.textMuted}>{cmd.description}</text>
              </box>
            )}
          </For>
        </Show>

        <Show when={dialog() === "models"}>
          <text fg={theme.yellow}><b>Providers, Routes &amp; Health</b></text>
          <Show when={store.state.providers.length === 0}>
            <text fg={theme.textMuted}>No providers configured. Run /provider-add.</text>
          </Show>
          <For each={store.state.providers}>
            {(p) => (
              <text fg={theme.text}>
                {`• ${p.display_name ?? p.id}  model=${p.model ?? "?"}  url=${p.base_url ?? ""}`}
              </text>
            )}
          </For>
          <text fg={theme.textMuted}>
            {`Routes configured: ${store.state.routes.length} · Health tracked: ${store.state.modelHealth.length}`}
          </text>
        </Show>

        <Show when={dialog() === "provider-add"}>
          <text fg={theme.green}><b>Add Provider (API key sent only to kernel, never saved to agent.json)</b></text>
          <text fg={theme.textMuted}>Display Name:</text>
          <input value={provName()} focused={true} placeholder="e.g. OpenAI Prod" onInput={(v: string) => setProvName(v)} />
          <text fg={theme.textMuted}>Base URL:</text>
          <input value={provUrl()} placeholder="https://api.openai.com/v1" onInput={(v: string) => setProvUrl(v)} />
          <text fg={theme.textMuted}>Model:</text>
          <input value={provModel()} placeholder="gpt-4.1" onInput={(v: string) => setProvModel(v)} />
          <text fg={theme.textMuted}>API Key (masked):</text>
          <input
            value={provKey()}
            placeholder="sk-..."
            onInput={(v: string) => setProvKey(v)}
            onSubmit={() => {
              if (!provName() || !provUrl() || !provModel() || !provKey()) {
                setProvError("All fields are required.");
                return;
              }
              setProvError(null);
              void store
                .addProvider({
                  display_name: provName(),
                  base_url: provUrl(),
                  model: provModel(),
                  api_key: provKey(),
                  bindAll: true,
                })
                .then(() => {
                  setProvKey("");
                  props.onClose();
                })
                .catch((e) => setProvError(String(e)));
            }}
          />
          <Show when={provError()}>
            <text fg={theme.red}>{provError()!}</text>
          </Show>
        </Show>

        <Show when={dialog() === "sessions"}>
          <text fg={theme.accent}><b>Sessions</b></text>
          <For each={store.state.sessions.slice(0, 15)}>
            {(sess) => (
              <text
                fg={sess.id === store.state.sessionId ? theme.green : theme.text}
                onMouseUp={() => {
                  void store.selectSession(sess.id);
                  props.onClose();
                }}
              >
                {`${sess.id === store.state.sessionId ? "● " : "○ "}${sess.id.slice(0, 8)}  ${sess.title ?? "(untitled)"}`}
              </text>
            )}
          </For>
        </Show>

        <Show when={dialog() === "mode"}>
          <text fg={theme.accent}><b>Select Expert Roster Mode</b></text>
          <For each={store.state.availableModes.length > 0 ? store.state.availableModes : [{ slug: "experts-core", display_name: "5 roles" }, { slug: "experts-full", display_name: "10 roles" }]}>
            {(m) => (
              <text
                fg={store.state.mode === m.slug ? theme.green : theme.text}
                onMouseUp={() => {
                  void store.switchMode(m.slug);
                  props.onClose();
                }}
              >
                {`${store.state.mode === m.slug ? "● " : "○ "}${m.slug}  (${m.display_name ?? ""})`}
              </text>
            )}
          </For>
        </Show>

        <Show when={dialog() === "wish"}>
          <text fg={theme.cyan}><b>TinaChat Wish Planning</b></text>
          <input
            value={wishGoal()}
            focused={true}
            placeholder="Describe your goal to clarify with wish-planner…"
            onInput={(v: string) => setWishGoal(v)}
            onSubmit={() => {
              const g = wishGoal().trim();
              setWishGoal("");
              props.onClose();
              if (g) void store.startWishFlow(g);
            }}
          />
        </Show>

        <Show when={dialog() === "help"}>
          <text fg={theme.accent}><b>Keybindings</b></text>
          <text fg={theme.textMuted}>{"Ctrl+P       Command Palette"}</text>
          <text fg={theme.textMuted}>{"Ctrl+B       Toggle File Tree ([Files]/[Changes])"}</text>
          <text fg={theme.textMuted}>{"Ctrl+S       Toggle Experts/Subagents Sidebar"}</text>
          <text fg={theme.textMuted}>{"Ctrl+`       Toggle / Focus Real Embedded PTY Terminal"}</text>
          <text fg={theme.textMuted}>{"Ctrl+T       Attach recent PTY output to Composer"}</text>
          <text fg={theme.textMuted}>{"Ctrl+A       Focus Pending Approval Card"}</text>
          <text fg={theme.textMuted}>{"v            Toggle Split / Unified Diff"}</text>
          <text fg={theme.textMuted}>{"Esc          Close dialog / drawer / clear expert filter"}</text>
        </Show>

        <text fg={theme.textDim}>{"[Esc] close"}</text>
      </box>
    </Show>
  );
}
