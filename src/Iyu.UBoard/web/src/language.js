// The language of the screen's own words: the one the browser asks for first, of the ones the screen has.
// The assistant answers in the language the person writes in, whatever this is.

/** `'ko'` or `'en'` for the languages the browser prefers, first match wins; English when none is Korean or English. */
export function pickLanguage(languages = globalThis.navigator?.languages ?? []) {
  for (const language of languages) {
    if (/^ko\b/i.test(language)) return 'ko';
    if (/^en\b/i.test(language)) return 'en';
  }
  return 'en';
}
