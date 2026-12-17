import { useEffect, useState } from 'react';
import { checkBoard } from '@iyulab/u-board/check';
import { revisionAuthor, revisionNumber, revisionTime } from './host-api.js';
import { Tiles } from './tiles.jsx';

const when = (value, locale) => (value ? new Date(value).toLocaleString(locale, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' }) : '');

/**
 * The revisions of the board, newest first (the order the host answers in). What a person may do with one follows `can`: publishing (and so rolling back, which is publishing
 * an older revision) needs the right to publish; restoring one as the new draft needs the right to edit. Compare is reading.
 */
export function History({ revisions, current, published, can, onClose, onPublish, onRestore, onCompare, compare, words }) {
  const t = words.history;
  return (
    <div className="drawer" data-testid="drawer">
      <div style={{ display: 'flex', alignItems: 'center', marginBottom: 12 }}><b style={{ fontSize: 15 }}>{t.title}</b><span className="grow" /><button className="btn sm" data-act="closehist" onClick={onClose}>{words.close}</button></div>
      <p style={{ color: 'var(--muted)', margin: '0 0 12px', fontSize: 13 }}>
        {t.intro(can.publish)}
      </p>
      {revisions.map(row => {
        const n = revisionNumber(row);
        return (
          <div className="dr" key={n} data-rev={n}>
            <div className="h">r{n}{n === current ? <span className="pill draft">{t.draft}</span> : null}{n === published ? <span className="pill pub">{t.published}</span> : null}<span className="grow" /><span style={{ color: 'var(--faint)', fontWeight: 400, fontSize: 12 }}>{when(revisionTime(row), words.locale)}</span></div>
            <div className="s">{t.savedBy(revisionAuthor(row))}</div>
            {compare?.revision === n ? <div className="cmp" data-testid="compare">{compare.text}</div> : null}
            <div className="a">
              <button className="btn sm" data-act="compare" onClick={() => onCompare(n)}>{words.editor.compare}</button>
              {can.publish && n !== published ? <button className="btn sm" data-act="publish" data-rev={n} onClick={() => onPublish(n)}>{words.editor.publishDo(n)}</button> : null}
              {can.edit && n !== current ? <button className="btn sm" data-act="restore" onClick={() => onRestore(n)}>{t.restore}</button> : null}
            </div>
          </div>
        );
      })}
    </div>
  );
}

/**
 * The publication a reader sees: the one in force, or — when this viewer refuses it — the newest earlier one it accepts. `{ state }` is
 * loading, unpublished, published, fell-back (with `refused`) or nothing-usable; the ones that draw carry `revision` and `document`.
 */
export function usePublication(api, id, tick) {
  const [shown, setShown] = useState({ state: 'loading' });
  useEffect(() => {
    let live = true;
    (async () => {
      const published = await api.published(id);
      if (!published) return live && setShown({ state: 'unpublished' });
      const issues = checkBoard(published.document).issues;
      if (issues.length === 0) return live && setShown({ state: 'published', revision: published.revision, document: published.document });
      for (const candidate of await api.fallback(id))
        if (checkBoard(candidate.document).issues.length === 0)
          return live && setShown({ state: 'fell-back', revision: candidate.revision, refused: published.revision, document: candidate.document });
      return live && setShown({ state: 'nothing-usable', refused: published.revision });
    })();
    return () => { live = false; };
  }, [api, id, tick]);
  return shown;
}

/** What readers see: the published revision, or the newest earlier publication this viewer accepts, with a word that it is not the latest. */
export function Reader({ id, api, tick, adapters, answers, words }) {
  const t = words.history;
  const shown = usePublication(api, id, tick);
  return (
    <div className="cbody" data-testid="reader" data-reader-state={shown.state}>
      {shown.state === 'fell-back' ? (
        <div className="banner info" data-testid="fallback-banner"><span className="grow">{t.fellBack(shown.revision, shown.refused)}</span></div>
      ) : null}
      {shown.state === 'unpublished' ? <div className="empty"><h2>{t.nothingPublished}</h2><p>{t.nothingPublishedHint}</p></div> : null}
      {shown.state === 'nothing-usable' ? <div className="banner bad"><span className="grow">{t.nothingUsable(shown.refused)}</span></div> : null}
      {shown.document ? <Tiles document={shown.document} adapters={adapters} answers={answers} revision={shown.revision} words={words.tiles} /> : null}
    </div>
  );
}
