import { NATIVE_GEMINI_GAP_NOTE, type ModelCatalogEntry, type ReasoningVariant } from "../types";

export interface ModelMetadata {
  id: string;
  family: string;
  contextWindow: number;
  maxOutput: number;
  inputCostPerM: number;
  outputCostPerM: number;
  capabilities: {
    toolCall: boolean;
    vision: boolean;
    reasoning: boolean;
  };
  variants: ReasoningVariant[];
  recommendedProtocol?: string;
  nativeProtocolGap?: string;
}

const REGISTRY: Array<{ pattern: RegExp; meta: Omit<ModelMetadata, "id"> }> = [
  {
    pattern: /gpt-5\.4-mini|gpt-5-mini/i,
    meta: {
      family: "openai",
      contextWindow: 400_000,
      maxOutput: 128_000,
      inputCostPerM: 0.25,
      outputCostPerM: 2.0,
      capabilities: { toolCall: true, vision: true, reasoning: true },
      variants: ["none", "low", "medium", "high"],
      recommendedProtocol: "openai-responses",
    },
  },
  {
    pattern: /gpt-5/i,
    meta: {
      family: "openai",
      contextWindow: 400_000,
      maxOutput: 128_000,
      inputCostPerM: 1.25,
      outputCostPerM: 10.0,
      capabilities: { toolCall: true, vision: true, reasoning: true },
      variants: ["none", "low", "medium", "high", "xhigh"],
      recommendedProtocol: "openai-responses",
    },
  },
  {
    pattern: /gpt-4\.1-mini/i,
    meta: {
      family: "openai",
      contextWindow: 1_047_576,
      maxOutput: 32_768,
      inputCostPerM: 0.4,
      outputCostPerM: 1.6,
      capabilities: { toolCall: true, vision: true, reasoning: false },
      variants: ["none"],
      recommendedProtocol: "openai-chat",
    },
  },
  {
    pattern: /gpt-4\.1/i,
    meta: {
      family: "openai",
      contextWindow: 1_047_576,
      maxOutput: 32_768,
      inputCostPerM: 2.0,
      outputCostPerM: 8.0,
      capabilities: { toolCall: true, vision: true, reasoning: false },
      variants: ["none"],
      recommendedProtocol: "openai-chat",
    },
  },
  {
    pattern: /(^|[-_/])(o3|o4-mini)([-_/]|$)/i,
    meta: {
      family: "openai",
      contextWindow: 200_000,
      maxOutput: 100_000,
      inputCostPerM: 1.1,
      outputCostPerM: 4.4,
      capabilities: { toolCall: true, vision: true, reasoning: true },
      variants: ["low", "medium", "high"],
      recommendedProtocol: "openai-responses",
    },
  },
  {
    pattern: /claude-opus-4/i,
    meta: {
      family: "anthropic",
      contextWindow: 200_000,
      maxOutput: 32_000,
      inputCostPerM: 15.0,
      outputCostPerM: 75.0,
      capabilities: { toolCall: true, vision: true, reasoning: true },
      variants: ["none", "low", "medium", "high"],
      recommendedProtocol: "anthropic-messages",
    },
  },
  {
    pattern: /claude-sonnet-4|claude-3-7-sonnet/i,
    meta: {
      family: "anthropic",
      contextWindow: 200_000,
      maxOutput: 64_000,
      inputCostPerM: 3.0,
      outputCostPerM: 15.0,
      capabilities: { toolCall: true, vision: true, reasoning: true },
      variants: ["none", "low", "medium", "high"],
      recommendedProtocol: "anthropic-messages",
    },
  },
  {
    pattern: /claude.*haiku/i,
    meta: {
      family: "anthropic",
      contextWindow: 200_000,
      maxOutput: 8_192,
      inputCostPerM: 0.8,
      outputCostPerM: 4.0,
      capabilities: { toolCall: true, vision: true, reasoning: false },
      variants: ["none"],
      recommendedProtocol: "anthropic-messages",
    },
  },
  {
    pattern: /deepseek-reasoner|deepseek-r1/i,
    meta: {
      family: "deepseek",
      contextWindow: 128_000,
      maxOutput: 32_000,
      inputCostPerM: 0.55,
      outputCostPerM: 2.19,
      capabilities: { toolCall: true, vision: false, reasoning: true },
      variants: ["medium", "high"],
      recommendedProtocol: "openai-chat",
    },
  },
  {
    pattern: /deepseek-chat|deepseek-v3/i,
    meta: {
      family: "deepseek",
      contextWindow: 128_000,
      maxOutput: 8_192,
      inputCostPerM: 0.27,
      outputCostPerM: 1.1,
      capabilities: { toolCall: true, vision: false, reasoning: false },
      variants: ["none"],
      recommendedProtocol: "openai-chat",
    },
  },
  {
    pattern: /gemini-2\.5-pro/i,
    meta: {
      family: "google",
      contextWindow: 1_048_576,
      maxOutput: 65_536,
      inputCostPerM: 1.25,
      outputCostPerM: 10.0,
      capabilities: { toolCall: true, vision: true, reasoning: true },
      variants: ["low", "medium", "high"],
      recommendedProtocol: "openai-chat",
      nativeProtocolGap: NATIVE_GEMINI_GAP_NOTE,
    },
  },
  {
    pattern: /gemini-2\.5-flash|gemini/i,
    meta: {
      family: "google",
      contextWindow: 1_048_576,
      maxOutput: 65_536,
      inputCostPerM: 0.3,
      outputCostPerM: 2.5,
      capabilities: { toolCall: true, vision: true, reasoning: true },
      variants: ["none", "low", "medium", "high"],
      recommendedProtocol: "openai-chat",
      nativeProtocolGap: NATIVE_GEMINI_GAP_NOTE,
    },
  },
  {
    pattern: /qwen/i,
    meta: {
      family: "qwen",
      contextWindow: 128_000,
      maxOutput: 8_192,
      inputCostPerM: 0.35,
      outputCostPerM: 1.2,
      capabilities: { toolCall: true, vision: false, reasoning: false },
      variants: ["none"],
      recommendedProtocol: "openai-chat",
    },
  },
  {
    pattern: /ollama|llama|mistral|codestral/i,
    meta: {
      family: "local",
      contextWindow: 128_000,
      maxOutput: 8_192,
      inputCostPerM: 0,
      outputCostPerM: 0,
      capabilities: { toolCall: true, vision: false, reasoning: false },
      variants: ["none"],
      recommendedProtocol: "openai-chat",
    },
  },
];

export function lookupModelMetadata(modelId: string, catalogEntry?: ModelCatalogEntry | null): ModelMetadata {
  const id = (modelId || "").trim();
  const matched = REGISTRY.find((entry) => entry.pattern.test(id));
  const base: ModelMetadata = matched
    ? { id, ...matched.meta }
    : {
        id,
        family: "custom",
        contextWindow: 128_000,
        maxOutput: 8_192,
        inputCostPerM: 0,
        outputCostPerM: 0,
        capabilities: { toolCall: true, vision: false, reasoning: false },
        variants: ["none", "low", "medium", "high"],
      };

  if (!catalogEntry) return base;
  return {
    ...base,
    contextWindow: catalogEntry.context_window ?? base.contextWindow,
    inputCostPerM: catalogEntry.input_cost_per_million ?? base.inputCostPerM,
    outputCostPerM: catalogEntry.output_cost_per_million ?? base.outputCostPerM,
    capabilities: {
      toolCall: catalogEntry.supports_tool_calls ?? base.capabilities.toolCall,
      vision: catalogEntry.supports_vision ?? base.capabilities.vision,
      reasoning: catalogEntry.supports_reasoning ?? base.capabilities.reasoning,
    },
  };
}

export function formatContextWindow(tokens: number): string {
  if (tokens >= 1_000_000) return `${(tokens / 1_000_000).toFixed(tokens % 1_000_000 === 0 ? 0 : 1)}M`;
  return `${Math.round(tokens / 1000)}k`;
}

export function formatCostPerMillion(input: number, output: number): string {
  if (input === 0 && output === 0) return "local/custom";
  const fmt = (v: number) => (v >= 1 ? `$${v.toFixed(v % 1 === 0 ? 0 : 2)}` : `$${v.toFixed(2)}`);
  return `${fmt(input)}/${fmt(output)} per 1M`;
}
