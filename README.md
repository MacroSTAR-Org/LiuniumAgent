# LiuniumAgent (`v0.1.0`)

**OpenCode-architecture runnable, governed multi-agent client built on the frozen [`Liunium v0.1.0`](../Liunium) headless kernel.**

[English](README.md) · [简体中文](README.zh-CN.md)

## Architecture

- **`src/LiuniumAgent.ToolHost`** — Hardened stdio v2 tool host with POSIX-faithful segment-by-segment `PathGuard` (blocks traversal, dangling file/dir symlinks, chained symlinks, and symlink loops) and deadlock-free `McpBridge` (continuous stderr drain, startup/call timeouts, process-tree cleanup).
- **`src/LiuniumAgent.Core`** — `KernelSupervisor`, typed `LiuniumApiClient`, and atomic `0600` config/secret management (`agent.json` never stores plaintext API keys; keys live in env vars or `0600 ~/.config/liunium-agent/magpie-key`).
- **`src/LiuniumAgent.Gateway`** — Loopback ASP.NET Core client gateway providing token-authenticated `/api/v1/*` reverse proxy (unbuffered SSE), read-only `PathGuard`-enforced `/client/v1/fs/{tree,search,read}`, `/client/v1/vcs/{status,diff,preview-diff}`, and real POSIX interactive OS PTY WebSockets (`/client/v1/pty/*`).
- **`clients/sdk` (`@liunium/client`)** — Shared typed TypeScript SDK for HTTP, W3C SSE (`after_seq`), and PTY WebSockets.
- **`clients/tui` (`@liunium/tui`)** — OpenTUI (`@opentui/core` + `@opentui/solid` + Bun) multi-pane workspace featuring:
  - Collapsible **Experts / Subagents Sidebar** (`Ctrl+S`) with live status, `write_scope`, specialist timeline drill-down, Team Plan progress, and model cooling health.
  - **`@` File/Expert Mention & `/` Command Composer** with `fuzzysort` + frecency ranking, `#Lstart-Lend` line ranges, CJK-safe width alignment, and `Ctrl+P` Command Palette.
  - **Split / Unified `PatchDiff` & Inline `ApprovalDock`** (`Ctrl+A`, `v` toggle, >3000-line virtual chunking, live pre-approval diff previews, `a` Approve / `d` Deny).
  - **Real Embedded Multi-Tab OS PTY Terminal** (`Ctrl+\``) backed by `@xterm/headless` + Gateway WebSocket (`/dev/pts/*`, resize sync, credential stripping, `Ctrl+T` attach recent output).
  - **Dual-Tab Workspace File Tree & Changes Browser** (`Ctrl+B`, `[Files]` / `[Changes]`, VCS `+add/-del`, expert `write_scope` markers).

## Quick Start

```bash
./start.sh doctor     # Verify kernel DLL, experts pack, tool host, bun, TUI & sandbox
./start.sh            # Launch kernel + loopback gateway + OpenTUI workspace
./start.sh gateway    # Run kernel + gateway only (headless)
./start.sh run --prompt "Summarize this repository structure"
```

## Build & Test

```bash
# .NET suites
dotnet build LiuniumAgent.slnx -c Release
dotnet test tests/LiuniumAgent.ToolHost.Tests/LiuniumAgent.ToolHost.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.Core.Tests/LiuniumAgent.Core.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.Gateway.Tests/LiuniumAgent.Gateway.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.E2E.Tests/LiuniumAgent.E2E.Tests.csproj -c Release --no-build

# TypeScript SDK & OpenTUI client
cd clients && bun run typecheck && bun run test
```
