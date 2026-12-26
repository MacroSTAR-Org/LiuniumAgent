import type { ModelFailoverEvent, ModelHealthEntry, ModelHealthSnapshot } from "../types";

export interface HealthBadgeInfo {
  label: string;
  severity: "ok" | "warn" | "error";
  coolingCount: number;
  degradedCount: number;
}

function getHealthEntries(snapshot: ModelHealthSnapshot | null | undefined): ModelHealthEntry[] {
  if (!snapshot) return [];
  const raw = snapshot as ModelHealthSnapshot & { items?: ModelHealthEntry[] };
  return Array.isArray(raw.entries) ? raw.entries : Array.isArray(raw.items) ? raw.items : [];
}

export function summarizeModelHealth(snapshot: ModelHealthSnapshot | null | undefined): HealthBadgeInfo {
  const entries = getHealthEntries(snapshot);
  const cooling = entries.filter((e) => e.is_cooling || e.status === "cooling");
  const degraded = entries.filter((e) => !e.is_cooling && e.status === "degraded");
  if (cooling.length > 0) {
    const minTtl = Math.max(0, Math.round(Math.min(...cooling.map((e) => e.remaining_cooldown_seconds ?? 0))));
    return {
      label: `${cooling.length} cooling ${minTtl}s`,
      severity: "error",
      coolingCount: cooling.length,
      degradedCount: degraded.length,
    };
  }
  if (degraded.length > 0) {
    return {
      label: `${degraded.length} degraded`,
      severity: "warn",
      coolingCount: 0,
      degradedCount: degraded.length,
    };
  }
  return { label: "ok", severity: "ok", coolingCount: 0, degradedCount: 0 };
}

export function formatHealthEntryLine(entry: ModelHealthEntry): string {
  const name = entry.provider_display_name || entry.provider_instance_id;
  const status = entry.is_cooling
    ? `COOLING ${Math.max(0, Math.round(entry.remaining_cooldown_seconds))}s`
    : (entry.status ?? "healthy").toUpperCase();
  const ratio = `${entry.consecutive_failures}/${entry.failure_threshold ?? 2}`;
  const cat = entry.last_category ? ` · ${entry.last_category}` : "";
  return `${name}/${entry.model} [${entry.protocol || "auto"}] ${status} (${ratio})${cat}`;
}

export function formatFailoverReason(evt: ModelFailoverEvent): string {
  const raw = evt as ModelFailoverEvent & { error_category?: string | null; safe_error_message?: string | null };
  const from = raw.model || raw.provider_instance_id || "primary";
  const to = raw.fallback_model ? ` → ${raw.fallback_model}` : "";
  const why = [raw.category ?? raw.error_category, raw.reason ?? raw.safe_error_message].filter(Boolean).join(": ") || raw.status || "failover";
  return `[${raw.purpose || "chat"}] ${from}${to} (${why})`;
}

export function findHealthForModel(
  snapshot: ModelHealthSnapshot | null | undefined,
  providerInstanceId: string,
  model: string,
): ModelHealthEntry | undefined {
  return getHealthEntries(snapshot).find(
    (e) => e.provider_instance_id === providerInstanceId && e.model === model,
  );
}
