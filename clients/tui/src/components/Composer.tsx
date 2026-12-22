import fuzzysort from "fuzzysort";
import { For, Show, createEffect, createMemo, createSignal } from "solid-js";
import type { FileSearchMatch } from "@liunium/client";
import { useStore } from "../context/store";
import { findAutocompleteTrigger, realignPromptMentions } from "../prompt/mentions";
import { theme } from "../theme";

export interface SlashCommandDef {
  name: string;
  usage: string;
  description: string;
  argOptions?: string[];
}

export const SLASH_COMMANDS: SlashCommandDef[] = [
  { name: "/help", usage: "/help", description: "Show keybindings and commands" },
  { name: "/mode", usage: "/mode [experts-core|experts-full]", description: "Switch active expert roster", argOptions: ["experts-core", "experts-full"] },
  { name: "/wish", usage: "/wish <goal>", description: "Start TinaChat wish-planning & intent check" },
  { name: "/approvals", usage: "/approvals", description: "Focus pending approval cards" },
  { name: "/models", usage: "/models", description: "Inspect providers, routes & cooling health" },
  { name: "/provider-add", usage: "/provider-add", description: "Add OpenAI-compatible provider (masked key)" },
  { name: "/sessions", usage: "/sessions", description: "Browse and switch persisted sessions" },
  { name: "/diff", usage: "/diff [path]", description: "Open Split/Unified diff drawer" },
  { name: "/files", usage: "/files", description: "Toggle workspace file tree (Ctrl+B)" },
  { name: "/terminal", usage: "/terminal", description: "Toggle embedded real OS PTY terminal (Ctrl+`)" },
  { name: "/cancel", usage: "/cancel", description: "Cancel active run" },
  { name: "/quit", usage: "/quit", description: "Shutdown kernel, gateway & exit" },
];

export interface AutocompleteOption {
  display: string;
  value: string;
  description: string;
  kind: "file" | "expert" | "command" | "arg";
}

export interface ComposerProps {
  focused?: boolean;
  value: string;
  onValueChange: (next: string) => void;
  onSubmitPrompt: (text: string) => void;
  onSlashCommand: (cmd: string) => void;
}

/**
 * Multi-line Composer with @ file/expert mention autocomplete (fuzzysort + frecency),
 * / slash command & argument autocomplete, CJK-safe mention chip bar, and attached context chips.
 */
export function Composer(props: ComposerProps) {
  const store = useStore();
  const [fileResults, setFileResults] = createSignal<FileSearchMatch[]>([]);
  const [selectedIdx, setSelectedIdx] = createSignal(0);

  const trigger = createMemo(() => findAutocompleteTrigger(props.value));

  // Query Gateway fuzzy path index whenever @ trigger changes.
  createEffect(() => {
    const t = trigger();
    if (!t || t.mode !== "mention") {
      setFileResults([]);
      return;
    }
    const q = t.query.split("#")[0] ?? "";
    void store.client
      .searchFiles(q, 20)
      .then((res) => setFileResults(res.matches))
      .catch(() => setFileResults([]));
  });

  const options = createMemo<AutocompleteOption[]>(() => {
    const t = trigger();
    if (!t) return [];

    if (t.mode === "slash") {
      const spaceIdx = t.query.indexOf(" ");
      if (spaceIdx >= 0) {
        const cmdName = "/" + t.query.slice(0, spaceIdx).toLowerCase();
        const argQuery = t.query.slice(spaceIdx + 1).trim();
        const cmd = SLASH_COMMANDS.find((c) => c.name === cmdName);
        if (!cmd?.argOptions) return [];
        return cmd.argOptions
          .filter((a) => !argQuery || a.toLowerCase().includes(argQuery.toLowerCase()))
          .map((a) => ({
            display: `${cmd.name} ${a}`,
            value: `${cmd.name} ${a}`,
            description: `argument for ${cmd.name}`,
            kind: "arg" as const,
          }));
      }

      const q = "/" + t.query;
      const matched = q.length <= 1
        ? SLASH_COMMANDS
        : fuzzysort.go(q, SLASH_COMMANDS, { key: "name" }).map((r) => r.obj);
      return matched.map((c) => ({
        display: c.usage,
        value: c.name,
        description: c.description,
        kind: "command" as const,
      }));
    }

    // @ mentions: merge experts + workspace files ranked by frecency.
    const experts = [
      "wish-planner",
      "coordinator",
      "researcher",
      "architect",
      "designer",
      "coder",
      "refactorer",
      "integrator",
      "reviewer",
      "doc-writer",
      ...store.state.experts.map((e) => e.handle ?? e.agent_slug ?? ""),
    ]
      .filter(Boolean)
      .filter((v, i, arr) => arr.indexOf(v) === i);

    const q = t.query.toLowerCase();
    const expertOpts: AutocompleteOption[] = experts
      .filter((h) => !q || h.toLowerCase().includes(q))
      .slice(0, 5)
      .map((h) => ({
        display: `@${h}`,
        value: `@${h}`,
        description: "expert / subagent",
        kind: "expert" as const,
      }));

    const fileOpts: AutocompleteOption[] = fileResults()
      .map((f) => ({
        opt: {
          display: `@${f.path}${f.vcs_status ? ` [${f.vcs_status}]` : ""}`,
          value: `@${f.path}`,
          description: f.kind === "dir" ? "directory" : "workspace file",
          kind: "file" as const,
        },
        rank: f.score + store.frecency.score(f.path) * 25,
      }))
      .sort((a, b) => b.rank - a.rank)
      .slice(0, 8)
      .map((x) => x.opt);

    return [...expertOpts, ...fileOpts];
  });

  const activeChips = createMemo(() => {
    const matches = props.value.match(/(?:^|\s)@([^\s@]+)/g) ?? [];
    const tokens = matches.map((m) => ({
      text: m.trim(),
      kind: (m.includes("/") || m.includes(".") ? "file" : "expert") as "file" | "expert",
    }));
    return realignPromptMentions(props.value, tokens);
  });

  const applyOption = (opt: AutocompleteOption) => {
    const t = trigger();
    if (!t) return;
    if (opt.kind === "file") {
      store.frecency.record(opt.value.slice(1));
    }
    const prefix = props.value.slice(0, t.triggerIndex);
    props.onValueChange(`${prefix}${opt.value} `);
    setSelectedIdx(0);
  };

  const handleSubmit = () => {
    const raw = props.value.trim();
    if (!raw) return;
    if (raw.startsWith("/")) {
      props.onSlashCommand(raw);
      props.onValueChange("");
      return;
    }
    props.onSubmitPrompt(raw);
    props.onValueChange("");
  };

  return (
    <box flexDirection="column" width="100%">
      {/* Autocomplete Popup anchored above Composer */}
      <Show when={props.focused && options().length > 0}>
        <box
          flexDirection="column"
          width="100%"
          border={true}
          borderColor={theme.accent}
          backgroundColor={theme.raised}
          paddingLeft={1}
          paddingRight={1}
        >
          <text fg={theme.textDim}>
            {trigger()?.mode === "slash" ? "Slash Commands ([Tab] accept)" : "@ File & Expert Mentions (fuzzysort + frecency)"}
          </text>
          <For each={options().slice(0, 8)}>
            {(opt, idx) => {
              const active = () => idx() === Math.min(selectedIdx(), Math.max(0, options().length - 1));
              return (
                <box
                  flexDirection="row"
                  justifyContent="space-between"
                  backgroundColor={active() ? theme.accentBg : undefined}
                  onMouseUp={() => applyOption(opt)}
                >
                  <text fg={opt.kind === "expert" ? theme.magenta : opt.kind === "command" ? theme.cyan : theme.text}>
                    {`${active() ? "▸ " : "  "}${opt.display}`}
                  </text>
                  <text fg={theme.textDim}>{opt.description}</text>
                </box>
              );
            }}
          </For>
        </box>
      </Show>

      {/* Active @ Chip & Attachment Summary Strip */}
      <Show when={activeChips().length > 0 || store.state.composerAttachments.length > 0}>
        <box flexDirection="row" gap={1} paddingLeft={1} backgroundColor={theme.panelAlt}>
          <For each={activeChips()}>
            {(chip) => (
              <text fg={chip.kind === "expert" ? theme.magenta : theme.cyan}>
                {`[${chip.text}]`}
              </text>
            )}
          </For>
          <For each={store.state.composerAttachments}>
            {(_, idx) => (
              <text fg={theme.yellow} onMouseUp={() => store.removeAttachment(idx())}>
                {`[attachment #${idx() + 1} ×]`}
              </text>
            )}
          </For>
        </box>
      </Show>

      {/* Multi-line Input Box */}
      <box
        flexDirection="column"
        width="100%"
        border={true}
        borderColor={props.focused ? theme.borderFocused : theme.border}
        backgroundColor={theme.surface}
        paddingLeft={1}
        paddingRight={1}
      >
        <input
          value={props.value}
          focused={props.focused}
          placeholder={`[${store.state.mode}] Ask your expert team… (@ file/expert, / command)`}
          onInput={(val: string) => {
            props.onValueChange(val);
            setSelectedIdx(0);
          }}
          onSubmit={handleSubmit}
        />
        <box flexDirection="row" justifyContent="space-between">
          <text fg={theme.textDim}>{"Enter send · @ cite · / cmd · Ctrl+P palette"}</text>
          <text fg={theme.textDim}>
            {`seq:${store.state.lastEventSeq} · ${store.state.connection}`}
          </text>
        </box>
      </box>
    </box>
  );
}
