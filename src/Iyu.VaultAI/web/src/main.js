import { app } from '@iyulab/modern-app';
import { html } from 'lit';
import { getReports } from './api.js';
import './report-viewer.js';

// The server writes the host's settings into the page: <script>window.__VAULT_AI_CONFIG__={"basePath":"/...","title":"..."}</script>.
const config = globalThis.__VAULT_AI_CONFIG__ ?? {};
const basePath = config.basePath ?? '/vault-ai-reports';
const title = config.title ?? '리포트';

const reports = await getReports();

await app.load({
  basepath: basePath,
  // A report's icon is the host's /icons/{name}.svg, named by the `icon` of the report's info.json.
  iconBasepath: '/icons/',
  layout: {
    type: 'sidebar',
    title,
    main: reports.map(r => ({ type: 'link', label: r.name, href: `${basePath}/${r.folder}`, ...(r.icon ? { icon: r.icon } : {}) })),
  },
  routes: [
    ...reports.map(r => ({ path: r.folder, render: () => html`<report-viewer .report=${r}></report-viewer>` })),
    {
      index: true,
      render: () => reports.length > 0
        ? html`<report-viewer .report=${reports[0]}></report-viewer>`
        : html`<p style="padding:2rem;color:var(--text-muted,#888)">생성된 리포트가 없습니다.</p>`,
    },
  ],
  theme: { default: 'system' },
});
