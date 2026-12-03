# Overhaul roadmap

## Done: v2.0 desktop and v1.1 extension (2026-12-02)

**Desktop**
- New UI built on owner-drawn controls (toggle, segmented, input, card) with DPI-scaled layout, a dark title bar and scrollbars, and taskbar progress.
- A status card with stages and ETA, plus Play / Show in folder / Copy caption when a download finishes.
- MP4 is now the default and is saved with no re-encode. Before, every download was re-encoded to VP9, which made small jobs slow.
- yt-dlp reports the exact output path (`--print after_move:filepath`) instead of the app guessing the newest `.mp4`.
- Progress never goes backwards, and progress lines from the tools are kept out of the log. The log is batched (one UI update every 120 ms) and capped at 1,500 lines.
- Tool downloads write to `.part` files and are moved into place only when finished, so a cancelled first run no longer leaves a corrupt `ffmpeg.exe` behind. ffplay is no longer extracted.
- Temporary work goes in `.rd-work/` and is always cleaned up, including after a cancel or an error. The old version left gigabytes of PNG frames behind.
- yt-dlp updates itself every 3 days, and a failed download triggers one update and retry.
- Errors show the actual line from the tool, plus a plain-language explanation in the UI.
- The API key is encrypted with DPAPI, and the old plaintext key is migrated. Settings are written atomically.
- Falls back to `%LOCALAPPDATA%` when the exe's folder is read-only.
- Running `ReelDownloader.exe <url>` starts a download directly.
- The build is smaller: English-only resources and no PDB bring it from 68 to 63 MB. `-Lite` produces a 268 KB build.
- WebM pipeline is probe-driven. Facebook serves AV1 + HE-AAC, so the video is stream-copied (bit-exact) and only audio becomes Opus at 1.25× the source bitrate. For an 11 s reel this takes 0.4 s instead of 11 s, and the file is 32 % smaller. If the copy fails, it falls back to a re-encode.
- The forced-VP9 encode uses realtime/cpu-used 5, a CRF scaled by resolution, a bitrate cap relative to the source, tiles from the frame width, and `-g` set to 10 s. On a 26 s H.264 reel at 1100×718 the encode went from 15.1 s to 3.6 s (about 4× faster) at the same size, with SSIM 0.9930 vs 0.9928. A full 26 s AV1 reel at 1652×1078, download included, now takes 11 s; the encode alone used to take 28.5 s. Enhance output keeps good/cpu-used 4 with alt-ref.

**Extension**
- The recording fallback works again. ArrayBuffer messages and `createObjectURL` in the service worker were both broken; it now uses a data URL.
- Candidate URLs are tracked per video id, so prefetched reels no longer replace the one you're watching.
- Debug logging is off by default and buffered when on. Network scanning is limited to GraphQL/ajax responses, and the `tabs` permission is gone.
- Popup, options and debug pages are redesigned with light and dark themes. The on-page button uses Shadow DOM.

## Next, in priority order

### 1. Confirm against live Facebook
- [ ] Record real GraphQL responses as fixtures in `extension/test/fixtures` and add node tests for `parseForCombinedUrls` and the video-id lookback. The id heuristic is the main thing not yet checked against current Facebook.
- [ ] Desktop smoke test of the whole matrix: MP4, WebM, Enhance at 2× and 4×, caption, cancel at every stage, and the first run with an empty `tools/`.

### 2. Reliability
- [ ] Check SHA-256 for downloaded tools (yt-dlp publishes `SHA2-256SUMS`, gyan.dev publishes `.sha256`).
- [ ] Optional browser cookies for login-gated reels (`--cookies-from-browser firefox`). Chrome and Edge app-bound encryption blocks reading their cookies, so this should go through the extension bridge (item 4).
- [ ] Rescale fonts when moving between monitors with different DPI (layout already rescales).
- [ ] Single instance: a second launch with a URL hands it to the running window.

### 3. Lighter
- [ ] Swap the ~100 MB ffmpeg "essentials" build for a minimal build (only the h264/vp9/opus/aac/png codecs are used), or use yt-dlp's own ffmpeg builds.
- [ ] Enhance: process in chunks of N frames so disk use stays bounded on long clips (today it writes every frame twice as PNG).
- [ ] Make the `-Lite` build the default once a runtime check and install prompt exist.

### 4. One product
- [ ] Native-messaging bridge: the extension's button sends the URL and cookies to the desktop app for WebM, Enhance or caption. The extension keeps the logged-in session; the desktop app does the heavy work.
- [ ] Shared settings model, so the AI model and key are configured in one place.
- [ ] Delete `ReelDownloader.ps1` and `reel.bat`; `ReelDownloader.exe <url>` replaces them.

### 5. Ship
- [ ] Unit tests: extract the yt-dlp and ffmpeg line parsers and `ProgressPlan` into testable classes, then add an xUnit project.
- [ ] CI: build both front ends, zip the extension, and attach them to GitHub Releases.
- [ ] Code signing (to avoid SmartScreen) and an in-app update check.
- [ ] Queue and history: paste several links and see past downloads.
