// A diagram's SVG is drawn from a declaration a model wrote, so it is put in the page as parsed nodes that cannot run anything:
// no script-bearing elements, no event-handler attributes, and links only to fragments of the same drawing.
const REMOVED_ELEMENTS = new Set(['script', 'foreignobject', 'iframe', 'object', 'embed', 'animate', 'animatemotion',
  'animatetransform', 'set', 'handler', 'listener']);

// Cleans an SVG element tree in place and returns it.
export function cleanSvg(root) {
  const walk = element => {
    for (const child of [...element.children]) {
      if (REMOVED_ELEMENTS.has(child.localName.toLowerCase())) child.remove();
      else walk(child);
    }
    for (const attribute of [...element.attributes]) {
      // Judged by local name, so a link attribute is caught under any prefix, and on the value with whitespace and control
      // characters removed, so a scheme split by them ("java\tscript:") is still seen.
      const local = (attribute.localName ?? attribute.name).toLowerCase();
      const value = attribute.value.replace(/[\u0000-\u0020\u007f-\u009f]/g, '').toLowerCase();
      if (local.startsWith('on')
        || (local === 'href' && !value.startsWith('#'))
        || /(javascript|vbscript|data):/.test(value)) {
        element.removeAttributeNode(attribute);
      }
    }
  };
  walk(root);
  return root;
}

// Parses SVG markup into a cleaned element in this document, or null when the markup is not an SVG document.
export function safeSvg(markup, parser = new DOMParser()) {
  const parsed = parser.parseFromString(markup, 'image/svg+xml');
  const root = parsed.documentElement;
  if (!root || root.localName !== 'svg' || parsed.getElementsByTagName('parsererror').length > 0) return null;
  return document.importNode(cleanSvg(root), true);
}
