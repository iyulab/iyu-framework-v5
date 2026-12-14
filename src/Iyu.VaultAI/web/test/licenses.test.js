import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { licenseViolations } from '../../../Shared/web/licenses.mjs';

const path = name => fileURLToPath(new URL(`../${name}`, import.meta.url));
const read = name => JSON.parse(readFileSync(path(name), 'utf8'));

test('every package the viewer ships has a licence on the allow-list', () => {
  assert.deepEqual(licenseViolations(read('package-lock.json'), read('licenses.json').allowed), []);
});

test('a licence text kept for a package is a file that is there', () => {
  for (const file of Object.values(read('licenses.json').licenseTextFile ?? {})) assert.ok(existsSync(path(file)), file);
});
