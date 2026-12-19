// Server-sent events read from a response's body. EventSource asks with GET only, and a turn is a POST.

/** Gives `{ name, data }` for each event of a `text/event-stream` body, `data` parsed as JSON. What is left unfinished at the end is no event. */
export async function* eventsOf(body) {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let held = '';
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) return;
      held += decoder.decode(value, { stream: true });
      const blocks = held.split(/\r?\n\r?\n/);
      held = blocks.pop();
      for (const block of blocks) {
        const lines = block.split(/\r?\n/);
        const field = name => lines.filter(line => line.startsWith(`${name}:`)).map(line => line.slice(name.length + 1).replace(/^ /, '')).join('\n');
        const data = field('data');
        if (data) yield { name: field('event'), data: JSON.parse(data) };
      }
    }
  } finally {
    reader.cancel().catch(() => {}); // whoever stops reading is done with the request
  }
}
