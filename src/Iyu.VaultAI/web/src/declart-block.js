// u-declart-block — draws a declart diagram from its declaration. A report writes one as a `declart` fence whose body is the
// declaration (JSON); u-marked-block hands the parsed body to `declaration`.
import { LitElement, html, css, nothing } from 'lit';
import { registerFenceBlock } from '@iyulab/chat-components';
import { DIAGRAM_FENCE } from './blocks.js';
import { safeSvg } from './svg-safe.js';

// The renderer is a WebAssembly module: it is fetched the first time a page has a diagram, and once per page.
let renderer;
const loadRenderer = () => (renderer ??= import('@iyulab/declart-web'));

// `view` belongs to the `flow` and `hierarchy` kinds only, and the renderer refuses it elsewhere as an unknown field. A model adds it
// to the other kinds often enough (a timeline with `view: "timeline"`) that the stray field is dropped rather than failing the diagram.
const VIEWLESS_KINDS = new Set(['tier', 'matrix', 'comparison', 'timeline']);
export function normalizeDeclaration(declaration) {
  if (!declaration || typeof declaration !== 'object') return declaration;
  if (VIEWLESS_KINDS.has(declaration.kind) && 'view' in declaration) {
    const { view: _dropped, ...rest } = declaration;
    return rest;
  }
  return declaration;
}

export class DeclartBlock extends LitElement {
  static properties = {
    declaration: { type: Object },
    theme: { type: String },
    width: { type: Number },
    _svg: { state: true },
    _error: { state: true },
    _busy: { state: true },
  };

  constructor() {
    super();
    this.theme = 'default';
    this._svg = null;
    this._error = '';
    this._busy = false;
  }

  willUpdate(changed) {
    if (changed.has('declaration') || changed.has('theme') || changed.has('width')) void this._draw();
  }

  async _draw() {
    if (!this.declaration) {
      this._svg = null;
      this._error = '';
      return;
    }
    this._busy = true;
    try {
      const { renderJson } = await loadRenderer();
      const svg = safeSvg(renderJson(JSON.stringify(normalizeDeclaration(this.declaration)), this.theme || 'default', this.width));
      if (!svg) throw new Error('the renderer returned no SVG');
      this._svg = svg;
      this._error = '';
    } catch (e) {
      // A declaration the renderer refuses shows as a short notice in its place; the rest of the report reads on.
      this._error = e?.message ?? String(e);
      this._svg = null;
    } finally {
      this._busy = false;
    }
  }

  render() {
    if (this._error) return html`<figure class="error">⚠ 다이어그램을 그리지 못했습니다: ${this._error}</figure>`;
    if (!this._svg) return this._busy ? html`<figure class="loading">다이어그램 준비 중…</figure>` : nothing;
    return html`<figure>${this._svg}</figure>`;
  }

  static styles = css`
    :host { display: block; margin: 1rem 0; }
    figure { margin: 0; text-align: center; }
    figure svg { max-width: 100%; height: auto; }
    .error {
      color: #b91c1c; background: #fef2f2; border: 1px solid #fecaca;
      border-radius: 6px; padding: .5rem .75rem; font-size: .85rem; text-align: left;
    }
    .loading { color: #6b7280; font-size: .85rem; }
  `;
}

customElements.define('u-declart-block', DeclartBlock);
registerFenceBlock({ lang: DIAGRAM_FENCE, tag: 'u-declart-block', property: 'declaration', as: 'json' });
