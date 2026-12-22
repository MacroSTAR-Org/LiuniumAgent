#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$HOME/.bun/bin:$DOTNET_ROOT:$PATH"

CLI_DLL="$SCRIPT_DIR/src/LiuniumAgent.Cli/bin/Release/net11.0/liunium-agent.dll"
TOOLHOST_BIN="$SCRIPT_DIR/src/LiuniumAgent.ToolHost/bin/Release/net11.0/LiuniumAgent.ToolHost"

if [[ ! -d "$SCRIPT_DIR/clients/node_modules" ]]; then
  echo "[LiuniumAgent] Installing client workspace dependencies..."
  (cd "$SCRIPT_DIR/clients" && bun install)
fi

if [[ ! -f "$CLI_DLL" || ! -f "$TOOLHOST_BIN" ]]; then
  echo "[LiuniumAgent] Building Release binaries..."
  dotnet build "$SCRIPT_DIR/LiuniumAgent.slnx" -c Release
fi

exec dotnet "$CLI_DLL" "$@"
