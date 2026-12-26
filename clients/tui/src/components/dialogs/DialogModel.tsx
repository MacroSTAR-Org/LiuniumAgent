import { createMemo } from "solid-js";
import { findHealthForModel, formatContextWindow, formatCostPerMillion, lookupModelMetadata, summarizeModelHealth } from "@liunium/client";
import { useStore } from "../../context/store";
import { DialogSelect, type DialogSelectOption } from "../../ui/DialogSelect";

export function DialogModel(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();

  const options = createMemo<DialogSelectOption<{ providerId: string; model: string }>[]>(() => {
    const out: DialogSelectOption<{ providerId: string; model: string }>[] = [];
    for (const p of store.state.providers) {
      const models = Array.isArray(p.models) && p.models.length > 0 ? p.models : p.model ? [p.model] : [""];
      for (const m of models) {
        const meta = lookupModelMetadata(m);
        const h = findHealthForModel(store.state.modelHealthSnapshot, p.id, m);
        const probe = store.state.probeResults[p.id];
        const healthTag = h?.is_cooling
          ? `COOLING ${Math.round(h.remaining_cooldown_seconds)}s (${h.consecutive_failures}/${h.failure_threshold})`
          : h?.status === "degraded"
            ? `DEGRADED (${h.consecutive_failures}/${h.failure_threshold})`
            : probe?.status === "ok"
              ? `PROBE ${probe.latency_ms ?? 0}ms`
              : probe?.status === "failed"
                ? "PROBE FAIL"
                : "OK";
        const caps = [
          meta.capabilities.toolCall ? "T" : "",
          meta.capabilities.vision ? "V" : "",
          meta.capabilities.reasoning ? "R" : "",
        ].filter(Boolean).join("");
        out.push({
          id: `${p.id}:${m}`,
          label: `${p.display_name ?? p.driver}/${m || "(default)"}`,
          badge: `${String(p.protocol ?? "openai-chat")} · ${healthTag}`,
          description: `${formatContextWindow(meta.contextWindow)} ${formatCostPerMillion(meta.inputCostPerM, meta.outputCostPerM)} [${caps}]`,
          value: { providerId: p.id, model: m },
        });
      }
    }
    return out;
  });

  const healthSummary = createMemo(() => summarizeModelHealth(store.state.modelHealthSnapshot));

  return (
    <DialogSelect
      title={`Models & Health (${healthSummary().label})`}
      options={options()}
      placeholder="Search provider / model / protocol…"
      footerHint="Enter bind chat · [t] probe · [a] add · [r] routes · [x] reset · [d] del"
      width={props.width}
      height={props.height}
      onClose={props.onClose}
      onSelect={(opt) => {
        void store.saveRouteCandidates("chat", [{ provider_instance_id: opt.value.providerId, model: opt.value.model }]);
        props.onClose();
      }}
      onExtraKey={(key, cur) => {
        if (key === "a") {
          store.setEditingProviderId(null);
          store.setDialog("provider-add");
          return true;
        }
        if (key === "r") {
          store.setDialog("route-chain");
          return true;
        }
        if (key === "x") {
          void store.resetModelHealth(cur ? { provider_instance_id: cur.value.providerId, model: cur.value.model } : undefined);
          return true;
        }
        if (key === "t" && cur) {
          void store.probeProvider(cur.value.providerId, cur.value.model);
          return true;
        }
        if (key === "d" && cur) {
          void store.deleteProvider(cur.value.providerId);
          return true;
        }
        return false;
      }}
    />
  );
}
