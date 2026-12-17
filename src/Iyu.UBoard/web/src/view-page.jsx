import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { createAssistant } from './agent-loop.js';
import { Chat } from './chat.jsx';
import { usePublication } from './history.jsx';
import { boardPage, publishedTurnUrl } from './host-api.js';
import { makeODataAdapter } from './odata-adapter.js';
import { readDrawn } from './render-check.js';
import { Tiles } from './tiles.jsx';
import { askedTiles, citedTiles } from './view-answer.js';
import { viewWords } from './view-words.js';

/**
 * A board as its readers see it: the publication (or the earlier one this viewer falls back to), and — when the host has an assistant —
 * a panel that only answers, about that publication. The turn goes to the publication's route, which reads the revision from the store;
 * what the person sees (the values drawn, the variables as chosen) the assistant reads with read_view. Framed by a page of the same origin,
 * it drops what only a page of its own needs.
 */
export function ViewPage({ id, access, api, endpoints, fetcher, words = viewWords() }) {
  const shown = usePublication(api, id, 0);
  const [board, setBoard] = useState(undefined); // the envelope: the board's name and what the person may do; null when it is not theirs
  const [answers, setAnswers] = useState({});
  const [thread, setThread] = useState([]);
  const [busy, setBusy] = useState(false);
  const [cited, setCited] = useState([]);
  const [values, setValues] = useState({});
  const [open, setOpen] = useState(true);
  const assistant = useRef(null);
  const stopping = useRef(null);
  const seen = useRef(undefined); // what read_view answered in the last turn: the values the answer may quote
  const valuesRef = useRef(values);
  valuesRef.current = values;
  const adaptersRef = useRef(null);
  if (!adaptersRef.current) adaptersRef.current = [makeODataAdapter((path, rows, count) => setAnswers(prev => ({ ...prev, [path]: { rows, count } })), fetcher)];
  const framed = useMemo(() => { try { return window.self !== window.top; } catch { return true; } }, []);

  useEffect(() => {
    let live = true;
    api.board(id).then(envelope => live && setBoard(envelope));
    return () => { live = false; };
  }, [api, id]);

  const emit = useCallback(event => {
    if (event.type === 'turn-start') {
      setBusy(true);
      setThread(t => [...t.map(m => ({ ...m, chips: [] })), { role: 'u', text: event.text }, { role: 'a', steps: [], text: null, chips: [] }]);
    } else if (event.type === 'step') {
      setThread(t => {
        const next = [...t];
        const at = next.length - 1;
        const steps = [...(next[at].steps ?? [])];
        const found = steps.findIndex(s => s.id === event.step.id);
        if (found >= 0) steps[found] = event.step; else steps.push(event.step);
        next[at] = { ...next[at], steps };
        return next;
      });
    }
  }, []);

  // One assistant per publication shown: its board is that revision, and its turns name it when the page fell back to an earlier one.
  const drawn = shown.document ? shown : null;
  useEffect(() => {
    assistant.current = null;
    if (!access.assistant || !drawn) return;
    const loaded = { name: board?.name ?? id, revision: drawn.revision, document: drawn.document };
    assistant.current = createAssistant({
      fetch: fetcher,
      endpoints,
      board: { id, loaded },
      emit,
      canEdit: false,
      catalog: access.catalog,
      turnUrl: publishedTurnUrl(endpoints, id, shown.state === 'fell-back' ? drawn.revision : undefined),
      readView: async () => (seen.current = await readDrawn({ document: drawn.document, revision: drawn.revision, fetcher, variables: valuesRef.current })),
    });
  }, [access, board?.name, drawn, emit, endpoints, fetcher, id, shown.state]);

  const send = useCallback(async message => {
    if (!message.trim() || !assistant.current) return;
    setCited([]);
    seen.current = undefined;
    stopping.current = new AbortController();
    const conditions = valuesRef.current;
    const result = await assistant.current.send(message, { signal: stopping.current.signal });
    const cites = result.failure ? [] : citedTiles(result.reply, drawn?.document, seen.current);
    setThread(t => {
      const next = [...t];
      const at = next.length - 1;
      next[at] = {
        ...next[at],
        text: result.failure ? words.failure(result.failure) : result.reply,
        chips: result.failure && result.failure.kind !== 'permission' ? [words.retry] : [],
        retry: message,
        failure: result.failure,
        answer: !result.failure,
        cites,
        conditions,
      };
      return next;
    });
    setCited(cites.map(cite => cite.id));
    setBusy(false);
  }, [drawn, words]);

  const onChip = useCallback(chip => {
    if (chip === words.retry) {
      const last = [...thread].reverse().find(m => m.retry);
      if (last) send(last.retry);
    } else send(chip);
  }, [send, thread, words]);

  const onCite = useCallback(part => {
    setCited([part]);
    document.querySelector(`.tile[data-id="${CSS.escape(part)}"]`)?.scrollIntoView({ behavior: 'smooth', block: 'center' });
  }, []);

  if (board === null) return <div className="empty" data-testid="missing"><h2>{words.notHere}</h2><p>{words.notHereHint}</p></div>;
  if (shown.state === 'loading' || board === undefined) return <p className="loading" role="status">…</p>;

  const chat = access.assistant && Boolean(drawn);
  const now = JSON.stringify(values);
  const opening = drawn ? { role: 'hello', text: words.hello, chips: words.starters(askedTiles(drawn.document)) } : null;
  const shownThread = [
    ...(opening ? [{ ...opening, chips: thread.length ? [] : opening.chips }] : []),
    ...thread.map(m => (m.conditions && JSON.stringify(m.conditions) !== now ? { ...m, stale: words.stale(m.conditions) } : m)),
  ];

  return (
    <div className={`view ${framed ? 'framed' : ''} ${chat && open ? '' : 'nochat'}`} lang={words.lang} data-testid="view" data-view-state={shown.state}>
      <div className="app">
        <header className="top">
          {framed ? null : <div className="logo">B</div>}
          <span className="title" data-testid="board-title">{board.name ?? id}</span>
          {drawn ? <span className="pill pub" data-testid="pill-published">{words.published(drawn.revision)}</span> : null}
          <span className="grow" />
          {chat ? (
            <button className={`btn ${open ? '' : 'primary'}`} data-act="ask" aria-pressed={open} onClick={() => setOpen(value => !value)}>{open ? words.hideAsk : words.ask}</button>
          ) : null}
        </header>
        <div className="main">
          <div className="canvas">
            <div className="cbody" data-testid="reader" data-reader-state={shown.state}>
              {shown.state === 'fell-back' ? <div className="banner info" data-testid="fallback-banner"><span className="grow">{words.fellBack(shown.revision, shown.refused)}</span></div> : null}
              {shown.state === 'nothing-usable' ? <div className="banner bad" data-testid="nothing-usable"><span className="grow">{words.nothingUsable(shown.refused)}</span></div> : null}
              {shown.state === 'unpublished' ? (
                <div className="empty" data-testid="unpublished">
                  <h2>{words.unpublished}</h2>
                  <p>{words.unpublishedHint(Boolean(board.can?.edit))}</p>
                  {board.can?.edit && !framed ? <a className="btn" href={boardPage(endpoints, id)}>{words.openEditor}</a> : null}
                </div>
              ) : null}
              {drawn ? (
                <Tiles document={drawn.document} adapters={adaptersRef.current} answers={answers} revision={drawn.revision} selected={cited} onVariables={setValues} words={words.tiles} />
              ) : null}
            </div>
          </div>
          {chat && open ? (
            <Chat
              thread={shownThread}
              revision={drawn.revision}
              busy={busy}
              canEdit={false}
              onSend={send}
              onStop={() => stopping.current?.abort()}
              onChip={onChip}
              words={words.chat}
              stepLabel={step => words.steps[step.tool] ?? step.label}
              stepDetail={words.stepDetail}
              context={words.context(drawn.revision, values)}
              onCite={onCite}
            />
          ) : null}
        </div>
      </div>
    </div>
  );
}
