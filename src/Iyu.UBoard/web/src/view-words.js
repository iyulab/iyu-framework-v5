// The words of the reader's page, in the language the browser asks for (the one its Accept-Language leads with): Korean or English.
// The assistant answers in the language the person writes in whatever this is; these are only the page's own words.
import { CHAT_WORDS } from './chat.jsx';
import { TILE_WORDS } from './tiles.jsx';

const variablesText = values => Object.entries(values ?? {}).map(([name, value]) => `${name} ${value}`).join(' · ');

const EN = {
  lang: 'en',
  published: revision => `Published r${revision}`,
  ask: 'Ask',
  hideAsk: 'Hide',
  notHere: 'This board is not here',
  notHereHint: 'It does not exist, or it is not one you may open.',
  unpublished: 'Nothing is published yet',
  unpublishedHint: canEdit => (canEdit ? 'Publish a revision from the board’s editing screen to show it here.' : 'This board has not been shared yet.'),
  openEditor: 'Open the editing screen',
  nothingUsable: revision => `Revision r${revision} is published but cannot be drawn here, and no earlier publication can.`,
  fellBack: (shown, refused) => `Showing r${shown} — the newest publication (r${refused}) cannot be drawn here, so you see the last one that can.`,
  hello: 'Ask anything about this board. Answers come from the numbers you see and the data you may read — nothing on the board changes.',
  starters: tiles => [
    ...tiles.slice(0, 3).map(({ title, kind }) =>
      kind === 'stat' ? `What is behind “${title}”?` : kind === 'table' ? `What stands out in “${title}”?` : `What is the largest in “${title}”?`),
    'What is the most notable change on this board?',
  ],
  context: (revision, values) => `Published r${revision}${variablesText(values) ? ` · ${variablesText(values)}` : ''} — answers only`,
  stale: values => `Answered for ${variablesText(values) || 'the earlier choices'}`,
  retry: 'Try again',
  failure: failure => {
    if (failure.kind === 'stopped') return 'Stopped.';
    if (failure.kind === 'permission') return 'This question needs data you may not read, so it was not answered.';
    if (failure.kind === 'model' && failure.status === 429) return 'The assistant is busy right now. Try again in a moment.';
    return 'The assistant could not finish this answer. The board is as it was.';
  },
  stepDetail: step => step.detail,
  steps: { read_view: 'Read what the board shows', read_catalog: 'Checked what can be read', query_data: 'Read the data', get_board: 'Read the board' },
  chat: { ...CHAT_WORDS, revision: revision => (revision ? `Published r${revision}` : ''), cites: 'From' },
  tiles: TILE_WORDS,
};

const KO = {
  lang: 'ko',
  published: revision => `게시본 r${revision}`,
  ask: '질문하기',
  hideAsk: '닫기',
  notHere: '찾을 수 없는 대시보드입니다',
  notHereHint: '없거나, 열 수 있는 대시보드가 아닙니다.',
  unpublished: '아직 게시된 것이 없습니다',
  unpublishedHint: canEdit => (canEdit ? '편집 화면에서 리비전을 게시하면 여기에 보입니다.' : '이 대시보드는 아직 공유되지 않았습니다.'),
  openEditor: '편집 화면 열기',
  nothingUsable: revision => `r${revision} 이 게시돼 있지만 여기서 그릴 수 없고, 그릴 수 있는 앞선 게시본도 없습니다.`,
  fellBack: (shown, refused) => `r${shown} 을 보여 줍니다 — 최신 게시본(r${refused})을 여기서 그릴 수 없어 그릴 수 있는 마지막 게시본을 보입니다.`,
  hello: '이 대시보드에 대해 무엇이든 물어보세요. 화면의 숫자와 내가 읽을 수 있는 데이터로 답하며, 대시보드는 바뀌지 않습니다.',
  starters: tiles => [
    ...tiles.slice(0, 3).map(({ title, kind }) =>
      kind === 'stat' ? `«${title}» 은 무엇으로 이루어져 있나요?` : kind === 'table' ? `«${title}» 에서 눈에 띄는 것은?` : `«${title}» 에서 가장 큰 것은?`),
    '이 대시보드에서 가장 눈에 띄는 변화는?',
  ],
  context: (revision, values) => `게시본 r${revision}${variablesText(values) ? ` · ${variablesText(values)}` : ''} — 답만 합니다`,
  stale: values => `이전 조건(${variablesText(values) || '앞선 선택'})에서의 답`,
  retry: '다시 시도',
  failure: failure => {
    if (failure.kind === 'stopped') return '멈췄습니다.';
    if (failure.kind === 'permission') return '이 질문에는 내 권한으로 읽을 수 없는 데이터가 필요해 답하지 못했습니다.';
    if (failure.kind === 'model' && failure.status === 429) return '어시스턴트가 지금 바쁩니다. 잠시 뒤 다시 시도하세요.';
    return '어시스턴트가 답을 끝내지 못했습니다. 대시보드는 그대로입니다.';
  },
  // The loop says what a step found in English; a Korean page keeps the counts and drops the rest.
  stepDetail: step => {
    const rows = /(\d[\d,]*) rows?/.exec(step.detail ?? '');
    if (step.state === 'error') return '실패';
    return rows ? `${rows[1]}행` : '';
  },
  steps: { read_view: '화면 값을 읽음', read_catalog: '읽을 수 있는 데이터를 확인함', query_data: '데이터를 확인함', get_board: '대시보드를 읽음' },
  chat: {
    ...CHAT_WORDS,
    title: '질문',
    viaServer: '서버 경유',
    viaServerTip: '모델 호출은 서버를 거치며 키는 브라우저에 오지 않습니다',
    revision: revision => (revision ? `게시본 r${revision}` : ''),
    showCall: '확인한 데이터 보기',
    answerOnly: '답 · 대시보드는 바뀌지 않음',
    context: () => '답만 합니다',
    on: titles => `${titles} 에 대해`,
    message: '어시스턴트에게 질문',
    placeholder: () => '이 대시보드에 대해 물어보세요…',
    cites: '근거',
  },
  tiles: {
    updating: '갱신 중…',
    edited: (mark, revision) => `r${revision} 에서 ${mark}`,
    noData: title => `«${title}» 에 맞는 데이터가 없습니다`,
    noDataHint: '아직 해당하는 것이 없습니다. 데이터가 생기면 채워집니다.',
    pageChosen: '서버의 한 페이지 · 페이지는 위에서 고릅니다',
    pageFixed: '서버의 한 페이지 · 더 나누지 않습니다',
  },
};

/** The page's words for the languages the browser prefers, first match wins; English when none is Korean or English. */
export function viewWords(languages = globalThis.navigator?.languages ?? []) {
  for (const language of languages) {
    if (/^ko\b/i.test(language)) return KO;
    if (/^en\b/i.test(language)) return EN;
  }
  return EN;
}
