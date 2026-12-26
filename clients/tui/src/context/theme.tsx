import { createContext, createSignal, useContext, type ParentProps } from "solid-js";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";

export type ThemeId =
  | "tokyo-night"
  | "catppuccin-mocha"
  | "github-dark"
  | "dracula"
  | "gruvbox-dark"
  | "solarized-light";

export interface ThemeTokens {
  id: ThemeId;
  name: string;
  bg: string;
  bgPanel: string;
  bgElement: string;
  bgSelected: string;
  fg: string;
  fgMuted: string;
  border: string;
  borderActive: string;
  accent: string;
  success: string;
  warning: string;
  error: string;
  info: string;
  thinking: string;
  diffAdd: string;
  diffAddBg: string;
  diffDel: string;
  diffDelBg: string;
}

export const THEMES: Record<ThemeId, ThemeTokens> = {
  "tokyo-night": {
    id: "tokyo-night",
    name: "Tokyo Night",
    bg: "#1a1b26",
    bgPanel: "#1f2335",
    bgElement: "#24283b",
    bgSelected: "#2e3c64",
    fg: "#c0caf5",
    fgMuted: "#6c76a0",
    border: "#3b4261",
    borderActive: "#7aa2f7",
    accent: "#7aa2f7",
    success: "#9ece6a",
    warning: "#e0af68",
    error: "#f7768e",
    info: "#7dcfff",
    thinking: "#bb9af7",
    diffAdd: "#9ece6a",
    diffAddBg: "#20303b",
    diffDel: "#f7768e",
    diffDelBg: "#37222c",
  },
  "catppuccin-mocha": {
    id: "catppuccin-mocha",
    name: "Catppuccin Mocha",
    bg: "#1e1e2e",
    bgPanel: "#181825",
    bgElement: "#313244",
    bgSelected: "#45475a",
    fg: "#cdd6f4",
    fgMuted: "#7f849c",
    border: "#45475a",
    borderActive: "#89b4fa",
    accent: "#89b4fa",
    success: "#a6e3a1",
    warning: "#f9e2af",
    error: "#f38ba8",
    info: "#89dceb",
    thinking: "#cba6f7",
    diffAdd: "#a6e3a1",
    diffAddBg: "#213329",
    diffDel: "#f38ba8",
    diffDelBg: "#38222a",
  },
  "github-dark": {
    id: "github-dark",
    name: "GitHub Dark",
    bg: "#0d1117",
    bgPanel: "#161b22",
    bgElement: "#21262d",
    bgSelected: "#1f6feb",
    fg: "#e6edf3",
    fgMuted: "#8b949e",
    border: "#30363d",
    borderActive: "#58a6ff",
    accent: "#58a6ff",
    success: "#3fb950",
    warning: "#d29922",
    error: "#f85149",
    info: "#79c0ff",
    thinking: "#bc8cff",
    diffAdd: "#3fb950",
    diffAddBg: "#12261e",
    diffDel: "#f85149",
    diffDelBg: "#2d1619",
  },
  dracula: {
    id: "dracula",
    name: "Dracula",
    bg: "#282a36",
    bgPanel: "#21222c",
    bgElement: "#343746",
    bgSelected: "#44475a",
    fg: "#f8f8f2",
    fgMuted: "#8b93b8",
    border: "#44475a",
    borderActive: "#bd93f9",
    accent: "#bd93f9",
    success: "#50fa7b",
    warning: "#f1fa8c",
    error: "#ff5555",
    info: "#8be9fd",
    thinking: "#ff79c6",
    diffAdd: "#50fa7b",
    diffAddBg: "#1e3628",
    diffDel: "#ff5555",
    diffDelBg: "#3d2226",
  },
  "gruvbox-dark": {
    id: "gruvbox-dark",
    name: "Gruvbox Dark",
    bg: "#282828",
    bgPanel: "#1d2021",
    bgElement: "#3c3836",
    bgSelected: "#504945",
    fg: "#ebdbb2",
    fgMuted: "#a89984",
    border: "#504945",
    borderActive: "#fabd2f",
    accent: "#fabd2f",
    success: "#b8bb26",
    warning: "#fe8019",
    error: "#fb4934",
    info: "#83a598",
    thinking: "#d3869b",
    diffAdd: "#b8bb26",
    diffAddBg: "#2e321e",
    diffDel: "#fb4934",
    diffDelBg: "#3a211f",
  },
  "solarized-light": {
    id: "solarized-light",
    name: "Solarized Light",
    bg: "#fdf6e3",
    bgPanel: "#eee8d5",
    bgElement: "#e4dec8",
    bgSelected: "#d3cbb8",
    fg: "#073642",
    fgMuted: "#657b83",
    border: "#93a1a1",
    borderActive: "#268bd2",
    accent: "#268bd2",
    success: "#859900",
    warning: "#b58900",
    error: "#dc322f",
    info: "#2aa198",
    thinking: "#6c71c4",
    diffAdd: "#5a6e00",
    diffAddBg: "#e9eed2",
    diffDel: "#b91c1c",
    diffDelBg: "#f5dfdd",
  },
};

export const THEME_LIST: ThemeTokens[] = Object.values(THEMES);

function prefsPath(): string {
  const dir = process.env.LIUNIUM_DATA_ROOT ?? join(homedir(), ".config", "liunium-agent");
  return join(dir, "tui-prefs.json");
}

function loadSavedThemeId(): ThemeId {
  try {
    const raw = JSON.parse(readFileSync(prefsPath(), "utf8")) as { theme?: string };
    if (raw.theme && raw.theme in THEMES) return raw.theme as ThemeId;
  } catch {
    // Missing or unreadable prefs file falls back cleanly to default theme.
  }
  return "tokyo-night";
}

function persistThemeId(id: ThemeId): void {
  try {
    const file = prefsPath();
    mkdirSync(join(file, ".."), { recursive: true });
    let existing: Record<string, unknown> = {};
    try {
      existing = JSON.parse(readFileSync(file, "utf8")) as Record<string, unknown>;
    } catch {
      existing = {};
    }
    writeFileSync(file, JSON.stringify({ ...existing, theme: id }, null, 2) + "\n", { mode: 0o600 });
  } catch {
    // Ignore persistence errors inside read-only sandboxes or headless tests.
  }
}

export interface ThemeContextValue {
  themeId: () => ThemeId;
  tokens: () => ThemeTokens;
  themes: ThemeTokens[];
  setTheme: (id: ThemeId, persist?: boolean) => void;
}

const ThemeContext = createContext<ThemeContextValue>();

export function ThemeProvider(props: ParentProps<{ initialTheme?: ThemeId }>) {
  const [themeId, setThemeId] = createSignal<ThemeId>(props.initialTheme ?? loadSavedThemeId());
  const setTheme = (id: ThemeId, persist = true) => {
    if (!(id in THEMES)) return;
    setThemeId(id);
    if (persist) persistThemeId(id);
  };
  return (
    <ThemeContext.Provider value={{ themeId, tokens: () => THEMES[themeId()], themes: THEME_LIST, setTheme }}>
      {props.children}
    </ThemeContext.Provider>
  );
}

export function useTheme(): ThemeContextValue {
  const ctx = useContext(ThemeContext);
  if (!ctx) {
    return {
      themeId: () => "tokyo-night",
      tokens: () => THEMES["tokyo-night"],
      themes: THEME_LIST,
      setTheme: () => {},
    };
  }
  return ctx;
}
