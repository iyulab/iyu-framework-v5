// Writes assistant.json next to the built screen: what the host tells the board assistant, as the screen's own text (prompt.js and
// U-Board's rulebook), so the rules the model is told and the rules the board check enforces stay one text. The host fills in what only
// it knows: where it serves its OData (dataRoot), and the board as its store keeps it (the board template's revision and document
// marks), or the board a conversation starts from when nothing is saved yet (unsaved).
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { emptyBoard } from '@iyulab/u-board/check';
import { setDataRoot } from '../src/odata.js';
import { boardSection, buildSystemPrompt } from '../src/prompt.js';

export const MARKS = { dataRoot: '/__iyu_uboard_data_root__', revision: '__iyu_uboard_revision__', document: '__iyu_uboard_document__' };

export function assistantInstructions() {
  setDataRoot(MARKS.dataRoot);
  try {
    const board = boardSection({ revision: MARKS.revision, document: MARKS.document }).replace(JSON.stringify(MARKS.document), MARKS.document);
    return {
      marks: MARKS,
      edit: buildSystemPrompt({ canEdit: true }),
      view: buildSystemPrompt({ canEdit: false }),
      board,
      unsaved: boardSection({ revision: 0, document: emptyBoard('grid') }),
    };
  } finally {
    setDataRoot(undefined);
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const out = resolve(dirname(fileURLToPath(import.meta.url)), '../../obj/uboard-web/assistant.json');
  mkdirSync(dirname(out), { recursive: true });
  writeFileSync(out, JSON.stringify(assistantInstructions()));
}
