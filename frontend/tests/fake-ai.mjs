// A stand-in for an AI model server for the e2e tests, so AI features can be tested without a GPU, a real model or
// network access, and with answers that never change between runs. Playwright starts it on port 5056.
//
// It speaks the OpenAI-compatible Chat Completions API (POST /v1/chat/completions), which Ollama also serves, so the
// API can point its IChatClient at it in place of Ollama or a hosted provider. Plain and streamed (SSE) replies and
// tool calls are supported.
//
// Tests steer it from the last user message, so tests running in parallel never affect each other:
//   [fake:reply Hello there]                  reply with exactly "Hello there"
//   [fake:tool search_menu {"query":"rice"}]  call that tool (it must be among the request's tools) with those arguments
//   [fake:error 503]                          fail with that HTTP status
//   [fake:delay 3000]                         wait that many milliseconds first (combines with the others)
// With no instruction it replies "Fake reply to: <message>". After a tool result it replies
// "Tool <name> returned: <result>", so a tool round-trip ends instead of looping.
//
// GET /requests?contains=<text> returns the request bodies the fake received that contain <text> (the newest 500 are
// kept), to check what the API sent the model: for example that customer details never reach it.
import { createServer } from 'node:http';

const PORT = 5056;
const API_KEY = 'fake-ai-key'; // keep in sync with FAKE_AI_KEY in tests/helpers.ts
const MAX_LOGGED = 500;
const received = []; // raw request bodies, oldest first

let nextId = 1;
const newId = (prefix) => `${prefix}-fake-${nextId++}`;

function sendJson(res, status, body) {
  res.writeHead(status, { 'Content-Type': 'application/json' });
  res.end(JSON.stringify(body));
}

function sendError(res, status, message, type = 'invalid_request_error') {
  sendJson(res, status, { error: { message, type, code: status } });
}

async function readBody(req) {
  let body = '';
  for await (const chunk of req) body += chunk;
  return body;
}

/** Message content can be a string or an array of parts ({ type: 'text', text }); returns the text. */
function textOf(content) {
  if (typeof content === 'string') return content;
  if (Array.isArray(content)) return content.map((part) => part?.text ?? '').join('');
  return '';
}

/** Reads the [fake:...] instructions from a message. */
function parseInstructions(text) {
  const found = {};
  for (const [, name, arg] of text.matchAll(/\[fake:(\w+)\s*([^\]]*)\]/g)) found[name] = arg.trim();
  return found;
}

/** Rough token count, so usage figures are present and stable. */
const countTokens = (text) => Math.max(1, Math.ceil(text.length / 4));

/** Works out the assistant's answer: { content } or { toolCall: { name, arguments } }, or { error: { status, message } }. */
function decide(request) {
  const messages = Array.isArray(request.messages) ? request.messages : [];
  const last = messages.at(-1);
  if (!last) return { error: { status: 400, message: "'messages' must not be empty" } };

  if (last.role === 'tool') {
    const call = messages.flatMap((m) => m.tool_calls ?? []).find((c) => c.id === last.tool_call_id);
    return { content: `Tool ${call?.function?.name ?? 'unknown'} returned: ${textOf(last.content)}` };
  }

  const text = textOf(last.content);
  const fake = parseInstructions(text);

  if (fake.error !== undefined) {
    const status = Number(fake.error) || 500;
    return { error: { status, message: `Fake AI error ${status}` } };
  }
  if (fake.tool !== undefined) {
    const [, name, args = '{}'] = fake.tool.match(/^(\S+)\s*(.*)$/s) ?? [];
    const offered = (request.tools ?? []).map((t) => t.function?.name);
    if (!name || !offered.includes(name)) {
      return { error: { status: 400, message: `Tool '${name}' was not offered; tools: ${offered.join(', ') || 'none'}` } };
    }
    try {
      JSON.parse(args);
    } catch {
      return { error: { status: 400, message: `Tool arguments are not JSON: ${args}` } };
    }
    return { toolCall: { name, arguments: args } };
  }
  if (fake.reply !== undefined) return { content: fake.reply };
  return { content: `Fake reply to: ${text}` };
}

function usageFor(request, answer) {
  const prompt = countTokens(JSON.stringify(request.messages ?? []));
  const completion = countTokens(answer.content ?? JSON.stringify(answer.toolCall));
  return { prompt_tokens: prompt, completion_tokens: completion, total_tokens: prompt + completion };
}

function sendCompletion(res, request, answer) {
  const toolCalls = answer.toolCall
    ? [{ id: newId('call'), type: 'function', function: answer.toolCall }]
    : undefined;
  sendJson(res, 200, {
    id: newId('chatcmpl'),
    object: 'chat.completion',
    created: Math.floor(Date.now() / 1000),
    model: request.model ?? 'fake-model',
    choices: [{
      index: 0,
      message: { role: 'assistant', content: answer.content ?? null, ...(toolCalls && { tool_calls: toolCalls }) },
      finish_reason: toolCalls ? 'tool_calls' : 'stop',
    }],
    usage: usageFor(request, answer),
  });
}

/** Streams the answer as server-sent events, a few words per chunk, like a real model. */
function streamCompletion(res, request, answer) {
  const base = { id: newId('chatcmpl'), object: 'chat.completion.chunk', created: Math.floor(Date.now() / 1000), model: request.model ?? 'fake-model' };
  const send = (choices, extra = {}) => res.write(`data: ${JSON.stringify({ ...base, choices, ...extra })}\n\n`);
  res.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache', Connection: 'keep-alive' });

  send([{ index: 0, delta: { role: 'assistant', content: '' }, finish_reason: null }]);
  if (answer.toolCall) {
    const call = { index: 0, id: newId('call'), type: 'function', function: { name: answer.toolCall.name, arguments: '' } };
    send([{ index: 0, delta: { tool_calls: [call] }, finish_reason: null }]);
    send([{ index: 0, delta: { tool_calls: [{ index: 0, function: { arguments: answer.toolCall.arguments } }] }, finish_reason: null }]);
  } else {
    for (const piece of answer.content.match(/\S+\s*|\s+/g) ?? []) {
      send([{ index: 0, delta: { content: piece }, finish_reason: null }]);
    }
  }
  send([{ index: 0, delta: {}, finish_reason: answer.toolCall ? 'tool_calls' : 'stop' }]);
  if (request.stream_options?.include_usage) send([], { usage: usageFor(request, answer) });
  res.end('data: [DONE]\n\n');
}

createServer(async (req, res) => {
  const url = new URL(req.url, `http://localhost:${PORT}`);
  const authorized = req.headers.authorization === `Bearer ${API_KEY}`;

  if (url.pathname === '/health') return sendJson(res, 200, { ok: true });

  if (req.method === 'GET' && url.pathname === '/requests') {
    const contains = url.searchParams.get('contains') ?? '';
    return sendJson(res, 200, received.filter((body) => body.includes(contains)).map((body) => JSON.parse(body)));
  }

  if (req.method === 'GET' && url.pathname === '/v1/models') {
    if (!authorized) return sendError(res, 401, 'Invalid API key', 'authentication_error');
    return sendJson(res, 200, { object: 'list', data: [{ id: 'fake-model', object: 'model', owned_by: 'fake-ai' }] });
  }

  if (req.method === 'POST' && url.pathname === '/v1/chat/completions') {
    if (!authorized) return sendError(res, 401, 'Invalid API key', 'authentication_error');
    const body = await readBody(req);
    let request;
    try {
      request = JSON.parse(body);
    } catch {
      return sendError(res, 400, 'Request body is not JSON');
    }
    received.push(body);
    if (received.length > MAX_LOGGED) received.shift();

    const lastText = textOf(request.messages?.at(-1)?.content);
    const delay = Number(parseInstructions(lastText).delay);
    if (delay > 0) await new Promise((resolve) => setTimeout(resolve, delay));

    const answer = decide(request);
    if (answer.error) return sendError(res, answer.error.status, answer.error.message);
    return request.stream ? streamCompletion(res, request, answer) : sendCompletion(res, request, answer);
  }

  sendError(res, 404, 'Not found');
}).listen(PORT, () => console.log(`Fake AI listening on http://localhost:${PORT}`));
