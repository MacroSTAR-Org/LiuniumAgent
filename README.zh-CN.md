# LiuniumAgent（`v0.1.0`）

**基于冻结 [`Liunium v0.1.0`](../Liunium) 无头内核打造的第 2 层可运行、受治理多智能体应用。**

[English](README.md) · [简体中文](README.zh-CN.md)

LiuniumAgent 将**真实本地工具宿主**（`LiuniumAgent.ToolHost`）、**一键本地编排器**（`KernelSupervisor`）与**交互式 CLI/TUI 客户端**（`liunium-agent`）完整对接到 `Liunium v0.1.0`，**零改动冻结内核**。

## 3 分钟快速上手

```bash
# 1. 环境自检（内核 DLL、10 人专家包、工具宿主与沙箱探测）
./start.sh doctor

# 2. 一键启动交互式会话（自动拉起 Liunium.Api + ToolHost，默认启用 experts-core 5 人班底）
./start.sh

# 3. 查看内核健康、工具层就绪与沙箱状态
./start.sh status

# 4. 切换 experts-core（5 人） / experts-full（10 人）
./start.sh mode experts-full
./start.sh mode experts-core

# 5. 非交互一次性执行
./start.sh run --prompt "总结当前仓库结构"
```

## 多模型 Provider 与主备候选链

在交互会话内：
- `/provider-add`：添加 OpenAI 兼容 Provider（输入密钥自动隐藏，绝不写入 `agent.json` 或日志），可选一键绑定 10 个 `experts-*` 路由槽位。
- `/models`：查看已配置的 Provider 与路由候选链。

数据目录默认 `~/.config/liunium-agent/`，可通过 `LIUNIUM_AGENT_HOME` 覆盖。宿主鉴权凭据自动生成在 `host-token`（POSIX 权限 `0600`）。

## 许愿规划 → 专家互聊 → 审批落盘

- `/wish <目标>`：创建 `TinaChat` 规划会话；存在 `blocking_questions` 时会被内核 `409 intent_requires_clarification` 拦截，澄清并采纳后交接进 `experts-core` / `experts-full`。
- 流式输出实时显示 `team_spawn`、`team_message`（`handoff`/`update`/`review`/`question`）、`team_plan` 与 `write_scope`。
- `/approvals`：列出并批准/拒绝挂起的审批请求（重启整个 Agent 后仍可从 SQLite 恢复未决审批）。

## 挂接外部 MCP Server

参考 [config/mcp.example.json](config/mcp.example.json)，复制到 `~/.config/liunium-agent/mcp.json`（或通过 `LIUNIUM_AGENT_MCP_CONFIG` 指定路径）。所有 MCP 工具统一合并进 v2 manifest，并强制标记 `risk: "high"` + `requires_approval: true`。

## 构建与测试

```bash
dotnet restore LiuniumAgent.slnx
dotnet build LiuniumAgent.slnx -c Release --no-restore
dotnet test tests/LiuniumAgent.ToolHost.Tests/LiuniumAgent.ToolHost.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.E2E.Tests/LiuniumAgent.E2E.Tests.csproj -c Release --no-build
```
