# LiuniumAgent（`v0.1.0`）

**基于冻结 [`Liunium v0.1.0`](../Liunium) 无头内核打造、对标 OpenCode 架构的可运行多智能体客户端。**

[English](README.md) · [简体中文](README.zh-CN.md)

## 核心架构

- **`src/LiuniumAgent.ToolHost`**：加固后的 stdio v2 工具宿主。`PathGuard` 采用逐段 POSIX `LinkTarget` 解析（阻断路径穿越、悬空文件/目录符号链接、链式符号链接及环路）；`McpBridge` 内置后台异步 stderr 消费（有界环形缓冲）、启动/调用超时、失败与超时强杀子进程树。
- **`src/LiuniumAgent.Core`**：`KernelSupervisor`、强类型 HTTP/SSE 客户端与原子 `0600` 凭据管理。**`agent.json` 绝不写入明文 API Key**（仅存环境变量名 `api_key_env`，密钥独立存入 `0600 ~/.config/liunium-agent/magpie-key` 并自动迁移清洗历史明文配置）。
- **`src/LiuniumAgent.Gateway`**：本地回环网关（`127.0.0.1` + `X-Tinadec-Host-Control` 鉴权），提供 `/api/v1/*` 无缓冲 SSE 透传代理、受 `PathGuard` 只读保护的 `/client/v1/fs/{tree,search,read}`、`/client/v1/vcs/{status,diff,preview-diff}` 以及真实 POSIX 交互式 OS PTY WebSocket（`/client/v1/pty/*`）。
- **`clients/sdk`（`@liunium/client`）**：共享强类型 TypeScript SDK（HTTP / W3C SSE `after_seq` / PTY WS）。
- **`clients/tui`（`@liunium/tui`）**：基于 `@opentui/core` + `@opentui/solid` + Bun 的三栏响应式终端工作台（已彻底移除旧版 `InteractiveShell.cs` 的 `Console.ReadLine`）：
  - **右侧专家/子代理侧栏**（`Ctrl+S`）：实时展示 `team_spawn` / `write_scope` / 工具状态、子代理视角过滤、计划进度、模型健康/冷却态与 MCP 状态。
  - **`@` 引用与 `/` 命令输入器**：`fuzzysort` + `Frecency` 模糊补全（支持 `#L起-止` 行号范围与 CJK 宽字符对齐）、斜杠参数补全及 `Ctrl+P` 全局命令面板。
  - **分栏 Diff 与内联审批卡片**（`Ctrl+A`）：宽屏自动 Split / 窄屏 Unified（`v` 切换，>3000 行按 128 行分块虚拟化），`write_file` / `edit_file` 审批前直接预览实时前后 Diff，支持 `a` 批准 / `d` 拒绝并跨重启从 SQLite 恢复。
  - **真实内嵌多标签 PTY 终端**（`Ctrl+\``）：经 WebSocket 直连 OS `/dev/pts/*` + `@xterm/headless` 解析 ANSI/光标/动态 Resize，剥离宿主机凭据，`Ctrl+T` 一键将终端输出附着进输入器。
  - **左侧文件树与变更视图**（`Ctrl+B`）：`[Files]` / `[Changes]` 双标签、Git 状态与 `+add/-del` 统计、`write_scope` 标记。

## 快速上手

```bash
./start.sh doctor     # 检查内核 DLL、专家包、ToolHost、Bun、TUI 与沙箱
./start.sh            # 一键拉起内核 + 本地网关 + OpenTUI 三栏工作台
./start.sh gateway    # 仅启动内核与本地回环网关
./start.sh run --prompt "总结当前仓库结构"
```

## 构建与测试

```bash
dotnet build LiuniumAgent.slnx -c Release
dotnet test tests/LiuniumAgent.ToolHost.Tests/LiuniumAgent.ToolHost.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.Core.Tests/LiuniumAgent.Core.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.Gateway.Tests/LiuniumAgent.Gateway.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.E2E.Tests/LiuniumAgent.E2E.Tests.csproj -c Release --no-build

cd clients && bun run typecheck && bun run test
```
