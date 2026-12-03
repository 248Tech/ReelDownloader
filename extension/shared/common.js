/**
 * shared/common.js — helpers shared by the service worker, content script and
 * extension pages (popup / options / debug). Exposes `globalThis.RD`.
 *
 * Debug logging is OFF by default (storage.sync `debugLog`). When on, entries
 * are buffered in memory and flushed at most once per second. Only the service
 * worker writes to storage, so there are no read-modify-write races between
 * contexts: everyone else forwards batches to it with an `RD_LOG` message.
 */
(() => {
  if (globalThis.RD) return;

  const LOG_KEY = 'rd_debug_log';
  const LOG_MAX = 1000;
  const PENDING_MAX = 300; // entries kept while the debug flag is still loading
  const IS_SW = typeof ServiceWorkerGlobalScope !== 'undefined' && self instanceof ServiceWorkerGlobalScope;

  // ─── Debug logger ────────────────────────────────────────────────────────
  let debugOn = null; // null = flag not loaded yet
  let buf = [];
  let timer = null;
  const debugListeners = new Set();

  function setDebug(v) {
    debugOn = !!v;
    if (!debugOn) {
      buf = [];
      clearTimeout(timer);
      timer = null;
    } else if (buf.length) {
      schedule();
    }
    debugListeners.forEach((fn) => { try { fn(debugOn); } catch { /* ignore */ } });
  }

  try {
    chrome.storage.sync.get({ debugLog: false }, (r) => setDebug(r?.debugLog));
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area === 'sync' && changes.debugLog) setDebug(changes.debugLog.newValue);
    });
  } catch {
    debugOn = false;
  }

  function schedule() {
    if (timer) return;
    timer = setTimeout(flush, 1000);
  }

  let writeChain = Promise.resolve();
  function persist(entries) {
    writeChain = writeChain.then(async () => {
      const r = await chrome.storage.local.get({ [LOG_KEY]: [] });
      let log = (Array.isArray(r[LOG_KEY]) ? r[LOG_KEY] : []).concat(entries);
      if (log.length > LOG_MAX) log = log.slice(-LOG_MAX);
      await chrome.storage.local.set({ [LOG_KEY]: log });
    }).catch(() => {});
  }

  function flush() {
    timer = null;
    if (!debugOn || !buf.length) return;
    const entries = buf;
    buf = [];
    if (IS_SW) {
      persist(entries);
      return;
    }
    try {
      const p = chrome.runtime.sendMessage({ type: 'RD_LOG', entries });
      if (p && typeof p.catch === 'function') p.catch(() => {});
    } catch { /* extension context gone (reloaded) */ }
  }

  function push(entry) {
    if (debugOn === false) return;
    if (debugOn === null && buf.length >= PENDING_MAX) return;
    buf.push(entry);
    if (debugOn) {
      console.log(`[RD:${entry.src}]`, entry.msg, entry.data ?? '');
      schedule();
    }
  }

  function logger(src) {
    return (msg, data, lvl) => push({
      ts: Date.now(), src, lvl: lvl || 'info', msg: String(msg), data: data ?? null,
    });
  }

  /** Service worker: accept a batch forwarded from another context. */
  function ingest(entries) {
    if (!Array.isArray(entries) || debugOn === false) return;
    for (const e of entries.slice(0, PENDING_MAX)) {
      if (e && typeof e === 'object') push({
        ts: Number(e.ts) || Date.now(),
        src: String(e.src || 'unknown').slice(0, 20),
        lvl: e.lvl === 'error' ? 'error' : 'info',
        msg: String(e.msg ?? '').slice(0, 500),
        data: e.data ?? null,
      });
    }
  }

  // ─── URL helpers ─────────────────────────────────────────────────────────
  const FB_MEDIA_HOST = /(^|\.)(facebook\.com|fbcdn\.net)$/i;

  function isFacebookPage(url) {
    try { return /(^|\.)facebook\.com$/i.test(new URL(url).hostname); } catch { return false; }
  }

  function isFbVideoUrl(url) {
    try {
      const u = new URL(url);
      return u.protocol === 'https:' && FB_MEDIA_HOST.test(u.hostname) && u.pathname.includes('.mp4');
    } catch { return false; }
  }

  function hasDashParams(url) {
    try {
      const u = new URL(url);
      return u.searchParams.has('bytestart') || u.searchParams.has('byteend');
    } catch { return false; }
  }

  function cleanVideoUrl(url) {
    try {
      const u = new URL(url);
      // Only re-serialise when needed: rewriting the query re-encodes signed params.
      if (!u.searchParams.has('bytestart') && !u.searchParams.has('byteend')) return url;
      u.searchParams.delete('bytestart');
      u.searchParams.delete('byteend');
      return u.toString();
    } catch { return url; }
  }

  /** fbcdn URLs often carry `efg` = base64 JSON that includes the video_id. */
  function videoIdFromCdnUrl(url) {
    try {
      const efg = new URL(url).searchParams.get('efg');
      if (!efg) return null;
      let b64 = efg.replace(/ /g, '+').replace(/-/g, '+').replace(/_/g, '/');
      while (b64.length % 4) b64 += '=';
      const m = /"video_id"\s*:\s*"?(\d{6,})/.exec(atob(b64));
      return m ? m[1] : null;
    } catch { return null; }
  }

  /** Video id of the reel/video the page URL points at, or null (feeds, share links). */
  function pageVideoId(pageUrl) {
    try {
      const u = new URL(pageUrl);
      const v = u.searchParams.get('v');
      if (v && /^\d{6,}$/.test(v)) return v;
      const m = /\/(?:reels?|videos|watch)\/(?:[^/]+\/)*?(\d{6,})(?:\/|$)/.exec(u.pathname);
      return m ? m[1] : null;
    } catch { return null; }
  }

  function sanitizeFilename(name, fallback = 'reel') {
    const clean = String(name || '')
      .replace(/[\\/:*?"<>|\u0000-\u001f]+/g, '_')
      .replace(/^[\s.]+|[\s.]+$/g, '')
      .slice(0, 120);
    return clean || fallback;
  }

  // ─── Settings ────────────────────────────────────────────────────────────
  /**
   * The OpenAI key lives in storage.local (never synced). Older versions kept
   * it in storage.sync — migrate it on first read.
   */
  async function getApiKey() {
    const { openAiKey: local = '' } = await chrome.storage.local.get('openAiKey');
    if (local) return local;
    const { openAiKey: synced = '' } = await chrome.storage.sync.get('openAiKey');
    if (synced) {
      await chrome.storage.local.set({ openAiKey: synced });
      await chrome.storage.sync.remove('openAiKey');
    }
    return synced;
  }

  async function setApiKey(key) {
    await chrome.storage.local.set({ openAiKey: String(key || '').trim() });
    await chrome.storage.sync.remove('openAiKey');
  }

  const DEFAULTS = Object.freeze({
    captionEnabled: false,
    aiNaming: false,
    quickDownload: false,
    downloadFolder: 'ReelDownloader',
    debugLog: false,
  });

  globalThis.RD = Object.freeze({
    LOG_KEY,
    DEFAULTS,
    logger,
    ingest,
    isDebug: () => debugOn === true,
    onDebugChange: (fn) => debugListeners.add(fn),
    isFacebookPage,
    isFbVideoUrl,
    hasDashParams,
    cleanVideoUrl,
    videoIdFromCdnUrl,
    pageVideoId,
    sanitizeFilename,
    getApiKey,
    setApiKey,
  });
})();
