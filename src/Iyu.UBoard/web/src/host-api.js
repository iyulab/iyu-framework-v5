// The page's way to the host. Where the board routes are is the server's to say: it writes the routes' prefix (and, on a board's own
// page, the board's id) into the page it serves. Every request is the same origin's, carrying whatever sign-in the host uses (a cookie),
// so the page holds no identity of its own.

const meta = name => document.querySelector(`meta[name="${name}"]`)?.getAttribute('content') ?? undefined;

/** What the server wrote into the page: the routes' prefix, the board this page is for (none on the list), and whether it is the reader's page. */
export function pageConfig(read = meta) {
  return {
    prefix: (read('uboard-prefix') ?? '/uboard').replace(/\/+$/, ''),
    board: read('uboard-board') || undefined,
    view: read('uboard-view') === 'published',
  };
}

/** Where the host serves what the screen asks of it. */
export const endpointsFor = prefix => ({ catalog: `${prefix}/catalog`, boards: `${prefix}/boards`, access: `${prefix}/access`, screen: `${prefix}/ui` });

/** The address of a board's page. An id is one path segment, whatever characters it holds. */
export const boardPage = (endpoints, id) => `${endpoints.screen}/boards/${encodeURIComponent(id)}`;

/** The address of a board's reader page: the publication, and the assistant only to answer. */
export const viewPage = (endpoints, id) => `${endpoints.screen}/view/${encodeURIComponent(id)}`;

/** Where the turn on a board's publication goes; `revision` names an earlier publication the page fell back to. */
export const publishedTurnUrl = (endpoints, id, revision) =>
  `${endpoints.boards}/${encodeURIComponent(id)}/published/turn${revision === undefined ? '' : `?revision=${revision}`}`;

/** A new board's id from the name the person typed: words and digits joined by dashes, with a short random tail so two boards of one name do not meet. */
export function newBoardId(name, random = Math.random) {
  const words = name.toLowerCase().normalize('NFKD').replace(/[̀-ͯ]/g, '').replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);
  return `${words || 'board'}-${Math.floor(random() * 0x10000).toString(16).padStart(4, '0')}`;
}

/** The header of the board list that names where the next page starts; the host leaves it out when there is no next page. */
export const NEXT_SKIP_HEADER = 'X-UBoard-Next-Skip';

const read = async response => (response.ok && response.status !== 204 ? response.json() : null);
const pick = (object, name) => object?.[name] ?? object?.[name[0].toUpperCase() + name.slice(1)];

/** `fetcher(url, init)` is the page's fetch (a test hands in its own). */
export function makeApi(fetcher, endpoints) {
  const board = id => `${endpoints.boards}/${encodeURIComponent(id)}`;
  return {
    /** `{ create, assistant, catalog, dataRoot }`: what the caller may do at all and what the host has switched on. Closed (nothing offered) when the host does not answer. */
    access: async () => {
      const answer = await read(await fetcher(endpoints.access));
      return { create: Boolean(pick(answer, 'create')), assistant: Boolean(pick(answer, 'assistant')), catalog: Boolean(pick(answer, 'catalog')), dataRoot: pick(answer, 'dataRoot') };
    },
    /**
     * One page of the boards the person may open: `{ items, next }`. `next` is the offset to ask for the following page from, and is
     * `null` only when the host has nothing more to look at — a short page, even an empty one, that carries it is not the end.
     */
    list: async ({ skip = 0, take = 100 } = {}) => {
      const response = await fetcher(`${endpoints.boards}?skip=${skip}&take=${take}`);
      const items = (await read(response)) ?? [];
      const next = Number.parseInt(response.headers?.get?.(NEXT_SKIP_HEADER) ?? '', 10);
      return { items, next: Number.isInteger(next) && next >= 0 ? next : null };
    },
    /** Renames a board: `{ status, board }` — 200 with the board, 403 when the person may not edit it, 404 when it is gone, 400 for a name the host refuses. */
    rename: async (id, name) => {
      const response = await fetcher(`${board(id)}/name?name=${encodeURIComponent(name)}`, { method: 'PUT' });
      return { status: response.status, board: response.ok ? await response.json() : null };
    },
    /** Deletes a board with its whole history: `{ status }` — 204 when it is gone, 403 when the person may not delete it, 404 when it was not there. */
    remove: async id => ({ status: (await fetcher(board(id), { method: 'DELETE' })).status }),
    board: async id => {
      const response = await fetcher(board(id));
      return response.status === 404 ? null : read(response);
    },
    revisions: async id => (await read(await fetcher(`${board(id)}/revisions`))) ?? [],
    revision: async (id, number) => read(await fetcher(`${board(id)}/revisions/${number}`)),
    published: async id => read(await fetcher(`${board(id)}/published`)),
    fallback: async id => (await read(await fetcher(`${board(id)}/fallback`))) ?? [],
    /** Makes a board: `{ status, board }` — 201 with the board, 409 when the id is taken, 403 when the person may not make boards. */
    create: async (id, name, document) => {
      const response = await fetcher(`${board(id)}?name=${encodeURIComponent(name)}`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(document) });
      return { status: response.status, board: response.ok ? await response.json() : null };
    },
    /** Resolves to the host's answer — `{ status, line }`; a refusal (403) is told, not thrown. */
    publish: async (id, number) => {
      const response = await fetcher(`${board(id)}/publish?revision=${number}`, { method: 'POST' });
      return { status: response.status, line: response.ok ? await response.json() : null };
    },
    // A save that goes through no store: what an import or another client does. Used to restore an old revision as the new draft.
    save: async (id, document, expected) => {
      const response = await fetcher(`${board(id)}?expected=${expected}`, { method: 'PUT', headers: { 'content-type': 'application/json' }, body: JSON.stringify(document) });
      return { status: response.status, board: response.status === 403 ? null : await response.json() };
    },
  };
}

export const revisionNumber = row => pick(row, 'revision');
export const revisionTime = row => pick(row, 'createdAt');
export const revisionAuthor = row => pick(row, 'createdBy');
