import { useEffect, useRef, useState } from 'react';
import { emptyBoard } from '@iyulab/u-board/check';
import { boardPage, newBoardId, viewPage } from './host-api.js';
import { addPage, readUntilSome } from './list-paging.js';

/** How many boards the list asks the host for at a time. */
export const LIST_PAGE = 50;

const stop = event => event.stopPropagation();

/** The boards the person may open, each with what they may do to it; a button for a new one only when the host lets them make one, and for a board a menu with what the host lets them do to it. */
export function BoardList({ access, api, endpoints, words }) {
  const t = words.list;
  const [boards, setBoards] = useState(null);
  const [next, setNext] = useState(null); // where the host says the next page starts; null when it has nothing more to look at. A short page is not the end: only this says so.
  const [loadingMore, setLoadingMore] = useState(false);
  const [dialog, setDialog] = useState(null); // { kind: 'new' } | { kind: 'rename' | 'delete', board }
  const more = next !== null;
  useEffect(() => {
    let live = true;
    readUntilSome(api, { skip: 0, take: LIST_PAGE }).then(page => {
      if (!live) return;
      setBoards(page.items);
      setNext(page.next);
    });
    return () => { live = false; };
  }, [api]);

  const showMore = async () => {
    setLoadingMore(true);
    const page = await readUntilSome(api, { skip: next, take: LIST_PAGE });
    setBoards(current => addPage(current, page.items));
    setNext(page.next);
    setLoadingMore(false);
  };

  const create = access.create;
  const open = address => { location.assign(address); };
  // A board is made when the dialog is confirmed — an empty one, which the host's rules then give to the person who made it — and then opened.
  // An id someone else took is tried again with another tail; a refusal is said in the dialog.
  const start = async name => {
    const trimmed = name.trim();
    if (!trimmed) return t.needsName;
    for (let attempt = 0; attempt < 3; attempt++) {
      const id = newBoardId(trimmed);
      const { status } = await api.create(id, trimmed, emptyBoard('grid'));
      if (status === 201) return location.assign(boardPage(endpoints, id));
      if (status === 403) return t.mayNotMake;
      if (status !== 409) return t.notMade(status);
    }
    return t.nameTaken;
  };

  // The host decides; what comes back is what the list then shows. A board that is gone is gone from the list too, whatever was asked.
  const rename = async (board, name) => {
    const trimmed = name.trim();
    if (!trimmed) return t.needsName;
    const { status, board: renamed } = await api.rename(board.id, trimmed);
    if (status === 200) {
      setBoards(current => current.map(row => (row.id === board.id ? { ...row, name: renamed?.name ?? trimmed } : row)));
      return setDialog(null);
    }
    if (status === 403) return t.mayNotRename;
    if (status === 404) { setBoards(current => current.filter(row => row.id !== board.id)); return t.gone; }
    return t.notRenamed(status);
  };
  const remove = async board => {
    const { status } = await api.remove(board.id);
    if (status === 204 || status === 404) {
      setBoards(current => current.filter(row => row.id !== board.id));
      return setDialog(null);
    }
    if (status === 403) return t.mayNotDelete;
    return t.notDeleted(status);
  };

  return (
    <div className="listpage" data-testid="board-list">
      <header className="top">
        <div className="logo">B</div>
        <span className="title">{t.title}</span>
        <span className="grow" />
        {create ? <button className="btn primary" data-act="newboard" onClick={() => setDialog({ kind: 'new' })}>＋ {t.newBoard}</button> : null}
      </header>
      <div className="list">
        <div className="sub" data-testid="list-sub">
          {t.intro(access)}
        </div>
        {boards === null ? <p role="status">{words.loading}</p> : boards.length === 0 && more ? null : boards.length === 0 ? (
          <div className="tile empty" style={{ minHeight: 300 }} data-testid="no-boards">
            <div>
              <h2 style={{ fontSize: 17 }}>{t.none}</h2>
              <p style={{ margin: '0 0 12px', color: 'var(--muted)' }}>{t.noneHint(access)}</p>
              {create ? <button className="btn primary" data-act="newboard" onClick={() => setDialog({ kind: 'new' })}>＋ {t.newBoard}</button> : null}
            </div>
          </div>
        ) : (
          <table className="btbl">
            <thead><tr><th>{words.name}</th><th>{t.createdBy}</th><th>{t.updated}</th><th>{t.latest}</th><th>{t.published}</th><th>{t.access}</th><th aria-label={t.actions} /></tr></thead>
            <tbody>
              {boards.map(board => {
                const can = board.can ?? {};
                const address = can.viewDraft ? boardPage(endpoints, board.id) : viewPage(endpoints, board.id);
                return (
                  <tr key={board.id} data-board={board.id} tabIndex={0} onClick={() => open(address)} onKeyDown={event => { if (event.key === 'Enter' && event.target === event.currentTarget) open(address); }}>
                    <td><a href={address} onClick={stop}><b>{board.name}</b></a></td>
                    <td data-col="created-by">{board.createdBy ?? <span style={{ color: 'var(--faint)' }}>—</span>}</td>
                    <td data-col="updated">{board.updatedAt ? <time dateTime={board.updatedAt} title={board.updatedBy ? t.updatedBy(board.updatedBy) : undefined}>{new Date(board.updatedAt).toLocaleString(words.locale)}</time> : <span style={{ color: 'var(--faint)' }}>—</span>}</td>
                    <td>{board.revision ? `r${board.revision}` : <span style={{ color: 'var(--faint)' }}>{can.viewDraft ? t.empty : '—'}</span>}</td>
                    <td>{board.publishedRevision ? `r${board.publishedRevision}` : <span style={{ color: 'var(--faint)' }}>{t.notPublished}</span>}</td>
                    <td><span className={`acc ${can.edit ? 'edit' : 'read'}`}>{can.edit ? `● ${t.canEdit}` : `🔒 ${t.readOnly}`}</span></td>
                    <td className="rowact" onClick={stop}>
                      {can.edit || can.delete ? <RowMenu words={t} board={board} can={can} onRename={() => setDialog({ kind: 'rename', board })} onDelete={() => setDialog({ kind: 'delete', board })} /> : null}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        )}
        {more ? (
          <div className="more" data-testid="list-more">
            <span>{boards.length === 0 ? t.noneSoFar : t.first(boards.length)}</span>
            <button className="btn sm" data-act="moreboards" disabled={loadingMore} onClick={showMore}>{loadingMore ? t.loading : t.more}</button>
          </div>
        ) : null}
        <div className="hint">{t.hint}</div>
      </div>
      {dialog?.kind === 'new' ? <NewBoard words={words} onCancel={() => setDialog(null)} onCreate={start} /> : null}
      {dialog?.kind === 'rename' ? <RenameBoard words={words} board={dialog.board} onCancel={() => setDialog(null)} onRename={rename} /> : null}
      {dialog?.kind === 'delete' ? <DeleteBoard words={words} board={dialog.board} onCancel={() => setDialog(null)} onDelete={remove} /> : null}
    </div>
  );
}

/** What the person may do to one board, as a menu: only the actions the host said they may. The host refuses the rest whatever this shows. */
function RowMenu({ words, board, can, onRename, onDelete }) {
  const [open, setOpen] = useState(false);
  const root = useRef(null);
  useEffect(() => {
    if (!open) return undefined;
    const away = event => { if (!root.current?.contains(event.target)) setOpen(false); };
    const escape = event => { if (event.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', away);
    document.addEventListener('keydown', escape);
    return () => { document.removeEventListener('mousedown', away); document.removeEventListener('keydown', escape); };
  }, [open]);
  const choose = action => () => { setOpen(false); action(); };
  return (
    <div className="rowmenu" ref={root}>
      <button className="btn sm" data-act="rowmenu" aria-haspopup="menu" aria-expanded={open} aria-label={words.actionsFor(board.name)} onClick={() => setOpen(value => !value)}>⋯</button>
      {open ? (
        <div className="menu" role="menu" data-testid="row-menu">
          {can.edit ? <button role="menuitem" data-act="rename" onClick={choose(onRename)}>{words.rename}</button> : null}
          {can.delete ? <button role="menuitem" data-act="delete" className="danger" onClick={choose(onDelete)}>{words.remove}</button> : null}
        </div>
      ) : null}
    </div>
  );
}

function NewBoard({ words, onCancel, onCreate }) {
  const t = words.list;
  const [name, setName] = useState('');
  const [working, setWorking] = useState(false);
  const [problem, setProblem] = useState('');
  const input = useRef(null);
  useEffect(() => { input.current?.focus(); }, []);
  const submit = async event => {
    event.preventDefault();
    setWorking(true);
    setProblem((await onCreate(name)) ?? '');
    setWorking(false);
  };
  return (
    <div className="modal" data-act="closedialog" onClick={onCancel}>
      <form className="card" onClick={event => event.stopPropagation()} onSubmit={submit} data-testid="new-board-dialog" role="dialog" aria-label={t.newBoard}>
        <h3 style={{ margin: '0 0 10px' }}>{t.newBoard}</h3>
        <label className="field">{words.name}<input ref={input} value={name} maxLength={120} onChange={event => setName(event.target.value)} aria-label={words.boardName} /></label>
        <div className="note" style={{ marginBottom: 14 }}>{t.newHint}</div>
        {problem ? <div className="banner bad" role="alert" data-testid="new-board-problem">{problem}</div> : null}
        <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
          <button type="button" className="btn" data-act="closedialog" onClick={onCancel}>{words.cancel}</button>
          <button type="submit" className="btn primary" data-act="createboard" disabled={!name.trim() || working}>{t.create}</button>
        </div>
      </form>
    </div>
  );
}

function RenameBoard({ words, board, onCancel, onRename }) {
  const t = words.list;
  const [name, setName] = useState(board.name);
  const [working, setWorking] = useState(false);
  const [problem, setProblem] = useState('');
  const input = useRef(null);
  useEffect(() => { input.current?.select(); }, []);
  const submit = async event => {
    event.preventDefault();
    setWorking(true);
    setProblem((await onRename(board, name)) ?? '');
    setWorking(false);
  };
  return (
    <div className="modal" data-act="closedialog" onClick={onCancel}>
      <form className="card" onClick={event => event.stopPropagation()} onSubmit={submit} data-testid="rename-board-dialog" role="dialog" aria-label={t.renameBoard}>
        <h3 style={{ margin: '0 0 10px' }}>{t.renameBoard}</h3>
        <label className="field">{words.name}<input ref={input} value={name} maxLength={120} onChange={event => setName(event.target.value)} aria-label={words.boardName} /></label>
        <div className="note" style={{ marginBottom: 14 }}>{t.renameHint}</div>
        {problem ? <div className="banner bad" role="alert" data-testid="rename-board-problem">{problem}</div> : null}
        <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
          <button type="button" className="btn" data-act="closedialog" onClick={onCancel}>{words.cancel}</button>
          <button type="submit" className="btn primary" data-act="renameboard" disabled={!name.trim() || name.trim() === board.name || working}>{t.renameDo}</button>
        </div>
      </form>
    </div>
  );
}

function DeleteBoard({ words, board, onCancel, onDelete }) {
  const t = words.list;
  const [working, setWorking] = useState(false);
  const [problem, setProblem] = useState('');
  const submit = async event => {
    event.preventDefault();
    setWorking(true);
    setProblem((await onDelete(board)) ?? '');
    setWorking(false);
  };
  return (
    <div className="modal" data-act="closedialog" onClick={onCancel}>
      <form className="card" onClick={event => event.stopPropagation()} onSubmit={submit} data-testid="delete-board-dialog" role="alertdialog" aria-label={t.deleteBoard}>
        <h3 style={{ margin: '0 0 10px' }}>{t.deleteAsk(board.name)}</h3>
        <p style={{ margin: '0 0 14px', color: 'var(--muted)' }}>
          {t.deleteHint({ revision: board.revision, published: board.publishedRevision })}
        </p>
        {problem ? <div className="banner bad" role="alert" data-testid="delete-board-problem">{problem}</div> : null}
        <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
          <button type="button" className="btn" data-act="closedialog" onClick={onCancel} autoFocus>{words.cancel}</button>
          <button type="submit" className="btn danger" data-act="deleteboard" disabled={working}>{t.deleteBoard}</button>
        </div>
      </form>
    </div>
  );
}
