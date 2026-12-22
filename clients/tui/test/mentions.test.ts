import { describe, expect, test } from "bun:test";
import {
  FrecencyTracker,
  PromptStash,
  displayCellWidth,
  extractFileMentions,
  findAutocompleteTrigger,
  parseFileLineRange,
  realignPromptMentions,
} from "../src/prompt/mentions";

describe("mentions & composer helpers", () => {
  test("detects @ mention and / slash triggers accurately", () => {
    expect(findAutocompleteTrigger("check @src/app")).toEqual({
      mode: "mention",
      triggerIndex: 6,
      query: "src/app",
    });
    expect(findAutocompleteTrigger("email@domain.com")).toBeNull();
    expect(findAutocompleteTrigger("/mode exp")).toEqual({
      mode: "slash",
      triggerIndex: 0,
      query: "mode exp",
    });
    expect(findAutocompleteTrigger("normal text")).toBeNull();
  });

  test("parses #L start/end line ranges and extracts mentions", () => {
    expect(parseFileLineRange("@src/PathGuard.cs#L10-L45")).toEqual({
      path: "src/PathGuard.cs",
      startLine: 10,
      endLine: 45,
    });
    expect(parseFileLineRange("README.md#L7")).toEqual({
      path: "README.md",
      startLine: 7,
      endLine: 7,
    });
    expect(extractFileMentions("fix @a.cs#L1-L3 and ask @coder")).toEqual([
      { path: "a.cs", startLine: 1, endLine: 3 },
      { path: "coder" },
    ]);
  });

  test("realigns mention offsets using terminal display cell width (CJK-safe)", () => {
    const content = "请检查 @src/a.ts 然后 @coder";
    const spans = realignPromptMentions(content, [
      { text: "@src/a.ts", kind: "file" },
      { text: "@coder", kind: "expert" },
    ]);
    expect(spans).toHaveLength(2);
    expect(spans[0].start).toBe(displayCellWidth("请检查 "));
    expect(spans[0].end).toBe(spans[0].start + displayCellWidth("@src/a.ts"));
    expect(spans[1].start).toBe(displayCellWidth("请检查 @src/a.ts 然后 "));
  });

  test("FrecencyTracker ranks recently/frequently used files higher", () => {
    const tracker = new FrecencyTracker();
    const now = 1_000_000_000;
    tracker.record("a.ts", now - 10 * 24 * 3_600_000);
    tracker.record("b.ts", now - 60_000);
    tracker.record("b.ts", now - 10_000);
    expect(tracker.score("b.ts", now)).toBeGreaterThan(tracker.score("a.ts", now));
  });

  test("PromptStash persists per-session drafts and history", () => {
    const stash = new PromptStash();
    stash.saveDraft("s1", { text: "draft-1", attachments: ["a.ts"] });
    expect(stash.loadDraft("s1")).toEqual({ text: "draft-1", attachments: ["a.ts"] });
    expect(stash.loadDraft("s2")).toEqual({ text: "", attachments: [] });
    stash.pushHistory("first");
    stash.pushHistory("second");
    expect(stash.prev()).toBe("second");
    expect(stash.prev()).toBe("first");
    expect(stash.next()).toBe("second");
    expect(stash.next()).toBe("");
  });
});
