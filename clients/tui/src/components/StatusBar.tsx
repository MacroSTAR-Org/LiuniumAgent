import { createMemo } from "solid-js";
import { lookupModelMetadata, resolveRouteChain, summarizeModelHealth, formatContextUsage } from "@liunium/client";
import { useStore } from "../context/store";
import { useTheme } from "../context/theme";
import { displayWidth, truncateEnd } from "../util/layout";

export interface StatusBarProps {
  width: number;
}

export function StatusBar(props: StatusBarProps) {
  const store = useStore();
  const { tokens } = useTheme();

  const activeRoute = createMemo(() =>
    resolveRouteChain("chat", store.state.routes, store.state.providers, store.state.modelCatalog),
  );

  const modelLabel = createMemo(() => {
    const primary = activeRoute().primary;
    if (primary) {
      const pname = primary.provider?.display_name ?? primary.providerId.slice(0, 8);
      return `${pname}/${primary.model} [${primary.protocol}]`;
    }
    const first = store.state.providers[0];
    if (first?.model) return `${first.display_name ?? first.driver}/${first.model} [${first.protocol ?? "openai-chat"}]`;
    return "no-model";
  });

  const ctxLabel = createMemo(() => {
    const model = activeRoute().primary?.model ?? store.state.providers[0]?.model ?? "gpt-4.1";
    const meta = lookupModelMetadata(model);
    const used = store.state.usageInputTokens + store.state.usageOutputTokens;
    return formatContextUsage(used, meta.contextWindow);
  });

  const health = createMemo(() => summarizeModelHealth(store.state.modelHealthSnapshot));

  const leftLine = createMemo(() => {
    const parts = [
      `[${store.state.mode}]`,
      modelLabel(),
      `var:${store.state.selectedVariant}`,
      ctxLabel(),
      `$${store.state.estimatedCostUsd.toFixed(3)}`,
    ];
    return parts.join("  ");
  });

  const rightLine = createMemo(() => {
    const conn = store.state.connection === "connected" ? "● ok" : store.state.connection === "reconnecting" ? "◐ sync" : "○ off";
    const h = health().severity === "ok" ? conn : `⚠ ${health().label}  ${conn}`;
    if (props.width >= 112) return `^P Cmds  ^M Model  ^B Files  ^S Side  ^F Find  ^\` Term  ${h}`;
    if (props.width >= 90) return `^P ^M ^B ^S ^\`  ${h}`;
    return `^P ^M  ${h}`;
  });

  const formatted = createMemo(() => {
    const total = Math.max(40, props.width - 2);
    const r = rightLine();
    const maxL = Math.max(12, total - displayWidth(r) - 2);
    const l = truncateEnd(leftLine(), maxL);
    const gap = Math.max(2, total - displayWidth(l) - displayWidth(r));
    return { l, r, gap };
  });

  return (
    <box
      flexDirection="row"
      justifyContent="space-between"
      width="100%"
      height={1}
      backgroundColor={tokens().bgPanel}
      paddingLeft={1}
      paddingRight={1}
    >
      <text fg={tokens().fg}>{formatted().l}</text>
      <text fg={health().severity === "error" ? tokens().error : health().severity === "warn" ? tokens().warning : tokens().success}>
        {formatted().r}
      </text>
    </box>
  );
}
