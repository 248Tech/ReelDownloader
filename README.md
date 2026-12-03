# Reel Downloader

Save Facebook Reels in their original quality. There are two independent front ends:

| | Desktop app (`src/`) | Chrome extension (`extension/`) |
|---|---|---|
| What it is | WinForms app (.NET 8) that drives yt-dlp and ffmpeg | MV3 extension that grabs the video URL while you browse |
| Best for | Pasting links, WebM output, AI upscaling, captions | One-click saving from the reel you're watching |
| Login-gated reels | No (yt-dlp runs without your cookies) | Yes (uses your browser session) |

## Desktop app

```
dist\ReelDownloader.exe                         # open the app
dist\ReelDownloader.exe https://facebook.com/reel/123   # prefill the link and start right away
```

- **Paste, drop, or Ctrl+V** a link anywhere in the window. Facebook links on the clipboard are filled in automatically. **Enter** downloads and **Esc** cancels.
- **MP4** (the default) saves the original stream with no re-encode, so it finishes in seconds.
- **WebM** keeps Facebook's original AV1 video (lossless, instant) and only converts the AAC audio to Opus at a matched bitrate. Settings → *WebM video → Always VP9* re-encodes for older devices instead, using fast realtime VP9 with a resolution-scaled CRF and a bitrate cap tied to the source, so the file never grows past the original.
- **Enhance** upscales with Real-ESRGAN (needs a Vulkan GPU and is slow). **AI caption** sends one frame to OpenAI and saves a `.txt` next to the video.
- The tools (yt-dlp and ffmpeg, plus Real-ESRGAN when Enhance is on) download on first use into `tools\`. yt-dlp updates itself every 3 days. If a download fails, it updates and retries once.
- Settings (Ctrl+,) cover the output folder, OpenAI key and model, the Enhance model, and a manual yt-dlp update. The key is encrypted with Windows DPAPI.
- Data lives next to the exe (portable). If that folder isn't writable, it moves to `%LOCALAPPDATA%\ReelDownloader`.

### Build

Requires the .NET 8 SDK.

```powershell
.\build.ps1          # dist\ReelDownloader.exe, self-contained (~63 MB, runs anywhere)
.\build.ps1 -Lite    # framework-dependent (~270 KB, needs the .NET 8 Desktop Runtime)
```

If the SDK is a per-user install, set `DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet` first.

## Chrome extension

Load `extension/` unpacked from `chrome://extensions` (Developer mode). Open a reel and click the toolbar icon or the round button at the bottom left of the page.

- It downloads the original MP4 when the URL is found. If it isn't, it records the player instead (WebM).
- AI caption and AI file name are optional and use your OpenAI key, which is stored locally and not synced.
- Debug logging is off by default. Turn it on in Options when troubleshooting.

## Layout

```
src/            desktop app: MainForm (UI), DownloadEngine (pipeline), Controls/Theme (design system)
extension/      MV3 extension: background/, content/, popup/, options/, debug/, shared/
build.ps1       desktop build
ReelDownloader.ps1, reel.bat   legacy CLI (superseded by `ReelDownloader.exe <url>`)
```

See [ROADMAP.md](ROADMAP.md) for the overhaul plan.
