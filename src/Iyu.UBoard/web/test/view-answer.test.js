import test from 'node:test';
import assert from 'node:assert/strict';
import { askedTiles, citedTiles } from '../src/view-answer.js';

const document = {
  parts: {
    revenue: { as: 'stat', of: 'totals', show: 'Revenue', title: 'Revenue' },
    byRegion: { as: 'chart.bar', of: 'regions', title: 'Revenue by region' },
    top: { as: 'chart.bar', of: 'products', title: 'Top 5 products' },
    latest: { as: 'table', of: 'recent', title: 'Latest orders' },
    note: { as: 'label', text: 'Hi' },
  },
};
const view = {
  tiles: [
    { id: 'revenue', value: 301912.7 },
    { id: 'byRegion', rows: [{ RegionName: 'Central', Revenue: 65099.6 }, { RegionName: 'West', Revenue: 62752.3 }] },
    { id: 'top', rows: [{ ProductName: 'Delta Max', Revenue: 55173 }] },
  ],
};

test('an answer cites the tiles it names, and the ones whose drawn values it quotes', () => {
  const cited = citedTiles('가장 높은 지역은 Central 로, 65,099.6 입니다. 총 매출은 301,912.7 입니다.', document, view).map(tile => tile.id);
  assert.deepEqual(cited, ['revenue', 'byRegion']);
  assert.deepEqual(citedTiles('See "Latest orders".', document).map(tile => tile.id), ['latest'], 'by title, without knowing the values');
  assert.deepEqual(citedTiles('Delta Max sold well.', document, view), [], 'one value of a chart is not enough to say it was the source');
  assert.deepEqual(citedTiles('', document, view), []);
  const shared = { tiles: [...view.tiles, { id: 'latest', rows: [{ RegionName: 'Central', ProductName: 'Delta Max', Total: 192.85 }] }] };
  assert.deepEqual(citedTiles('"Revenue by region": Central 65,099.6, then Delta Max.', document, shared).map(tile => tile.id), ['byRegion'],
    'a title inside a longer one is not named, and names a table shares are not its numbers');
});

test('the opening asks about a chart, a figure and a table before a second of any kind', () => {
  assert.deepEqual(askedTiles(document).map(tile => tile.title), ['Revenue by region', 'Revenue', 'Latest orders', 'Top 5 products']);
});
