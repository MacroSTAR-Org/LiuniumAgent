import fs from "node:fs";
import os from "node:os";
import path from "node:path";

export const agent = {
  id: "liunium-agent",
  name: "LiuniumAgent",
  aliases: ["liunium", "la"],
  config: "~/.config/liunium-agent/agent.json",
  dir: "~/.config/liunium-agent",
  format: "json",
  model: "magpie.model",
  ua: ["LiuniumAgent", "Liunium"],
  effort: true,
  notice: "LiuniumAgent syncs magpie.base_url / magpie.model into the frozen Liunium kernel's 10 experts-* routes automatically on startup. The gateway key is stored in 0600 ~/.config/liunium-agent/magpie-key (never in agent.json).",
  settings: [
    {
      key: "mode",
      label: "Default expert roster mode",
      labels: { zh: "默认专家班底模式" },
      type: "choice",
      options: [
        { value: "experts-core", label: "experts-core (5 roles)" },
        { value: "experts-full", label: "experts-full (10 roles)" }
      ],
      default: "experts-core",
      path: "default_mode"
    }
  ]
};

function persistGatewayKey(apiKey) {
  if (!apiKey || typeof apiKey !== "string" || !apiKey.trim()) return;
  const dataRoot = process.env.LIUNIUM_AGENT_HOME || path.join(os.homedir(), ".config", "liunium-agent");
  fs.mkdirSync(dataRoot, { recursive: true });
  const keyFile = path.join(dataRoot, "magpie-key");
  const tmpFile = `${keyFile}.${process.pid}.${Date.now()}.tmp`;
  const fd = fs.openSync(tmpFile, "w", 0o600);
  try {
    fs.writeFileSync(fd, apiKey.trim(), "utf8");
    fs.fsyncSync(fd);
  } finally {
    fs.closeSync(fd);
  }
  fs.renameSync(tmpFile, keyFile);
  try { fs.chmodSync(keyFile, 0o600); } catch {}
}

export function connect({ gateway, model }) {
  const modelId = model && model.id ? model.id : "";
  if (gateway && gateway.key) {
    persistGatewayKey(gateway.key);
  }
  return {
    "magpie.enabled": true,
    "magpie.base_url": gateway.v1,
    "magpie.api_key_env": "LIUNIUM_MAGPIE_API_KEY",
    "magpie.model": modelId
  };
}
