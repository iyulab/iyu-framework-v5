// The report API the module serves under /api/vault-ai. Requests carry the browser's own credentials; a request that changes something
// carries X-Requested-With, which a form or a link on another site cannot send.

const API = '/api/vault-ai';

async function ok(response) {
  if (response.ok) return response;
  let message = `${response.status}`;
  try {
    const body = await response.json();
    if (body?.detail) message = body.detail;
  } catch { /* not JSON: the status says it */ }
  throw new Error(message);
}

/** @returns {Promise<import('./types.js').ReportInfo[]>} */
export async function getReports() {
  return (await ok(await fetch(`${API}/reports`, { credentials: 'same-origin' }))).json();
}

/** The text of one output of a report. */
export async function getOutput(folder, file) {
  return (await ok(await fetch(`${API}/reports/${encodeURIComponent(folder)}/outputs/${encodeURIComponent(file)}`, { credentials: 'same-origin' }))).text();
}

/** Starts a generation of the report and returns at once with the server's message; the new output appears when the run ends. */
export async function startGeneration(folder) {
  const response = await ok(await fetch(`${API}/reports/${encodeURIComponent(folder)}/start`, {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'X-Requested-With': 'XMLHttpRequest' },
  }));
  return (await response.json()).message ?? '';
}
