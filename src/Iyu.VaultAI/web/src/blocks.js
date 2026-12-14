// How a report's charts and diagrams are written, and how older reports are read.
//
// A report asks for a chart with a `block-json` fence naming `u-chart-block` (the chart block of @iyulab/chat-components) and for a
// diagram with a `declart` fence whose body is the diagram's declaration. Reports written before this viewer used one `view-json`
// fence for both (`u-chart-view`, `u-declart-view`); those files stay as they are, and are rewritten here, before they are drawn.

/** The fence a diagram is written in. */
export const DIAGRAM_FENCE = 'declart';

const LEGACY = /```view-json[^\S\n]*\n([\s\S]*?)```/g;

/**
 * The markdown with every `view-json` fence of an older report rewritten in the current form. A fence that is not JSON, or names a
 * tag this viewer never drew, is left as it is (it shows as code, as it did).
 * @param {string} markdown
 * @returns {string}
 */
export function currentBlocks(markdown) {
  return markdown.replace(LEGACY, (fence, body) => {
    let block;
    try {
      block = JSON.parse(body);
    } catch {
      return fence;
    }
    const properties = block?.properties ?? {};
    if (block?.tag === 'u-chart-view')
      return '```block-json\n' + JSON.stringify({ tag: 'u-chart-block', properties }, null, 2) + '\n```';
    if (block?.tag === 'u-declart-view' && properties.declaration)
      return '```' + DIAGRAM_FENCE + '\n' + JSON.stringify(properties.declaration, null, 2) + '\n```';
    return fence;
  });
}
