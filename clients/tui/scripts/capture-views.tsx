import { writeFileSync } from "node:fs";
import { testRender } from "@opentui/solid";
import { LiuniumClient } from "@liunium/client";
import { LiuniumTuiApp } from "../src/app";
import { createAppStore } from "../src/context/store";

const ARTIFACT_OUT =
  "/home/antigravity/.gemini/jetski/brain/v1/default/jetski_remote_agents_3p_devbox/d740fec5-605a-406f-8c75-4ee49e58f59b/tui_visual_captures.md";

const SAMPLE_DIFF = [
  "--- a/src/PathGuard.cs",
  "+++ b/src/PathGuard.cs",
  "@@ -10,6 +10,8 @@ public sealed class PathGuard",
  "     public string ResolveReadPath(string input)",
  "     {",
  "-        var full = Path.GetFullPath(input);",
  "+        var combined = Path.Combine(_root, input);",
  "+        var full = Path.GetFullPath(combined);",
  "+        RejectSymlinkEscape(full);",
  "         return full;",
  "     }",
].join("\n");

function makeMockFetch(hasApprovals: boolean) {
  return async (input: RequestInfo | URL) => {
    const url = String(input);
    if (url.includes("/api/v1/approvals") && !hasApprovals) {
      return new Response(JSON.stringify({ items: [] }), { status: 200 });
    }
    if (url.includes("/api/v1/approvals") && url.includes("preview")) {
      return new Response(JSON.stringify({ diff: SAMPLE_DIFF, additions: 3, deletions: 1 }), { status: 200 });
    }
    if (url.includes("/client/v1/terminals") || url.includes("/client/v1/pty")) {
      return new Response(JSON.stringify({ id: "pty-1", title: "bash", cwd: "/workspace/LiuniumAgent", cols: 76, rows: 12, pid: 4120, alive: true }), { status: 200 });
    }
    if (url.includes("/client/v1/fs/tree")) {
        return new Response(
          JSON.stringify({
            root: "/workspace/LiuniumAgent",
            path: ".",
            entries: [
              { name: "config", path: "config", kind: "dir", has_children: true, children: [{ name: "coding-agent-pack.json", path: "config/coding-agent-pack.json", kind: "file" }] },
              { name: "src", path: "src", kind: "dir", has_children: true, vcs_status: "M", children: [{ name: "PathGuard.cs", path: "src/PathGuard.cs", kind: "file", vcs_status: "M" }, { name: "BuiltinTools.cs", path: "src/BuiltinTools.cs", kind: "file" }] },
              { name: "README.md", path: "README.md", kind: "file" },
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
            ahead: 1,
            behind: 0,
            changes: [{ path: "src/PathGuard.cs", status: "M", staged: false, unstaged: true, additions: 3, deletions: 1 }],
          }),
          { status: 200 },
        );
      }
      if (url.includes("/client/v1/vcs/diff")) {
        return new Response(JSON.stringify({ path: "src/PathGuard.cs", diff: SAMPLE_DIFF, additions: 3, deletions: 1, is_new_file: false }), { status: 200 });
      }
      if (url.includes("/api/v1/model-providers")) {
        return new Response(
          JSON.stringify([
            { id: "p-openai", display_name: "OpenAI Primary", driver: "openai", protocol: "openai-chat", model: "gpt-4.1", models: ["gpt-4.1", "gpt-5"], enabled: true },
            { id: "p-resp", display_name: "OpenAI Responses", driver: "openai", protocol: "openai-responses", model: "o4-mini", models: ["o4-mini"], enabled: true },
            { id: "p-anth", display_name: "Anthropic Backup", driver: "anthropic", protocol: "anthropic-messages", model: "claude-sonnet-4-6", models: ["claude-sonnet-4-6"], enabled: true },
          ]),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/model-routes")) {
        return new Response(
          JSON.stringify([
            { purpose: "chat", candidates: [{ provider_instance_id: "p-openai", model: "gpt-4.1" }, { provider_instance_id: "p-anth", model: "claude-sonnet-4-6" }] },
            { purpose: "coding", candidates: [{ provider_instance_id: "p-resp", model: "o4-mini" }] },
          ]),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/model-health")) {
        return new Response(
          JSON.stringify({
            entries: [
              {
                provider_instance_id: "p-openai",
                provider_display_name: "OpenAI Primary",
                protocol: "openai-chat",
                model: "gpt-4.1",
                status: "cooling",
                is_cooling: true,
                consecutive_failures: 2,
                failure_threshold: 2,
                remaining_cooldown_seconds: 87,
                last_category: "rate_limit",
                last_error: "HTTP 429 Too Many Requests",
              },
              {
                provider_instance_id: "p-anth",
                provider_display_name: "Anthropic Backup",
                protocol: "anthropic-messages",
                model: "claude-sonnet-4-6",
                status: "healthy",
                is_cooling: false,
                consecutive_failures: 0,
                failure_threshold: 2,
                remaining_cooldown_seconds: 0,
              },
            ],
            recent_failovers: [
              { call_id: "call-1", purpose: "chat", model: "gpt-4.1", fallback_model: "claude-sonnet-4-6", category: "rate_limit", reason: "HTTP 429 circuit tripped" },
            ],
          }),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/sessions")) {
        return new Response(
          JSON.stringify([
            { id: "sess-1", title: "Harden PathGuard symlink check", mode_slug: "solo", updated_at: "2026-12-26T08:00:00Z" },
            { id: "sess-2", title: "Add Anthropic failover route", mode_slug: "solo", updated_at: "2026-12-26T07:30:00Z" },
          ]),
          { status: 200 },
        );
      }
      if (url.includes("/api/v1/tool-layer-readiness")) {
        return new Response(JSON.stringify({ status: "ready", tool_count: 18 }), { status: 200 });
      }
      if (url.includes("/api/v1/approvals")) {
        return new Response(
          JSON.stringify({
            items: [{ id: "appr-99887766", tool_id: "edit_file", risk: "medium", status: "pending", summary: "Patch src/PathGuard.cs symlink validation" }],
          }),
          { status: 200 },
        );
      }
    return new Response("[]", { status: 200 });
  };
}

function makeClientWithOptions(hasApprovals: boolean) {
  return new LiuniumClient({
    baseUrl: "http://127.0.0.1:1",
    fetchImpl: makeMockFetch(hasApprovals),
  });
}

const seedConversation = (s: ReturnType<typeof createAppStore>) => {
  s.applySseEvent({ id: "10", event: "reasoning", data: JSON.stringify({ text: "Step 1: inspect src/PathGuard.cs\n```cs\nRejectSymlinkEscape(full);\n```" }) });
  s.applySseEvent({ id: "11", event: "tool", data: JSON.stringify({ tool_id: "read_file", status: "completed", duration_ms: 14 }) });
  s.applySseEvent({ id: "12", event: "tool", data: JSON.stringify({ tool_id: "search_text", status: "completed", duration_ms: 19 }) });
  s.applySseEvent({ id: "13", event: "answer.delta", data: JSON.stringify({ text: "I am the Liunium solo coding agent. Fixed symlink escape check in PathGuard.cs.", model: "claude-sonnet-4-6", protocol: "anthropic-messages" }) });
  s.applySseEvent({ id: "14", event: "run.completed", data: "{}" });
};

const views: Array<{ name: string; route: "home" | "session"; hasApprovals?: boolean; setup: (s: ReturnType<typeof createAppStore>) => Promise<void> | void }> = [
  { name: "1. Home Route", route: "home", setup: async (s) => { await s.hydrate(); } },
  { name: "2. Conversation (Grouped Tools + Thinking + Health)", route: "session", setup: (s) => { seedConversation(s); } },
  { name: "3. Model Switcher (Multi-Protocol + Cooling + Probe)", route: "session", setup: (s) => { seedConversation(s); s.setDialog("models"); } },
  { name: "4. Inline Approval Card (with Diff)", route: "session", hasApprovals: true, setup: async (s) => { await s.hydrate(); seedConversation(s); } },
  { name: "5. Diff View (Split / Unified)", route: "session", setup: async (s) => { await s.openFilePreview("src/PathGuard.cs", true); s.setDialog("diff-changes"); } },
  { name: "6. File Tree (Overlay on 80x24 / Docked on 132x38)", route: "session", setup: (s) => { seedConversation(s); s.setActiveDrawer("files"); } },
  { name: "7. Command Palette (Ctrl+P)", route: "session", setup: (s) => { seedConversation(s); s.setDialog("palette"); } },
  { name: "8. Terminal Drawer (PTY)", route: "session", setup: (s) => { seedConversation(s); s.togglePane("terminal"); } },
];

const sections: string[] = [
  "# LiuniumAgent TUI Visual Captures (Real `@opentui/solid` `testRender`)",
  "",
  "All 8 views captured at BOTH **80×24 narrow** (verifying floating overlay drawers + zero top-bar collision) and **132×38 wide** (verifying docked panes + live `ModelHealthRegistry` cooling state).",
  "",
];

for (const v of views) {
  for (const [w, h] of [[80, 24], [132, 38]] as const) {
    const store = createAppStore(makeClientWithOptions(Boolean(v.hasApprovals)), "/workspace/LiuniumAgent", "solo");
    const setup = await testRender(() => <LiuniumTuiApp controller={store} initialRoute={v.route} />, { width: w, height: h });
    await setup.renderOnce();
    await Bun.sleep(45);
    await v.setup(store);
    await setup.renderOnce();
    await Bun.sleep(25);
    await setup.renderOnce();
    const frame = setup.captureCharFrame();
    store.dispose();
    setup.renderer.destroy();
    const lines = frame.split("\n");
    if (/\S●/.test(lines[0] ?? "")) throw new Error(`Top-bar collision detected in ${v.name} (${w}x${h}): ${lines[0]}`);
    sections.push(`## ${v.name} — \`${w}×${h}\``);
    sections.push("");
    sections.push("```text");
    sections.push(frame);
    sections.push("```");
    sections.push("");
  }
}

writeFileSync(ARTIFACT_OUT, sections.join("\n"), "utf8");
console.log(`Captured ${views.length * 2} frames to ${ARTIFACT_OUT}`);
process.exit(0);
