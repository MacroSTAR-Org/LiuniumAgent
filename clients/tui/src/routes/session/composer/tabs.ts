export type ComposerTabId = "prompt" | "subagents" | "jobs" | "shell";

export interface ComposerTabDef {
  id: ComposerTabId;
  label: string;
  hotkey: string;
  count?: number;
}

export function buildComposerTabs(counts: { subagents: number; jobs: number; shells: number }): ComposerTabDef[] {
  return [
    { id: "prompt", label: "Prompt", hotkey: "Alt+1" },
    { id: "subagents", label: "Subagents", hotkey: "Alt+2", count: counts.subagents },
    { id: "jobs", label: "Jobs", hotkey: "Alt+3", count: counts.jobs },
    { id: "shell", label: "Shell", hotkey: "Alt+4", count: counts.shells },
  ];
}
