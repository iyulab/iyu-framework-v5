import { useEffect, useRef } from 'react';
import { UMarkedBlock, UMessage, UPrompt, UTextBlock } from '@iyulab/chat-components/react';
import { setAllowedImagePrefixes } from '@iyulab/chat-components';

// What the model writes is shown as the chat components show it: markdown, with the components' own rules for links and images.
// A reply may quote data the host holds, so a picture may come from this host and from nowhere else.
setAllowedImagePrefixes([`${location.origin}/`]);

/** The chips after a turn that failed in a way the person can answer with one press; a turn that went well offers none. `words` are the editor's. */
export function chipsAfter(result, words) {
  const failure = result.failure;
  if (!failure) return [];
  if (failure.kind === 'permission') return failure.alternatives.slice(0, 2).map(words.useChip);
  if (failure.kind === 'rejected') return [...(failure.near ? [words.useChip(failure.near)] : []), words.cancelChip];
  if (failure.kind === 'conflict') return [words.reloadChip(failure.serverRevision)];
  return [];
}

function Step({ step, words }) {
  const fail = step.state === 'error' || step.outcome === 'rejected';
  const wrong = step.outcome === 'drew-wrong'; // saved, but a tile did not draw as intended
  const cls = step.state === 'running' ? 'run' : step.state === 'pending' ? 'wait' : fail ? 'fail' : wrong ? 'warn' : 'done';
  const icon = step.state === 'running' ? <span className="spin" /> : step.state === 'pending' ? '○' : fail ? '✕' : wrong ? '!' : '✓';
  return (
    <div className={`step ${cls}`} data-step={step.kind} data-state={step.state} data-outcome={step.outcome ?? ''}>
      <span className="ic">{icon}</span>
      <div>
        <b>{step.label}</b>
        {step.detail ? <span style={{ color: 'var(--muted)' }}> — {step.detail}</span> : null}
        {step.raw && (step.state === 'done' || step.state === 'error') ? (
          <details>
            <summary>{words.showCall}</summary>
            <pre className="mono" data-testid="raw-call">{step.raw}</pre>
          </details>
        ) : null}
      </div>
    </div>
  );
}

/**
 * The assistant's panel. `canEdit` false: a person who may read the board but not change it — the panel says so and only answers.
 * `words` are the panel's (see screen-words.js). A reader's page hands in its own, the line that says what the answers are about (`context`), and
 * `onCite(id)` for the tiles an answer cites (`m.cites`); an answer given under other conditions than the board's now carries `m.stale`.
 */
export function Chat({ thread, revision, busy, canEdit, onSend, onStop, onChip, pointing = [], onClearPointing, words, context, onCite }) {
  const ref = useRef(null);
  const prompt = useRef(null);
  useEffect(() => {
    if (ref.current) ref.current.scrollTop = ref.current.scrollHeight;
  }, [thread]);
  const submit = () => {
    const value = prompt.current?.value ?? '';
    if (!value.trim() || busy) return;
    prompt.current.value = '';
    onSend(value);
  };
  return (
    <aside className="chat" data-testid="chat">
      <div className="chead">
        <span className="tt">{words.title}</span>
        <span className="pill hide-s" data-tip={words.viaServerTip}>{words.viaServer}</span>
        <span className="grow" />
        <span className="pill" data-testid="chat-rev">{words.revision(revision)}</span>
      </div>
      <div className="msgs" id="msgs" ref={ref}>
        {thread.map((m, i) => {
          if (m.role === 'u')
            return (
              <UMessage key={i} data-role="user" author="user" position="right" variant="bubble">
                <UTextBlock value={m.text} />
                {m.on?.length ? <span className="on" data-testid="user-on">{words.on(m.on.map(o => o.title ?? o.id).join(', '))}</span> : null}
              </UMessage>
            );
          const last = i === thread.length - 1;
          return (
            <div key={i} className="m a" data-role="assistant">
              <div className="av">✦</div>
              <UMessage author="assistant" position="left" loading={busy && last && !m.text && !m.draft}>
                {m.stale ? <span className="stale" data-testid="stale">{m.stale}</span> : null}
                {m.steps?.length ? <div className="steps">{m.steps.map(step => <Step key={step.id} step={step} words={words} />)}</div> : null}
                {m.draft?.label ? <div className="steps" data-testid="draft-step"><div className="step run"><span className="ic"><span className="spin" /></span><div><b>{m.draft.label}</b></div></div></div> : null}
                {m.draft?.text ? <UMarkedBlock data-testid="draft" value={m.draft.text} /> : null}
                {m.answer && m.text ? <span className="ans" data-testid="answer-only">{words.answerOnly}</span> : null}
                {m.text ? <UMarkedBlock data-testid="reply" value={m.text} /> : null}
                {m.cites?.length ? (
                  <div className="cites" data-testid="cites"><span>{words.cites}</span>{m.cites.map(cite => <button key={cite.id} className="cite" data-cite={cite.id} onClick={() => onCite?.(cite.id)}>{cite.title}</button>)}</div>
                ) : null}
                {last && m.chips?.length ? (
                  <div className="chips">{m.chips.map(chip => <button key={chip} className="chip" data-chip={chip} disabled={busy} onClick={() => onChip(chip)}>{chip}</button>)}</div>
                ) : null}
              </UMessage>
            </div>
          );
        })}
      </div>
      <div className="compose">
        <div className="ctx" data-testid="ctx"><span>📌</span>{context ?? words.context(canEdit)}<span className="grow" /><span data-testid="ctx-rev">{revision ? `r${revision}` : ''}</span></div>
        {pointing.length ? (
          <div className="pointing" data-testid="selection-chip"><span>{words.pointingAt}</span><b>{pointing.map(p => p.title ?? p.id).join(', ')}</b><button aria-label={words.clearSelection} data-act="clear-selection" onClick={onClearPointing}>×</button></div>
        ) : null}
        <UPrompt ref={prompt} id="inp" loading={busy} minRows={1} maxRows={6} aria-label={words.message}
          placeholder={words.placeholder(canEdit, pointing.length > 0)} onSend={submit} onStop={onStop} />
      </div>
    </aside>
  );
}
