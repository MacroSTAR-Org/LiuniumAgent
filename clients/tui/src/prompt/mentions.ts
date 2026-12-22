export interface FileLineRange {
  path: string;
  startLine?: number;
  endLine?: number;
}

export interface MentionSpan {
  text: string;
  start: number;
  end: number;
  kind: "file" | "expert" | "skill";
}

export interface PromptDraft {
  text: string;
  attachments: string[];
}

export interface AutocompleteTrigger {
  mode: "mention" | "slash";
  triggerIndex: number;
  query: string;
}

/**
 * Finds the active @ mention trigger before the end of input (matching OpenCode display.ts semantics).
 */
export function findAutocompleteTrigger(value: string): AutocompleteTrigger | null {
  if (!value) return null;

  // 行首 slash 命令触发 (supports "/mode experts-core" argument mode too)
  if (value.startsWith("/") && !value.includes("\n")) {
    return {
      mode: "slash",
      triggerIndex: 0,
      query: value.slice(1),
    };
  }

  // Find the last '@' separated by start-of-string or whitespace with no whitespace after it.
  for (let i = value.length - 1; i >= 0; i--) {
    const ch = value[i];
    if (ch === " " || ch === "\t" || ch === "\n" || ch === "\r") {
      return null;
    }
    if (ch === "@") {
      const prev = i === 0 ? "" : value[i - 1];
      if (i === 0 || prev === " " || prev === "\t" || prev === "\n" || prev === "\r") {
        return {
          mode: "mention",
          triggerIndex: i,
          query: value.slice(i + 1),
        };
      }
      return null;
    }
  }
  return null;
}

/**
 * Parses @path#L10-L45 or @path#L12 file line-range references.
 */
export function parseFileLineRange(raw: string): FileLineRange {
  const cleaned = raw.startsWith("@") ? raw.slice(1) : raw;
  const match = cleaned.match(/^(.*?)#L(\d+)(?:-L?(\d+))?$/i);
  if (!match) return { path: cleaned };
  const start = Number.parseInt(match[2], 10);
  const end = match[3] ? Number.parseInt(match[3], 10) : start;
  return {
    path: match[1],
    startLine: Number.isFinite(start) ? start : undefined,
    endLine: Number.isFinite(end) ? Math.max(start, end) : undefined,
  };
}

/**
 * Computes terminal display cell width (CJK wide characters = 2 cells).
 */
export function displayCellWidth(text: string): number {
  return Bun.stringWidth(text);
}

/**
 * Re-aligns mention chip ranges in terminal cell coordinates (CJK-safe, mirroring OpenCode mention.ts).
 */
export function realignPromptMentions(
  content: string,
  mentions: ReadonlyArray<{ text: string; kind: "file" | "expert" | "skill" }>,
): MentionSpan[] {
  const occupied: Array<{ start: number; end: number }> = [];
  const result: MentionSpan[] = [];

  const sorted = [...mentions].sort((a, b) => b.text.length - a.text.length);
  for (const m of sorted) {
    if (!m.text) continue;
    let searchFrom = 0;
    while (searchFrom <= content.length) {
      const idx = content.indexOf(m.text, searchFrom);
      if (idx < 0) break;
      const start = displayCellWidth(content.slice(0, idx));
      const end = start + displayCellWidth(m.text);
      const overlaps = occupied.some((o) => !(end <= o.start || start >= o.end));
      if (!overlaps) {
        occupied.push({ start, end });
        result.push({ text: m.text, start, end, kind: m.kind });
        break;
      }
      searchFrom = idx + m.text.length;
    }
  }

  return result.sort((a, b) => a.start - b.start);
}

/**
 * Extracts all @file / @file#L1-L5 tokens present in a prompt message.
 */
export function extractFileMentions(content: string): FileLineRange[] {
  const regex = /(?:^|\s)@([^\s@]+)/g;
  const seen = new Set<string>();
  const refs: FileLineRange[] = [];
  let match: RegExpExecArray | null;
  while ((match = regex.exec(content)) !== null) {
    const token = match[1];
    if (!token || seen.has(token)) continue;
    seen.add(token);
    refs.push(parseFileLineRange(token));
  }
  return refs;
}

/**
 * Frequency x Recency ranker for @ mention autocomplete (modeled after OpenCode frecency.tsx).
 */
export class FrecencyTracker {
  private readonly entries = new Map<string, { count: number; lastUsedMs: number }>();

  record(key: string, nowMs = Date.now()) {
    const prev = this.entries.get(key);
    this.entries.set(key, {
      count: (prev?.count ?? 0) + 1,
      lastUsedMs: nowMs,
    });
  }

  score(key: string, nowMs = Date.now()): number {
    const item = this.entries.get(key);
    if (!item) return 0;
    const ageHours = Math.max(0, (nowMs - item.lastUsedMs) / 3_600_000);
    const recencyWeight = ageHours < 1 ? 4 : ageHours < 24 ? 2 : ageHours < 168 ? 1.2 : 0.6;
    return item.count * recencyWeight;
  }
}

/**
 * Per-session draft stash & history buffer (modeled after OpenCode draft-stash.ts & history.tsx).
 */
export class PromptStash {
  private readonly drafts = new Map<string, PromptDraft>();
  private readonly history: string[] = [];
  private cursor = -1;

  saveDraft(sessionId: string, draft: PromptDraft) {
    this.drafts.set(sessionId, { text: draft.text, attachments: [...draft.attachments] });
  }

  loadDraft(sessionId: string): PromptDraft {
    const d = this.drafts.get(sessionId);
    return d ? { text: d.text, attachments: [...d.attachments] } : { text: "", attachments: [] };
  }

  clearDraft(sessionId: string) {
    this.drafts.delete(sessionId);
  }

  pushHistory(text: string) {
    const trimmed = text.trim();
    if (!trimmed) return;
    if (this.history[this.history.length - 1] !== trimmed) {
      this.history.push(trimmed);
      if (this.history.length > 200) this.history.shift();
    }
    this.cursor = this.history.length;
  }

  prev(): string | null {
    if (this.history.length === 0) return null;
    this.cursor = Math.max(0, (this.cursor < 0 ? this.history.length : this.cursor) - 1);
    return this.history[this.cursor] ?? null;
  }

  next(): string | null {
    if (this.history.length === 0) return null;
    this.cursor = Math.min(this.history.length, this.cursor + 1);
    return this.cursor >= this.history.length ? "" : (this.history[this.cursor] ?? "");
  }
}
