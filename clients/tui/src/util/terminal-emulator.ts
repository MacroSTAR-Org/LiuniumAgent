import { Terminal } from "@xterm/headless";

export interface TerminalSnapshot {
  cols: number;
  rows: number;
  cursorX: number;
  cursorY: number;
  lines: string[];
  alternateScreen: boolean;
}

/**
 * Headless VT terminal emulator backed by @xterm/headless for real embedded PTY rendering.
 * Parses ANSI/CSI/OSC/256-color/TrueColor/alternate-screen sequences from Gateway WebSocket streams.
 */
export class TerminalEmulator {
  private readonly term: Terminal;

  constructor(cols = 100, rows = 14, scrollback = 1000) {
    this.term = new Terminal({
      cols: Math.max(20, cols),
      rows: Math.max(4, rows),
      scrollback,
      allowProposedApi: true,
    });
  }

  get cols() {
    return this.term.cols;
  }

  get rows() {
    return this.term.rows;
  }

  write(data: string | Uint8Array): Promise<void> {
    return new Promise((resolve) => {
      this.term.write(data, () => resolve());
    });
  }

  resize(cols: number, rows: number) {
    this.term.resize(Math.max(20, cols), Math.max(4, rows));
  }

  snapshot(): TerminalSnapshot {
    const buffer = this.term.buffer.active;
    const lines: string[] = [];
    for (let r = 0; r < this.term.rows; r++) {
      const line = buffer.getLine(buffer.viewportY + r);
      lines.push(line ? line.translateToString(true) : "");
    }
    return {
      cols: this.term.cols,
      rows: this.term.rows,
      cursorX: buffer.cursorX,
      cursorY: buffer.cursorY,
      lines,
      alternateScreen: this.term.buffer.active.type === "alternate",
    };
  }

  /**
   * Extracts recent non-empty output lines for pasting into the Agent Composer as a context chip.
   */
  getRecentOutput(maxLines = 40): string {
    const buffer = this.term.buffer.active;
    let lastNonEmpty = buffer.length - 1;
    while (lastNonEmpty >= 0) {
      const line = buffer.getLine(lastNonEmpty);
      if (line && line.translateToString(true).trim() !== "") break;
      lastNonEmpty--;
    }
    if (lastNonEmpty < 0) return "";
    const collected: string[] = [];
    for (let i = Math.max(0, lastNonEmpty - maxLines + 1); i <= lastNonEmpty; i++) {
      const line = buffer.getLine(i);
      collected.push(line ? line.translateToString(true) : "");
    }
    return collected.join("\n");
  }

  dispose() {
    this.term.dispose();
  }
}
