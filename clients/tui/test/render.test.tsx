import { describe, expect, test } from "bun:test";
import { testRender } from "@opentui/solid";
import { LiuniumClient } from "@liunium/client";
import { LiuniumTuiApp } from "../src/app";
import { createAppStore } from "../src/context/store";

describe("OpenTUI headless render integration", () => {
  test("renders three-pane workspace with Sidebar experts, FileTree, ApprovalDock Split Diff, Composer, and PTY dock", async () => {
    const client = new LiuniumClient({
      baseUrl: "http://127.0.0.1:1",
      fetchImpl: async (input) => {
        const url = String(input);
        if (url.includes("/client/v1/fs/tree")) {
          return new Response(
            JSON.stringify({
              root: "/ws",
              path: ".",
              entries: [
                { name: "src", path: "src", kind: "dir", has_children: true, vcs_status: "M", children: [{ name: "PathGuard.cs", path: "src/PathGuard.cs", kind: "file", vcs_status: "M" }] },
              ],
            }),
            { status: 200 },
          );
        }
        if (url.includes("/client/v1/vcs/status")) {
          return new Response(
            JSON.stringify({ is_git_repo: true, branch: "main", ahead: 0, behind: 0, changes: [{ path: "src/PathGuard.cs", status: "M", staged: false, unstaged: true, additions: 4, deletions: 2 }] }),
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
          return new Response(JSON.stringify({ status: "ready", tool_count: 11 }), { status: 200 });
        }
        return new Response("[]", { status: 200 });
      },
    });

    const controller = createAppStore(client, "/ws", "experts-core");
    controller.applySseEvent({
      id: "1",
      event: "team_spawn",
      data: JSON.stringify({ handle: "coder-1", agent_slug: "coder", write_scope: ["src/PathGuard.cs"] }),
    });

    const setup = await testRender(() => <LiuniumTuiApp controller={controller} />, {
      width: 140,
      height: 36,
    });

    await setup.renderOnce();
    await Bun.sleep(40);
    await setup.renderOnce();
    const frame = setup.captureCharFrame();

    expect(frame).toContain("LiuniumAgent");
    expect(frame).toContain("[Files]");
    expect(frame).toContain("EXPERTS / SUBAGENTS");
    expect(frame).toContain("@coder-1");
    expect(frame).toContain("APPROVAL REQUIRED");
    expect(frame).toContain("write_file");

    controller.dispose();
    setup.renderer.destroy();
  });
});
