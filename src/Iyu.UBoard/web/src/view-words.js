// The words of the reader's page, in the language the browser asks for (the one its Accept-Language leads with): Korean or English.
// The assistant answers in the language the person writes in whatever this is; these are only the page's own words.
import { pickLanguage } from './language.js';
import { LOOP_EN, LOOP_KO } from './loop-words.js';
import { CHAT_EN, CHAT_KO, TILES_EN, TILES_KO } from './screen-words.js';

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
  loop: { ...LOOP_EN, steps: { ...LOOP_EN.steps, read_catalog: 'Checked what can be read' }, queried: () => 'Read the data' },
  chat: { ...CHAT_EN, revision: revision => (revision ? `Published r${revision}` : ''), cites: 'From' },
  tiles: TILES_EN,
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
  nothingUsable: revision => `r${revision}이(가) 게시돼 있지만 여기서 그릴 수 없고, 그릴 수 있는 앞선 게시본도 없습니다.`,
  fellBack: (shown, refused) => `지금 보이는 것은 r${shown}입니다. 최신 게시본(r${refused})을 여기서 그릴 수 없어, 그릴 수 있는 마지막 게시본을 보입니다.`,
  hello: '이 대시보드에 대해 무엇이든 물어보세요. 화면의 숫자와 내가 읽을 수 있는 데이터로 답하며, 대시보드는 바뀌지 않습니다.',
  starters: tiles => [
    ...tiles.slice(0, 3).map(({ title, kind }) =>
      kind === 'stat' ? `«${title}»은(는) 무엇으로 이루어져 있나요?` : kind === 'table' ? `«${title}»에서 눈에 띄는 것은?` : `«${title}»에서 가장 큰 것은?`),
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
  loop: { ...LOOP_KO, queried: () => '데이터를 확인함' },
  chat: {
    ...CHAT_KO,
    title: '질문',
    revision: revision => (revision ? `게시본 r${revision}` : ''),
    showCall: '확인한 데이터 보기',
    context: () => '답만 합니다',
    message: '어시스턴트에게 질문',
    placeholder: () => '이 대시보드에 대해 물어보세요…',
  },
  tiles: TILES_KO,
};

export const VIEW_WORDS = { en: EN, ko: KO };

/** The page's words for the languages the browser prefers. */
export const viewWords = languages => VIEW_WORDS[pickLanguage(languages)];
