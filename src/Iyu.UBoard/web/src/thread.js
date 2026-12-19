// The conversation as the panel shows it, and what each thing a turn tells does to it. Both pages with a panel read it here.

/** The thread after `event` of the assistant's loop; an event that is not about the conversation leaves it as it is. `on`: the parts pointed at. */
export function threadAfter(thread, event, { on } = {}) {
  if (event.type === 'turn-start')
    return [...thread.map(m => ({ ...m, chips: [] })), { role: 'u', text: event.text, ...(on && { on }) }, { role: 'a', steps: [], text: null, chips: [] }];
  if (event.type !== 'step' && event.type !== 'draft') return thread;
  const reply = { ...thread.at(-1) };
  // What is being written is shown until what it came to is: the steps of the tools asked for, or the reply.
  if (event.type === 'draft') reply.draft = event.draft;
  else {
    const steps = [...(reply.steps ?? [])];
    const found = steps.findIndex(step => step.id === event.step.id);
    if (found >= 0) steps[found] = event.step;
    else steps.push(event.step);
    Object.assign(reply, { steps, draft: undefined });
  }
  return [...thread.slice(0, -1), reply];
}
