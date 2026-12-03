/**
 * content.js — isolated world, document_start (after shared/common.js)
 *
 * • Relays video URLs found by interceptor.js (MAIN world) to the service worker.
 * • Adds a small floating download button on reel / video pages.
 * • Records the player (MediaRecorder) as a fallback when no source file is found.
 */
(() => {
  if (window.__rdContent) return;
  window.__rdContent = true;

  const CHANNEL = '__rd_video_url__';
  const LOG_CH = '__rd_log__';
  const CTRL = '__rd_ctrl__';
  const INLINE_LIMIT = 45 * 1024 * 1024; // larger recordings are saved via <a download>

  const log = RD.logger('content');
  const logInterceptor = RD.logger('interceptor');

  // ─── Messaging helpers ─────────────────────────────────────────────────────
  function send(msg) {
    try {
      return chrome.runtime.sendMessage(msg).catch(() => null);
    } catch {
      return Promise.resolve(null); // extension reloaded; this script is orphaned
    }
  }

  function hello() {
    window.postMessage({ type: CTRL, cmd: 'hello', debug: RD.isDebug() }, '*');
  }

  // ─── Relay from interceptor ────────────────────────────────────────────────
  window.addEventListener('message', (e) => {
    if (e.source !== window || !e.data || typeof e.data !== 'object') return;
    const d = e.data;

    if (d.type === CTRL && d.cmd === 'ready') { hello(); return; }

    if (d.type === LOG_CH) {
      logInterceptor(String(d.msg ?? ''), d.data ?? null);
      return;
    }

    if (d.type === CHANNEL && typeof d.url === 'string' && RD.isFbVideoUrl(d.url)) {
      send({
        type: 'SET_VIDEO_URL',
        url: d.url,
        priority: Number(d.priority) || 0,
        videoId: typeof d.videoId === 'string' ? d.videoId : null,
        hd: !!d.hd,
      });
    }
  });

  // Tell the interceptor our debug setting once known, and ask it to replay.
  chrome.storage.sync.get({ debugLog: false }, () => hello());
  RD.onDebugChange(() => hello());

  /** Ask the interceptor to rescan page JSON, then give the relay a moment. */
  function rescan() {
    window.postMessage({ type: CTRL, cmd: 'rescan' }, '*');
    return new Promise((r) => setTimeout(r, 250));
  }

  // ─── Recording fallback ────────────────────────────────────────────────────
  /** The video the user is most likely watching: largest visible, playing first. */
  function pickVideo() {
    const vh = window.innerHeight;
    const vw = window.innerWidth;
    let best = null;
    let bestScore = 0;
    for (const v of document.querySelectorAll('video')) {
      const r = v.getBoundingClientRect();
      const w = Math.max(0, Math.min(r.right, vw) - Math.max(r.left, 0));
      const h = Math.max(0, Math.min(r.bottom, vh) - Math.max(r.top, 0));
      const score = w * h * (v.paused ? 1 : 2);
      if (score > bestScore) { bestScore = score; best = v; }
    }
    return best;
  }

  function blobToDataUrl(blob) {
    return new Promise((resolve, reject) => {
      const fr = new FileReader();
      fr.onload = () => resolve(fr.result);
      fr.onerror = () => reject(fr.error || new Error('FileReader failed'));
      fr.readAsDataURL(blob);
    });
  }

  function saveViaAnchor(blob, filename) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = filename;
    a.style.display = 'none';
    (document.body || document.documentElement).appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 60_000);
  }

  async function saveRecording(blob, filename) {
    if (blob.size > INLINE_LIMIT) {
      log('recording too large for message, using <a download>', { bytes: blob.size });
      saveViaAnchor(blob, filename);
      return;
    }
    const dataUrl = await blobToDataUrl(blob);
    const res = await send({ type: 'SAVE_RECORDING', dataUrl, filename });
    if (!res?.success) {
      log('SAVE_RECORDING failed, falling back to <a download>', { err: res?.error }, 'error');
      saveViaAnchor(blob, filename);
    }
  }

  let recording = false;

  function startRecording(filename) {
    return new Promise((resolve, reject) => {
      if (recording) return reject(new Error('Already recording'));
      const video = pickVideo();
      if (!video) return reject(new Error('No video on screen — open the reel first'));
      if (!video.readyState) return reject(new Error('Video not loaded yet — play it, then try again'));

      let stream;
      try { stream = video.captureStream(); } catch (e) {
        return reject(new Error(`Can't capture this video (${e.message})`));
      }
      if (!stream.getVideoTracks().length) return reject(new Error('No video track — play the reel first'));
      if (!stream.getAudioTracks().length) log('no audio track; recording video only', null, 'error');

      const mimeType = ['video/webm;codecs=vp9,opus', 'video/webm;codecs=vp8,opus', 'video/webm']
        .find((m) => MediaRecorder.isTypeSupported(m)) || 'video/webm';
      const recorder = new MediaRecorder(stream, { mimeType });
      const chunks = [];
      const wasLoop = video.loop;
      let lastTime = 0;
      let seekFallback = 0;
      let safetyTimer = 0;
      recording = true;
      log('recording start', { mimeType, duration: video.duration });

      const stop = () => { if (recorder.state !== 'inactive') recorder.stop(); };
      const onTime = () => {
        // Reels loop: stop when playback wraps back to the start.
        if (video.currentTime + 0.5 < lastTime) stop();
        lastTime = video.currentTime;
      };
      const cleanup = () => {
        recording = false;
        clearTimeout(seekFallback);
        clearTimeout(safetyTimer);
        video.removeEventListener('ended', stop);
        video.removeEventListener('timeupdate', onTime);
        video.loop = wasLoop;
        stream.getTracks().forEach((t) => t.stop());
      };

      recorder.ondataavailable = (e) => { if (e.data.size > 0) chunks.push(e.data); };
      recorder.onerror = (e) => { cleanup(); reject(new Error(e.error?.message || 'Recorder error')); };
      recorder.onstop = () => {
        cleanup();
        const blob = new Blob(chunks, { type: mimeType });
        const finalName = RD.sanitizeFilename(filename.replace(/\.[^.]+$/, '') + '.webm', 'reel.webm');
        if (!blob.size) return reject(new Error('Recording was empty — play the reel, then try again'));
        saveRecording(blob, finalName)
          .then(() => resolve({ success: true, filename: finalName, sizeBytes: blob.size, method: 'record' }))
          .catch((err) => reject(err));
      };

      const begin = () => {
        clearTimeout(seekFallback);
        video.removeEventListener('seeked', begin);
        if (recorder.state !== 'inactive') return;
        lastTime = 0;
        recorder.start(250);
        video.addEventListener('ended', stop);
        video.addEventListener('timeupdate', onTime);
        video.play().catch((err) => log('play() rejected', { err: err.message }, 'error'));
      };

      // Recording during a seek corrupts the WebM, so seek to 0 first.
      video.loop = false;
      video.addEventListener('seeked', begin);
      seekFallback = setTimeout(begin, 600);
      video.currentTime = 0;

      const dur = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : 120;
      safetyTimer = setTimeout(stop, Math.min((dur + 5) * 1000, 600_000));
    });
  }

  // ─── Floating button (Shadow DOM so Facebook's CSS can't touch it) ─────────
  const ICONS = {
    idle: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/>',
    success: '<polyline points="20 6 9 17 4 12"/>',
    error: '<line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/>',
  };

  const OVERLAY_CSS = `
    :host { all: initial; }
    .wrap { position: fixed; left: 20px; bottom: 20px; z-index: 2147483647;
      display: flex; align-items: center; gap: 8px;
      font: 500 12px/1.2 system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; }
    button { all: unset; box-sizing: border-box; width: 44px; height: 44px; border-radius: 50%;
      display: grid; place-items: center; cursor: pointer; color: #fff; background: #6366f1;
      box-shadow: 0 6px 18px rgba(79,70,229,.45), inset 0 0 0 1px rgba(255,255,255,.12);
      transition: transform .15s ease, background-color .15s ease, box-shadow .15s ease; }
    button:hover { background: #4f46e5; transform: translateY(-2px); }
    button:active { transform: translateY(0); }
    button:focus-visible { outline: 3px solid #a5b4fc; outline-offset: 2px; }
    button[aria-busy="true"] { cursor: progress; }
    .wrap[data-state="success"] button { background: #16a34a; box-shadow: 0 6px 18px rgba(22,163,74,.4); }
    .wrap[data-state="error"] button { background: #dc2626; box-shadow: 0 6px 18px rgba(220,38,38,.4); }
    svg { width: 20px; height: 20px; fill: none; stroke: currentColor; stroke-width: 2.5;
      stroke-linecap: round; stroke-linejoin: round; }
    .spin { width: 18px; height: 18px; border-radius: 50%; border: 2.5px solid rgba(255,255,255,.35);
      border-top-color: #fff; animation: rd-spin .8s linear infinite; }
    @keyframes rd-spin { to { transform: rotate(360deg); } }
    .tip { padding: 6px 10px; border-radius: 8px; background: rgba(24,24,27,.92); color: #fafafa;
      box-shadow: 0 4px 14px rgba(0,0,0,.3); white-space: nowrap; max-width: 260px;
      overflow: hidden; text-overflow: ellipsis; opacity: 0; transform: translateX(-4px);
      transition: opacity .15s ease, transform .15s ease; pointer-events: none; }
    .wrap:hover .tip, .wrap[data-state]:not([data-state="idle"]) .tip { opacity: 1; transform: none; }
    @media (prefers-reduced-motion: reduce) { * { transition: none !important; animation-duration: 2s !important; } }
  `;

  let overlay = null; // { host, wrap, btn, tip, timer }

  function setOverlayState(state, text) {
    if (!overlay) return;
    const { wrap, btn, tip } = overlay;
    clearTimeout(overlay.timer);
    wrap.dataset.state = state;
    tip.textContent = text;
    btn.setAttribute('aria-label', text);
    btn.setAttribute('aria-busy', state === 'working' ? 'true' : 'false');
    btn.innerHTML = state === 'working'
      ? '<span class="spin" aria-hidden="true"></span>'
      : `<svg viewBox="0 0 24 24" aria-hidden="true">${ICONS[state] || ICONS.idle}</svg>`;
    if (state === 'success' || state === 'error') {
      overlay.timer = setTimeout(() => setOverlayState('idle', 'Download reel'), 4000);
    }
  }

  function isVideoPage() {
    return /\/(reels?|watch|videos)(\/|$|\?)/.test(location.pathname + location.search) ||
      /[?&]v=\d/.test(location.search);
  }

  function injectOverlay() {
    if (overlay || !isVideoPage() || !document.body) return;
    const host = document.createElement('div');
    host.setAttribute('data-reeldownloader', '');
    const root = host.attachShadow({ mode: 'closed' });
    root.innerHTML = `<style>${OVERLAY_CSS}</style>
      <div class="wrap" data-state="idle"><button type="button"></button><span class="tip" role="status" aria-live="polite"></span></div>`;
    overlay = {
      host,
      wrap: root.querySelector('.wrap'),
      btn: root.querySelector('button'),
      tip: root.querySelector('.tip'),
      timer: 0,
    };
    overlay.btn.addEventListener('click', onOverlayClick);
    setOverlayState('idle', 'Download reel');
    document.body.appendChild(host);
  }

  function removeOverlay() {
    if (!overlay) return;
    clearTimeout(overlay.timer);
    overlay.host.remove();
    overlay = null;
  }

  async function onOverlayClick() {
    if (!overlay || overlay.wrap.dataset.state === 'working') return;
    setOverlayState('working', 'Finding video…');
    const id = RD.pageVideoId(location.href) || location.pathname.split('/').filter(Boolean).pop() || 'reel';
    const base = RD.sanitizeFilename(`reel_${id}`);

    await rescan();
    const res = await send({ type: 'GET_VIDEO_URL_FOR_CURRENT_TAB', pageUrl: location.href });
    if (res?.url) {
      const dl = await send({ type: 'DOWNLOAD_VIDEO', url: res.url, filename: `${base}.mp4` });
      if (dl?.success) setOverlayState('success', 'Download started');
      else setOverlayState('error', dl?.error || 'Download failed');
      return;
    }

    setOverlayState('working', 'Recording from player…');
    try {
      await startRecording(base);
      setOverlayState('success', 'Saved recording');
    } catch (e) {
      log('overlay recording error', { err: e.message }, 'error');
      setOverlayState('error', e.message);
    }
  }

  // ─── Messages from popup ───────────────────────────────────────────────────
  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    if (msg?.type === 'PING') {
      sendResponse({ ok: true, href: location.href });
      return false;
    }
    if (msg?.type === 'FIND_VIDEO_URL') {
      rescan().then(() => sendResponse({ ok: true }));
      return true;
    }
    if (msg?.type === 'START_RECORDING') {
      startRecording(String(msg.filename || 'reel'))
        .then((r) => sendResponse(r))
        .catch((e) => {
          log('recording error', { err: e.message }, 'error');
          sendResponse({ success: false, error: e.message });
        });
      return true;
    }
    return false;
  });

  // ─── SPA navigation: cheap URL poll ────────────────────────────────────────
  let lastHref = location.href;
  function onNavigate() {
    if (location.href === lastHref) return;
    lastHref = location.href;
    removeOverlay();
    injectOverlay();
  }
  setInterval(onNavigate, 1000);

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', injectOverlay, { once: true });
  } else {
    injectOverlay();
  }
  log('content script loaded', { href: location.href.slice(0, 80) });
})();
