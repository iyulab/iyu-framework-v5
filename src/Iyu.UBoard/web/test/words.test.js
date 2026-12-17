// The screen's two languages: each says everything the other does, and the Korean one says it in Korean.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { pickLanguage } from '../src/language.js';
import { createAssistant } from '../src/agent-loop.js';
import { LOOP_EN, LOOP_KO } from '../src/loop-words.js';
import { SCREEN_WORDS } from '../src/screen-words.js';
import { VIEW_WORDS } from '../src/view-words.js';
import { FIRST_PATCH, badPatch, calls, makeWorld } from '../testkit/world.js';

const leaves = (value, path = '') =>
  value && typeof value === 'object' && !Array.isArray(value) ? Object.entries(value).flatMap(([key, inner]) => leaves(inner, path ? `${path}.${key}` : key)) : [[path, value]];
const shape = words => leaves(words).map(([path, value]) => `${path}:${Array.isArray(value) ? `list${value.length}` : typeof value}`).sort();

test('the language is the first one the browser asks for that the screen has', () => {
  assert.equal(pickLanguage(['ko-KR', 'en']), 'ko');
  assert.equal(pickLanguage(['en-GB', 'ko']), 'en');
  assert.equal(pickLanguage(['fr', 'ko']), 'ko');
  assert.equal(pickLanguage(['fr']), 'en');
  assert.equal(pickLanguage([]), 'en');
});

test('a word one language has, the other has too', () => {
  assert.deepEqual(shape(SCREEN_WORDS.ko), shape(SCREEN_WORDS.en));
  assert.deepEqual(shape(VIEW_WORDS.ko), shape(VIEW_WORDS.en));
});

test('no word was left in English on the Korean screen', () => {
  const left = [...leaves(SCREEN_WORDS.ko), ...leaves(VIEW_WORDS.ko)]
    .filter(([path]) => !['lang', 'locale'].includes(path))
    .flatMap(([path, value]) => [value].flat().map(text => [path, text]))
    .filter(([, text]) => typeof text === 'string' && text !== '' && !/[가-힣]/.test(text));
  assert.deepEqual(left, []);
});

test('a field the person may not read is refused in their language, by name, whatever the model was told', () => {
  const denied = { field: 'Order.Margin', reason: 'locked', message: 'Order.Margin is hidden by a read policy for your role.', alternatives: ['Order.Total'] };
  assert.match(LOOP_EN.reply.permission(denied), /hidden by a read policy.*Order\.Total/);
  const korean = LOOP_KO.reply.permission(denied);
  assert.match(korean, /Order\.Margin.*권한.*Order\.Total/);
  assert.doesNotMatch(korean, /hidden by/);
});

test('what the model is told does not follow the language of the screen', async () => {
  const told = [];
  const said = [];
  for (const words of [LOOP_EN, LOOP_KO]) {
    const world = makeWorld({ model: [
      calls(['query_data', { entity: 'Order', select: ['Nothing'], top: 5 }]),
      calls(['patch_board', { patch: FIRST_PATCH }]),
      calls(['patch_board', { patch: badPatch('mix') }]),
      calls(['patch_board', { patch: badPatch('mix2') }]),
    ] });
    const assistant = createAssistant(world.assistantDeps({ emit: () => {}, words }));
    const result = await assistant.send('Build the board.');
    said.push(result);
    told.push(world.modelRequests().map(request => request.body));
  }
  assert.ok(told[0].length >= 4, 'the turn had its rounds');
  // The reply the turn closes with is the person's: everything before it is the same.
  assert.deepEqual(told[1].slice(0, 4), told[0].slice(0, 4));
  assert.match(said[0].reply, /Nothing was saved/);
  assert.match(said[1].reply, /저장된 것이 없고/);
  for (const step of said[1].steps) assert.match(step.label, /[가-힣]/);
});
