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
  notice: "LiuniumAgent syncs magpie.base_url / magpie.model into the frozen Liunium kernel's 10 experts-* routes automatically on startup.",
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

export function connect({ gateway, model }) {
  const modelId = model && model.id ? model.id : "";
  return {
    "magpie.enabled": true,
    "magpie.base_url": gateway.v1,
    "magpie.api_key": gateway.key,
    "magpie.model": modelId
  };
}
