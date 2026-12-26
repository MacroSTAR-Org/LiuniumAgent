import { For, Show, createSignal } from "solid-js";
import { useKeyboard } from "@opentui/solid";
import { HTTP_PROTOCOLS, NATIVE_GEMINI_GAP_NOTE, REASONING_VARIANTS, type ReasoningVariant } from "@liunium/client";
import { useStore } from "../../context/store";
import { useTheme } from "../../context/theme";
import { truncateEnd } from "../../util/layout";

export function DialogProviderEditor(props: { width: number; height: number; onClose: () => void }) {
  const store = useStore();
  const { tokens } = useTheme();
  const [tab, setTab] = createSignal<"http" | "harness">("http");
  const [fieldIdx, setFieldIdx] = createSignal(0);
  const [name, setName] = createSignal("Custom Provider");
  const [protocolIdx, setProtocolIdx] = createSignal(0);
  const [baseUrl, setBaseUrl] = createSignal("https://api.openai.com/v1");
  const [model, setModel] = createSignal("gpt-4.1");
  const [apiKeyEnv, setApiKeyEnv] = createSignal("");
  const [headersRaw, setHeadersRaw] = createSignal("");
  const [timeoutSec, setTimeoutSec] = createSignal("120");
  const [variantIdx, setVariantIdx] = createSignal(2);
  const [status, setStatus] = createSignal("");

  const fields = [
    { key: "name", label: "Display Name", get: name, set: setName },
    { key: "protocol", label: "Protocol (←/→)", get: () => HTTP_PROTOCOLS[protocolIdx()]!, set: () => {} },
    { key: "base_url", label: "Base URL", get: baseUrl, set: setBaseUrl },
    { key: "model", label: "Model", get: model, set: setModel },
    { key: "headers", label: "Headers (k=v,k2=v2)", get: headersRaw, set: setHeadersRaw },
    { key: "timeout", label: "Timeout sec (5-600)", get: timeoutSec, set: setTimeoutSec },
    { key: "variant", label: "Default Variant (←/→)", get: () => REASONING_VARIANTS[variantIdx()]!, set: () => {} },
    { key: "key", label: "API Key (stored 0600)", get: apiKeyEnv, set: setApiKeyEnv },
  ];

  const isGemini = () => /gemini|generativelanguage/i.test(`${baseUrl()} ${model()} ${name()}`);

  useKeyboard((evt) => {
    if (evt.name === "escape") {
      props.onClose();
      return;
    }
    if (evt.name === "tab") {
      const next = tab() === "http" ? "harness" : "http";
      setTab(next);
      if (next === "harness") void store.discoverHarnesses();
      return;
    }
    if (tab() === "harness") {
      if (evt.name === "return" || evt.name === "enter") {
        const cand = store.state.harnessCandidates[0];
        if (cand) {
          void store.connectHarness({
            driver: cand.driver,
            binary_path: cand.binary_path,
            protocol: cand.channels?.[0]?.protocol ?? "acp",
            display_name: cand.display_name,
          });
          props.onClose();
        }
      }
      return;
    }
    if (evt.name === "up") setFieldIdx((i) => Math.max(0, i - 1));
    else if (evt.name === "down") setFieldIdx((i) => Math.min(fields.length - 1, i + 1));
    else if (evt.name === "left" || evt.name === "right") {
      const d = evt.name === "right" ? 1 : -1;
      if (fieldIdx() === 1) setProtocolIdx((i) => (i + d + HTTP_PROTOCOLS.length) % HTTP_PROTOCOLS.length);
      if (fieldIdx() === 6) setVariantIdx((i) => (i + d + REASONING_VARIANTS.length) % REASONING_VARIANTS.length);
    } else if (evt.name === "return" || evt.name === "enter") {
      const headers: Record<string, string> = {};
      for (const pair of headersRaw().split(",")) {
        const [k, v] = pair.split("=");
        if (k?.trim() && v?.trim()) headers[k.trim()] = v.trim();
      }
      const parsedTimeout = Number.parseInt(timeoutSec(), 10);
      void store.addProvider({
        display_name: name().trim() || "Provider",
        driver: HTTP_PROTOCOLS[protocolIdx()] === "anthropic-messages" ? "anthropic" : "openai",
        protocol: HTTP_PROTOCOLS[protocolIdx()],
        base_url: baseUrl().trim(),
        model: model().trim(),
        api_key: apiKeyEnv().trim() || undefined,
        headers: Object.keys(headers).length > 0 ? headers : undefined,
        timeout_seconds: Number.isFinite(parsedTimeout) ? Math.max(5, Math.min(600, parsedTimeout)) : 120,
        default_variant: REASONING_VARIANTS[variantIdx()] as ReasoningVariant,
        bindAll: false,
      }).then(() => props.onClose()).catch((e) => setStatus(String(e)));
    } else if (evt.name === "backspace") {
      const f = fields[fieldIdx()];
      if (f && f.key !== "protocol" && f.key !== "variant") f.set(f.get().slice(0, -1));
    } else if (!evt.ctrl && !evt.meta && evt.name && evt.name.length === 1) {
      const f = fields[fieldIdx()];
      if (f && f.key !== "protocol" && f.key !== "variant") f.set(f.get() + evt.name);
    }
  });

  const innerW = Math.max(28, props.width - 4);

  return (
    <box flexDirection="column" width={props.width} height={props.height} backgroundColor={tokens().bgPanel} border borderColor={tokens().borderActive} paddingLeft={1} paddingRight={1}>
      <box flexDirection="row" justifyContent="space-between" width="100%">
        <text fg={tokens().accent}>{tab() === "http" ? "[HTTP API]  Harness" : " HTTP API  [Harness]"}</text>
        <text fg={tokens().fgMuted}>Tab switch · Esc</text>
      </box>
      <Show
        when={tab() === "http"}
        fallback={
          <box flexDirection="column" flexGrow={1}>
            <text fg={tokens().fgMuted}>Protocols: acp / opencode-serve / headless-cli / tui</text>
            <For each={store.state.harnessCandidates.slice(0, 6)}>
              {(c) => <text fg={tokens().fg}>{truncateEnd(`• ${c.display_name} (${c.driver}) ${c.binary_path ?? ""}`, innerW)}</text>}
            </For>
            <Show when={store.state.harnessCandidates.length === 0}>
              <text fg={tokens().fgMuted}>No local harness binaries detected.</text>
            </Show>
          </box>
        }
      >
        <box flexDirection="column" flexGrow={1}>
          <For each={fields}>
            {(f, idx) => (
              <box backgroundColor={idx() === fieldIdx() ? tokens().bgSelected : undefined} width="100%">
                <text fg={idx() === fieldIdx() ? tokens().fg : tokens().fgMuted}>
                  {truncateEnd(`${f.label}: ${f.key === "key" && f.get() ? "●".repeat(Math.min(8, f.get().length)) : f.get()}`, innerW)}
                </text>
              </box>
            )}
          </For>
          <Show when={isGemini()}>
            <text fg={tokens().warning}>{truncateEnd(NATIVE_GEMINI_GAP_NOTE, innerW)}</text>
          </Show>
          <Show when={status()}>
            <text fg={tokens().error}>{truncateEnd(status(), innerW)}</text>
          </Show>
        </box>
      </Show>
      <text fg={tokens().fgMuted}>↑/↓ field · ←/→ cycle · Enter save (0600 cred vault)</text>
    </box>
  );
}
