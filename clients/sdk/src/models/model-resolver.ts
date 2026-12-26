import type { ModelCatalogEntry, ModelProvider, ModelRoute, ReasoningVariant } from "../types";
import { lookupModelMetadata, type ModelMetadata } from "./models-dev";

export interface ResolvedRouteChain {
  purpose: string;
  primary: { provider?: ModelProvider; providerId: string; model: string; protocol: string; meta: ModelMetadata } | null;
  backups: Array<{ provider?: ModelProvider; providerId: string; model: string; protocol: string; meta: ModelMetadata }>;
}

export function resolveRouteChain(
  purpose: string,
  routes: ModelRoute[],
  providers: ModelProvider[],
  catalog: ModelCatalogEntry[] = [],
): ResolvedRouteChain {
  const route = routes.find((r) => r.purpose.toLowerCase() === purpose.toLowerCase());
  const byId = new Map(providers.map((p) => [p.id, p]));
  const items = (route?.candidates ?? []).map((cand) => {
    const provider = byId.get(cand.provider_instance_id);
    const model = cand.model || provider?.model || "";
    const cat = catalog.find((c) => c.provider_instance_id === cand.provider_instance_id && c.model === model) ?? null;
    return {
      provider,
      providerId: cand.provider_instance_id,
      model,
      protocol: String(provider?.protocol ?? "openai-chat"),
      meta: lookupModelMetadata(model, cat),
    };
  });
  return {
    purpose,
    primary: items[0] ?? null,
    backups: items.slice(1),
  };
}

export function estimateUsageCostUsd(
  inputTokens: number,
  outputTokens: number,
  meta: ModelMetadata,
): number {
  const inCost = (Math.max(0, inputTokens) / 1_000_000) * meta.inputCostPerM;
  const outCost = (Math.max(0, outputTokens) / 1_000_000) * meta.outputCostPerM;
  return inCost + outCost;
}

export function formatContextUsage(usedTokens: number, contextWindow: number): string {
  const safeWindow = Math.max(1, contextWindow);
  const pct = Math.min(999, Math.round((Math.max(0, usedTokens) / safeWindow) * 100));
  const fmt = (n: number) => (n >= 1000 ? `${(n / 1000).toFixed(n >= 10_000 ? 0 : 1)}k` : String(n));
  return `${fmt(usedTokens)}/${fmt(safeWindow)} ${pct}%`;
}

export function resolveEffectiveVariant(
  requested: ReasoningVariant | string | null | undefined,
  providerDefault: ReasoningVariant | string | null | undefined,
  protocol: string,
): ReasoningVariant {
  const candidate = String(requested || providerDefault || "").toLowerCase();
  if (candidate === "none" || candidate === "low" || candidate === "medium" || candidate === "high" || candidate === "xhigh") {
    return candidate;
  }
  return protocol === "openai-responses" ? "medium" : "none";
}

export function protocolSupportsReasoningParam(protocol: string): boolean {
  return protocol === "openai-chat" || protocol === "openai-responses";
}
