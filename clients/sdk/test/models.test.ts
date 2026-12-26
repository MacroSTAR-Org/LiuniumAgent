import { describe, expect, test } from "bun:test";
import {
  NATIVE_GEMINI_GAP_NOTE,
  LiuniumClient,
  estimateUsageCostUsd,
  formatContextUsage,
  formatCostPerMillion,
  formatFailoverReason,
  formatHealthEntryLine,
  lookupModelMetadata,
  resolveEffectiveVariant,
  resolveRouteChain,
  summarizeModelHealth,
} from "../src";

describe("@liunium/client models helpers", () => {
  test("lookupModelMetadata provides context, pricing, capabilities, and Gemini gap", () => {
    const claude = lookupModelMetadata("claude-sonnet-4-6");
    expect(claude.contextWindow).toBe(200_000);
    expect(claude.capabilities.toolCall).toBe(true);
    expect(claude.capabilities.vision).toBe(true);
    expect(claude.capabilities.reasoning).toBe(true);
    expect(claude.recommendedProtocol).toBe("anthropic-messages");

    const gemini = lookupModelMetadata("gemini-2.5-pro");
    expect(gemini.nativeProtocolGap).toBe(NATIVE_GEMINI_GAP_NOTE);
    expect(gemini.recommendedProtocol).toBe("openai-chat");
    expect(formatCostPerMillion(gemini.inputCostPerM, gemini.outputCostPerM)).toContain("$1.25/$10");
  });

  test("resolveRouteChain and cost/context helpers work end-to-end", () => {
    const chain = resolveRouteChain(
      "chat",
      [
        {
          purpose: "chat",
          candidates: [
            { provider_instance_id: "p1", model: "gpt-5" },
            { provider_instance_id: "p2", model: "claude-sonnet-4-6" },
          ],
        },
      ],
      [
        { id: "p1", display_name: "OpenAI", protocol: "openai-responses" },
        { id: "p2", display_name: "Anthropic", protocol: "anthropic-messages" },
      ],
    );
    expect(chain.primary?.protocol).toBe("openai-responses");
    expect(chain.backups[0]?.protocol).toBe("anthropic-messages");
    expect(formatContextUsage(20_000, 200_000)).toBe("20k/200k 10%");
    expect(estimateUsageCostUsd(1_000_000, 500_000, chain.backups[0]!.meta)).toBeCloseTo(10.5, 4);
    expect(resolveEffectiveVariant(undefined, "high", "openai-responses")).toBe("high");
    expect(resolveEffectiveVariant(undefined, undefined, "openai-responses")).toBe("medium");
  });

  test("model-retry summarizes ModelHealthRegistry cooling and failover events", () => {
    const badge = summarizeModelHealth({
      entries: [
        {
          provider_instance_id: "p1",
          provider_display_name: "Primary",
          protocol: "openai-chat",
          model: "gpt-4.1",
          status: "cooling",
          is_cooling: true,
          consecutive_failures: 3,
          failure_threshold: 2,
          remaining_cooldown_seconds: 88,
          last_category: "rate_limit",
        },
      ],
      recent_failovers: [
        {
          call_id: "c1",
          purpose: "chat",
          model: "gpt-4.1",
          fallback_model: "claude-sonnet-4-6",
          category: "rate_limit",
          reason: "HTTP 429",
        },
      ],
    });
    expect(badge.severity).toBe("error");
    expect(badge.label).toBe("1 cooling 88s");
    expect(formatHealthEntryLine({
      provider_instance_id: "p1",
      provider_display_name: "Primary",
      protocol: "openai-chat",
      model: "gpt-4.1",
      status: "cooling",
      is_cooling: true,
      consecutive_failures: 3,
      failure_threshold: 2,
      remaining_cooldown_seconds: 88,
      last_category: "rate_limit",
    })).toContain("COOLING 88s");
    expect(formatFailoverReason({
      call_id: "c1",
      purpose: "chat",
      model: "gpt-4.1",
      fallback_model: "claude-sonnet-4-6",
      category: "rate_limit",
      reason: "HTTP 429",
    })).toContain("gpt-4.1 → claude-sonnet-4-6");
  });

  test("LiuniumClient sends multi-protocol provider headers, timeout, probe, and health reset", async () => {
    const seen: Array<{ url: string; method: string; body: string | null }> = [];
    const client = new LiuniumClient({
      baseUrl: "http://127.0.0.1:48730",
      hostControlToken: "tok-123",
      fetchImpl: async (input, init) => {
        seen.push({ url: String(input), method: init?.method ?? "GET", body: typeof init?.body === "string" ? init.body : null });
        return new Response(JSON.stringify({ ok: true }), { status: 200 });
      },
    });
    await client.createProvider({
      display_name: "Anthropic Prod",
      driver: "anthropic",
      protocol: "anthropic-messages",
      base_url: "https://api.anthropic.com/v1",
      model: "claude-sonnet-4-6",
      headers: { "X-Team": "core" },
      timeout_seconds: 60,
      default_variant: "high",
    });
    await client.probeProvider("p-1", "claude-sonnet-4-6");
    await client.getModelHealth();
    await client.resetModelHealth({ provider_instance_id: "p-1" });
    await client.searchSymbols("Hello", 20);

    expect(seen[0]?.url).toContain("/api/v1/model-providers");
    expect(JSON.parse(seen[0]?.body ?? "{}").protocol).toBe("anthropic-messages");
    expect(JSON.parse(seen[0]?.body ?? "{}").timeout_seconds).toBe(60);
    expect(seen[1]?.url).toContain("/api/v1/model-providers/p-1/probe");
    expect(seen[2]?.url).toContain("/api/v1/model-health");
    expect(seen[3]?.url).toContain("/api/v1/model-health/reset");
    expect(seen[4]?.url).toContain("/client/v1/fs/symbols?q=Hello&limit=20");
  });
});
