export function displayWidth(text: string): number {
  if (!text) return 0;
  if (typeof Bun !== "undefined" && typeof Bun.stringWidth === "function") {
    return Bun.stringWidth(text);
  }
  return [...text].length;
}

export function truncateEnd(text: string, maxWidth: number): string {
  if (maxWidth <= 0) return "";
  if (displayWidth(text) <= maxWidth) return text;
  if (maxWidth === 1) return "…";
  let out = "";
  let w = 0;
  for (const ch of text) {
    const cw = displayWidth(ch);
    if (w + cw > maxWidth - 1) break;
    out += ch;
    w += cw;
  }
  return `${out}…`;
}

export function padEndDisplay(text: string, targetWidth: number): string {
  const w = displayWidth(text);
  if (w >= targetWidth) return text;
  return text + " ".repeat(targetWidth - w);
}

export interface TopBarLayoutInput {
  totalWidth: number;
  appLabel: string;
  modeLabel: string;
  connected: boolean;
  sessionTitle?: string;
  rightHints: string[];
  coolingBadge?: string;
}

export interface TopBarLayoutResult {
  left: string;
  right: string;
  gap: number;
  line: string;
}

/**
 * Guarantees a minimum 2-space gap between left and right top-bar clusters and
 * spaces around the connection dot `●`, making `experts-full● connected` structurally impossible
 * at every width (80, 96, 120, 140+).
 */
export function computeTopBarLayout(input: TopBarLayoutInput): TopBarLayoutResult {
  const totalWidth = Math.max(40, input.totalWidth);
  const statusDot = input.connected ? "● connected" : "○ offline";
  const rightParts = [...(input.coolingBadge ? [input.coolingBadge] : []), statusDot];

  // Progressively add optional shortcut hints only while at least 2 spaces remain between clusters.
  const baseLeftParts = [input.appLabel, input.modeLabel].filter(Boolean);
  let left = baseLeftParts.join("  ");
  if (input.sessionTitle) {
    const maxTitle = Math.max(8, Math.floor(totalWidth * 0.28));
    const candidate = `${left}  · ${truncateEnd(input.sessionTitle, maxTitle)}`;
    if (displayWidth(candidate) + 2 + displayWidth(rightParts.join("  ")) <= totalWidth) {
      left = candidate;
    }
  }

  let right = rightParts.join("  ");
  for (const hint of input.rightHints) {
    const nextRight = `${hint}  ${right}`;
    if (displayWidth(left) + 2 + displayWidth(nextRight) <= totalWidth) {
      right = nextRight;
    }
  }

  // If even minimal left + right exceed totalWidth, truncate left cluster safely while keeping status readable.
  const maxLeft = Math.max(10, totalWidth - displayWidth(right) - 2);
  if (displayWidth(left) > maxLeft) {
    left = truncateEnd(left, maxLeft);
  }
  const gap = Math.max(2, totalWidth - displayWidth(left) - displayWidth(right));
  const line = `${left}${" ".repeat(gap)}${right}`;
  return { left, right, gap, line: displayWidth(line) > totalWidth ? truncateEnd(line, totalWidth) : line };
}

export type DrawerKind = "files" | "sidebar" | "diff" | "terminal" | null;

export interface WorkspaceLayoutInput {
  width: number;
  height: number;
  showFileTree: boolean;
  showSidebar: boolean;
  showDiff: boolean;
  showTerminal: boolean;
  activeDrawer: DrawerKind;
}

export interface OverlayRect {
  kind: Exclude<DrawerKind, null>;
  left: number;
  top: number;
  width: number;
  height: number;
}

export interface WorkspaceLayoutResult {
  tier: "narrow" | "medium" | "wide";
  fileTreeWidth: number;
  sidebarWidth: number;
  diffHeight: number;
  terminalHeight: number;
  centerWidth: number;
  centerHeight: number;
  overlay: OverlayRect | null;
}

/**
 * Responsive workspace layout solver.
 * - Wide (`>= 108` cols): docked FileTree + Sidebar + Center + optional Diff/Terminal dock.
 * - Medium (`96..107` cols): single docked side panel + Center.
 * - Narrow (`< 96` cols, including macOS 80×24): FileTree / Sidebar / Diff / Terminal NEVER silently
 *   collapse to width=0; they open as centered floating overlay drawers with non-zero width & height!
 */
export function computeWorkspaceLayout(input: WorkspaceLayoutInput): WorkspaceLayoutResult {
  const width = Math.max(40, input.width);
  const height = Math.max(12, input.height);
  const chromeRows = 2; // top bar + bottom status bar
  const usableHeight = Math.max(8, height - chromeRows);

  if (width >= 108) {
    const fileTreeWidth = input.showFileTree ? 26 : 0;
    const sidebarWidth = input.showSidebar ? 30 : 0;
    const centerWidth = Math.max(42, width - fileTreeWidth - sidebarWidth - (fileTreeWidth > 0 ? 1 : 0) - (sidebarWidth > 0 ? 1 : 0));
    const terminalHeight = input.showTerminal ? Math.min(10, Math.max(6, Math.floor(usableHeight * 0.28))) : 0;
    const diffHeight = input.showDiff ? Math.min(12, Math.max(7, Math.floor(usableHeight * 0.34))) : 0;
    const centerHeight = Math.max(6, usableHeight - terminalHeight - diffHeight);
    return { tier: "wide", fileTreeWidth, sidebarWidth, diffHeight, terminalHeight, centerWidth, centerHeight, overlay: null };
  }

  if (width >= 96) {
    const fileTreeWidth = input.showFileTree ? 24 : 0;
    const sidebarWidth = !input.showFileTree && input.showSidebar ? 26 : 0;
    const centerWidth = Math.max(40, width - fileTreeWidth - sidebarWidth - 1);
    const terminalHeight = input.showTerminal ? Math.min(8, Math.max(5, Math.floor(usableHeight * 0.28))) : 0;
    const diffHeight = 0;
    const overlayKind = input.activeDrawer === "diff"
      ? "diff"
      : input.showFileTree && input.showSidebar && input.activeDrawer === "sidebar"
        ? "sidebar"
        : null;
    const overlay = overlayKind ? makeOverlay(overlayKind, width, height) : null;
    return { tier: "medium", fileTreeWidth, sidebarWidth, diffHeight, terminalHeight, centerWidth, centerHeight: Math.max(6, usableHeight - terminalHeight), overlay };
  }

  // Narrow mode (< 96 cols, e.g. 80×24): drawers never collapse silently when toggled;
  // they open cleanly as centered floating overlays only when explicitly active.
  const requestedOverlay: DrawerKind = input.activeDrawer;

  return {
    tier: "narrow",
    fileTreeWidth: 0,
    sidebarWidth: 0,
    diffHeight: 0,
    terminalHeight: 0,
    centerWidth: width,
    centerHeight: usableHeight,
    overlay: requestedOverlay ? makeOverlay(requestedOverlay, width, height) : null,
  };
}

function makeOverlay(kind: Exclude<DrawerKind, null>, width: number, height: number): OverlayRect {
  const w = Math.max(36, Math.min(width - 4, kind === "diff" ? width - 2 : 72));
  const h = Math.max(10, Math.min(height - 4, kind === "diff" ? height - 3 : 19));
  return {
    kind,
    left: Math.max(1, Math.floor((width - w) / 2)),
    top: Math.max(1, Math.floor((height - h) / 2)),
    width: w,
    height: h,
  };
}
