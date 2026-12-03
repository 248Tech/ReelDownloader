using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReelDownloader;

public enum LogLevel { Header, Info, Ok, Warn, Error }

public enum Stage { Preparing, Downloading, Enhancing, Encoding, Captioning, Done }

/// <summary>Overall progress (0–100, monotonic within a run) plus a human detail line.</summary>
public readonly record struct ProgressInfo(Stage Stage, int Percent, string? Detail);

public record DownloadRequest(
    string       Url,
    string       OutputDir,
    OutputFormat Format,
    bool         Restore,
    int          Scale,
    string       EsrganModel,
    bool         Caption,
    string?      ApiKey,
    string       CaptionModel,
    bool         WebmForceVp9 = false);

public record DownloadResult(string FilePath, long Bytes, string? Caption);

/// <summary>A tool exited non-zero; Message is the most useful line of its output.</summary>
public class ToolException(string message) : Exception(message);

public sealed class DownloadEngine
{
    private readonly string toolsDir;

    private static readonly HttpClient Http = CreateHttp();
    private static readonly TimeSpan YtDlpUpdateInterval = TimeSpan.FromDays(3);

    private string YtDlp   => Path.Combine(toolsDir, "yt-dlp.exe");
    private string Ffmpeg  => Path.Combine(toolsDir, "ffmpeg.exe");
    private string Ffprobe => Path.Combine(toolsDir, "ffprobe.exe");
    private string Esrgan  => Path.Combine(toolsDir, "realesrgan-ncnn-vulkan.exe");
    private string YtDlpStamp => Path.Combine(toolsDir, "yt-dlp.checked");

    public DownloadEngine(string toolsDir)
    {
        this.toolsDir = toolsDir;
        Directory.CreateDirectory(toolsDir);
    }

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("ReelDownloader/2.0");
        return h;
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Pipeline
    // ═════════════════════════════════════════════════════════════════════════

    public async Task<DownloadResult> RunAsync(
        DownloadRequest req, IProgress<ProgressInfo> progress, Action<LogLevel, string> log, CancellationToken ct)
    {
        var p = new ProgressPlan(progress, req);
        Directory.CreateDirectory(req.OutputDir);

        // Work dir lives on the output drive so the final move is a rename.
        string work = Path.Combine(req.OutputDir, ".rd-work", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        try { File.SetAttributes(Path.Combine(req.OutputDir, ".rd-work"), FileAttributes.Directory | FileAttributes.Hidden); } catch { }

        try
        {
            // ── 1. Tools ─────────────────────────────────────────────────────
            p.Report(Stage.Preparing, 0, "Checking tools…");
            await EnsureYtDlp(log, p, ct);
            await EnsureFfmpeg(log, p, ct); // yt-dlp needs it to merge DASH video+audio
            if (req.Restore) await EnsureEsrgan(log, p, ct);
            await MaybeUpdateYtDlp(log, p, force: false, ct);
            p.Report(Stage.Preparing, 1, null);

            // ── 2. Download ──────────────────────────────────────────────────
            log(LogLevel.Header, "Downloading");
            bool direct = !req.Restore && req.Format == OutputFormat.Mp4;
            string dlDir = direct ? req.OutputDir : work;

            string downloaded;
            try
            {
                downloaded = await YtDlpDownload(req.Url, dlDir, work, log, p, ct);
            }
            catch (ToolException ex) when (!ct.IsCancellationRequested)
            {
                // Facebook changes often; a stale yt-dlp is the #1 cause of failures. Update once and retry.
                log(LogLevel.Warn, ex.Message);
                if (!await MaybeUpdateYtDlp(log, p, force: true, ct)) throw;
                log(LogLevel.Info, "Retrying with updated yt-dlp…");
                downloaded = await YtDlpDownload(req.Url, dlDir, work, log, p, ct);
            }
            log(LogLevel.Ok, $"Downloaded {Path.GetFileName(downloaded)} ({FormatBytes(new FileInfo(downloaded).Length)})");
            p.Report(Stage.Downloading, 1, null);

            // ── 3. Enhance / encode ──────────────────────────────────────────
            string final = downloaded;
            if (!direct)
            {
                string stem = Path.GetFileNameWithoutExtension(downloaded);
                string ext  = req.Format == OutputFormat.WebM ? ".webm" : ".mp4";
                string suffix = req.Restore ? $"_x{EffectiveScale(req)}" : "";
                final = UniquePath(Path.Combine(req.OutputDir, stem + suffix + ext));

                if (req.Restore) await RestoreAndEncode(downloaded, final, work, req, log, p, ct);
                else             await Encode(downloaded, final, req, log, p, ct);
            }
            long bytes = new FileInfo(final).Length;
            log(LogLevel.Ok, $"Saved {Path.GetFileName(final)} ({FormatBytes(bytes)})");

            // ── 4. Caption ───────────────────────────────────────────────────
            string? caption = null;
            if (req.Caption)
                caption = await GenerateCaption(final, req, work, log, p, ct);

            p.Report(Stage.Done, 1, Path.GetFileName(final));
            return new DownloadResult(final, bytes, caption);
        }
        finally
        {
            TryDeleteDir(work);
            try
            {
                string root = Path.Combine(req.OutputDir, ".rd-work");
                if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
            }
            catch { }
        }
    }

    // ── yt-dlp ───────────────────────────────────────────────────────────────

    private async Task<string> YtDlpDownload(
        string url, string outDir, string work, Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        string? finalPath = null;
        string? lastDest = null, planned = null;
        int part = 0;
        double lastTotal = -1;
        DateTime started = DateTime.Now;

        string[] args =
        [
            "--no-playlist", "--newline", "--no-colors", "--encoding", "utf-8",
            "--no-mtime", "--windows-filenames",
            "--ffmpeg-location", toolsDir,
            "-f", "bv*[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/bv*+ba/b",
            "--merge-output-format", "mp4",
            "-P", outDir, "-P", "temp:" + work,
            "-o", "reel_%(id)s.%(ext)s",
            "--progress",
            "--progress-template", "download:[rd]%(progress.downloaded_bytes)s/%(progress.total_bytes,progress.total_bytes_estimate)s/%(progress.speed)s/%(progress.eta)s",
            "--print", "before_dl:RDPLAN:%(_filename)s",
            "--print", "after_move:RDFILE:%(filepath)s",
            url,
        ];

        await RunProcess(YtDlp, args, log, line =>
        {
            if (line.StartsWith("[rd]"))
            {
                var parts = line[4..].Split('/');
                if (parts.Length >= 4 && TryNum(parts[0], out double done) && TryNum(parts[1], out double total) && total > 0)
                {
                    if (lastTotal > 0 && Math.Abs(total - lastTotal) > 1 && done < total * 0.5) part++; // video → audio stream
                    lastTotal = total;
                    double f = Math.Min(1, done / total);
                    double overall = part == 0 ? f * 0.85 : 0.85 + Math.Min(1, f) * 0.15;
                    string detail = $"{FormatBytes((long)done)} of {FormatBytes((long)total)}";
                    if (TryNum(parts[2], out double spd) && spd > 0) detail += $"  ·  {FormatBytes((long)spd)}/s";
                    if (TryNum(parts[3], out double eta) && eta >= 0) detail += $"  ·  {FormatEta(eta)} left";
                    p.Report(Stage.Downloading, overall, detail);
                }
                return true;
            }
            if (line.StartsWith("RDFILE:")) { finalPath = line[7..].Trim(); return true; }

            var m = Regex.Match(line, @"^\[(?:download|Merger)\] (?:Destination: |Merging formats into "")(.+?)""?$");
            if (m.Success) lastDest = m.Groups[1].Value;
            m = Regex.Match(line, @"^\[download\] (.+) has already been downloaded");
            if (m.Success) { lastDest = m.Groups[1].Value; log(LogLevel.Info, "Already downloaded — reusing existing file."); return true; }

            if (line.StartsWith("RDPLAN:")) { planned = line[7..].Trim(); return true; }
            return line.StartsWith("[download]");
        }, ct);

        foreach (var cand in new[] { finalPath, lastDest, planned })
            if (!string.IsNullOrEmpty(cand) && File.Exists(cand)) return cand;

        // Last resort: newest media file written during this run.
        var newest = new DirectoryInfo(outDir).EnumerateFiles("reel_*.*")
            .Where(f => f.LastWriteTime >= started.AddSeconds(-2) && f.Extension is ".mp4" or ".webm" or ".mkv")
            .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
        return newest?.FullName ?? throw new ToolException("yt-dlp finished but no video file was produced.");
    }

    private async Task<bool> MaybeUpdateYtDlp(Action<LogLevel, string> log, ProgressPlan p, bool force, CancellationToken ct)
    {
        try
        {
            DateTime last = File.Exists(YtDlpStamp) ? File.GetLastWriteTimeUtc(YtDlpStamp) : DateTime.MinValue;
            if (!force && DateTime.UtcNow - last < YtDlpUpdateInterval) return false;
            if (force && DateTime.UtcNow - last < TimeSpan.FromMinutes(10)) return false; // already fresh

            p.Report(Stage.Preparing, 0.5, "Checking for yt-dlp updates…");
            bool updated = false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            await RunProcess(YtDlp, ["-U"], log, line =>
            {
                if (line.Contains("Updated yt-dlp to", StringComparison.OrdinalIgnoreCase)) { updated = true; log(LogLevel.Ok, line.Trim()); }
                return true;
            }, timeout.Token, throwOnError: false);
            File.WriteAllText(YtDlpStamp, DateTime.UtcNow.ToString("O"));
            return updated;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { log(LogLevel.Warn, "yt-dlp update check timed out."); return false; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { log(LogLevel.Warn, $"yt-dlp update check failed: {ex.Message}"); return false; }
    }

    /// <summary>Manual update (Settings). Returns yt-dlp's own summary line.</summary>
    public async Task<string> UpdateYtDlpAsync(Action<LogLevel, string> log, CancellationToken ct)
    {
        var p = new ProgressPlan(new Progress<ProgressInfo>(), null);
        await EnsureYtDlp(log, p, ct);
        string summary = "yt-dlp is up to date.";
        await RunProcess(YtDlp, ["-U"], log, line =>
        {
            if (line.Contains("yt-dlp", StringComparison.OrdinalIgnoreCase) &&
                (line.Contains("up to date", StringComparison.OrdinalIgnoreCase) || line.Contains("Updated", StringComparison.Ordinal)))
                summary = line.Trim();
            return false;
        }, ct, throwOnError: false);
        try { File.WriteAllText(YtDlpStamp, DateTime.UtcNow.ToString("O")); } catch { }
        return summary;
    }

    public async Task<string?> GetYtDlpVersionAsync(CancellationToken ct)
    {
        if (!File.Exists(YtDlp)) return null;
        try { var (o, _) = await Capture(YtDlp, ["--version"], ct); return o.Trim(); }
        catch { return null; }
    }

    // ── Encode (no enhancement) ──────────────────────────────────────────────

    /// <summary>
    /// Source → WebM. Facebook serves AV1 (sometimes VP9/H.264) with AAC audio. WebM allows
    /// AV1/VP9/VP8 + Opus/Vorbis, so any stream already in one of those is copied bit-exact
    /// (instant, lossless). Only what WebM can't hold is re-encoded.
    /// </summary>
    private async Task Encode(string src, string dst, DownloadRequest req, Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        log(LogLevel.Header, "Converting to WebM");
        var m = await Probe(src, ct);
        bool copyVideo = !req.WebmForceVp9 && WebmVideoCodecs.Contains(m.VCodec ?? "");

        try
        {
            await RunWebm(copyVideo);
        }
        catch (ToolException ex) when (copyVideo && !ct.IsCancellationRequested)
        {
            // Odd stream the WebM muxer rejects — re-encode instead of failing the download.
            log(LogLevel.Warn, $"Stream copy failed ({ex.Message}) — re-encoding to VP9.");
            TryDelete(dst);
            await RunWebm(copyVideo: false);
        }

        async Task RunWebm(bool copyVideo)
        {
            var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
                                          "-i", src, "-map", "0:v:0", "-map", "0:a:0?", "-dn", "-sn" };
            if (copyVideo)
            {
                args.AddRange(["-c:v", "copy"]);
                log(LogLevel.Info, $"Video: {CodecName(m.VCodec)} {Dims(m)} — copied as-is (lossless)");
            }
            else
            {
                var (vargs, desc) = Vp9Args(m, m.Width, m.Height, highQuality: false);
                args.AddRange(vargs);
                log(LogLevel.Info, $"Video: {CodecName(m.VCodec)} {Dims(m)} → {desc}");
            }
            args.AddRange(OpusArgs(m, log));
            args.AddRange(["-cues_to_front", "1", "-f", "webm", "-y", dst]);
            await RunFfmpeg(args, m.Duration, 0, Stage.Encoding, log, p, ct);
        }
    }

    private static readonly HashSet<string> WebmVideoCodecs = new(["av1", "vp9", "vp8"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> WebmAudioCodecs = new(["opus", "vorbis"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// VP9 settings, benchmarked on real reels (i5-14400F, 1100×718 H.264, 26 s):
    ///   old  good/cpu-used 4, CRF 31     15.1 s  SSIM 0.9930  (output larger than the source)
    ///   new  realtime/cpu-used 5, CRF 33  3.6 s  SSIM 0.9928  (same size), -g 300 then −10 % size
    /// cpu-used 5/6 in "good" mode was slower than 4 here; realtime mode gives ~4× the speed for
    /// ~0.2 % less SSIM. High quality mode (Enhance output, where Real-ESRGAN dominates the time
    /// anyway) keeps good/cpu-used 4 with alt-ref frames and a lower CRF.
    /// </summary>
    private static (string[] Args, string Desc) Vp9Args(MediaInfo m, int width, int height, bool highQuality)
    {
        int shortSide = width > 0 && height > 0 ? Math.Min(width, height) : 720;
        // Resolution-scaled CRF (after Google's VP9 VOD guidance), one notch looser for realtime speed.
        int crf = shortSide switch { <= 480 => 35, <= 720 => 34, <= 1080 => 33, <= 1440 => 31, _ => 30 };
        if (highQuality) crf -= 4;

        // Constrained quality: cap the average bitrate relative to the source so the output is never
        // bloated past what the source carried. VP9 needs ~40 % more bits than AV1/HEVC for equal quality.
        long cap = 0;
        if (!highQuality && m.VBitrate > 0)
        {
            double factor = (m.VCodec ?? "").ToLowerInvariant() switch
            {
                "av1" or "hevc" or "vp9" => 1.4,
                "h264" => 1.0,
                _ => 0.8, // mpeg4/vp8 and older
            };
            cap = (long)Math.Max(150, m.VBitrate * factor / 1000);
        }

        // Tile columns (log2): one per 256 px of width, up to 16. Pairs with row-mt for parallelism —
        // portrait reels are narrow, so row-mt carries most of the threading.
        int tiles = width > 0 ? Math.Clamp((int)Math.Floor(Math.Log2(width / 256.0)), 0, 4) : 2;
        int gop = m.Fps > 0 ? (int)Math.Clamp(Math.Round(m.Fps * 10), 30, 300) : 300; // keyframe ≤ every 10 s

        var a = new List<string>
        {
            "-c:v", "libvpx-vp9", "-pix_fmt", "yuv420p",
            "-crf", crf.ToString(CultureInfo.InvariantCulture), "-b:v", cap > 0 ? $"{cap}k" : "0",
            "-row-mt", "1", "-tile-columns", tiles.ToString(CultureInfo.InvariantCulture),
            "-g", gop.ToString(CultureInfo.InvariantCulture),
        };
        a.AddRange(highQuality
            ? ["-deadline", "good", "-cpu-used", "4", "-lag-in-frames", "25", "-auto-alt-ref", "1"]
            : ["-deadline", "realtime", "-cpu-used", "5"]);

        string desc = $"VP9 (CRF {crf}{(cap > 0 ? $", ≤ {cap} kb/s" : "")}{(highQuality ? ", high quality" : "")})";
        return ([.. a], desc);
    }

    /// <summary>Opus/Vorbis is copied; anything else becomes Opus at a bitrate matched to the source.</summary>
    private static string[] OpusArgs(MediaInfo m, Action<LogLevel, string> log)
    {
        if (m.ACodec == null) return [];
        if (WebmAudioCodecs.Contains(m.ACodec))
        {
            log(LogLevel.Info, $"Audio: {CodecName(m.ACodec)} — copied as-is");
            return ["-c:a", "copy"];
        }
        // Facebook audio is HE-AAC at 48–80 kb/s; Opus needs a little more to be transparent to it.
        // Re-encoding at 128k+ only adds size — the source detail isn't there.
        int kbps = m.ABitrate > 0
            ? Math.Clamp((int)Math.Round(m.ABitrate * 1.25 / 1000 / 16) * 16, 64, 160)
            : 128;
        log(LogLevel.Info, $"Audio: {CodecName(m.ACodec)}{(m.ABitrate > 0 ? $" {m.ABitrate / 1000} kb/s" : "")} → Opus {kbps} kb/s");
        return ["-c:a", "libopus", "-b:a", $"{kbps}k", "-vbr", "on"];
    }

    /// <summary>MP4 output only exists for Enhance (plain MP4 is saved straight from yt-dlp).</summary>
    private static string[] H264Args() =>
        ["-c:v", "libx264", "-crf", "17", "-preset", "medium", "-pix_fmt", "yuv420p", "-movflags", "+faststart"];

    private static string CodecName(string? c) => (c ?? "").ToLowerInvariant() switch
    {
        "av1" => "AV1", "vp9" => "VP9", "vp8" => "VP8", "h264" => "H.264", "hevc" => "HEVC",
        "aac" => "AAC", "opus" => "Opus", "vorbis" => "Vorbis", "mp3" => "MP3", "" => "unknown",
        var x => x.ToUpperInvariant(),
    };

    private static string Dims(MediaInfo m) => m.Width > 0 ? $"{m.Width}×{m.Height}" : "";

    // ── Real-ESRGAN ──────────────────────────────────────────────────────────

    private static int EffectiveScale(DownloadRequest r) => r.EsrganModel == "realesr-animevideov3" ? r.Scale : 4;

    private async Task RestoreAndEncode(
        string src, string dst, string work, DownloadRequest req, Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        int scale = EffectiveScale(req);
        log(LogLevel.Header, $"Enhancing with Real-ESRGAN ({scale}× · {req.EsrganModel})");
        if (scale != req.Scale) log(LogLevel.Warn, $"{req.EsrganModel} only supports 4× — using 4×.");

        string rawDir = Path.Combine(work, "frames_raw");
        string upDir  = Path.Combine(work, "frames_up");
        Directory.CreateDirectory(rawDir);
        Directory.CreateDirectory(upDir);

        var m = await Probe(src, ct);
        string fps = m.FpsRational;
        double dur = m.Duration;
        double fpsNum = ParseRate(fps);
        int estFrames = (int)Math.Max(1, dur * fpsNum);

        // a) extract frames — 0..8 % of the Enhancing stage
        p.Report(Stage.Enhancing, 0, "Extracting frames…");
        using (var poll = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var t = PollCount(rawDir, estFrames, f => p.Report(Stage.Enhancing, f * 0.08, $"Extracting frames… {f:P0}"), poll.Token);
            await RunProcess(Ffmpeg, ["-hide_banner", "-nostdin", "-loglevel", "error", "-i", src,
                                       "-fps_mode", "passthrough", Path.Combine(rawDir, "f%08d.png")], log, null, ct);
            await poll.CancelAsync(); await t;
        }
        int total = Directory.EnumerateFiles(rawDir, "*.png").Count();
        if (total == 0) throw new ToolException("ffmpeg extracted no frames.");
        log(LogLevel.Info, $"{total} frames at {fpsNum:0.##} fps — this can take a while.");

        // b) upscale — 8..100 %
        var esr = new List<string> { "-i", rawDir, "-o", upDir, "-n", req.EsrganModel, "-s", scale.ToString(), "-f", "png" };
        string models = Path.Combine(toolsDir, "models");
        if (Directory.Exists(models)) esr.AddRange(["-m", models]);

        var sw = Stopwatch.StartNew();
        using (var poll = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var t = PollCount(upDir, total, f =>
            {
                int done = (int)(f * total);
                string eta = done > 3 ? $"  ·  {FormatEta(sw.Elapsed.TotalSeconds / done * (total - done))} left" : "";
                p.Report(Stage.Enhancing, 0.08 + f * 0.92, $"Upscaling frame {done:N0} of {total:N0}{eta}");
            }, poll.Token);
            // ESRGAN prints per-frame percentages to stderr — swallow them.
            await RunProcess(Esrgan, [.. esr], log, l => Regex.IsMatch(l, @"^\s*\d+(\.\d+)?%\s*$"), ct);
            await poll.CancelAsync(); await t;
        }
        TryDeleteDir(rawDir);

        // c) reassemble with original audio
        log(LogLevel.Header, "Encoding");
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
            "-framerate", fps, "-i", Path.Combine(upDir, "f%08d.png"),
            "-i", src, "-map", "0:v:0", "-map", "1:a:0?",
        };
        if (req.Format == OutputFormat.WebM)
        {
            var (vargs, desc) = Vp9Args(m, m.Width * scale, m.Height * scale, highQuality: true);
            log(LogLevel.Info, $"Video: {desc}");
            args.AddRange(vargs);
            args.AddRange(OpusArgs(m, log));
            args.AddRange(["-cues_to_front", "1"]);
        }
        else
        {
            args.AddRange(H264Args());
            args.AddRange(["-c:a", "copy"]);
        }
        args.AddRange(["-shortest", "-y", dst]);
        await RunFfmpeg(args, dur, total, Stage.Encoding, log, p, ct);
    }

    private static async Task PollCount(string dir, int total, Action<double> report, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(800, ct);
                int n = Directory.EnumerateFiles(dir).Count();
                report(Math.Min(1.0, (double)n / Math.Max(1, total)));
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunFfmpeg(List<string> args, double durSec, int totalFrames, Stage stage,
        Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        await RunProcess(Ffmpeg, [.. args], log, line =>
        {
            // -progress key=value stream on stdout
            int eq = line.IndexOf('=');
            if (eq <= 0) return false;
            string key = line[..eq], val = line[(eq + 1)..];
            if (key == "out_time_us" && durSec > 0 && long.TryParse(val, out long us) && us > 0)
                p.Report(stage, us / 1e6 / durSec, $"{FormatEta(us / 1e6)} of {FormatEta(durSec)} encoded");
            else if (key == "frame" && totalFrames > 0 && durSec <= 0 && int.TryParse(val, out int fr))
                p.Report(stage, (double)fr / totalFrames, $"Frame {fr:N0} of {totalFrames:N0}");
            else if (key == "speed" && val.EndsWith('x'))
                p.Speed = val.Trim();
            return true; // never log progress keys
        }, ct);
    }

    // ── Caption ──────────────────────────────────────────────────────────────

    private async Task<string?> GenerateCaption(
        string video, DownloadRequest req, string work, Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        log(LogLevel.Header, "AI caption");
        if (string.IsNullOrWhiteSpace(req.ApiKey))
        {
            log(LogLevel.Warn, "No OpenAI API key set — skipped. Add one in Settings.");
            return null;
        }

        p.Report(Stage.Captioning, 0.1, "Sampling a frame…");
        double dur = await GetDuration(video, ct);
        string thumb = Path.Combine(work, "thumb.jpg");
        string at = (dur > 0 ? dur * 0.4 : 1).ToString("0.###", CultureInfo.InvariantCulture);
        await RunProcess(Ffmpeg, ["-hide_banner", "-nostdin", "-loglevel", "error", "-ss", at, "-i", video,
                                   "-frames:v", "1", "-vf", "scale='min(768,iw)':-2", "-q:v", "3", "-y", thumb],
                         log, null, ct, throwOnError: false);
        if (!File.Exists(thumb))
        {
            log(LogLevel.Warn, "Could not extract a frame for captioning.");
            return null;
        }

        p.Report(Stage.Captioning, 0.4, $"Asking {req.CaptionModel}…");
        string b64 = Convert.ToBase64String(await File.ReadAllBytesAsync(thumb, ct));
        var body = new
        {
            model = req.CaptionModel,
            max_tokens = 300,
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = "Write a compelling, engaging social media caption for this short video. Keep it concise (1-3 sentences), use relevant emojis, and include 3-5 hashtags. Respond with only the caption text." },
                        new { type = "image_url", image_url = new { url = $"data:image/jpeg;base64,{b64}", detail = "low" } },
                    },
                },
            },
        };

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", req.ApiKey);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            using var resp = await Http.SendAsync(httpReq, timeout.Token);
            string json = await resp.Content.ReadAsStringAsync(timeout.Token);
            if (!resp.IsSuccessStatusCode)
            {
                string msg = json;
                try { msg = JsonDocument.Parse(json).RootElement.GetProperty("error").GetProperty("message").GetString() ?? json; } catch { }
                log(LogLevel.Error, $"OpenAI error {(int)resp.StatusCode}: {msg}");
                return null;
            }
            using var doc = JsonDocument.Parse(json);
            string caption = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
            string txt = Path.ChangeExtension(video, ".txt");
            await File.WriteAllTextAsync(txt, caption, Encoding.UTF8, ct);
            log(LogLevel.Ok, $"Caption saved to {Path.GetFileName(txt)}");
            log(LogLevel.Info, caption);
            return caption;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log(LogLevel.Error, "OpenAI request timed out.");
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log(LogLevel.Error, $"Caption failed: {ex.Message}");
            return null;
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Tool bootstrap (atomic: download to .part, then move)
    // ═════════════════════════════════════════════════════════════════════════

    private async Task EnsureYtDlp(Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        if (File.Exists(YtDlp)) return;
        log(LogLevel.Info, "First run: downloading yt-dlp…");
        await DownloadFile("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", YtDlp,
            f => p.Report(Stage.Preparing, f * 0.3, $"Downloading yt-dlp… {f:P0}"), ct);
        File.WriteAllText(YtDlpStamp, DateTime.UtcNow.ToString("O"));
        log(LogLevel.Ok, "yt-dlp ready.");
    }

    private async Task EnsureFfmpeg(Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        if (File.Exists(Ffmpeg) && File.Exists(Ffprobe)) return;
        log(LogLevel.Info, "First run: downloading ffmpeg (~100 MB, one time)…");
        string zip = Path.Combine(toolsDir, "ffmpeg.zip");
        await DownloadFile("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip", zip,
            f => p.Report(Stage.Preparing, 0.3 + f * 0.6, $"Downloading ffmpeg… {f:P0}"), ct);
        try
        {
            p.Report(Stage.Preparing, 0.92, "Unpacking ffmpeg…");
            using var arch = ZipFile.OpenRead(zip);
            foreach (var e in arch.Entries)
            {
                string fn = Path.GetFileName(e.FullName);
                if (fn is not ("ffmpeg.exe" or "ffprobe.exe")) continue; // ffplay not needed
                string dest = Path.Combine(toolsDir, fn);
                e.ExtractToFile(dest + ".part", overwrite: true);
                File.Move(dest + ".part", dest, overwrite: true);
            }
        }
        finally { TryDelete(zip); }
        if (!File.Exists(Ffmpeg)) throw new ToolException("ffmpeg.exe was not found in the downloaded archive.");
        log(LogLevel.Ok, "ffmpeg ready.");
    }

    private async Task EnsureEsrgan(Action<LogLevel, string> log, ProgressPlan p, CancellationToken ct)
    {
        if (File.Exists(Esrgan)) return;
        log(LogLevel.Info, "First use: downloading Real-ESRGAN (ncnn-vulkan)…");
        string url = await ResolveLatestEsrganUrl(ct)
            ?? "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip";
        string zip = Path.Combine(toolsDir, "realesrgan.zip");
        string tmp = Path.Combine(toolsDir, "esrgan_tmp");
        await DownloadFile(url, zip, f => p.Report(Stage.Preparing, 0.5 + f * 0.45, $"Downloading Real-ESRGAN… {f:P0}"), ct);
        try
        {
            TryDeleteDir(tmp);
            ZipFile.ExtractToDirectory(zip, tmp);
            string exe = Directory.GetFiles(tmp, "realesrgan-ncnn-vulkan.exe", SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new ToolException("realesrgan-ncnn-vulkan.exe not found in archive.");
            string srcDir = Path.GetDirectoryName(exe)!;
            // Bring the vulkan/omp DLLs along with the exe.
            foreach (var dll in Directory.GetFiles(srcDir, "*.dll"))
                File.Move(dll, Path.Combine(toolsDir, Path.GetFileName(dll)), overwrite: true);
            string srcModels = Path.Combine(srcDir, "models"), dstModels = Path.Combine(toolsDir, "models");
            if (Directory.Exists(srcModels)) { TryDeleteDir(dstModels); Directory.Move(srcModels, dstModels); }
            File.Move(exe, Esrgan, overwrite: true);
        }
        finally { TryDelete(zip); TryDeleteDir(tmp); }
        log(LogLevel.Ok, "Real-ESRGAN ready.");
    }

    private static async Task<string?> ResolveLatestEsrganUrl(CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://api.github.com/repos/xinntao/Real-ESRGAN/releases/latest", ct));
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                string name = a.GetProperty("name").GetString() ?? "";
                if (name.Contains("ncnn-vulkan", StringComparison.OrdinalIgnoreCase) &&
                    name.Contains("windows", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip"))
                    return a.GetProperty("browser_download_url").GetString();
            }
        }
        catch { }
        return null;
    }

    private static async Task DownloadFile(string url, string dest, Action<double>? onProgress, CancellationToken ct)
    {
        string part = dest + ".part";
        try
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                var buf = new byte[1 << 16];
                long done = 0; int n; var tick = Stopwatch.StartNew();
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0 && tick.ElapsedMilliseconds > 150) { onProgress?.Invoke((double)done / total.Value); tick.Restart(); }
                }
            }
            File.Move(part, dest, overwrite: true);
        }
        finally { TryDelete(part); }
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Process helpers
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Runs a tool. <paramref name="onLine"/> returns true when it consumed the line (not logged).
    /// On failure throws <see cref="ToolException"/> carrying the most relevant error line.
    /// </summary>
    private static async Task RunProcess(
        string exe, string[] args, Action<LogLevel, string> log, Func<string, bool>? onLine,
        CancellationToken ct, bool throwOnError = true)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var tail = new Queue<string>();
        void Handle(string? data)
        {
            if (string.IsNullOrWhiteSpace(data)) return;
            lock (tail) { tail.Enqueue(data); if (tail.Count > 25) tail.Dequeue(); }
            bool consumed = false;
            try { consumed = onLine?.Invoke(data) ?? false; } catch { }
            if (!consumed) log(data.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) ? LogLevel.Error
                             : data.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warn
                             : LogLevel.Info, data);
        }

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => Handle(e.Data);
        proc.ErrorDataReceived  += (_, e) => Handle(e.Data);

        try { proc.Start(); }
        catch (Exception ex) { throw new ToolException($"Could not start {Path.GetFileName(exe)}: {ex.Message}"); }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using (ct.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } }))
            await proc.WaitForExitAsync(CancellationToken.None);
        proc.WaitForExit(); // flush async output

        ct.ThrowIfCancellationRequested();
        if (proc.ExitCode != 0 && throwOnError)
        {
            string[] lines; lock (tail) lines = [.. tail];
            string best = lines.LastOrDefault(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase))
                       ?? lines.LastOrDefault(l => !l.Contains('=') || l.Contains(' '))
                       ?? $"exit code {proc.ExitCode}";
            best = Regex.Replace(best, @"^ERROR:\s*", "");
            throw new ToolException($"{Path.GetFileNameWithoutExtension(exe)}: {best}");
        }
    }

    private static async Task<(string Out, string Err)> Capture(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        using (ct.Register(() => { try { proc.Kill(true); } catch { } }))
        {
            var o = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var e = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            await proc.WaitForExitAsync(CancellationToken.None);
            return (await o, await e);
        }
    }

    private async Task<double> GetDuration(string file, CancellationToken ct)
    {
        try
        {
            var (o, _) = await Capture(Ffprobe, ["-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", file], ct);
            return TryNum(o.Trim(), out double d) ? d : 0;
        }
        catch { return 0; }
    }

    /// <summary>First video + first audio stream of a file. Unknown fields stay 0/null.</summary>
    private sealed record MediaInfo(
        string? VCodec, int Width, int Height, string FpsRational, long VBitrate,
        string? ACodec, long ABitrate, double Duration)
    {
        public double Fps => ParseRate(FpsRational);
        public static readonly MediaInfo Unknown = new(null, 0, 0, "30", 0, null, 0, 0);
    }

    private async Task<MediaInfo> Probe(string file, CancellationToken ct)
    {
        try
        {
            var (o, _) = await Capture(Ffprobe, ["-v", "error", "-of", "json", "-show_entries",
                "stream=codec_type,codec_name,width,height,avg_frame_rate,r_frame_rate,bit_rate:format=duration,bit_rate", file], ct);
            using var doc = JsonDocument.Parse(o);
            var root = doc.RootElement;

            static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) ? v.ToString() : null;
            static long Num(JsonElement e, string k) => TryNum(Str(e, k) ?? "", out double d) ? (long)d : 0;

            JsonElement v = default, a = default;
            bool hasV = false, hasA = false;
            if (root.TryGetProperty("streams", out var streams))
                foreach (var s in streams.EnumerateArray())
                {
                    string? type = Str(s, "codec_type");
                    if (type == "video" && !hasV && Str(s, "codec_name") is not ("png" or "mjpeg")) { v = s; hasV = true; } // skip cover art
                    else if (type == "audio" && !hasA) { a = s; hasA = true; }
                }

            bool hasF = root.TryGetProperty("format", out var fmt);
            double dur = hasF && TryNum(Str(fmt, "duration") ?? "", out double d) ? d : 0;
            long total = hasF ? Num(fmt, "bit_rate") : 0;

            string fps = "30";
            if (hasV)
                foreach (var k in new[] { "avg_frame_rate", "r_frame_rate" })
                    if (Str(v, k) is string r && ParseRate(r) is > 1 and < 241) { fps = r; break; }

            long ab = hasA ? Num(a, "bit_rate") : 0;
            long vb = hasV ? Num(v, "bit_rate") : 0;
            if (vb <= 0 && total > 0) vb = Math.Max(0, total - ab); // WebM/MKV streams often lack per-stream bitrate

            return new MediaInfo(
                hasV ? Str(v, "codec_name") : null, hasV ? (int)Num(v, "width") : 0, hasV ? (int)Num(v, "height") : 0,
                fps, vb, hasA ? Str(a, "codec_name") : null, ab, dur);
        }
        catch (OperationCanceledException) { throw; }
        catch { return MediaInfo.Unknown; }
    }

    private static double ParseRate(string s)
    {
        var m = Regex.Match(s, @"^(\d+(?:\.\d+)?)(?:/(\d+))?$");
        if (!m.Success) return 0;
        double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        double d = m.Groups[2].Success ? double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
        return d == 0 ? 0 : n / d;
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Small utilities
    // ═════════════════════════════════════════════════════════════════════════

    private static bool TryNum(string s, out double v) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    public static string FormatBytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };

    private static string FormatEta(double sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{t:m\\:ss}";
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string c = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(c)) return c;
        }
    }

    private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
    private static void TryDeleteDir(string d) { try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { } }

    // ═════════════════════════════════════════════════════════════════════════
    // Progress plan: maps (stage, local fraction) → monotonic overall %, throttled
    // ═════════════════════════════════════════════════════════════════════════

    private sealed class ProgressPlan
    {
        private readonly IProgress<ProgressInfo> sink;
        private readonly Dictionary<Stage, (double Start, double Span)> ranges = [];
        private int lastPct = -1;
        private Stage lastStage = (Stage)(-1);
        private string? lastDetail;
        private long lastTick;
        public string? Speed { get; set; }

        public ProgressPlan(IProgress<ProgressInfo> sink, DownloadRequest? r)
        {
            this.sink = sink;
            var w = new List<(Stage, double)> { (Stage.Preparing, 3), (Stage.Downloading, 40) };
            if (r?.Restore == true) { w.Add((Stage.Enhancing, 120)); w.Add((Stage.Encoding, 25)); }
            else if (r?.Format == OutputFormat.WebM) w.Add((Stage.Encoding, r.WebmForceVp9 ? 25 : 8)); // usually a stream copy
            if (r?.Caption == true) w.Add((Stage.Captioning, 6));
            double sum = w.Sum(x => x.Item2), acc = 0;
            foreach (var (s, wt) in w) { ranges[s] = (acc / sum * 100, wt / sum * 100); acc += wt; }
        }

        public void Report(Stage stage, double fraction, string? detail)
        {
            int pct = stage == Stage.Done ? 100
                : ranges.TryGetValue(stage, out var r) ? (int)(r.Start + Math.Clamp(fraction, 0, 1) * r.Span) : Math.Max(0, lastPct);
            pct = Math.Max(pct, lastPct); // never go backwards
            if (Speed != null && stage == Stage.Encoding && detail != null) detail += $"  ·  {Speed}";

            long now = Environment.TickCount64;
            bool changed = pct != lastPct || stage != lastStage;
            if (!changed && (detail == lastDetail || now - lastTick < 250)) return;

            lastPct = pct; lastStage = stage; lastDetail = detail; lastTick = now;
            sink.Report(new ProgressInfo(stage, pct, detail));
        }
    }
}
