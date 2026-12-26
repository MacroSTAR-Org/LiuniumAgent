import { describe, expect, test } from "bun:test";
import { testRender } from "@opentui/solid";
import { LiuniumClient } from "@liunium/client";
import { LiuniumTuiApp } from "../src/app";
import { createAppStore } from "../src/context/store";

function createSeededClient() {
  return new LiuniumClient({
    baseUrl: "http://127.0.0.1:1",
    fetchImpl: async (input) => {
      const url = String(input);
      if (url.includes("/client/v1/fs/tree")) {
        return new Response(
          JSON.stringify({
            root: "/ws",
            path: ".",
            entries: [
              {
                name: "src",
                path: "src",
                kind: "dir",
                has_children: true,
                vcs_status: "M",
                children: [{ name: "PathGuard.cs", path: "src/PathGuard.cs", kind: "file", vcs_status: "M" }],
              },
            ],
          }),
          { status: 200 },
        );
      }
      if (url.includes("/client/v1/vcs/status")) {
        return new Response(
          JSON.stringify({
            is_git_repo: true,
            branch: "main",
            ahead: 0,
            behind: 0,
            changes: [{ path: "src/PathGuard.cs", status: "M", staged: false, unstaged: true, additions: 4, deletions: 2 }],
          }),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/model-providers")) {
        return new Response(
          JSON.stringify([
            { id: "p1", display_name: "OpenAI Primary", driver: "openai", protocol: "openai-chat", model: "gpt-4.1", models: ["gpt-4.1"], enabled: true },
            { id: "p2", display_name: "Anthropic Backup", driver: "anthropic", protocol: "anthropic-messages", model: "claude-sonnet-4-6", models: ["claude-sonnet-4-6"], enabled: true },
          ]),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/model-routes")) {
        return new Response(
          JSON.stringify([{ purpose: "chat", candidates: [{ provider_instance_id: "p1", model: "gpt-4.1" }, { provider_instance_id: "p2", model: "claude-sonnet-4-6" }] }]),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/model-health")) {
        return new Response(
          JSON.stringify({
            entries: [
              {
                provider_instance_id: "p1",
                provider_display_name: "OpenAI Primary",
                protocol: "openai-chat",
                model: "gpt-4.1",
                status: "cooling",
                is_cooling: true,
                consecutive_failures: 2,
                failure_threshold: 2,
                remaining_cooldown_seconds: 95,
                last_category: "rate_limit",
              },
            ],
            recent_failovers: [
              { call_id: "c1", purpose: "chat", model: "gpt-4.1", fallback_model: "claude-sonnet-4-6", category: "rate_limit", reason: "HTTP 429" },
            ],
          }),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/approvals")) {
        return new Response(
          JSON.stringify({ items: [{ id: "appr-12345678", tool_id: "write_file", risk: "medium", status: "pending", summary: "write src/PathGuard.cs" }] }),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/tool-layer-readiness")) {
        return new Response(JSON.stringify({ status: "ready", tool_count: 18 }), { status: 200 });
      }
      return new Response("[]", { status: 200 });
    },
  });
}

describe("OpenTUI headless render tests at 80x24 narrow and 132x38 wide", () => {
  test("wide 132x38 renders docked workspace, live health cooling, approval, and zero top-bar collision", async () => {
    const controller = createAppStore(createSeededClient(), "/ws", "solo");
    controller.applySseEvent({ id: "1", event: "team_spawn", data: JSON.stringify({ handle: "coder-1", agent_slug: "coder", write_scope: ["src/PathGuard.cs"] }) });
    controller.applySseEvent({ id: "2", event: "answer.delta", data: JSON.stringify({ text: "Patched boundary check." }) });
    const setup = await testRender(() => <LiuniumTuiApp controller={controller} initialRoute="session" />, { width: 132, height: 38 });
    await setup.renderOnce();
    await Bun.sleep(50);
    await setup.renderOnce();
    const frame = setup.captureCharFrame();

    expect(frame).toContain("LiuniumAgent");
    expect(frame).toContain("solo");
    expect(frame).not.toMatch(/\S●/);
    expect(frame).toContain("[Files]");
    expect(frame).toContain("EXPERTS / SUBAGENTS");
    expect(frame).toContain("MODEL HEALTH (LIVE)");
    expect(frame).toContain("COOLING");
    expect(frame).toContain("APPROVAL REQUIRED");

    controller.dispose();
    setup.renderer.destroy();
  });

  test("narrow 80x24 renders Home route, FileTree overlay drawer, Model dialog, and Command Palette cleanly", async () => {
    const controller = createAppStore(createSeededClient(), "/ws", "solo");
    const setup = await testRender(() => <LiuniumTuiApp controller={controller} initialRoute="home" />, { width: 80, height: 24 });
    await setup.renderOnce();
    await Bun.sleep(40);
    await setup.renderOnce();
    const homeFrame = setup.captureCharFrame();
    expect(homeFrame).toContain("LIUNIUM");
    expect(homeFrame).toContain("Recent Sessions");
    expect(homeFrame).not.toMatch(/\S●/);

    controller.setActiveDrawer("files");
    await setup.renderOnce();
    const filesFrame = setup.captureCharFrame();
    expect(filesFrame).toContain("[Files]");
    expect(filesFrame).toContain("PathGuard.cs");

    controller.setActiveDrawer(null);
    controller.setDialog("models");
    await setup.renderOnce();
    const modelFrame = setup.captureCharFrame();
    expect(modelFrame).toContain("anthropic-messages");
    expect(modelFrame).toContain("COOLING");

    controller.setDialog("palette");
    await setup.renderOnce();
    const paletteFrame = setup.captureCharFrame();
    expect(paletteFrame).toContain("Command Palette");
    expect(paletteFrame).toContain("Switch Model");

    controller.dispose();
    setup.renderer.destroy();
  });
});
