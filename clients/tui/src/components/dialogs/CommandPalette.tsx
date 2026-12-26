import { useStore, type DialogKind } from "../../context/store";
import { DialogSelect, type DialogSelectOption } from "../../ui/DialogSelect";

export interface CommandPaletteProps {
  width: number;
  height: number;
  onAction: (id: string) => void;
  onClose: () => void;
}

const COMMANDS: DialogSelectOption<string>[] = [
  { id: "model", label: "Switch Model / Health / Probe", description: "Open DialogModel", group: "Models", shortcut: "^M", value: "models" },
  { id: "provider", label: "Add / Edit Provider", description: "HTTP & Harness protocols", group: "Models", value: "provider-add" },
  { id: "routes", label: "Edit Route Chains", description: "Primary & backup chains", group: "Models", value: "route-chain" },
  { id: "variant", label: "Switch Reasoning Variant", description: "none / low / medium / high / xhigh", group: "Models", shortcut: "^V", value: "variant" },
  { id: "agent", label: "Switch Mode / Agent", description: "solo / team / plan / review", group: "Session", value: "agent" },
  { id: "new", label: "New Coding Session", description: "Start fresh in solo/coder", group: "Session", value: "action:new" },
  { id: "sessions", label: "Session List", description: "Open/rename/delete/fork", group: "Session", value: "sessions" },
  { id: "rename", label: "Rename Current Session", description: "PATCH /api/v1/sessions/:id", group: "Session", value: "session-rename" },
  { id: "fork", label: "Fork Current Session", description: "Branch conversation", group: "Session", value: "session-fork" },
  { id: "delete", label: "Trash Current Session", description: "POST /api/v1/sessions/:id/trash", group: "Session", value: "session-delete" },
  { id: "anchors", label: "Timeline Anchors", description: "Jump to #1..#N", group: "Navigate", value: "timeline-anchors" },
  { id: "find", label: "Find in Session", description: "Search messages & tools", group: "Navigate", shortcut: "^F", value: "action:find" },
  { id: "diff", label: "Workspace File Changes", description: "Split / Unified Diff viewer", group: "Workspace", value: "diff-changes" },
  { id: "files", label: "Toggle FileTree Drawer", description: "Open overlay on 80x24", group: "Workspace", shortcut: "^B", value: "action:files" },
  { id: "sidebar", label: "Toggle Sidebar Drawer", description: "Context & live model health", group: "Workspace", shortcut: "^S", value: "action:sidebar" },
  { id: "terminal", label: "Toggle Terminal Drawer", description: "Interactive OS PTY shell", group: "Workspace", shortcut: "^`", value: "action:terminal" },
  { id: "mcp", label: "MCP Servers", description: "Inspect / toggle / test", group: "Tools", value: "mcp" },
  { id: "skill", label: "Skills Catalog", description: "Layered scope & shadow_by", group: "Tools", value: "skill" },
  { id: "status", label: "System Status & Gemini Gap", description: "Kernel, tools, health", group: "System", value: "status" },
  { id: "errors", label: "Error & Failover Details", description: "Inspect last failure", group: "System", value: "error-details" },
  { id: "theme", label: "Switch Color Theme", description: "6 themes with live preview", group: "System", value: "theme" },
  { id: "wish", label: "Wish Planner (/wish)", description: "Explicit TinaChat flow", group: "Advanced", value: "wish" },
  { id: "home", label: "Go to Home Route", description: "Logo & recent sessions", group: "Navigate", value: "action:home" },
  { id: "help", label: "Keyboard Help", description: "All shortcuts", group: "System", value: "help" },
];

export function CommandPalette(props: CommandPaletteProps) {
  const store = useStore();
  return (
    <DialogSelect
      title="Command Palette"
      placeholder="Search commands…"
      footerHint="↑/↓ navigate · Enter run · Esc close"
      options={COMMANDS}
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        if (opt.value.startsWith("action:")) {
          props.onAction(opt.value.slice(7));
        } else {
          store.setDialog(opt.value as DialogKind);
        }
      }}
    />
  );
}
