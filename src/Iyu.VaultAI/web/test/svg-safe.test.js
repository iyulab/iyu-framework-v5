import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cleanSvg } from '../src/svg-safe.js';

// A small element tree with the parts of the DOM cleanSvg reads, so the rules run without a browser.
function el(localName, attrs = {}, children = []) {
  const node = {
    localName,
    parent: null,
    children: [],
    attributes: Object.entries(attrs).map(([name, value]) => ({ name, localName: name.includes(':') ? name.split(':')[1] : name, value })),
    removeAttributeNode(attr) { this.attributes = this.attributes.filter(a => a !== attr); },
    remove() { this.parent.children = this.parent.children.filter(c => c !== this); },
  };
  for (const child of children) { child.parent = node; node.children.push(child); }
  return node;
}
const names = node => node.children.map(c => c.localName);
const attrs = node => Object.fromEntries(node.attributes.map(a => [a.name, a.value]));

test('script-bearing elements are removed wherever they sit', () => {
  const g = el('g', {}, [el('text'), el('script'), el('foreignObject'), el('animate'), el('set')]);
  const svg = cleanSvg(el('svg', {}, [g, el('script')]));
  assert.deepEqual(names(svg), ['g']);
  assert.deepEqual(names(g), ['text']);
});

test('event handlers and script links are removed, drawing attributes and fragment links are kept', () => {
  const a = el('a', { href: 'javascript:alert(1)', 'xlink:href': 'https://elsewhere.example' });
  const use = el('use', { href: '#marker' });
  const rect = el('rect', { onclick: 'x()', ONLOAD: 'y()', fill: '#123456', style: 'fill: url(javascript:z)', width: '10' });
  cleanSvg(el('svg', {}, [a, use, rect]));
  assert.deepEqual(attrs(a), {});
  assert.deepEqual(attrs(use), { href: '#marker' });
  assert.deepEqual(attrs(rect), { fill: '#123456', width: '10' });
});

test('a link attribute under any prefix and a scheme split by control characters are both caught', () => {
  const a = el('a', { 'x:href': 'https://elsewhere.example', fill: 'url(java\tscript:z)' });
  const b = el('a', { href: ' \n#ok' });
  cleanSvg(el('svg', {}, [a, b]));
  assert.deepEqual(attrs(a), {});
  assert.deepEqual(attrs(b), { href: ' \n#ok' });
});
