import { useEffect, useState } from 'react';
import '@iyulab/u-board/styles.css';
import { BoardEditor } from './board-editor.jsx';
import { BoardList } from './board-list.jsx';
import { setDataRoot } from './odata.js';
import { screenWords } from './screen-words.js';
import { ViewPage } from './view-page.jsx';

/**
 * The screen: a list of the boards the person may open, or — when the server wrote a board's id into the page — that board's editor,
 * or its reader's page (the publication, and the assistant only to answer) when the server said the page is that.
 * What the person may do, and what the host has switched on, is asked once, first.
 */
export function App({ config, endpoints, fetcher, api, words = screenWords() }) {
  const [access, setAccess] = useState(null);
  useEffect(() => {
    let live = true;
    api.access().then(answer => {
      if (!live) return;
      setDataRoot(answer.dataRoot);
      setAccess(answer);
    });
    return () => { live = false; };
  }, [api]);

  if (!access) return <p className="loading" role="status">{words.loading}</p>;
  if (config.board && config.view) return <ViewPage id={config.board} access={access} api={api} endpoints={endpoints} fetcher={fetcher} />;
  return config.board
    ? <BoardEditor id={config.board} access={access} api={api} endpoints={endpoints} fetcher={fetcher} words={words} />
    : <BoardList access={access} api={api} endpoints={endpoints} words={words} />;
}
