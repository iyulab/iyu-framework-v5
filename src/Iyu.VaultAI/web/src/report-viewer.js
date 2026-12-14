import { LitElement, html, css } from 'lit';
import '@iyulab/chat-components';        // u-marked-block
import '@iyulab/chat-components/extra';  // u-chart-block
import './declart-block.js';             // u-declart-block, and the `declart` fence
import { currentBlocks } from './blocks.js';
import { getOutput, getReports, startGeneration } from './api.js';

// One report: its newest output, a list to pick an older one, and a button that starts a new one.
export class ReportViewer extends LitElement {
  static properties = {
    report: { type: Object },
    _file: { state: true },
    _content: { state: true },
    _loading: { state: true },
    _error: { state: true },
    _notice: { state: true },
    _starting: { state: true },
  };

  constructor() {
    super();
    this._file = '';
    this._content = '';
    this._loading = false;
    this._error = '';
    this._notice = '';
    this._starting = false;
  }

  updated(changed) {
    if (changed.has('report') && this.report?.outputs.length > 0) {
      this._file = this.report.outputs[0];
      void this._load();
    }
  }

  async _load() {
    if (!this._file || !this.report) return;
    this._loading = true;
    this._error = '';
    try {
      this._content = currentBlocks(await getOutput(this.report.folder, this._file));
    } catch (e) {
      this._error = `리포트를 불러오지 못했습니다: ${e.message ?? e}`;
      this._content = '';
    } finally {
      this._loading = false;
    }
  }

  // The page carries a <base> naming the viewer's root, so a link to a fragment of the report ("#top") would resolve against the
  // root and leave the report. It is followed inside the report instead: the element with that id or name is scrolled into view.
  _followFragment(e) {
    const link = e.composedPath().find(n => n instanceof HTMLAnchorElement);
    const href = link?.getAttribute('href');
    if (!href?.startsWith('#') || e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey) return;
    e.preventDefault();
    const id = decodeURIComponent(href.slice(1));
    if (!id) { this.scrollTo({ top: 0 }); return; }
    const find = root => {
      for (const element of root.querySelectorAll('*')) {
        if (element.id === id || element.getAttribute('name') === id) return element;
        const inner = element.shadowRoot && find(element.shadowRoot);
        if (inner) return inner;
      }
      return null;
    };
    find(this.renderRoot)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  _select(e) {
    this._file = e.target.value;
    void this._load();
  }

  async _start() {
    this._starting = true;
    this._notice = '';
    try {
      this._notice = await startGeneration(this.report.folder);
    } catch (e) {
      this._notice = `생성을 시작하지 못했습니다: ${e.message ?? e}`;
    } finally {
      this._starting = false;
    }
  }

  // Reads the report's outputs again: a generation started here is written when its run ends, so the list is fetched on request.
  async _refresh() {
    const fresh = (await getReports()).find(r => r.folder === this.report.folder);
    if (fresh) this.report = fresh;
    this._notice = '';
  }

  render() {
    const outputs = this.report?.outputs ?? [];
    return html`
      <div class="article">
        <div class="header">
          <h2>${this.report?.name ?? ''}</h2>
          ${outputs.length > 0 ? html`
            <select @change=${this._select} aria-label="리포트 시점">
              ${outputs.map(f => html`<option value=${f} ?selected=${f === this._file}>${f.replace('.md', '')}</option>`)}
            </select>` : ''}
          <button @click=${this._start} ?disabled=${this._starting}>${this._starting ? '시작하는 중…' : '지금 생성'}</button>
        </div>
        ${this._notice ? html`<div class="notice">${this._notice} <button class="link" @click=${this._refresh}>새로 읽기</button></div>` : ''}
        ${outputs.length === 0
          ? html`<div class="empty">아직 생성된 리포트가 없습니다. 다음 예약 실행 뒤에 보거나, 지금 생성하세요.</div>`
          : this._loading
            ? html`<div class="empty">불러오는 중…</div>`
            : this._error
              ? html`<div class="empty error">${this._error}</div>`
              : html`<u-marked-block .value=${this._content} @click=${this._followFragment}></u-marked-block>`}
      </div>`;
  }

  static styles = css`
    :host { display: flex; flex-direction: column; overflow-y: auto; height: 100%; box-sizing: border-box; }
    .article {
      width: 100%; max-width: 800px; margin: 0 auto; padding: 1.5rem 2rem; box-sizing: border-box;
      display: flex; flex-direction: column; gap: 1rem; flex: 1;
    }
    .header {
      display: flex; align-items: center; gap: 1rem; flex-shrink: 0;
      border-bottom: 1px solid var(--border-color, #ddd); padding-bottom: 1rem;
    }
    h2 { margin: 0; flex: 1; font-size: 1.2rem; }
    select, button { padding: .3rem .6rem; border-radius: 4px; border: 1px solid var(--border-color, #ccc); font: inherit; }
    button { cursor: pointer; background: transparent; color: inherit; }
    button:disabled { cursor: default; opacity: .6; }
    button.link { border: none; padding: 0; text-decoration: underline; }
    .notice { font-size: .9rem; padding: .5rem .75rem; border-radius: 4px; background: var(--surface-muted, #f3f4f6); }
    u-marked-block { display: block; min-width: 0; }
    .empty { padding: 3rem 1rem; color: var(--text-muted, #888); font-size: .95rem; }
    .empty.error { color: #c0392b; }
  `;
}

customElements.define('report-viewer', ReportViewer);
