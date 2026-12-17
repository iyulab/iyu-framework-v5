import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { licenseAllowed, licenseViolations, shippedPackages } from '../../../Shared/web/licenses.mjs';

const ALLOWED = ['MIT', 'ISC', 'BSD-3-Clause', 'Apache-2.0'];

test('an expression is allowed when every AND side is and one OR side is', () => {
  assert.equal(licenseAllowed('MIT', ALLOWED), true);
  assert.equal(licenseAllowed('(MIT OR GPL-3.0-only)', ALLOWED), true, 'one permissive side is enough for an OR');
  assert.equal(licenseAllowed('MIT AND GPL-3.0-only', ALLOWED), false, 'every side of an AND must be allowed');
  assert.equal(licenseAllowed('(MIT AND ISC) OR AGPL-3.0-only', ALLOWED), true);
  assert.equal(licenseAllowed('GPL-3.0-only', ALLOWED), false);
});

test('a package with no licence, or an empty one, is not allowed', () => {
  assert.equal(licenseAllowed(undefined, ALLOWED), false);
  assert.equal(licenseAllowed('', ALLOWED), false);
  assert.equal(licenseAllowed('SEE LICENSE IN LICENSE.txt', ALLOWED), false);
});

test('the packages that ship are the lockfile\'s, without the root and the ones only the build tools need', () => {
  const lock = {
    packages: {
      '': { name: 'root', license: 'GPL-3.0-only' },
      'node_modules/a': { version: '1.0.0', license: 'MIT' },
      'node_modules/a/node_modules/b': { version: '2.0.0', license: 'ISC' },
      'node_modules/tool': { version: '3.0.0', license: 'GPL-3.0-only', dev: true },
    },
  };
  assert.deepEqual(shippedPackages(lock).map(pkg => `${pkg.name}@${pkg.version}`), ['a@1.0.0', 'b@2.0.0']);
  assert.deepEqual(licenseViolations(lock, ALLOWED), []);
  lock.packages['node_modules/c'] = { version: '1.0.0', license: 'GPL-3.0-only' };
  lock.packages['node_modules/d'] = { version: '1.0.0' };
  assert.deepEqual(licenseViolations(lock, ALLOWED).map(pkg => pkg.name), ['c', 'd']);
});

test('what the screen ships today is all on the allow-list', () => {
  const read = name => JSON.parse(readFileSync(fileURLToPath(new URL(`../${name}`, import.meta.url)), 'utf8'));
  const rules = read('licenses.json');
  assert.deepEqual(licenseViolations(read('package-lock.json'), rules.allowed), []);
});

// ---- the notices file: every shipped package comes with a licence text, or the build stops
import { buildNotices } from '../../../Shared/web/notices.mjs';

const lockOf = packages => ({ packages: Object.fromEntries(Object.entries(packages).map(([name, license]) => [`node_modules/${name}`, { version: '1.0.0', license }])) });
const RULES = { allowed: ['MIT', 'BSD-3-Clause'], licenseTextFrom: { shim: 'lit' } };
const texts = { 'node_modules/a': 'MIT text of a', 'node_modules/lit': 'BSD text of lit' };
const installed = path => ({ text: texts[path], repository: `https://example.test/${path}` });

test('every shipped package has a section with its licence and the text its package carries', () => {
  const built = buildNotices(lockOf({ a: 'MIT', lit: 'BSD-3-Clause' }), RULES, installed);
  assert.deepEqual(built.problems, []);
  assert.equal(built.count, 2);
  assert.match(built.text, /a 1\.0\.0\nLicense: MIT\nSource: https:\/\/example\.test\/node_modules\/a\n\nMIT text of a/);
  assert.match(built.text, /lit 1\.0\.0\nLicense: BSD-3-Clause[^]*BSD text of lit/);
});

test('a package with no licence text stops the notices, whatever its licence', () => {
  const missing = buildNotices(lockOf({ a: 'MIT', b: 'BSD-3-Clause' }), RULES, installed);
  assert.equal(missing.text, undefined);
  assert.match(missing.problems.join('\n'), /b@1\.0\.0/);
  assert.doesNotMatch(missing.problems.join('\n'), /a@1\.0\.0/);
});

test('a package that carries no text borrows the one of the sibling named for it, and says so', () => {
  const built = buildNotices(lockOf({ lit: 'BSD-3-Clause', shim: 'BSD-3-Clause' }), RULES, installed);
  assert.deepEqual(built.problems, []);
  assert.match(built.text, /shim 1\.0\.0\nLicense: BSD-3-Clause[^]*the text below is the one of lit[^]*BSD text of lit/);
  const absent = buildNotices(lockOf({ shim: 'BSD-3-Clause' }), RULES, installed);
  assert.match(absent.problems.join('\n'), /shim@1\.0\.0/, 'a named sibling that is not shipped gives no text');
});

test('a licence off the list stops the notices before any text is looked at', () => {
  const built = buildNotices(lockOf({ a: 'MIT', g: 'GPL-3.0-only' }), RULES, installed);
  assert.match(built.problems[0], /g@1\.0\.0: GPL-3\.0-only/);
});

test('a package that ships no licence file takes the text kept for it, and the notice says where it came from', () => {
  const built = buildNotices(lockOf({ a: 'MIT', bare: 'MIT' }), { ...RULES, licenseTexts: { bare: 'MIT text of the bare project' } }, installed);
  assert.deepEqual(built.problems, []);
  assert.match(built.text, /bare 1\.0\.0\nLicense: MIT[^]*ships no licence file; the text below is the licence of its source repository[^]*MIT text of the bare project/);
});

// ---- what a package carries as its notices: the licence, and every notice file that travels with it
import { mkdtempSync, mkdirSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { readLicenseText } from '../../../Shared/web/notices.mjs';

const packageFolder = files => {
  const folder = mkdtempSync(join(tmpdir(), 'notices-'));
  for (const [name, text] of Object.entries(files)) {
    mkdirSync(join(folder, name, '..'), { recursive: true });
    writeFileSync(join(folder, name), text);
  }
  return folder;
};

test('a package with one licence file gives that file as it is', () => {
  const folder = packageFolder({ 'LICENSE': 'MIT text\r\n', 'README.md': 'not a notice', 'licenses/third.txt': 'a folder of them is not read' });
  try { assert.equal(readLicenseText(folder), 'MIT text'); } finally { rmSync(folder, { recursive: true }); }
});

test('a package that bundles others gives its licence and every notice file it carries, each named', () => {
  const folder = packageFolder({
    'LICENSE': 'MIT text', 'THIRD-PARTY-NOTICES.md': 'bundles a font and crates', 'OFL.txt': 'SIL Open Font License', 'README.md': 'not a notice',
  });
  try {
    const text = readLicenseText(folder);
    for (const part of ['MIT text', 'bundles a font and crates', 'SIL Open Font License', '== THIRD-PARTY-NOTICES.md ==', '== OFL.txt ==']) assert.ok(text.includes(part), part);
    assert.ok(!text.includes('not a notice'));
    assert.ok(text.indexOf('MIT text') < text.indexOf('bundles a font'));   // the package's own licence first
  } finally { rmSync(folder, { recursive: true }); }
});

test('a font package that keeps its licence under dist is still read', () => {
  const folder = packageFolder({ 'dist/LICENSE.txt': 'OFL for the font', 'index.js': '' });
  try { assert.equal(readLicenseText(folder), 'OFL for the font'); } finally { rmSync(folder, { recursive: true }); }
});
