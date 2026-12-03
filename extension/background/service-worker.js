importScripts('../shared/common.js');

const log = RD.logger('sw');

// ─── Per-tab candidate store ─────────────────────────────────────────────────
// Each tab keeps up to MAX_CANDIDATES video URLs seen on the page, tagged with
// the Facebook video id when we can work it out. When the popup asks for "the"
// video we prefer the candidate whose id matches the reel in the tab URL, so a
// prefetched *next* reel can't hijack the download.
//
// Priority: 2 = GraphQL/network response, 1 = page JSON scan, 0 = webRequest.
// The in-memory cache is authoritative while the worker lives; it is mirrored
// to chrome.storage.session (debounced) so it survives worker restarts.

const TTL_MS = 10 * 60_000;
const MAX_CANDIDATES = 30;
const PERSIST_DELAY_MS = 300;

const sessionKey = (tabId) => `rd_tab_${tabId}`;
const cache = new Map();         // tabId -> candidate[]
const persistTimers = new Map(); // tabId -> timeout id

let chain = Promise.resolve();
function serial(fn) {
  const p = chain.then(fn);
  chain = p.catch(() => {});
  return p;
}

async function loadCandidates(tabId) {
  if (!cache.has(tabId)) {
    const key = sessionKey(tabId);
    const r = await chrome.storage.session.get(key);
    const v = r[key];
    cache.set(tabId, Array.isArray(v?.cands) ? v.cands : []);
  }
  const now = Date.now();
  const fresh = cache.get(tabId).filter((c) => now - c.ts < TTL_MS);
  cache.set(tabId, fresh);
  return fresh;
}

function schedulePersist(tabId) {
  clearTimeout(persistTimers.get(tabId));
  persistTimers.set(tabId, setTimeout(() => {
    persistTimers.delete(tabId);
    const cands = cache.get(tabId);
    if (cands) chrome.storage.session.set({ [sessionKey(tabId)]: { cands } }).catch(() => {});
  }, PERSIST_DELAY_MS));
}

function addCandidate(tabId, { url, priority = 0, videoId = null, hd = false }) {
  if (typeof url !== 'string' || !RD.isFbVideoUrl(url) || RD.hasDashParams(url)) return Promise.resolve();
  return serial(async () => {
    const clean = RD.cleanVideoUrl(url);
    const id = (typeof videoId === 'string' && /^\d{6,}$/.test(videoId) ? videoId : null)
      || RD.videoIdFromCdnUrl(clean);
    const pri = Number(priority) | 0;
    let cands = await loadCandidates(tabId);
    const existing = cands.find((c) => c.url === clean);
    if (existing) {
      existing.ts = Date.now();
      existing.priority = Math.max(existing.priority, pri);
      existing.videoId = existing.videoId || id;
      existing.hd = existing.hd || !!hd;
    } else {
      cands.push({ url: clean, videoId: id, priority: pri, hd: !!hd, ts: Date.now() });
      if (cands.length > MAX_CANDIDATES) cands = cands.slice(-MAX_CANDIDATES);
      cache.set(tabId, cands);
      log(`candidate pri=${pri} id=${id || '?'} hd=${!!hd}`, { url: clean.slice(0, 100) });
    }
    schedulePersist(tabId);
  });
}

// Matched pool: same video → prefer HD, then source reliability, then newest.
const rankMatched = (a, b) => (b.hd - a.hd) || (b.priority - a.priority) || (b.ts - a.ts);
// Fallback pool (old behaviour): highest priority, newest, then HD.
const rankFallback = (a, b) => (b.priority - a.priority) || (b.ts - a.ts) || (b.hd - a.hd);

function resolveVideo(tabId, pageUrl) {
  return serial(async () => {
    const cands = await loadCandidates(tabId);
    const pageId = RD.pageVideoId(pageUrl || '');
    const matchedPool = pageId ? cands.filter((c) => c.videoId === pageId) : [];
    const matched = matchedPool.length > 0;
    const best = matched
      ? [...matchedPool].sort(rankMatched)[0]
      : [...cands].sort(rankFallback)[0];
    const res = {
      url: best?.url ?? null,
      videoId: best?.videoId ?? null,
      pageVideoId: pageId,
      matched,
      count: cands.length,
    };
    log(`resolve tab=${tabId} page=${pageId || '?'} matched=${matched} n=${cands.length}`,
      { url: res.url ? res.url.slice(0, 80) : null });
    return res;
  });
}

chrome.tabs.onRemoved.addListener((tabId) => {
  cache.delete(tabId);
  clearTimeout(persistTimers.get(tabId));
  persistTimers.delete(tabId);
  chrome.storage.session.remove(sessionKey(tabId)).catch(() => {});
});

// ─── webRequest: progressive (non-DASH) MP4s requested by the player ─────────
chrome.webRequest.onBeforeRequest.addListener(
  (details) => {
    if (details.tabId < 0) return;
    const url = details.url;
    if (url.includes('_preview') || RD.hasDashParams(url)) return;
    addCandidate(details.tabId, { url, priority: 0 });
  },
  { urls: ['*://*.fbcdn.net/*.mp4*'] },
);

// ─── Downloads ───────────────────────────────────────────────────────────────

async function downloadTarget(basename) {
  const { quickDownload, downloadFolder } = await chrome.storage.sync.get({
    quickDownload: RD.DEFAULTS.quickDownload,
    downloadFolder: RD.DEFAULTS.downloadFolder,
  });
  const name = RD.sanitizeFilename(basename, 'reel.mp4');
  const folder = String(downloadFolder || '')
    .split(/[/\\]+/)
    .map((p) => RD.sanitizeFilename(p, ''))
    .filter(Boolean)
    .join('/');
  return {
    filename: quickDownload && folder ? `${folder}/${name}` : name,
    saveAs: !quickDownload,
  };
}

async function startDownload(url, basename) {
  const target = await downloadTarget(basename);
  const downloadId = await chrome.downloads.download({
    url,
    filename: target.filename,
    saveAs: target.saveAs,
    conflictAction: 'uniquify',
  });
  log('download started', { downloadId, filename: target.filename });
  return { downloadId, filename: target.filename };
}

// ─── Messages ────────────────────────────────────────────────────────────────

function respond(promise, sendResponse) {
  promise
    .then((res) => sendResponse(res))
    .catch((err) => {
      log('handler error', { err: err?.message }, 'error');
      sendResponse({ success: false, error: err?.message || String(err) });
    });
  return true; // keep the channel open for the async response
}

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  // Only accept messages from our own extension (pages + content scripts).
  if (sender.id !== chrome.runtime.id) return false;

  switch (message?.type) {
    case 'RD_LOG':
      RD.ingest(message.entries);
      return false;

    case 'SET_VIDEO_URL': {
      const tabId = sender.tab?.id;
      if (tabId == null) return false;
      addCandidate(tabId, message);
      return false;
    }

    case 'GET_VIDEO_URL':
      return respond(resolveVideo(message.tabId, message.pageUrl), sendResponse);

    case 'GET_VIDEO_URL_FOR_CURRENT_TAB': {
      const tabId = sender.tab?.id;
      if (tabId == null) { sendResponse({ url: null }); return false; }
      return respond(resolveVideo(tabId, message.pageUrl || sender.tab.url), sendResponse);
    }

    case 'DOWNLOAD_VIDEO': {
      if (!RD.isFbVideoUrl(message.url)) {
        sendResponse({ success: false, error: 'Refusing to download a non-Facebook URL' });
        return false;
      }
      return respond(
        startDownload(message.url, message.filename || 'reel.mp4')
          .then((r) => ({ success: true, ...r })),
        sendResponse,
      );
    }

    case 'SAVE_RECORDING': {
      // Content script sends the recording as a data: URL string — runtime
      // messages are JSON, so ArrayBuffers/Blobs don't survive, and MV3 service
      // workers have no URL.createObjectURL. chrome.downloads accepts data URLs.
      const dataUrl = message.dataUrl;
      if (typeof dataUrl !== 'string' || !dataUrl.startsWith('data:video/')) {
        sendResponse({ success: false, error: 'Invalid recording payload' });
        return false;
      }
      log('SAVE_RECORDING', { filename: message.filename, chars: dataUrl.length });
      return respond(
        startDownload(dataUrl, message.filename || 'reel.webm')
          .then((r) => ({ success: true, ...r })),
        sendResponse,
      );
    }

    case 'GENERATE_CAPTION':
      return respond(
        generateCaption(message.imageDataUrl).then((caption) => ({ success: true, caption })),
        sendResponse,
      );

    case 'GENERATE_FILENAME':
      return respond(
        generateFilename(message.imageDataUrl).then((name) => ({ success: true, name })),
        sendResponse,
      );

    default:
      return false;
  }
});

// ─── OpenAI helpers ──────────────────────────────────────────────────────────

async function openAiVision(imageDataUrl, prompt, maxTokens, detail = 'auto') {
  if (typeof imageDataUrl !== 'string' || !imageDataUrl.startsWith('data:image/')) {
    throw new Error('No screenshot available');
  }
  const apiKey = await RD.getApiKey();
  if (!apiKey) throw new Error('Add your OpenAI API key in Settings');

  const response = await fetch('https://api.openai.com/v1/chat/completions', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${apiKey}` },
    body: JSON.stringify({
      model: 'gpt-4o',
      messages: [{
        role: 'user',
        content: [
          { type: 'image_url', image_url: { url: imageDataUrl, detail } },
          { type: 'text', text: prompt },
        ],
      }],
      max_tokens: maxTokens,
    }),
  });
  if (!response.ok) {
    const err = await response.json().catch(() => ({}));
    throw new Error(err.error?.message || `OpenAI API error ${response.status}`);
  }
  const data = await response.json();
  return String(data.choices?.[0]?.message?.content || '').trim();
}

async function generateFilename(imageDataUrl) {
  const slug = await openAiVision(
    imageDataUrl,
    'Look at this video frame and reply with ONLY a short filename slug (3–5 words, lowercase, hyphen-separated, no extension, no punctuation). Examples: golden-retriever-playing-fetch, sunset-beach-timelapse, cooking-pasta-tutorial.',
    30,
    'low',
  );
  return slug.toLowerCase().replace(/[^a-z0-9-]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 80) || 'reel';
}

async function generateCaption(imageDataUrl) {
  const caption = await openAiVision(
    imageDataUrl,
    'Generate an engaging social media caption for this Facebook Reel. Make it punchy and optimized for engagement. Include 5–8 relevant hashtags at the end.',
    500,
  );
  if (!caption) throw new Error('Empty response from OpenAI');
  return caption;
}

// Migrate an API key stored by older versions in storage.sync.
chrome.runtime.onInstalled.addListener(() => { RD.getApiKey().catch(() => {}); });
