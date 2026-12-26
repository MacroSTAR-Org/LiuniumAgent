import { describe, expect, test } from "bun:test";
import { HOST_CONTROL_HEADER, LiuniumApiError, LiuniumClient, STORAGE_SCOPE_HEADER } from "../src/client";

describe("LiuniumClient", () => {
  test("sends host-control and storage scope headers and retries 428 with If-Match", async () => {
    const calls: Array<{ url: string; method: string; headers: Headers; body?: string }> = [];
    let putCount = 0;

    const fakeFetch = async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? "GET";
      const headers = new Headers(init?.headers);
      calls.push({ url, method, headers, body: init?.body ? String(init.body) : undefined });

      if (method === "PUT" && url.includes("/api/v1/model-routes/experts-coding")) {
        putCount++;
        if (putCount === 1) {
          return new Response(JSON.stringify({ code: "precondition_required" }), { status: 428 });
        }
        return new Response(JSON.stringify({ purpose: "experts-coding", revision: 6 }), { status: 200 });
      }
      if (method === "GET" && url.endsWith("/api/v1/model-routes")) {
        return new Response(JSON.stringify({ items: [{ purpose: "experts-coding", revision: 5 }] }), { status: 200 });
      }
      return new Response(JSON.stringify({ status: "ok" }), { status: 200 });
    };

    const client = new LiuniumClient({
      baseUrl: "http://127.0.0.1:12345/",
      hostControlToken: "tok-abc",
      fetchImpl: fakeFetch,
    }).withStorageScope("proj-scope-1");

    const route = await client.setRouteCandidates("experts-coding", [
      { provider_instance_id: "p1", model: "m1" },
    ]);

    expect(route.revision).toBe(6);
    expect(calls[0].headers.get(HOST_CONTROL_HEADER)).toBe("tok-abc");
    expect(calls[0].headers.get(STORAGE_SCOPE_HEADER)).toBe("proj-scope-1");
    expect(calls[2].headers.get("If-Match")).toBe('"5"');
  });

  test("parses structured LiuniumApiError codes and builds WS PTY URL", async () => {
    const fakeFetch = async () =>
      new Response(JSON.stringify({ code: "intent_requires_clarification", message: "blocked" }), {
        status: 409,
      });

    const client = new LiuniumClient({
      baseUrl: "http://127.0.0.1:8080",
      hostControlToken: "secret123",
      fetchImpl: fakeFetch,
    });

    await expect(client.getHealth()).rejects.toMatchObject({
      status: 409,
      code: "intent_requires_clarification",
    });
    expect(new LiuniumApiError(403, '{"code":"forbidden"}').code).toBe("forbidden");
    expect(client.ptyWebSocketUrl("pty-1")).toBe("ws://127.0.0.1:8080/client/v1/pty/pty-1/ws?token=secret123");
  });
});
