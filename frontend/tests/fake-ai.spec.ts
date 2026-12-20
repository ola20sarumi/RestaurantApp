import { APIRequestContext, expect, test } from '@playwright/test';

import { FAKE_AI_BASE_URL, FAKE_AI_KEY, fakeAiRequestsContaining, uniqueName } from './helpers';

// The fake AI server (tests/fake-ai.mjs) is what the AI features' e2e tests will run against, so these tests pin down
// the behaviour they rely on: the OpenAI-compatible responses, the [fake:...] instructions, and the request log.

const searchMenuTool = {
  type: 'function',
  function: {
    name: 'search_menu',
    description: 'Finds dishes on the menu',
    parameters: { type: 'object', properties: { query: { type: 'string' } }, required: ['query'] },
  },
};

type Message = { role: string; content?: string | null; tool_calls?: unknown[]; tool_call_id?: string };

function chat(request: APIRequestContext, messages: Message[], extra: object = {}, key = FAKE_AI_KEY) {
  return request.post(`${FAKE_AI_BASE_URL}chat/completions`, {
    headers: { Authorization: `Bearer ${key}` },
    data: { model: 'fake-model', messages, ...extra },
  });
}

/** Reads a streamed (SSE) response into its chunks; checks it ends with [DONE]. */
async function readStream(response: Awaited<ReturnType<typeof chat>>) {
  expect(response.headers()['content-type']).toContain('text/event-stream');
  const events = (await response.text()).split('\n\n').filter(Boolean).map((e) => e.replace(/^data: /, ''));
  expect(events.at(-1)).toBe('[DONE]');
  return events.slice(0, -1).map((e) => JSON.parse(e));
}

test.describe('Fake AI server', () => {
  test('rejects a request without the API key', async ({ request }) => {
    const response = await chat(request, [{ role: 'user', content: 'Hi' }], {}, 'wrong-key');
    expect(response.status()).toBe(401);
    expect((await response.json()).error.type).toBe('authentication_error');
  });

  test('replies predictably, in the OpenAI response format', async ({ request }) => {
    const response = await chat(request, [
      { role: 'system', content: 'You are a waiter.' },
      { role: 'user', content: 'What is good today?' },
    ]);
    expect(response.ok()).toBeTruthy();
    const body = await response.json();
    expect(body.object).toBe('chat.completion');
    expect(body.model).toBe('fake-model');
    expect(body.choices[0].message).toEqual({ role: 'assistant', content: 'Fake reply to: What is good today?' });
    expect(body.choices[0].finish_reason).toBe('stop');
    expect(body.usage.total_tokens).toBe(body.usage.prompt_tokens + body.usage.completion_tokens);
  });

  test('reads the message content when it is sent as parts', async ({ request }) => {
    const response = await chat(request, [
      { role: 'user', content: [{ type: 'text', text: '[fake:reply From parts]' }] as unknown as string },
    ]);
    expect((await response.json()).choices[0].message.content).toBe('From parts');
  });

  test('[fake:reply] sets the exact answer', async ({ request }) => {
    const response = await chat(request, [{ role: 'user', content: 'Hello [fake:reply Welcome to the restaurant!]' }]);
    expect((await response.json()).choices[0].message.content).toBe('Welcome to the restaurant!');
  });

  test('[fake:tool] calls a tool, and the tool result ends the round-trip', async ({ request }) => {
    const ask: Message = { role: 'user', content: 'Anything with rice? [fake:tool search_menu {"query":"rice"}]' };
    const first = await (await chat(request, [ask], { tools: [searchMenuTool] })).json();

    expect(first.choices[0].finish_reason).toBe('tool_calls');
    const call = first.choices[0].message.tool_calls[0];
    expect(call.type).toBe('function');
    expect(call.function.name).toBe('search_menu');
    expect(JSON.parse(call.function.arguments)).toEqual({ query: 'rice' });

    const second = await (await chat(request, [
      ask,
      first.choices[0].message,
      { role: 'tool', tool_call_id: call.id, content: '[{"name":"Jollof Rice","price":3500}]' },
    ], { tools: [searchMenuTool] })).json();
    expect(second.choices[0].finish_reason).toBe('stop');
    expect(second.choices[0].message.content).toBe('Tool search_menu returned: [{"name":"Jollof Rice","price":3500}]');
  });

  test('[fake:tool] refuses a tool the request did not offer', async ({ request }) => {
    const response = await chat(request, [{ role: 'user', content: '[fake:tool place_order {}]' }], { tools: [searchMenuTool] });
    expect(response.status()).toBe(400);
    expect((await response.json()).error.message).toContain("Tool 'place_order' was not offered");
  });

  test('[fake:error] fails with the given status', async ({ request }) => {
    const response = await chat(request, [{ role: 'user', content: '[fake:error 503]' }]);
    expect(response.status()).toBe(503);
    expect((await response.json()).error.message).toBe('Fake AI error 503');
  });

  test('[fake:delay] waits before answering', async ({ request }) => {
    const started = Date.now();
    const response = await chat(request, [{ role: 'user', content: '[fake:delay 500][fake:reply Late]' }]);
    expect(Date.now() - started).toBeGreaterThanOrEqual(500);
    expect((await response.json()).choices[0].message.content).toBe('Late');
  });

  test('streams a reply as server-sent events', async ({ request }) => {
    const response = await chat(
      request,
      [{ role: 'user', content: '[fake:reply Your jollof is on its way.]' }],
      { stream: true, stream_options: { include_usage: true } },
    );
    const chunks = await readStream(response);

    expect(chunks.every((c) => c.object === 'chat.completion.chunk')).toBeTruthy();
    const text = chunks.flatMap((c) => c.choices).map((choice) => choice.delta.content ?? '').join('');
    expect(text).toBe('Your jollof is on its way.');
    expect(chunks.at(-2).choices[0].finish_reason).toBe('stop');
    expect(chunks.at(-1).choices).toEqual([]);
    expect(chunks.at(-1).usage.total_tokens).toBeGreaterThan(0);
  });

  test('streams a tool call', async ({ request }) => {
    const response = await chat(
      request,
      [{ role: 'user', content: '[fake:tool search_menu {"query":"suya"}]' }],
      { stream: true, tools: [searchMenuTool] },
    );
    const deltas = (await readStream(response)).flatMap((c) => c.choices).flatMap((choice) => choice.delta.tool_calls ?? []);

    expect(deltas[0].function.name).toBe('search_menu');
    expect(JSON.parse(deltas.map((d) => d.function.arguments).join(''))).toEqual({ query: 'suya' });
  });

  test('logs the requests it receives, searchable by text', async ({ request }) => {
    const marker = uniqueName('Logged');
    await chat(request, [{ role: 'user', content: `Remember ${marker}` }], { tools: [searchMenuTool] });

    const logged = await fakeAiRequestsContaining(request, marker);
    expect(logged).toHaveLength(1);
    expect(logged[0].messages[0].content).toBe(`Remember ${marker}`);
    expect(logged[0].tools?.[0].function.name).toBe('search_menu');
    expect(await fakeAiRequestsContaining(request, uniqueName('Never sent'))).toEqual([]);
  });
});
