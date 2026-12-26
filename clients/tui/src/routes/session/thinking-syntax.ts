export interface ThinkingSegment {
  kind: "text" | "heading" | "code" | "path";
  text: string;
}

export function highlightThinking(raw: string): ThinkingSegment[] {
  const lines = raw.split(/\r?\n/);
  const out: ThinkingSegment[] = [];
  let inCode = false;
  for (const line of lines) {
    if (line.trim().startsWith("```")) {
      inCode = !inCode;
      out.push({ kind: "code", text: line });
      continue;
    }
    if (inCode) {
      out.push({ kind: "code", text: line });
      continue;
    }
    if (/^\s*(#{1,3}\s|Step\s+\d+:|[-*]\s+[A-Z])/.test(line)) {
      out.push({ kind: "heading", text: line });
      continue;
    }
    if (/\b[\w./-]+\.(ts|tsx|js|cs|json|vue|py|md)\b/.test(line)) {
      out.push({ kind: "path", text: line });
      continue;
    }
    out.push({ kind: "text", text: line });
  }
  return out;
}
