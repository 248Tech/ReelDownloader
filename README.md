# Reel Downloader: Facebook Reels and Video Downloader for Windows and Chrome

**Download Facebook Reels and videos in their original HD quality.** Reel Downloader is a free, open-source Facebook video downloader with two parts:

- **a Windows desktop app.** Paste a link to save MP4 or WebM, optionally upscale with AI and write a caption.
- **a Chrome extension.** One click saves the reel you're watching, including reels that need you to be logged in.

No ads, no watermark, no account, and no upload to a third-party website. Everything runs on your PC.

[![Latest release](https://img.shields.io/github/v/release/248Tech/ReelDownloader?label=download&color=6366f1)](https://github.com/248Tech/ReelDownloader/releases/latest)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4)
![Chrome / Edge](https://img.shields.io/badge/Chrome%20%7C%20Edge-MV3%20extension-34a853)
![.NET 8](https://img.shields.io/badge/.NET-8-512bd4)

<p align="center">
  <img src="docs/screenshots/app-encoding.png" alt="Reel Downloader desktop app converting a Facebook Reel to WebM, with a progress bar and an activity log" width="420">
  <img src="docs/screenshots/app-saved.png" alt="Reel Downloader desktop app after a Facebook Reel download, with Play and Show in folder buttons" width="420">
</p>

## Contents

- [Features](#features)
- [Install the Windows app](#install-the-windows-app)
- [Install the Chrome extension](#install-the-chrome-extension)
- [How to download a Facebook Reel](#how-to-download-a-facebook-reel)
- [Settings](#settings)
- [FAQ](#faq)
- [Build from source](#build-from-source)

## Features

| | Windows app | Chrome extension |
|---|---|---|
| Original quality (no re-compression) | ✅ MP4 | ✅ MP4 |
| WebM output | ✅ lossless AV1 or VP9 | Only when recording the player |
| Login-only and private reels | ❌ | ✅ uses your browser session |
| AI upscaling (Real-ESRGAN, 2× / 4×) | ✅ | ❌ |
| AI caption and hashtags (OpenAI) | ✅ | ✅ (plus AI file names) |
| Paste, drag-drop, Ctrl+V or command line | ✅ | ❌ |

- **Original quality.** Facebook already serves Reels as high-bitrate AV1 or H.264. The app saves that stream as-is, so a typical reel finishes in seconds.
- **Lossless WebM.** WebM output keeps Facebook's AV1 video bit-for-bit and only converts the audio to Opus. If you need VP9 for older devices, a fast re-encode is one setting away.
- **Fixes itself.** The yt-dlp engine updates itself every few days, and a failed download triggers an update and one retry. Facebook changes often.
- **Small footprint.** It's a single exe with no installer. Downloaded tools stay in a `tools` folder next to the exe and nothing is written to the registry.
- **Private by default.** Your OpenAI key (optional) is encrypted with your Windows account. AI features send one video frame and nothing else.

## Install the Windows app

1. Download **`ReelDownloader-2.0.0-win-x64.exe`** from the [latest release](https://github.com/248Tech/ReelDownloader/releases/latest).
   - The lite build, **`ReelDownloader-2.0.0-win-x64-lite.exe`** (about 300 KB), works the same way but needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) installed.
2. Put it in a folder of its own, for example `C:\Tools\ReelDownloader\`. The app keeps its downloads, settings and tools next to the exe, so it's fully portable.
3. Double-click it. The exe isn't code-signed yet, so Windows SmartScreen may show **"Windows protected your PC"**. Click **More info**, then **Run anyway**.
4. On the first download, the app fetches **yt-dlp** and **ffmpeg** (about 100 MB, one time only) into the `tools` folder.

**Requirements:** Windows 10 (1809 or later) or Windows 11, 64-bit. Enhance (AI upscaling) also needs a GPU with Vulkan support.

To uninstall, delete the folder.

## Install the Chrome extension

The extension isn't on the Chrome Web Store yet, so you install it in developer mode. It takes about a minute and works in Chrome, Edge, Brave and other Chromium browsers.

1. Download **`ReelDownloader-extension-1.1.0.zip`** from the [latest release](https://github.com/248Tech/ReelDownloader/releases/latest) and unzip it into a folder you'll keep.
2. Open `chrome://extensions` (in Edge, `edge://extensions`).
3. Turn on **Developer mode** (top right).
4. Click **Load unpacked** and select the unzipped folder, the one that contains `manifest.json`.
5. Pin **ReelDownloader** from the puzzle-piece menu so the button is always visible.

<p align="center">
  <img src="docs/screenshots/extension-popup.png" alt="Reel Downloader Chrome extension popup in light and dark mode, showing 'Original video found' and a Download button" width="640">
</p>

To update, unzip the new version over the same folder and click the reload icon on `chrome://extensions`.

## How to download a Facebook Reel

**With the Windows app**

1. Copy the reel's link, for example `https://www.facebook.com/reel/1234567890`. Share → Copy link works.
2. Open Reel Downloader. Facebook links on the clipboard are filled in automatically. Otherwise, press **Ctrl+V** anywhere in the window or drag the link in.
3. Pick **MP4** or **WebM**, then press **Enter** or click **Download**.
4. When it's done, click **Play** or **Show in folder**. Press **Esc** to cancel at any time.

From the command line, `ReelDownloader.exe https://www.facebook.com/reel/1234567890` opens the app and starts downloading right away.

**With the Chrome extension**

1. Open a reel or video on facebook.com and let it start playing.
2. Click the toolbar icon, or the round download button at the bottom left of the page, and then **Download**.
3. If the original file can't be found, the extension records the player instead and saves a WebM.

## Settings

<p align="center">
  <img src="docs/screenshots/app-settings.png" alt="Reel Downloader settings: save folder, WebM codec, OpenAI caption key, Real-ESRGAN model and yt-dlp updates" width="420">
  <img src="docs/screenshots/extension-options.png" alt="Reel Downloader Chrome extension options: quick download, OpenAI key, AI caption, AI file name and debug logging" width="420">
</p>

- **Save to.** The download folder. The default is `downloads` next to the exe.
- **WebM video.** *Keep original* is instant and lossless. *Always VP9* re-encodes for older players.
- **AI caption.** Add an OpenAI API key to get a caption with hashtags saved as a `.txt` next to the video.
- **Enhance model.** Real-ESRGAN *Anime video* is fastest and supports 2×. The *4×* models are sharper but slower.
- **Tools.** Shows the yt-dlp version and lets you update it now.

## FAQ

**Is it free?** Yes. There are no ads and no account. AI captions use your own OpenAI key and are optional.

**What quality do I get?** The highest Facebook offers, saved without re-compression (often 1080×1920 AV1 for Reels).

**Why does a download fail?** Usually the reel is private or login-only, which the desktop app can't access, so use the extension for those. Or Facebook changed something: the app updates yt-dlp and retries automatically. You can also click **Update now** in Settings.

**Does the MP4 play everywhere?** Facebook now delivers most Reels as AV1. Windows 11, Chrome, Edge, Firefox, VLC and modern phones play it. On an old device, choose WebM with *Always VP9*.

**Instagram, TikTok or YouTube?** It's built for Facebook. The app uses yt-dlp, so other links may work, but they aren't supported.

**Is downloading Facebook videos legal?** Download only videos you own or have permission to save, and follow Facebook's Terms and copyright law. This tool is for personal archiving.

## Build from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
.\build.ps1          # dist\ReelDownloader.exe, self-contained (~63 MB)
.\build.ps1 -Lite    # framework-dependent (~280 KB, needs the .NET 8 Desktop Runtime)
```

If the SDK is a per-user install, set `DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet` first.

```
src/            Windows app (WinForms, .NET 8): MainForm (UI), DownloadEngine (yt-dlp/ffmpeg pipeline), Controls/Theme
extension/      Chrome MV3 extension: background/, content/, popup/, options/, debug/, shared/
docs/           screenshots
build.ps1       desktop build
ReelDownloader.ps1, reel.bat   legacy CLI (superseded by `ReelDownloader.exe <url>`)
```

See [ROADMAP.md](ROADMAP.md) for what's next. Issues and pull requests are welcome.

---

*Reel Downloader isn't affiliated with or endorsed by Meta or Facebook. It is built on [yt-dlp](https://github.com/yt-dlp/yt-dlp), [FFmpeg](https://ffmpeg.org) and [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN).*
