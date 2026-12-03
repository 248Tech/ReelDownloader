const $ = (id) => document.getElementById(id);
const rdLog = RD.logger('popup');

const SOURCE_WAIT_MS = 3000;  // how long Download waits for a source URL before recording
const DETECT_POLL_MS = 1500;  // background re-check while the popup is open
const DETECT_POLL_MAX = 10;

const state = {
  tab: null,
  contentReady: false,
  source: null,      // { url, matched, videoId, pageVideoId }
  busy: false,
  hasKey: false,
  settings: { ...RD.DEFAULTS },
  pollTimer: 0,
};

// ─── Init ────────────────────────────────────────────────────────────────────

document.addEventListener('DOMContentLoaded', async () => {
  $('version').textContent = `v${chrome.runtime.getManifest().version}`;

  const [settings, apiKey] = await Promise.all([
    chrome.storage.sync.get(RD.DEFAULTS),
    RD.getApiKey().catch(() => ''),
  ]);
  state.settings = settings;
  state.hasKey = !!apiKey;

  $('captionCheck').checked = !!settings.captionEnabled;
  $('namingCheck').checked = !!settings.aiNaming;
  $('debugBtn').hidden = !settings.debugLog;
  updateKeyHint();

  $('captionCheck').addEventListener('change', (e) => saveToggle('captionEnabled', e.target.checked));
  $('namingCheck').addEventListener('change', (e) => saveToggle('aiNaming', e.target.checked));
  $('downloadBtn').addEventListener('click', onDownload);
  $('copyBtn').addEventListener('click', onCopy);
  $('settingsBtn').addEventListener('click', openSettings);
  $('keyHintLink').addEventListener('click', (e) => { e.preventDefault(); openSettings(); });
  $('debugBtn').addEventListener('click', () => chrome.tabs.create({ url: chrome.runtime.getURL('debug/debug.html') }));

  await detect();
});

function openSettings() {
  chrome.runtime.openOptionsPage();
}

function saveToggle(key, value) {
  state.settings[key] = value;
  chrome.storage.sync.set({ [key]: value });
  updateKeyHint();
}

function aiWanted() {
  return !!(state.settings.captionEnabled || state.settings.aiNaming);
}

function updateKeyHint() {
  $('keyHint').hidden = !(aiWanted() && !state.hasKey);
}

// ─── Detection ───────────────────────────────────────────────────────────────

async function detect() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  state.tab = tab || null;

  if (!tab || !RD.isFacebookPage(tab.url || '')) {
    setHero('off', 'Open a Facebook reel', 'Downloads work on facebook.com reel and video pages.');
    setButton(false, 'Download');
    return;
  }

  setHero('looking', 'Looking for the video…', '');
  setButton(true, 'Download');

  try {
    await chrome.tabs.sendMessage(tab.id, { type: 'FIND_VIDEO_URL' });
    state.contentReady = true;
  } catch (e) {
    rdLog('content script unreachable', { err: e.message });
    state.contentReady = false;
    setHero('error', 'Reload the Facebook tab', 'The page was opened before ReelDownloader was ready.');
    setButton(false, 'Download');
    return;
  }

  await refreshSource();
  if (!state.source?.url) startDetectPoll();
}

async function querySource() {
  if (!state.tab) return null;
  const res = await chrome.runtime.sendMessage({
    type: 'GET_VIDEO_URL',
    tabId: state.tab.id,
    pageUrl: state.tab.url,
  }).catch(() => null);
  return res?.url ? res : null;
}

async function refreshSource() {
  const src = await querySource();
  if (src) state.source = src;
  if (!state.busy) showSourceState();
  return src;
}

function showSourceState() {
  const src = state.source;
  if (src?.url) {
    const sub = src.matched
      ? 'Full-quality MP4 for this reel'
      : src.pageVideoId
        ? 'Full-quality MP4 — couldn’t confirm it’s this exact reel'
        : 'Full-quality MP4';
    setHero('ready', 'Original video found', sub);
  } else {
    setHero('record', 'Will record from the player',
      'No source file yet. Play the reel for a moment, or download now to record it in real time.');
  }
}

function startDetectPoll() {
  let n = 0;
  clearInterval(state.pollTimer);
  state.pollTimer = setInterval(async () => {
    if (state.busy) return;
    if (++n > DETECT_POLL_MAX) { clearInterval(state.pollTimer); return; }
    if (n % 3 === 0 && state.contentReady) {
      await chrome.tabs.sendMessage(state.tab.id, { type: 'FIND_VIDEO_URL' }).catch(() => {});
    }
    const src = await refreshSource();
    if (src) clearInterval(state.pollTimer);
  }, DETECT_POLL_MS);
}

/** Wait up to `timeoutMs` for a source URL (interceptor may still be scanning). */
async function waitForSource(timeoutMs) {
  if (state.source?.url) return state.source;
  const deadline = Date.now() + timeoutMs;
  if (state.contentReady) {
    await chrome.tabs.sendMessage(state.tab.id, { type: 'FIND_VIDEO_URL' }).catch(() => {});
  }
  while (Date.now() < deadline) {
    const src = await querySource();
    if (src) { state.source = src; return src; }
    const left = Math.ceil((deadline - Date.now()) / 1000);
    setLabel(`Looking for source… ${left}s`);
    await sleep(500);
  }
  return null;
}

// ─── Download ────────────────────────────────────────────────────────────────

async function onDownload() {
  if (state.busy || !state.tab) return;
  state.busy = true;
  clearInterval(state.pollTimer);
  setButton(false, 'Starting…', true);
  setHero('working', 'Working…', '');

  const useAi = aiWanted() && state.hasKey;
  // Capture right away while the popup's activeTab grant is fresh.
  const screenshot = useAi ? captureTab() : Promise.resolve(null);
  if (aiWanted() && !state.hasKey) log('warn', 'AI skipped — no OpenAI API key set');

  try {
    const imageDataUrl = await screenshot;
    if (useAi && !imageDataUrl) log('err', 'Screenshot failed — AI features skipped this time');

    const filename = await buildFilename(imageDataUrl);
    const source = await waitForSource(SOURCE_WAIT_MS);

    let result;
    if (source?.url) {
      setLabel('Downloading…');
      log('info', 'Source file found — saving original quality');
      const res = await chrome.runtime.sendMessage({ type: 'DOWNLOAD_VIDEO', url: source.url, filename });
      if (!res?.success) throw new Error(res?.error || 'Download failed');
      log('ok', `Saved ${filename}`);
      result = { title: 'Download started', sub: filename };
    } else {
      if (!state.contentReady) throw new Error('Reload the Facebook tab and try again');
      setLabel('Recording…');
      setHero('working', 'Recording the reel', 'Plays once in real time. You can close this popup.');
      log('info', 'No source file — recording from the player');
      const res = await chrome.tabs.sendMessage(state.tab.id, { type: 'START_RECORDING', filename });
      if (!res?.success) throw new Error(res?.error || 'Recording failed');
      const mb = res.sizeBytes ? ` · ${(res.sizeBytes / 1048576).toFixed(1)} MB` : '';
      log('ok', `Recorded ${res.filename}${mb}`);
      result = { title: 'Recording saved', sub: `${res.filename}${mb}` };
    }

    if (state.settings.captionEnabled && imageDataUrl) await generateCaption(imageDataUrl);
    setHero('done', result.title, result.sub);
    finish('Download again');
  } catch (err) {
    rdLog('download failed', { err: err.message }, 'error');
    log('err', err.message);
    setHero('error', 'Download failed', err.message);
    finish('Try again');
  }
}

function finish(label) {
  state.busy = false;
  setButton(true, label);
}

function captureTab() {
  return new Promise((resolve) => {
    chrome.tabs.captureVisibleTab(state.tab.windowId, { format: 'jpeg', quality: 85 }, (dataUrl) => {
      resolve(chrome.runtime.lastError ? null : (dataUrl || null));
    });
  });
}

async function buildFilename(imageDataUrl) {
  if (state.settings.aiNaming && imageDataUrl) {
    setLabel('Naming…');
    const res = await chrome.runtime.sendMessage({ type: 'GENERATE_FILENAME', imageDataUrl }).catch(() => null);
    if (res?.success) {
      log('ok', `AI name: ${res.name}.mp4`);
      return `${res.name}.mp4`;
    }
    log('err', `AI naming failed (${res?.error || 'no response'}) — using default name`);
  }
  let id = RD.pageVideoId(state.tab.url || '');
  if (!id) {
    try { id = new URL(state.tab.url).pathname.split('/').filter(Boolean).pop(); } catch { /* ignore */ }
  }
  return `${RD.sanitizeFilename(`reel_${id || Date.now()}`)}.mp4`;
}

async function generateCaption(imageDataUrl) {
  setLabel('Writing caption…');
  const res = await chrome.runtime.sendMessage({ type: 'GENERATE_CAPTION', imageDataUrl }).catch(() => null);
  if (res?.success) {
    $('captionText').value = res.caption;
    $('captionCard').hidden = false;
    log('ok', 'Caption ready');
  } else {
    log('err', `Caption failed: ${res?.error || 'no response'}`);
  }
}

async function onCopy() {
  const text = $('captionText').value;
  if (!text) return;
  try {
    await navigator.clipboard.writeText(text);
    $('copyBtn').textContent = 'Copied';
  } catch {
    $('captionText').select();
    $('copyBtn').textContent = 'Press Ctrl+C';
  }
  setTimeout(() => { $('copyBtn').textContent = 'Copy'; }, 1500);
}

// ─── UI helpers ──────────────────────────────────────────────────────────────

function setHero(kind, title, sub) {
  $('hero').dataset.state = kind;
  $('heroTitle').textContent = title;
  $('heroSub').textContent = sub || '';
}

function setButton(enabled, label, busy = false) {
  const btn = $('downloadBtn');
  btn.disabled = !enabled;
  btn.classList.toggle('is-busy', busy);
  btn.setAttribute('aria-busy', busy ? 'true' : 'false');
  setLabel(label);
}

function setLabel(text) {
  $('downloadLabel').textContent = text;
}

let logCount = 0;
function log(level, text) {
  rdLog(text, null, level === 'err' ? 'error' : 'info');
  const li = document.createElement('li');
  if (level === 'ok') li.className = 'ok';
  if (level === 'err' || level === 'warn') li.className = 'err';
  li.textContent = text;
  const list = $('logList');
  list.appendChild(li);
  list.scrollTop = list.scrollHeight;
  $('activityCount').textContent = String(++logCount);
  if (level === 'err') $('activity').open = true;
}

function sleep(ms) {
  return new Promise((r) => setTimeout(r, ms));
}
