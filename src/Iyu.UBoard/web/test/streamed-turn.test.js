import test from 'node:test';
import assert from 'node:assert/strict';
import { createAssistant } from '../src/agent-loop.js';
import { eventsOf } from '../src/events.js';
import { threadAfter } from '../src/thread.js';
import { calls, makeWorld, recorder, say } from '../testkit/world.js';

const bytes = text => new TextEncoder().encode(text);
const event = (name, data) => `event: ${name}\ndata: ${JSON.stringify(data)}\n\n`;

/** A response whose body is `pieces`: strings or bytes, or a function called when the reader gets there. */
const streamed = (...pieces) => new Response(new ReadableStream({
  async pull(controller) {
    if (!pieces.length) return controller.close();
    const next = pieces.shift();
    const piece = typeof next === 'function' ? await next() : next;
    controller.enqueue(typeof piece === 'string' ? bytes(piece) : piece);
  },
}), { status: 200, headers: { 'content-type': 'text/event-stream' } });

/** The scripted world with a host that tells its turns as they happen: `before(answer, n)` is what the n-th turn says before its answer. */
function streamingWorld(model, before) {
  const world = makeWorld({ model });
  const accepts = [];
  const fetch = async (url, init = {}) => {
    const response = await world.fetch(url, init);
    if (!/\/turn$/.test(url)) return response;
    accepts.push(init.headers.accept);
    if (!init.headers.accept.includes('text/event-stream')) return response;
    const answer = await response.json();
    return streamed(...before(answer, accepts.length), event('answer', answer));
  };
  return { world, accepts, deps: extra => ({ ...world.assistantDeps(extra), fetch }) };
}

test('events are read whole however the bytes were cut, and a comment or an unfinished event is none', async () => {
  const all = bytes(`: quiet\n\n${event('delta', { text: '매출은 1,234' })}${event('answer', { ok: true })}event: delta\ndata: {"te`);
  for (const size of [1, 2, 5, 7, all.length]) {
    const pieces = [];
    for (let at = 0; at < all.length; at += size) pieces.push(all.slice(at, at + size));
    const read = [];
    for await (const found of eventsOf(streamed(...pieces).body)) read.push(found);
    assert.deepEqual(read, [{ name: 'delta', data: { text: '매출은 1,234' } }, { name: 'answer', data: { ok: true } }], `cut every ${size}`);
  }
});

test('the screen hears the words as they are written and the tool as it is named; the result is the one a turn told at once has', async () => {
  const script = () => [calls(['read_catalog', {}]), say('Revenue is 1,234.')];
  const { accepts, deps } = streamingWorld(script(), (answer, turn) =>
    turn === 1 ? [event('delta', { text: 'Let me look.' }), event('tool', { name: 'read_catalog' })] : [event('delta', { text: 'Revenue ' }), event('later', {}), event('delta', { text: 'is 1,234.' })]);
  const rec = recorder();
  const result = await createAssistant(deps({ emit: rec.emit })).send('How much?');
  const plain = await createAssistant(makeWorld({ model: script() }).assistantDeps()).send('How much?');

  assert.deepEqual(rec.ofType('draft').map(e => e.draft), [{ text: 'Let me look.' }, { label: 'Read the catalog' }, { text: 'Revenue ' }, { text: 'Revenue is 1,234.' }]);
  assert.equal(result.reply, plain.reply);
  assert.deepEqual(result.steps.map(s => [s.kind, s.state]), plain.steps.map(s => [s.kind, s.state]));
  assert.ok(accepts.every(accept => accept.startsWith('text/event-stream')));
});

test('a turn that fails after it has spoken says the failure in the words of its kind, not what was written', async () => {
  const { deps } = streamingWorld([say('never read')], () => [event('delta', { text: 'The key is' }), event('error', { error: 'guard' })]);
  const result = await createAssistant(deps()).send('Hi');
  assert.equal(result.outcome, 'error');
  assert.deepEqual({ kind: result.failure.kind, status: result.failure.status }, { kind: 'model', status: 502 });
  assert.match(result.reply, /safety check/);
  assert.doesNotMatch(result.reply, /The key is/);
});

test('a stream that ends, or breaks, before its answer is a failure and not an answer of what came', async () => {
  for (const end of [() => streamed(event('delta', { text: 'Half an ans' })), () => streamed(event('delta', { text: 'Half an ans' }), () => Promise.reject(new TypeError('network error')))]) {
    const world = makeWorld();
    const result = await createAssistant({ ...world.assistantDeps(), fetch: async () => end() }).send('Hi');
    assert.equal(result.failure.kind, 'model');
    assert.doesNotMatch(result.reply, /Half an ans/);
  }
});

test('pressing stop while the words come ends the turn as stopped', async () => {
  const stop = new AbortController();
  const world = makeWorld();
  const fetch = async () => streamed(event('delta', { text: 'A long' }), () => new Promise((_, refuse) => {
    if (stop.signal.aborted) return refuse(new DOMException('aborted', 'AbortError'));
    stop.signal.addEventListener('abort', () => refuse(new DOMException('aborted', 'AbortError')));
  }));
  const result = await createAssistant({ ...world.assistantDeps({ emit: e => e.type === 'draft' && stop.abort() }), fetch }).send('Hi', { signal: stop.signal });
  assert.equal(result.outcome, 'stopped');
});

test('what is being written leaves the thread when the step it was about comes', () => {
  const after = events => events.reduce((thread, e) => threadAfter(thread, e), []);
  const start = { type: 'turn-start', text: 'Hi' };
  const draft = { type: 'draft', draft: { label: 'Read the catalog' } };
  const step = state => ({ type: 'step', step: { id: 's1', state } });

  assert.deepEqual(after([start, draft]).at(-1).draft, { label: 'Read the catalog' });
  const done = after([start, draft, step('running'), step('done')]).at(-1);
  assert.equal(done.draft, undefined);
  assert.deepEqual(done.steps, [{ id: 's1', state: 'done' }]);
  const thread = after([start]);
  assert.equal(threadAfter(thread, { type: 'message', text: 'x' }), thread);
});
