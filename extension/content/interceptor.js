/**
 * interceptor.js — MAIN world, document_start
 *
 * Finds progressive (audio+video) MP4 URLs in Facebook's own data:
 *   • GraphQL / ajax responses (fetch + XHR), priority 2
 *   • JSON <script type="application/json"> blobs in the page, priority 1
 *
 * Each URL is tagged with the nearest video id so the extension can pick the
 * reel the user is actually looking at. Results go to content.js through
 * window.postMessage; everything found is kept and replayed when content.js
 * says hello (it loads in a separate world and may start listening later).
 *
 * Kept deliberately cheap: only API responses are scanned, bodies over 8 MB are
 * skipped, duplicates are dropped, and debug logs are only posted when the
 * user enabled debug logging.
 */
(() => {
  if (window.__rdInterceptor) return;
  window.__rdInterceptor = true;

  const CHANNEL = '__rd_video_url__';
  const LOG_CH = '__rd_log__';
  const CTRL = '__rd_ctrl__';
  const MAX_BODY = 8 * 1024 * 1024;
  const ID_LOOKBACK = 4000;

  const KEYS = [
    ['playable_url_quality_hd', true],
    ['browser_native_hd_url', true],
    ['hd_src', true],
    ['playable_url', false],
    ['browser_native_sd_url', false],
    ['video_url', false],
    ['sd_src', false],
  ];
  const ID_PATTERNS = [
    /"video_id":"?(\d{6,})/g,
    /"videoId":"?(\d{6,})/g,
    /"id":"(\d{8,})"/g,
  ];

  // ── Debug log (posted to content.js only when enabled) ───────────────────
  let cfgKnown = false;
  let debug = false;
  const preLog = [];
  function log(msg, data) {
    if (!cfgKnown) { if (preLog.length < 50) preLog.push({ msg, data: data ?? null }); return; }
    if (!debug) return;
    window.postMessage({ type: LOG_CH, msg, data: data ?? null }, '*');
  }

  // ── Found URLs ───────────────────────────────────────────────────────────
  const found = new Map(); // url -> { url, priority, videoId, hd }

  function post(c) {
    window.postMessage({ type: CHANNEL, url: c.url, priority: c.priority, videoId: c.videoId, hd: c.hd }, '*');
  }

  /** Undo JSON string escaping (\/ and \uXXXX) inside a matched URL. */
  function unescapeJson(s) {
    return s
      .replace(/\\\//g, '/')
      .replace(/\\u([0-9a-fA-F]{4})/g, (_, h) => String.fromCharCode(parseInt(h, 16)));
  }

  function cleanUrl(url) {
    try {
      const u = new URL(url);
      // Only re-serialise when needed: rewriting the query re-encodes signed params.
      if (!u.searchParams.has('bytestart') && !u.searchParams.has('byteend')) return url;
      u.searchParams.delete('bytestart');
      u.searchParams.delete('byteend');
      return u.toString();
    } catch { return url; }
  }

  function isCandidate(url) {
    if (typeof url !== 'string' || !url.startsWith('https://') || !url.includes('.mp4')) return false;
    if (url.includes('_preview')) return false;
    try {
      const u = new URL(url);
      if (!/(^|\.)(fbcdn\.net|facebook\.com)$/i.test(u.hostname)) return false;
      return !u.searchParams.has('bytestart') && !u.searchParams.has('byteend');
    } catch { return false; }
  }

  function idFromEfg(url) {
    try {
      const efg = new URL(url).searchParams.get('efg');
      if (!efg) return null;
      let b64 = efg.replace(/ /g, '+').replace(/-/g, '+').replace(/_/g, '/');
      while (b64.length % 4) b64 += '=';
      const m = /"video_id"\s*:\s*"?(\d{6,})/.exec(atob(b64));
      return m ? m[1] : null;
    } catch { return null; }
  }

  /** Nearest video id that appears before `idx` in `text`. */
  function idBefore(text, idx) {
    const start = Math.max(0, idx - ID_LOOKBACK);
    const win = text.slice(start, idx);
    let bestPos = -1;
    let bestId = null;
    for (const re of ID_PATTERNS) {
      re.lastIndex = 0;
      let m;
      while ((m = re.exec(win)) !== null) {
        if (m.index > bestPos) { bestPos = m.index; bestId = m[1]; }
      }
    }
    return bestId;
  }

  function emit(rawUrl, priority, hd, text, idx, source, force) {
    if (!isCandidate(rawUrl)) return false;
    const url = cleanUrl(rawUrl);
    const prev = found.get(url);
    if (prev && !force && prev.priority >= priority && (prev.hd || !hd)) return false;
    const videoId = prev?.videoId || idFromEfg(url) || idBefore(text, idx);
    const c = {
      url,
      priority: Math.max(priority, prev?.priority ?? 0),
      videoId: videoId || null,
      hd: !!(hd || prev?.hd),
    };
    found.set(url, c);
    post(c);
    log(`URL [${source}] pri=${c.priority} id=${c.videoId || '?'} hd=${c.hd}`, { url: url.slice(0, 120) });
    return true;
  }

  /** Scan text for progressive MP4 URLs. Returns the number of new URLs. */
  function parse(text, priority, source, force = false) {
    if (!text || text.indexOf('.mp4') === -1) return 0;
    let n = 0;
    const seen = new Set();

    // Pass 1: known keys — JSON-escaped (\/) and plain.
    for (const [key, hd] of KEYS) {
      if (text.indexOf(`"${key}"`) === -1) continue;
      const reEsc = new RegExp(`"${key}":"(https:\\\\/\\\\/[^"]{10,1000}?\\.mp4[^"]{0,1500}?)"`, 'g');
      const reRaw = new RegExp(`"${key}":\\s*"(https://[^"]{10,1000}?\\.mp4[^"]{0,1500}?)"`, 'g');
      let m;
      while ((m = reEsc.exec(text)) !== null) {
        const url = unescapeJson(m[1]);
        seen.add(url);
        if (emit(url, priority, hd, text, m.index, `${source}:${key}`, force)) n++;
      }
      while ((m = reRaw.exec(text)) !== null) {
        seen.add(m[1]);
        if (emit(m[1], priority, hd, text, m.index, `${source}:${key}`, force)) n++;
      }
    }

    // Pass 2: any other fbcdn MP4 URL (escaped JSON).
    const brute = /https:\\\/\\\/(?:[^"\\]|\\\/){10,2000}?\.mp4[^"]{0,1500}?(?=")/g;
    let m2;
    while ((m2 = brute.exec(text)) !== null) {
      const url = unescapeJson(m2[0]);
      if (seen.has(url)) continue;
      if (emit(url, priority, false, text, m2.index, `${source}:brute`, force)) n++;
    }
    return n;
  }

  // ── Network hooks (API endpoints only) ───────────────────────────────────
  const WANT_URL = /\/api\/graphql|\/ajax\//;
  const WANT_TYPE = /json|text\/|javascript/i;

  function requestUrl(input) {
    try {
      if (typeof input === 'string') return input;
      if (input instanceof Request) return input.url;
      return String(input);
    } catch { return ''; }
  }

  function wantBody(contentType, contentLength) {
    if (contentType && !WANT_TYPE.test(contentType)) return false;
    const len = Number(contentLength) || 0;
    return len <= MAX_BODY;
  }

  const origFetch = window.fetch;
  window.fetch = function (input, ...rest) {
    const promise = origFetch.call(this, input, ...rest);
    try {
      if (WANT_URL.test(requestUrl(input))) {
        promise.then((res) => {
          if (!res.ok || !wantBody(res.headers.get('content-type'), res.headers.get('content-length'))) return;
          res.clone().text().then((t) => {
            if (t.length <= MAX_BODY) parse(t, 2, 'fetch');
          }).catch(() => {});
        }).catch(() => {});
      }
    } catch { /* never break the page */ }
    return promise;
  };

  const origOpen = XMLHttpRequest.prototype.open;
  const origSend = XMLHttpRequest.prototype.send;

  XMLHttpRequest.prototype.open = function (method, url, ...rest) {
    try { this.__rdScan = WANT_URL.test(String(url)); } catch { this.__rdScan = false; }
    return origOpen.call(this, method, url, ...rest);
  };

  XMLHttpRequest.prototype.send = function (...args) {
    if (this.__rdScan) {
      this.addEventListener('load', () => {
        try {
          if (this.responseType && this.responseType !== 'text') return;
          if (!wantBody(this.getResponseHeader('content-type'), this.getResponseHeader('content-length'))) return;
          const t = this.responseText || '';
          if (t.length <= MAX_BODY) parse(t, 2, 'xhr');
        } catch { /* ignore */ }
      });
    }
    return origSend.apply(this, args);
  };

  // ── Page JSON scan (priority 1) ──────────────────────────────────────────
  const scannedScripts = new WeakSet();
  function scanJsonScripts(force = false) {
    let n = 0;
    for (const s of document.querySelectorAll('script[type="application/json"]')) {
      if (!force && scannedScripts.has(s)) continue;
      scannedScripts.add(s);
      const t = s.textContent;
      if (t && t.length <= MAX_BODY) n += parse(t, 1, 'json', force);
    }
    return n;
  }

  function startPeriodicScan() {
    let ticks = 0;
    const timer = setInterval(() => {
      const n = scanJsonScripts();
      if (n > 0 || ++ticks >= 10) clearInterval(timer);
    }, 2000);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', () => { scanJsonScripts(); startPeriodicScan(); }, { once: true });
  } else {
    scanJsonScripts();
    startPeriodicScan();
  }

  // ── Control channel from content.js ──────────────────────────────────────
  window.addEventListener('message', (e) => {
    if (e.source !== window || e.data?.type !== CTRL) return;
    if (e.data.cmd === 'hello') {
      const wasKnown = cfgKnown;
      cfgKnown = true;
      debug = !!e.data.debug;
      if (!wasKnown && debug) {
        for (const p of preLog) window.postMessage({ type: LOG_CH, msg: p.msg, data: p.data }, '*');
      }
      preLog.length = 0;
      for (const c of found.values()) post(c); // replay anything found before content.js listened
    } else if (e.data.cmd === 'rescan') {
      const n = scanJsonScripts(true);
      log(`rescan found=${n} total=${found.size}`);
    }
  });

  window.postMessage({ type: CTRL, cmd: 'ready' }, '*');
  log('interceptor initialised', { href: location.href.slice(0, 80) });
})();
