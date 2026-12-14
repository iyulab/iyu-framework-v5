import test from 'node:test';
import assert from 'node:assert/strict';
import { currentBlocks } from '../src/blocks.js';

const fence = (lang, body) => '```' + lang + '\n' + body + '\n```';

test('a chart of an older report becomes the chart block, with its properties as they were', () => {
  const properties = { type: 'bar', data: { labels: ['A'], datasets: [{ label: 'n', data: [1] }] } };
  const out = currentBlocks('before\n' + fence('view-json', JSON.stringify({ tag: 'u-chart-view', properties })) + '\nafter');
  assert.equal(out, 'before\n' + fence('block-json', JSON.stringify({ tag: 'u-chart-block', properties }, null, 2)) + '\nafter');
});

test('a diagram of an older report becomes a declart fence holding its declaration', () => {
  const declaration = { kind: 'flow', view: 'cycle', title: 'T', items: [{ label: 'a' }, { label: 'b' }] };
  const out = currentBlocks(fence('view-json', JSON.stringify({ tag: 'u-declart-view', properties: { declaration } })));
  assert.equal(out, fence('declart', JSON.stringify(declaration, null, 2)));
});

test('every older fence of a report is rewritten, and the text between them is kept', () => {
  const chart = fence('view-json', JSON.stringify({ tag: 'u-chart-view', properties: { type: 'pie', data: {} } }));
  const out = currentBlocks(`# R\n\n${chart}\n\ntext\n\n${chart}\n`);
  assert.equal(out.match(/```block-json/g).length, 2);
  assert.ok(out.includes('\n\ntext\n\n'));
  assert.ok(!out.includes('view-json'));
});

test('a fence that is not JSON, or names a tag the viewer never drew, is left as it is', () => {
  const broken = fence('view-json', '{ "tag": "u-chart-view", ');
  const unknown = fence('view-json', JSON.stringify({ tag: 'u-map-view', properties: {} }));
  assert.equal(currentBlocks(broken), broken);
  assert.equal(currentBlocks(unknown), unknown);
});

test('a report in the current form is not changed', () => {
  const text = '# R\n\n' + fence('block-json', '{"tag":"u-chart-block","properties":{}}') + '\n\n' + fence('declart', '{"kind":"tier"}');
  assert.equal(currentBlocks(text), text);
});
