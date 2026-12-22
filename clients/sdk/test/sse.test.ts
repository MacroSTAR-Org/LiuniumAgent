import { describe, expect, test } from "bun:test";
import { parseSseStream } from "../src/sse";

function streamFromChunks(chunks: string[]): ReadableStream<Uint8Array> {
  const enc = new TextEncoder();
  return new ReadableStream({
    start(controller) {
      for (const c of chunks) controller.enqueue(enc.encode(c));
      controller.close();
    },
  });
}

describe("parseSseStream", () => {
  test("parses multi-line data, events, ids, comments, and CRLF splits", async () => {
    const stream = streamFromChunks([
      ": keepalive\r\n",
      "id: 1\r\nevent: token.delta\r\ndata: {\"text\":\"hel",
      "lo\"}\r\n\r\n",
      "id: 2\nevent: team_message\ndata: line1\ndata: line2\n\n",
    ]);

    const events = [];
    for await (const ev of parseSseStream(stream)) {
      events.push(ev);
    }

    expect(events).toEqual([
      { id: "1", event: "token.delta", data: '{"text":"hello"}' },
      { id: "2", event: "team_message", data: "line1\nline2" },
    ]);
  });
});
