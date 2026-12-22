import { describe, expect, test } from "bun:test";
import { LiuniumClient } from "@liunium/client";
import { createAppStore, deriveModelHealth } from "../src/context/store";

describe("AppStore SSE & Experts projection", () => {
  test("projects team_spawn, team_message, team_plan, streaming deltas, and completion", () => {
    const client = new LiuniumClient({
      baseUrl: "http://127.0.0.1:1",
      fetchImpl: async () => new Response("{}", { status: 200 }),
    });
    const store = createAppStore(client, "/ws", "experts-core");

    store.applySseEvent({
      id: "10",
      event: "team_spawn",
      data: JSON.stringify({ handle: "coder-1", agent_slug: "coder", write_scope: ["src/a.cs"] }),
    });
    store.applySseEvent({
      id: "11",
      event: "team_message",
      data: JSON.stringify({ kind: "handoff", from: "coder-1", target: "reviewer-1", content: "ready for review" }),
    });
    store.applySseEvent({
      id: "12",
      event: "team_plan",
      data: JSON.stringify({ tasks: [{ task_key: "t1", title: "Patch PathGuard", status: "completed" }] }),
    });
    store.applySseEvent({ id: "13", event: "answer.delta", data: JSON.stringify({ text: "Hello " }) });
    store.applySseEvent({ id: "14", event: "answer.delta", data: JSON.stringify({ text: "world" }) });
    store.applySseEvent({ id: "15", event: "run.completed", data: "{}" });

    expect(store.state.lastEventSeq).toBe(15);
    expect(store.state.experts).toHaveLength(1);
    expect(store.state.experts[0].handle).toBe("coder-1");
    expect(store.state.experts[0].write_scope).toBe("src/a.cs");
    expect(store.state.experts[0].status).toBe("done");
    expect(store.state.teamPlan).toHaveLength(1);
    expect(store.state.runStatus).toBe("completed");
    const assistantMsg = store.state.timeline.find((t) => t.kind === "assistant");
    expect(assistantMsg?.text).toBe("Hello world");

    store.dispose();
  });

  test("derives cooling model health from repeated transient failures", () => {
    const health = deriveModelHealth([
      { model: "primary-flaky", status: "failed", error_category: "rate_limited" },
      { model: "primary-flaky", status: "failed", error_category: "provider_server_error" },
      { model: "backup-healthy", status: "succeeded" },
    ]);
    expect(health.find((h) => h.model === "primary-flaky")?.status).toBe("cooling");
    expect(health.find((h) => h.model === "backup-healthy")?.status).toBe("healthy");
  });
});
