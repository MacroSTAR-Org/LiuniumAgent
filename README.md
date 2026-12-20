# LiuniumAgent (`v0.1.0`)

**Layer 2 runnable, governed multi-agent application built on the frozen [`Liunium v0.1.0`](../Liunium) headless kernel.**

[English](README.md) · [简体中文](README.zh-CN.md)

LiuniumAgent connects a real cross-platform external tool host (`LiuniumAgent.ToolHost`), a local kernel supervisor (`KernelSupervisor`), and an interactive CLI/TUI client (`liunium-agent`) to `Liunium v0.1.0` — **without modifying the frozen kernel**.

## Quick Start (3 Minutes)

```bash
# 1. Verify environment, frozen Liunium kernel, experts pack & sandbox
./start.sh doctor

# 2. Launch interactive CLI/TUI (auto-starts Liunium.Api + ToolHost + experts-core)
./start.sh

# 3. Check kernel health, tool-layer readiness & sandbox status
./start.sh status

# 4. Switch between experts-core (5 roles) and experts-full (10 roles)
./start.sh mode experts-full
./start.sh mode experts-core

# 5. One-shot non-interactive execution
./start.sh run --prompt "Summarize this repository structure"
```

## Configure Multi-Model Providers & Failover

Inside the interactive shell:
- `/provider-add` — add any OpenAI-compatible provider (API key input is masked and never written to `agent.json` or logs) and optionally bind it to all 10 `experts-*` route purposes.
- `/models` — inspect configured providers and route candidate chains.

Config templates (no real keys):
- [config/agent.example.json](config/agent.example.json)
- [config/mcp.example.json](config/mcp.example.json)

Copy `config/mcp.example.json` to `~/.config/liunium-agent/mcp.json` (or set `LIUNIUM_AGENT_MCP_CONFIG`) to mount external stdio MCP servers into the unified v2 tool manifest (all MCP tools are high-risk & approval-gated).

## Build & Test

```bash
dotnet restore LiuniumAgent.slnx
dotnet build LiuniumAgent.slnx -c Release --no-restore
dotnet test tests/LiuniumAgent.ToolHost.Tests/LiuniumAgent.ToolHost.Tests.csproj -c Release --no-build
dotnet test tests/LiuniumAgent.E2E.Tests/LiuniumAgent.E2E.Tests.csproj -c Release --no-build
```
