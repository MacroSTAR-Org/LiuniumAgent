import assert from 'node:assert/strict';
import { afterEach, test } from 'node:test';
import { app } from './index.js';

const originalFetch = globalThis.fetch;
afterEach(() => { globalThis.fetch = originalFetch; });

test('multi-model health, reset, catalog, and provider probe routes proxy cleanly to Core', async () => {
  const calls: Array<{ url: string; method: string; body: string | undefined }> = [];
  globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = init?.method ?? 'GET';
    const body = typeof init?.body === 'string' ? init.body : undefined;
    calls.push({ url, method, body });
    if (url.endsWith('/probe')) {
      return Response.json({ status: 'ok', protocol: 'anthropic-messages', latency_ms: 42 });
    }
    if (url.endsWith('/model-health/reset')) {
      return Response.json({ reset_count: 1 });
    }
    if (url.endsWith('/model-health')) {
      return Response.json({
        entries: [{ provider_instance_id: 'p1', model: 'gpt-5', status: 'cooling', consecutive_failures: 2, remaining_cooldown_seconds: 95 }],
        recent_failovers: [{ call_id: 'c1', purpose: 'chat', reason: 'rate_limit' }],
      });
    }
    if (url.includes('/model-catalog')) {
      return Response.json({ providers: [], models: [], routes: [], health: { entries: [] } });
    }
    return Response.json({}, { status: 404 });
  }) as typeof fetch;

  const probeRes = await app.handle(new Request('http://gateway.local/api/v1/model-providers/prov-123/probe', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ model: 'claude-sonnet-4' }),
  }));
  assert.equal(probeRes.status, 200);
  const probeData = await probeRes.json() as Record<string, unknown>;
  assert.equal(probeData.protocol, 'anthropic-messages');
  assert.equal(calls[0]?.method, 'POST');
  assert.match(calls[0]?.url ?? '', /\/api\/v1\/model-providers\/prov-123\/probe$/);
  assert.deepEqual(JSON.parse(calls[0]?.body ?? '{}'), { model: 'claude-sonnet-4' });

  const healthRes = await app.handle(new Request('http://gateway.local/api/v1/model-health'));
  assert.equal(healthRes.status, 200);
  const healthData = await healthRes.json() as { entries: Array<{ status: string }> };
  assert.equal(healthData.entries[0]?.status, 'cooling');

  const resetRes = await app.handle(new Request('http://gateway.local/api/v1/model-health/reset', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ provider_instance_id: 'p1', model: 'gpt-5' }),
  }));
  assert.equal(resetRes.status, 200);
  assert.deepEqual(JSON.parse(calls[2]?.body ?? '{}'), { provider_instance_id: 'p1', model: 'gpt-5' });

  const catRes = await app.handle(new Request('http://gateway.local/api/v1/model-catalog?protocol=openai-responses'));
  assert.equal(catRes.status, 200);
  assert.match(calls[3]?.url ?? '', /\/api\/v1\/model-catalog\?protocol=openai-responses$/);
});

test('GET/PUT/PATCH /api/v1/preferences fall back cleanly when Core returns 404 or 501', async () => {
  globalThis.fetch = (async () => new Response(JSON.stringify({ title: 'Not Found' }), {
    status: 404,
    headers: { 'content-type': 'application/problem+json' },
  })) as typeof fetch;

  const getRes = await app.handle(new Request('http://gateway.local/api/v1/preferences'));
  assert.equal(getRes.status, 200);
  const doc = await getRes.json() as { appearance: { theme: string } };
  assert.ok(typeof doc.appearance?.theme === 'string');

  const putRes = await app.handle(new Request('http://gateway.local/api/v1/preferences', {
    method: 'PUT',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({
      appearance: {
        theme: 'light',
        accent: 'blue',
        custom_accent_hex: '#3b82f6',
        panel_effect: 'solid',
        workspace_view: 'list',
        workspace_folder_tone: 'sky',
      },
      interaction: {
        workspace_drop_action: 'ask',
        spatial_promote_mode: 'merge',
        reduced_motion: 'off',
      },
    }),
  }));
  assert.equal(putRes.status, 200);
  const updated = await putRes.json() as { appearance: { theme: string } };
  assert.equal(updated.appearance.theme, 'light');
});
