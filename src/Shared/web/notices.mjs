// Writes THIRD-PARTY-NOTICES.txt next to a built screen: every package the screen ships, with its version, its licence and the
// licence text the package carries. Run by a screen's build after `vite build`, from the screen folder (the working directory: its
// lockfile, licenses.json and installed packages; no network). Shared by every package that builds a screen.
// It stops the build when a shipped package's licence is outside the allow-list, or when a package has no licence text to ship:
// a package that carries none borrows the text of a named sibling (`licenseTextFrom` in licenses.json) — never goes without.
import { existsSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { licenseViolations, shippedPackages } from './licenses.mjs';

const LICENSE_FILE = /^(licen[cs]e|copying|unlicense)/i;
// What else a package carries for the notices to travel with it: its NOTICE (Apache-2.0 §4d), the notices of what it bundles, and the
// licence of a bundled font (OFL.txt by the SIL convention).
const NOTICE_FILE = /^(notice|third[-_ ]?party[-_ ]?notices|ofl)\b/i;

const readText = file => readFileSync(file, 'utf8').replace(/\r\n/g, '\n').trim();

/**
 * The licence text of an installed package — at its top, else under `dist` (a font package keeps it there). When the package carries
 * notice files besides its licence, they follow it, each under its file name, so what a bundled component requires travels too.
 */
export function readLicenseText(directory) {
  for (const folder of [directory, join(directory, 'dist')]) {
    if (!existsSync(folder)) continue;
    const names = readdirSync(folder).filter(name => statSync(join(folder, name)).isFile()).sort();   // a `licenses/` folder is not a text
    const licences = names.filter(name => LICENSE_FILE.test(name));
    const notices = names.filter(name => NOTICE_FILE.test(name) && !LICENSE_FILE.test(name));
    const files = [...licences, ...notices];
    if (files.length === 0) continue;
    if (files.length === 1) return readText(join(folder, files[0]));
    return files.map(name => `== ${name} ==\n\n${readText(join(folder, name))}`).join('\n\n');
  }
  return undefined;
}

/** The repository a package names for itself, for the notice to point at; empty when its manifest does not say. */
export function readRepository(directory) {
  try {
    const meta = JSON.parse(readFileSync(join(directory, 'package.json'), 'utf8'));
    return typeof meta.repository === 'string' ? meta.repository : meta.repository?.url ?? meta.homepage ?? '';
  } catch {
    return '';
  }
}

/**
 * The text of the notices file, or the problems that stop it. `installed(path)` answers `{ text, repository }` for a package's
 * folder in the lockfile (`node_modules/…`): `text` is its licence file's content or undefined.
 * @returns {{ problems: string[], text?: string, count?: number }}
 */
export function buildNotices(lock, rules, installed, screen = 'The screen') {
  const problems = [];
  const violations = licenseViolations(lock, rules.allowed);
  if (violations.length > 0)
    problems.push(`The screen would ship ${violations.length} package(s) whose licence is not on the allow-list (licenses.json):\n  ${violations.map(pkg => `${pkg.name}@${pkg.version}: ${pkg.license ?? '(no licence)'}`).join('\n  ')}`);

  const packages = shippedPackages(lock);
  const byName = new Map(packages.map(pkg => [pkg.name, pkg]));
  const sections = [];
  const missing = [];
  for (const pkg of packages) {
    const own = installed(pkg.path);
    let { text } = own;
    let note = '';
    const donor = rules.licenseTextFrom?.[pkg.name];
    const kept = rules.licenseTexts?.[pkg.name];
    if (text === undefined && kept !== undefined) {
      text = kept;
      note = 'The package ships no licence file; the text below is the licence of its source repository, kept next to the screen\'s sources.\n\n';
    } else if (text === undefined && donor !== undefined) {
      const from = byName.get(donor);
      text = from ? installed(from.path).text : undefined;
      note = `The package ships no licence file; the text below is the one of ${donor}, released with it by the same project under the licence named above.\n\n`;
    }
    if (text === undefined) {
      missing.push(`${pkg.name}@${pkg.version}`);
      continue;
    }
    sections.push([`${pkg.name} ${pkg.version}`, `License: ${pkg.license}`, ...(own.repository ? [`Source: ${own.repository}`] : []), '', `${note}${text}`].join('\n'));
  }
  if (missing.length > 0)
    problems.push(`These shipped packages have no licence text to ship — name a sibling that carries it under licenseTextFrom, or keep the source repository's licence text in a file named under licenseTextFile, in licenses.json:\n  ${missing.join('\n  ')}`);
  if (problems.length > 0) return { problems };

  const header = [
    'Third-party notices',
    '',
    `${screen} is built from the packages below (the production packages of its lockfile). Each is used under`,
    'the licence named for it; the licence text is the one the package itself carries. The licences are permissive ones: the notice and',
    'the licence text are the condition of use, and this file is how they travel with the screen.',
  ].join('\n');
  const rule = `\n\n${'-'.repeat(78)}\n\n`;
  return { problems, text: `${header}${rule}${sections.join(rule)}\n`, count: sections.length };
}

// Run as `node <this file> <outDir> "<the screen, as the header names it>"` from the screen folder.
if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  const web = process.cwd();
  const [outArg, screen] = process.argv.slice(2);
  if (!outArg || !screen) {
    console.error('usage: node notices.mjs <outDir> "<screen name>"');
    process.exit(2);
  }
  const out = resolve(web, outArg);
  const lock = JSON.parse(readFileSync(join(web, 'package-lock.json'), 'utf8'));
  const rules = JSON.parse(readFileSync(join(web, 'licenses.json'), 'utf8'));
  // licenseTextFile: { package: file } — for a package that ships no licence file, its source repository's licence, kept in the screen folder.
  rules.licenseTexts = Object.fromEntries(Object.entries(rules.licenseTextFile ?? {})
    .map(([name, file]) => [name, readFileSync(join(web, file), 'utf8').replace(/\r\n/g, '\n').trim()]));
  const built = buildNotices(lock, rules, path => ({ text: readLicenseText(join(web, path)), repository: readRepository(join(web, path)) }), screen);
  if (built.problems.length > 0) {
    for (const problem of built.problems) console.error(problem);
    process.exit(1);
  }
  writeFileSync(join(out, 'THIRD-PARTY-NOTICES.txt'), built.text, 'utf8');
  console.log(`THIRD-PARTY-NOTICES.txt: ${built.count} packages`);
}
