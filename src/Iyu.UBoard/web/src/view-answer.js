// What the reader's page makes of an answer and of the board it answers about: the tiles an answer cites, and the questions the opening offers.

const plain = text => String(text).toLowerCase().replace(/(\d),(?=\d{3}\b)/g, '$1'); // 65,099.6 → 65099.6

// The values a tile drew that are worth finding in an answer: numbers of three digits or more, and words of three letters or more.
function telling(tile) {
  const values = tile.value !== undefined ? [tile.value] : (tile.rows ?? []).flatMap(row => Object.values(row ?? {}));
  const numbers = new Set(values.filter(value => typeof value === 'number' && Math.abs(value) >= 100).map(value => plain(value)));
  const words = new Set(values.filter(value => typeof value === 'string' && value.trim().length >= 3).map(value => plain(value).trim()));
  return { numbers: [...numbers], words: [...words] };
}

/**
 * The tiles an answer cites: those it names by title, and — when the page knows what it showed (`view`, the read_view answer) — those
 * whose drawn values it quotes: a figure's value, or two of a chart's or table's of which one is a number (names alone are shared by
 * tiles). A longer title takes its words first, so «Revenue» is not found inside «Revenue by region». In the board's order.
 */
export function citedTiles(text, document, view) {
  if (!text || !document?.parts) return [];
  let answer = plain(text);
  const parts = Object.entries(document.parts);
  const named = new Set();
  for (const [id, part] of [...parts].filter(([, part]) => typeof part.title === 'string' && part.title.trim().length >= 3).sort(([, a], [, b]) => b.title.length - a.title.length)) {
    const title = plain(part.title.trim());
    if (!answer.includes(title)) continue;
    named.add(id);
    answer = answer.split(title).join(' ');
  }
  const drawn = new Map((view?.tiles ?? []).map(tile => [tile.id, telling(tile)]));
  return parts
    .filter(([id, part]) => {
      if (named.has(id)) return true;
      const { numbers = [], words = [] } = drawn.get(id) ?? {};
      const found = numbers.filter(value => answer.includes(value)).length;
      return part.as === 'stat' ? found >= 1 : found >= 1 && found + words.filter(value => answer.includes(value)).length >= 2;
    })
    .map(([id, part]) => ({ id, title: part.title ?? id }));
}

// A chart first, then a figure, then a table, so the few questions offered are about different kinds of tile.
const RANK = kind => (String(kind).startsWith('chart.') ? 0 : kind === 'stat' ? 1 : kind === 'table' ? 2 : 3);

/** The tiles the opening's questions are made from: the ones that read data and have a title, one of each kind first. */
export function askedTiles(document) {
  const tiles = Object.values(document?.parts ?? {}).filter(part => part.title && part.of).map(part => ({ title: part.title, kind: part.as }));
  const firsts = tiles.filter((tile, at) => tiles.findIndex(other => RANK(other.kind) === RANK(tile.kind)) === at).sort((a, b) => RANK(a.kind) - RANK(b.kind));
  return [...firsts, ...tiles.filter(tile => !firsts.includes(tile))];
}
