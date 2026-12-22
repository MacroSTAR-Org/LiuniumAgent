import { describe, expect, test } from "bun:test";
import { TerminalEmulator } from "../src/util/terminal-emulator";

describe("TerminalEmulator (@xterm/headless)", () => {
  test("parses ANSI escapes, tracks cursor, resizes, and extracts recent output", async () => {
    const emu = new TerminalEmulator(80, 12);
    await emu.write("\x1b[32mPTY_OK\x1b[0m line1\r\nline2\r\nline3");
    const snap = emu.snapshot();
    expect(snap.lines[0]).toContain("PTY_OK line1");
    expect(snap.lines[1]).toBe("line2");
    expect(snap.lines[2]).toBe("line3");
    expect(snap.cursorY).toBe(2);

    emu.resize(120, 24);
    expect(emu.cols).toBe(120);
    expect(emu.rows).toBe(24);

    const recent = emu.getRecentOutput(5);
    expect(recent).toContain("PTY_OK line1");
    expect(recent).toContain("line3");
    emu.dispose();
  });
});
