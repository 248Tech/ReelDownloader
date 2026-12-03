const $ = (id) => document.getElementById(id);
const SOURCES = new Set(['interceptor', 'content', 'sw', 'popup']);

let lastKey = '';

function fmtTime(ts) {
  return new Date(ts).toISOString().slice(11, 23);
}

function span(cls, text) {
  const s = document.createElement('span');
  s.className = cls;
  s.textContent = text;
  return s;
}

function render(entries) {
  $('count').textContent = `${entries.length} entries`;
  const key = `${entries.length}:${entries[entries.length - 1]?.ts ?? ''}`;
  if (key === lastKey) return; // nothing new
  lastKey = key;

  const box = $('log');
  const stick = window.innerHeight + window.scrollY >= document.body.scrollHeight - 40;
  const frag = document.createDocumentFragment();

  if (!entries.length) {
    frag.appendChild(span('empty', 'No entries yet. Turn on debug logging, open a reel and press Download.'));
  }
  for (const e of entries) {
    const row = document.createElement('div');
    row.className = 'row';
    const src = SOURCES.has(e.src) ? e.src : 'unknown';
    row.append(
      span('ts', `[${fmtTime(e.ts)}] `),
      span(`src src-${src}`, `[${String(e.src || 'unknown')}]`),
      span(e.lvl === 'error' ? 'lvl-error' : '', ` ${String(e.msg ?? '')}`),
    );
    if (e.data != null) row.append(span('data', ` ${JSON.stringify(e.data).slice(0, 300)}`));
    frag.appendChild(row);
  }
  box.replaceChildren(frag);
  if (stick) window.scrollTo(0, document.body.scrollHeight);
}

async function load() {
  const r = await chrome.storage.local.get({ [RD.LOG_KEY]: [] });
  render(Array.isArray(r[RD.LOG_KEY]) ? r[RD.LOG_KEY] : []);
}

async function updateNotice() {
  const { debugLog } = await chrome.storage.sync.get({ debugLog: false });
  $('offNotice').hidden = !!debugLog;
}

$('refreshBtn').addEventListener('click', () => { lastKey = ''; load(); });

$('clearBtn').addEventListener('click', async () => {
  await chrome.storage.local.set({ [RD.LOG_KEY]: [] });
  lastKey = '';
  load();
});

$('enableBtn').addEventListener('click', () => chrome.storage.sync.set({ debugLog: true }));

$('copyBtn').addEventListener('click', async () => {
  const r = await chrome.storage.local.get({ [RD.LOG_KEY]: [] });
  const text = (r[RD.LOG_KEY] || []).map((e) => {
    const data = e.data != null ? ` ${JSON.stringify(e.data)}` : '';
    return `[${fmtTime(e.ts)}] [${e.src}] ${e.msg}${data}`;
  }).join('\n');
  await navigator.clipboard.writeText(text);
  $('copyBtn').textContent = 'Copied';
  setTimeout(() => { $('copyBtn').textContent = 'Copy all'; }, 1500);
});

// Live updates without polling: react to storage changes.
chrome.storage.onChanged.addListener((changes, area) => {
  if (area === 'local' && changes[RD.LOG_KEY] && document.visibilityState === 'visible') load();
  if (area === 'sync' && changes.debugLog) updateNotice();
});
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'visible') load();
});

updateNotice();
load();
