import type { SseEvent } from "./types";

/**
 * W3C Server-Sent Events parser matching LiuniumAgent.Core.SseEventParser
 * with full support for id / event / multi-line data / keepalive comments.
 */
export async function* parseSseStream(
  body: ReadableStream<Uint8Array>,
  signal?: AbortSignal,
): AsyncGenerator<SseEvent, void, unknown> {
  const reader = body.getReader();
  const decoder = new TextDecoder("utf-8");

  let buffer = "";
  let id: string | null = null;
  let eventType: string | null = null;
  let dataLines: string[] = [];

  const flush = (): SseEvent | null => {
    if (dataLines.length === 0 && eventType === null) return null;
    const ev: SseEvent = {
      id,
      event: eventType && eventType.trim().length > 0 ? eventType : "message",
      data: dataLines.join("\n"),
    };
    id = null;
    eventType = null;
    dataLines = [];
    return ev;
  };

  try {
    while (!signal?.aborted) {
      const { value, done } = await reader.read();
      if (done) {
        if (buffer.length > 0) {
          processLine(buffer.replace(/\r$/, ""));
          buffer = "";
        }
        const tail = flush();
        if (tail) yield tail;
        return;
      }

      buffer += decoder.decode(value, { stream: true });
      let newlineIdx = buffer.indexOf("\n");
      while (newlineIdx >= 0) {
        const rawLine = buffer.slice(0, newlineIdx);
        buffer = buffer.slice(newlineIdx + 1);
        const line = rawLine.endsWith("\r") ? rawLine.slice(0, -1) : rawLine;
        if (line.length === 0) {
          const ev = flush();
          if (ev) yield ev;
        } else {
          processLine(line);
        }
        newlineIdx = buffer.indexOf("\n");
      }
    }
  } finally {
    try {
      reader.releaseLock();
    } catch {
      // ignore
    }
  }

  function processLine(line: string) {
    if (line.startsWith(":")) return;
    const colon = line.indexOf(":");
    const field = colon >= 0 ? line.slice(0, colon) : line;
    let val = colon >= 0 ? line.slice(colon + 1) : "";
    if (val.startsWith(" ")) val = val.slice(1);

    switch (field) {
      case "id":
        id = val;
        break;
      case "event":
        eventType = val;
        break;
      case "data":
        dataLines.push(val);
        break;
    }
  }
}
