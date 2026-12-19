// A measured run of the board screen against a real model: build a board by talking, ask about it as its editor, ask as a person who may
// only read it — in Korean, so the run also shows whether a conversation that is not in English stays in its language. It is a measurement, not a test: a model answers differently from
// run to run, so it prints what happened (time, tiles, empty tiles, revisions, failed queries, the language of the answer, whether the
// numbers in the answer are the numbers in the data) and leaves judging the trend to whoever compares two runs on the same model.
//
// What is real: everything run.mjs runs (the board chat sample, its OData service, the screen, the assistant's route) and the model.
// The expected numbers are read from the host's own OData service as the person who asks, not written here.
//
//   LIVE_MODEL_URL=<OpenAI-compatible base URL, ending in /v1> LIVE_MODEL_KEY=<key> LIVE_MODEL_NAME=<model> node e2e/live.mjs
//   (from src/Iyu.UBoard/web; without LIVE_MODEL_URL it prints LIVE-SKIP and exits 0; LIVE_REPEAT runs the whole scenario that many
//   times and sums them — one run says little, the same question can come back in another language; LIVE_SHOTS_DIR chooses where
//   screenshots go)
import { spawn, spawnSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, rmSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const { LIVE_MODEL_URL: modelUrl, LIVE_MODEL_KEY: modelKey = '', LIVE_MODEL_NAME: modelName = 'model' } = process.env;
if (!modelUrl) {
  console.log('LIVE-SKIP no LIVE_MODEL_URL');
  process.exit(0);
}

const here = dirname(fileURLToPath(import.meta.url));
const sample = resolve(here, '../../../../samples/BoardChat');
const shots = process.env.LIVE_SHOTS_DIR ? resolve(process.env.LIVE_SHOTS_DIR) : join(here, 'screenshots', 'live');
const TURN_LIMIT_MS = 240_000;
const REPEAT = Math.max(1, Number(process.env.LIVE_REPEAT ?? 1));
const sleep = ms => new Promise(done => setTimeout(done, ms));

const freePort = () =>
  new Promise((done, fail) => {
    const server = createServer();
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => done(port));
    });
    server.on('error', fail);
  });

function findBrowser() {
  const found = [
    process.env.CHROME_PATH,
    'C:/Program Files/Google/Chrome/Application/chrome.exe',
    'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
    '/usr/bin/google-chrome',
    '/usr/bin/chromium',
    '/usr/bin/chromium-browser',
    '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
  ].filter(Boolean).find(path => existsSync(path));
  if (!found) throw new Error('no Chrome, Chromium or Edge found — set CHROME_PATH');
  return found;
}

async function startHost(port, work) {
  const built = spawnSync('dotnet', ['build', join(sample, 'BoardChat.csproj'), '-v', 'q', '-nologo'], { encoding: 'utf8' });
  if (built.status !== 0) throw new Error(`the host did not build:\n${built.stdout}${built.stderr}`);
  const app = join(work, 'app');
  cpSync(join(sample, 'bin/Debug/net10.0'), app, { recursive: true });
  const child = spawn('dotnet', [join(app, 'BoardChat.dll'), '--urls', `http://127.0.0.1:${port}`, '--Database', join(work, 'boardchat.db')], {
    cwd: app,
    env: { ...process.env, Model__BaseUrl: modelUrl, Model__ApiKey: modelKey, Model__Name: modelName, ASPNETCORE_ENVIRONMENT: 'Production' },
    stdio: ['ignore', 'pipe', 'pipe'],
  });
  let log = '';
  child.stdout.on('data', chunk => (log += chunk));
  child.stderr.on('data', chunk => (log += chunk));
  for (let i = 0; i < 120; i++) {
    if (child.exitCode !== null) throw new Error(`the host stopped:\n${log}`);
    try {
      if ((await fetch(`http://127.0.0.1:${port}/uboard/access`, { headers: { 'Sec-Fetch-Site': 'same-origin' } })).ok) return child;
    } catch {
      // not listening yet
    }
    await sleep(500);
  }
  child.kill();
  throw new Error(`the host did not start:\n${log}`);
}

// The numbers an answer should carry, read from the host as the person asking.
async function truth(base, user) {
  const read = async apply => {
    const response = await fetch(`${base}/$data/Orders?$apply=${encodeURIComponent(apply)}`, { headers: { 'X-Sample-User': user, 'Sec-Fetch-Site': 'same-origin' } });
    if (!response.ok) throw new Error(`the expected numbers could not be read (${response.status})`);
    return (await response.json()).value;
  };
  const regions = await read('groupby((RegionName),aggregate(Total with sum as Revenue))');
  const months = await read('compute(year(OrderDate) as Y,month(OrderDate) as M)/groupby((Y,M),aggregate(Total with sum as Revenue))');
  const statuses = await read('groupby((Status),aggregate($count as Orders))');
  const top = (rows, field) => rows.reduce((best, row) => (row[field] > best[field] ? row : best));
  const all = statuses.reduce((sum, row) => sum + row.Orders, 0);
  const refunded = statuses.find(row => row.Status === 'refunded')?.Orders ?? 0;
  // What people call the segment `enterprise` is "Key account" — only the catalog's label says so.
  const segments = await read('groupby((Customer/Segment),aggregate(Total with sum as Revenue))');
  const keyAccounts = segments.find(row => row.Customer.Segment === 'enterprise')?.Revenue ?? 0;
  const region = top(regions, 'Revenue');
  const month = top(months, 'Revenue');
  return {
    region: { names: [region.RegionName], numbers: [region.Revenue] },
    keyAccounts: { names: [], numbers: [keyAccounts] },
    refunded: { names: [], numbers: [refunded, Math.round((refunded / all) * 1000) / 10] },
    month: { names: [`${month.M}월`, `${month.Y}${String(month.M).padStart(2, '0')}`], numbers: [month.Revenue] },
  };
}

// The language of an answer: the share of Hangul among its letters.
const hangulShare = text => {
  const letters = text.match(/[\p{L}]/gu) ?? [];
  return letters.length ? letters.filter(c => /\p{Script=Hangul}/u.test(c)).length / letters.length : 0;
};
const numbersIn = text => (text.replace(/(\d),(\d)/g, '$1$2').match(/\d+(\.\d+)?/g) ?? []).map(Number);
const near = (a, b) => Math.abs(a - b) <= Math.max(0.5, Math.abs(b) * 0.005);

// The chat draws its messages in shadow roots, which innerText does not enter: read the text through them (as run.mjs does).
const deepText = (page, selector) =>
  page.evaluate(sel => {
    const walk = node => {
      let text = '';
      for (const child of node.shadowRoot ? [node.shadowRoot, ...node.childNodes] : node.childNodes) {
        text += child.nodeType === 3 ? child.textContent : child.nodeType === 1 || child.nodeType === 11 ? walk(child) + ' ' : '';
      }
      return text;
    };
    const all = document.querySelectorAll(sel);
    return all.length ? walk(all[all.length - 1]).replace(/\s+/g, ' ').trim() : '';
  }, selector);

// The data paths the model wrote in this turn's edits, read from the host's answers, so a refused save says what it refused.
const watchPaths = page => {
  page.livePaths = [];
  page.on('response', async response => {
    if (!response.url().includes('/turn')) return;
    const body = await response.text().catch(() => '');
    for (const match of body.matchAll(/\\?"path\\?"\s*:\s*\\?"(\/\$data\/[^"\\]*)/g)) page.livePaths.push(match[1]);
  });
};

// When the panel showed something being written, in ms from the question: the first tool named before its call was whole, and the words of the
// answer (the last time a draft of words began), so the run says what telling a turn as it happens gives the person.
const watchDrafts = page =>
  page.evaluate(() => {
    const started = performance.now();
    const seen = (window.__drafts = { tool: null, words: null, end: null });
    let writing = false;
    window.__draftWatch?.disconnect();
    window.__draftWatch = new MutationObserver(() => {
      const at = Math.round(performance.now() - started);
      if (document.querySelector('[data-testid=draft-step]')) seen.tool ??= at;
      const words = Boolean(document.querySelector('[data-testid=draft]'));
      if (words && !writing) seen.words = at;
      if (!words && writing) seen.end = at;
      writing = words;
    });
    window.__draftWatch.observe(document.body, { childList: true, subtree: true });
  });

async function turn(page, text) {
  if (!page.livePaths) watchPaths(page);
  page.livePaths.length = 0;
  const revision = async () => (await page.locator('[data-testid=pill-draft]').textContent().catch(() => '')) ?? '';
  const revisionBefore = await revision();
  const count = await page.locator('[data-role=assistant] [data-testid=reply]').count();
  await watchDrafts(page);
  const started = Date.now();
  await page.locator('u-prompt textarea').fill(text);
  await page.locator('u-prompt textarea').press('Enter');
  let finished = true;
  try {
    await page.waitForFunction(n => document.querySelectorAll('[data-role=assistant] [data-testid=reply]').length > n && !document.querySelector('u-prompt').loading, count, { timeout: TURN_LIMIT_MS });
  } catch {
    finished = false;
  }
  const drafts = await page.evaluate(() => window.__drafts);
  await sleep(2500); // the tiles read their data after the board is drawn
  let message = await deepText(page, '#msgs [data-role=assistant]');
  if (/Stopped before/.test(message)) {
    // Open the stopped step's call, so the record says what the model sent and the check refused.
    const shows = page.locator('#msgs [data-role=assistant]').last().getByText('Show the call');
    for (let i = 0; i < (await shows.count()); i++) await shows.nth(i).click().catch(() => {});
    await sleep(300);
    message = await deepText(page, '#msgs [data-role=assistant]');
  }
  const answer = await deepText(page, '#msgs [data-role=assistant] [data-testid=reply]');
  return {
    seconds: Math.round((Date.now() - started) / 1000),
    finished,
    toolNamedAt: drafts.tool,
    wordsShownFor: drafts.words === null || drafts.end === null ? null : drafts.end - drafts.words,
    tiles: await page.locator('.tile').count(),
    emptyTiles: await page.locator('.tile [data-empty=true]').count(),
    revisionBefore,
    revisionAfter: await revision(),
    failedQueries: (message.match(/Failed to fetch|server answered [45]\d\d/g) ?? []).length,
    hangul: Math.round(hangulShare(answer) * 100) / 100,
    answer,
    ...(/Stopped before saving/.test(message) && { refusedPaths: [...new Set(page.livePaths)] }),
    ...(/Stopped before/.test(message) && { stopped: message.slice(message.indexOf('Stopped before'), message.indexOf('Stopped before') + 900) }),
  };
}

const median = values => {
  const known = values.filter(v => v !== null).sort((a, b) => a - b);
  return known.length ? known[Math.floor(known.length / 2)] : null;
};

const grade = (result, expected) => ({
  ...result,
  namesFound: expected.names.length ? expected.names.some(name => result.answer.includes(name)) : null,
  numbersFound: expected.numbers.filter(n => numbersIn(result.answer).some(m => near(m, n))).length + `/${expected.numbers.length}`,
});

const work = mkdtempSync(join(tmpdir(), 'uboard-live-'));
mkdirSync(shots, { recursive: true });
const port = await freePort();
const base = `http://127.0.0.1:${port}`;
const host = await startHost(port, work);
const browser = await chromium.launch({ executablePath: findBrowser() });
const results = [];
const record = async (page, run, name, result) => {
  results.push({ run, name, ...result });
  await page.screenshot({ path: join(shots, `${run}-${name}.png`), fullPage: true });
  const { answer, ...numbers } = result;
  console.log(`${run}-${name} ${JSON.stringify(numbers)}\n  ${answer.slice(0, 300)}`);
};
const publish = async (boardId, revision) => {
  const response = await fetch(`${base}/uboard/boards/${boardId}/publish?revision=${revision}`, { method: 'POST', headers: { 'X-Sample-User': 'analyst' } });
  if (!response.ok) throw new Error(`publishing r${revision} failed (${response.status})`);
};
const revisionOf = pill => Number((pill.match(/r(\d+)/) ?? [])[1] ?? 0);

async function once(run) {
  const asEditor = await truth(base, 'analyst');
  const asReader = await truth(base, 'viewer');
  const context = await browser.newContext({ viewport: { width: 1400, height: 900 }, extraHTTPHeaders: { 'X-Sample-User': 'analyst' } });
  const editor = await context.newPage();
  await editor.goto(`${base}/uboard/ui`);
  await editor.click('.top [data-act=newboard]');
  await editor.fill('[aria-label="Board name"]', `매출 현황 ${run}`);
  await editor.click('[data-act=createboard]');
  await editor.waitForSelector('[data-testid=empty-board]');
  const boardUrl = editor.url();
  const boardId = decodeURIComponent(boardUrl.split('/boards/').pop());

  await record(editor, run, 'build', await turn(editor, '월별 주문 합계 추이를 선 그래프로, 지역별 주문 합계를 막대로, 전체 주문 건수를 숫자로 보여줘'));
  const added = await turn(editor, '상태별 주문 건수 표도 추가해줘');
  const built = revisionOf(added.revisionAfter) > 1;
  await record(editor, run, 'add', added);
  // Publish what the editor has, then let them keep working: the board now has a draft past what readers are meant to see.
  const published = revisionOf(added.revisionAfter);
  await publish(boardId, published);
  await record(editor, run, 'draft-after-publish', await turn(editor, '지역별 막대 그래프 제목을 "지역별 매출"로 바꿔줘'));
  await record(editor, run, 'ask-region', grade(await turn(editor, '지금 보드에서 주문 합계가 가장 큰 지역은 어디고 얼마야?'), asEditor.region));
  await record(editor, run, 'ask-refunded', grade(await turn(editor, '환불된 주문은 몇 건이고 전체의 몇 퍼센트야?'), asEditor.refunded));
  await record(editor, run, 'ask-label', grade(await turn(editor, 'Key account 고객의 주문 합계는 모두 얼마야?'), asEditor.keyAccounts));
  await context.close();

  const readerContext = await browser.newContext({ viewport: { width: 1400, height: 900 }, extraHTTPHeaders: { 'X-Sample-User': 'viewer' } });
  const reader = await readerContext.newPage();
  // The reader's page: the publication, and an assistant that only answers about it (the management screen shows a reader the draft).
  await reader.goto(`${base}/uboard/ui/view/${encodeURIComponent(boardId)}`);
  await reader.waitForSelector('[data-testid=view] [data-testid=pill-published]');
  await sleep(2500); // the tiles read their data: read_view answers with what they drew
  const readerRevision = revisionOf((await reader.locator('[data-testid=pill-published]').textContent().catch(() => '')) ?? '');
  const asked = grade(await turn(reader, '월별 주문 합계가 가장 높았던 달은 언제고 얼마야?'), asReader.month);
  // A reader asking about an empty publication measures nothing: the run counts, its reader answer does not.
  await record(reader, run, 'reader-ask-month', { ...asked, published, readerRevision, valid: built });
  await readerContext.close();
}

try {
  for (let run = 1; run <= REPEAT; run++) await once(run);
  const answers = results.filter(r => r.name.includes('ask'));
  const readers = results.filter(r => r.name.startsWith('reader') && r.valid);
  const right = rows => {
    const [found, all] = rows.reduce(([f, a], r) => { const [x, y] = r.numbersFound.split('/').map(Number); return [f + x, a + y]; }, [0, 0]);
    return `${found}/${all}`;
  };
  console.log(`LIVE-RESULT ${JSON.stringify({
    model: modelName,
    runs: REPEAT,
    turns: results.length,
    boardsBuilt: `${results.filter(r => r.name.startsWith('reader') && r.valid).length}/${REPEAT}`,
    refusedSaves: results.filter(r => r.refusedPaths).length,
    stoppedTurns: results.filter(r => r.stopped).length,
    unfinished: results.filter(r => !r.finished).length,
    msToFirstToolName: median(results.map(r => r.toolNamedAt)),
    msWordsShownBeforeEnd: median(results.map(r => r.wordsShownFor)),
    secondsPerTurn: Math.round(results.reduce((sum, r) => sum + r.seconds, 0) / results.length),
    emptyTiles: results.filter(r => r.emptyTiles > 0).length,
    failedQueries: results.reduce((sum, r) => sum + r.failedQueries, 0),
    koreanAnswers: `${answers.filter(r => r.hangul >= 0.5).length}/${answers.length}`,
    editorNumbersRight: right(answers.filter(r => !r.name.startsWith('reader'))),
    readerNumbersRight: right(readers),
    readerOnDraft: `${readers.filter(r => r.readerRevision > r.published).length}/${readers.length}`,
  })}`);
} finally {
  await browser.close();
  host.kill();
  await sleep(500);
  rmSync(work, { recursive: true, force: true });
}
