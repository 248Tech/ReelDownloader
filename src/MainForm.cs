using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ReelDownloader;

public sealed class MainForm : Form
{
    private readonly AppSettings    settings;
    private readonly DownloadEngine engine;
    private CancellationTokenSource? cts;
    private DownloadResult?          lastResult;

    // ── Controls ──────────────────────────────────────────────────────────────
    private readonly HeaderPanel   header      = new();
    private readonly RoundedButton settingsBtn = new() { Variant = ButtonVariant.Ghost, Glyph = Glyph.Settings, AccessibleName = "Settings" };
    private readonly Panel         body        = new() { BackColor = C.Bg };

    private readonly Label         urlLabel    = Ui.MakeLabel("Reel link", F.Label, C.TextMuted);
    private readonly InputBox      urlInput    = new();
    private readonly RoundedButton pasteBtn    = new() { Text = "Paste", Glyph = Glyph.Paste, Font = F.Small, CornerRadius = 5 };
    private readonly Label         urlHint     = Ui.MakeLabel("", F.Small, C.TextFaint);

    private readonly Card          optsCard    = new();
    private readonly Label         fmtTitle    = Ui.MakeLabel("Format", F.BodySemi, C.Text);
    private readonly Label         fmtDesc     = Ui.MakeLabel("", F.Small, C.TextMuted);
    private readonly Segmented     fmtSeg      = new() { Items = ["MP4", "WebM"], AccessibleName = "Output format" };
    private readonly Divider       div1        = new();
    private readonly Label         enhTitle    = Ui.MakeLabel("Enhance", F.BodySemi, C.Text);
    private readonly Label         enhDesc     = Ui.MakeLabel("Real-ESRGAN AI upscale · slow, needs a GPU", F.Small, C.TextMuted);
    private readonly Segmented     scaleSeg    = new() { Items = ["2×", "4×"], AccessibleName = "Upscale factor" };
    private readonly ToggleSwitch  enhToggle   = new() { AccessibleName = "Enhance with Real-ESRGAN" };
    private readonly Divider       div2        = new();
    private readonly Label         capTitle    = Ui.MakeLabel("AI caption", F.BodySemi, C.Text);
    private readonly Label         capDesc     = Ui.MakeLabel("", F.Small, C.TextMuted);
    private readonly ToggleSwitch  capToggle   = new() { AccessibleName = "Generate AI caption" };

    private readonly RoundedButton downloadBtn = new() { Text = "Download", Glyph = Glyph.Download, Variant = ButtonVariant.Primary, Font = F.Button, CornerRadius = 8 };

    private readonly Card              statusCard = new();
    private readonly Label             stageLbl   = Ui.MakeLabel("Ready", F.BodySemi, C.Text);
    private readonly Label             pctLbl     = Ui.MakeLabel("", F.BodySemi, C.AccentHov);
    private readonly SmoothProgressBar bar        = new();
    private readonly Label             detailLbl  = Ui.MakeLabel("Paste a reel link to get started.", F.Small, C.TextMuted);
    private readonly RoundedButton     openBtn    = new() { Text = "Play", Glyph = Glyph.Play, Font = F.Small, Visible = false };
    private readonly RoundedButton     revealBtn  = new() { Text = "Show in folder", Glyph = Glyph.Folder, Font = F.Small, Visible = false };
    private readonly RoundedButton     copyCapBtn = new() { Text = "Copy caption", Glyph = Glyph.Copy, Font = F.Small, Visible = false };

    private readonly Label         logLabel    = Ui.MakeLabel("Activity", F.Label, C.TextMuted);
    private readonly RoundedButton folderBtn   = new() { Text = "Downloads", Glyph = Glyph.Folder, Variant = ButtonVariant.Ghost, Font = F.Small };
    private readonly RoundedButton clearBtn    = new() { Text = "Clear", Glyph = Glyph.Clear, Variant = ButtonVariant.Ghost, Font = F.Small };
    private readonly Card          logCard     = new();
    private readonly RichTextBox   logBox      = new()
    {
        BackColor = C.Card, ForeColor = C.TextMuted, ReadOnly = true, WordWrap = true,
        BorderStyle = BorderStyle.None, ScrollBars = RichTextBoxScrollBars.Vertical, Font = F.Mono,
        DetectUrls = false, TabStop = false,
    };

    // ── Log batching (tools can emit hundreds of lines/s) ─────────────────────
    private readonly ConcurrentQueue<(LogLevel, string)> logQueue = new();
    private readonly System.Windows.Forms.Timer logTimer = new() { Interval = 120 };
    private const int MaxLogLines = 1500;

    private readonly string? initialUrl;

    /// <param name="initialUrl">Optional link from the command line — prefilled and started immediately.</param>
    public MainForm(string? initialUrl = null)
    {
        this.initialUrl = initialUrl;
        settings = AppSettings.Load();
        engine   = new DownloadEngine(AppPaths.Tools);
        Build();
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Build
    // ═════════════════════════════════════════════════════════════════════════

    private void Build()
    {
        Text            = "Reel Downloader";
        Icon            = Ui.MakeAppIcon();
        AutoScaleMode   = AutoScaleMode.None; // all pixel metrics go through S()
        BackColor       = C.Bg;
        ForeColor       = C.Text;
        Font            = F.Body;
        StartPosition   = FormStartPosition.CenterScreen;
        ClientSize      = new Size(this.S(580), this.S(760));
        MinimumSize     = new Size(this.S(480), this.S(640));
        KeyPreview      = true;
        AllowDrop       = true;

        SuspendLayout();
        header.Height = this.S(68);
        header.Controls.Add(settingsBtn);
        settingsBtn.Size = new Size(this.S(36), this.S(36));
        settingsBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        foreach (var l in new[] { urlLabel, urlHint, fmtTitle, fmtDesc, enhTitle, enhDesc, capTitle, capDesc, stageLbl, pctLbl, detailLbl, logLabel })
            l.BackColor = C.Bg;
        foreach (var l in new[] { fmtTitle, fmtDesc, enhTitle, enhDesc, capTitle, capDesc }) l.BackColor = C.Card;
        foreach (var l in new[] { stageLbl, pctLbl, detailLbl }) l.BackColor = C.Card;
        pctLbl.TextAlign = ContentAlignment.MiddleRight;

        urlInput.Box.PlaceholderText = "https://www.facebook.com/reel/…";
        urlInput.Box.AccessibleName  = "Reel link";
        pasteBtn.Width = pasteBtn.PreferredWidth();
        urlInput.Accessory = pasteBtn;

        optsCard.Controls.AddRange([fmtTitle, fmtDesc, fmtSeg, div1, enhTitle, enhDesc, scaleSeg, enhToggle, div2, capTitle, capDesc, capToggle]);
        statusCard.Controls.AddRange([stageLbl, pctLbl, bar, detailLbl, openBtn, revealBtn, copyCapBtn]);
        logCard.Controls.Add(logBox);
        Native.UseDarkScrollbars(logBox);

        body.Controls.AddRange([urlLabel, urlInput, urlHint, optsCard, downloadBtn, statusCard, logLabel, folderBtn, clearBtn, logCard]);
        body.Dock = DockStyle.Fill;
        Controls.Add(body);
        Controls.Add(header);

        // Initial state from settings
        fmtSeg.SelectedIndex   = settings.Format == OutputFormat.WebM ? 1 : 0;
        enhToggle.Checked      = settings.Restore;
        scaleSeg.SelectedIndex = settings.Scale == 4 ? 1 : 0;
        capToggle.Checked      = settings.Caption;
        RefreshOptionText();

        // ── Events ───────────────────────────────────────────────────────────
        settingsBtn.Click += (_, _) => OpenSettings();
        pasteBtn.Click    += (_, _) => PasteFromClipboard(force: true);
        downloadBtn.Click += (_, _) => { if (cts != null) Cancel(); else _ = StartDownload(); };
        openBtn.Click     += (_, _) => { if (lastResult != null) Shell(lastResult.FilePath); };
        revealBtn.Click   += (_, _) => { if (lastResult != null) Shell("explorer.exe", $"/select,\"{lastResult.FilePath}\""); };
        copyCapBtn.Click  += (_, _) => CopyCaption();
        folderBtn.Click   += (_, _) => { Directory.CreateDirectory(settings.ResolvedOutputDir); Shell(settings.ResolvedOutputDir); };
        clearBtn.Click    += (_, _) => logBox.Clear();

        fmtSeg.SelectedIndexChanged   += (_, _) => { settings.Format = fmtSeg.SelectedIndex == 1 ? OutputFormat.WebM : OutputFormat.Mp4; SaveOptions(); };
        enhToggle.CheckedChanged      += (_, _) => { settings.Restore = enhToggle.Checked; SaveOptions(); };
        scaleSeg.SelectedIndexChanged += (_, _) => { settings.Scale = scaleSeg.SelectedIndex == 1 ? 4 : 2; SaveOptions(); };
        capToggle.CheckedChanged      += (_, _) => { settings.Caption = capToggle.Checked; SaveOptions(); };

        urlInput.Box.TextChanged += (_, _) => ValidateUrl();
        urlInput.Box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && cts == null) { e.SuppressKeyPress = true; _ = StartDownload(); }
        };

        DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.Text) == true) e.Effect = DragDropEffects.Copy; };
        DragDrop  += (_, e) => { if (e.Data?.GetData(DataFormats.Text) is string t && cts == null) SetUrl(t, "Link dropped."); };

        body.Resize += (_, _) => DoLayout();
        optsCard.Resize += (_, _) => LayoutOptions();
        statusCard.Resize += (_, _) => LayoutStatus();
        logCard.Resize += (_, _) => logBox.SetBounds(this.S(12), this.S(10), logCard.Width - this.S(18), logCard.Height - this.S(18));

        logTimer.Tick += (_, _) => FlushLog();
        logTimer.Start();

        ResumeLayout(true);
        DoLayout();
        ValidateUrl();
        Log(LogLevel.Info, $"Saving to {settings.ResolvedOutputDir}");
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.UseDarkTitleBar(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        urlInput.Box.Focus();
        if (!string.IsNullOrWhiteSpace(initialUrl)) { SetUrl(initialUrl); _ = StartDownload(); }
        else PasteFromClipboard(force: false);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (cts == null && string.IsNullOrWhiteSpace(urlInput.Box.Text)) PasteFromClipboard(force: false);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        header.Height = this.S(68);
        settingsBtn.Size = new Size(this.S(36), this.S(36));
        DoLayout();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (cts != null)
        {
            var r = MessageBox.Show(this, "A download is still running. Cancel it and exit?", "Reel Downloader",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
            cts.Cancel();
        }
        logTimer.Stop();
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && cts != null) { Cancel(); return true; }
        if (keyData == (Keys.Control | Keys.V) && !urlInput.Box.Focused && cts == null) { PasteFromClipboard(force: true); return true; }
        if (keyData == (Keys.Control | Keys.Oemcomma)) { OpenSettings(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Layout (manual, DPI-scaled — cheap and predictable)
    // ═════════════════════════════════════════════════════════════════════════

    private void DoLayout()
    {
        int W = body.ClientSize.Width, H = body.ClientSize.Height;
        if (W < 50 || H < 50) return;
        int pad = this.S(20), w = W - pad * 2, y = this.S(16);

        settingsBtn.Location = new Point(header.Width - settingsBtn.Width - this.S(16), (header.Height - settingsBtn.Height) / 2);

        urlLabel.SetBounds(pad, y, w, this.S(20));                 y += this.S(24);
        pasteBtn.Width = pasteBtn.PreferredWidth();
        urlInput.SetBounds(pad, y, w, this.S(44));                 y += this.S(48);
        urlHint.SetBounds(pad + this.S(2), y, w, this.S(18));      y += this.S(28);

        int row = this.S(60);
        optsCard.SetBounds(pad, y, w, row * 3 + 2);                y += optsCard.Height + this.S(16);
        downloadBtn.SetBounds(pad, y, w, this.S(48));              y += this.S(48) + this.S(16);
        statusCard.SetBounds(pad, y, w, this.S(112));              y += statusCard.Height + this.S(18);

        int bh = this.S(28);
        clearBtn.Width  = clearBtn.PreferredWidth();
        folderBtn.Width = folderBtn.PreferredWidth();
        clearBtn.SetBounds(pad + w - clearBtn.Width, y - this.S(4), clearBtn.Width, bh);
        folderBtn.SetBounds(clearBtn.Left - folderBtn.Width - this.S(4), y - this.S(4), folderBtn.Width, bh);
        logLabel.SetBounds(pad, y, folderBtn.Left - pad, this.S(20)); y += this.S(28);

        logCard.SetBounds(pad, y, w, Math.Max(this.S(60), H - y - pad));
    }

    private void LayoutOptions()
    {
        int w = optsCard.Width, row = this.S(60), px = this.S(16);
        int titleH = this.S(20), descH = this.S(18);

        void Row(int i, Label title, Label desc, int rightEdgeOfText)
        {
            int top = i * (row + 1);
            int ty = top + (row - titleH - descH) / 2;
            title.SetBounds(px, ty, rightEdgeOfText - px, titleH);
            desc.SetBounds(px, ty + titleH, rightEdgeOfText - px, descH);
        }

        int segH = this.S(32);
        fmtSeg.Width = Math.Max(this.S(150), fmtSeg.PreferredWidth());
        fmtSeg.SetBounds(w - px - fmtSeg.Width, (row - segH) / 2, fmtSeg.Width, segH);
        Row(0, fmtTitle, fmtDesc, fmtSeg.Left - this.S(12));
        div1.SetBounds(px, row, w - px * 2, 1);

        int top2 = row + 1, tw = this.S(44), th = this.S(28);
        enhToggle.SetBounds(w - px - tw, top2 + (row - th) / 2, tw, th);
        scaleSeg.Width = Math.Max(this.S(96), scaleSeg.PreferredWidth());
        scaleSeg.SetBounds(enhToggle.Left - this.S(12) - scaleSeg.Width, top2 + (row - segH) / 2, scaleSeg.Width, segH);
        Row(1, enhTitle, enhDesc, scaleSeg.Left - this.S(12));
        div2.SetBounds(px, row * 2 + 1, w - px * 2, 1);

        int top3 = (row + 1) * 2;
        capToggle.SetBounds(w - px - tw, top3 + (row - th) / 2, tw, th);
        Row(2, capTitle, capDesc, capToggle.Left - this.S(12));
    }

    private void LayoutStatus()
    {
        int w = statusCard.Width, px = this.S(16);
        stageLbl.SetBounds(px, this.S(14), w - px * 2 - this.S(60), this.S(22));
        pctLbl.SetBounds(w - px - this.S(60), this.S(14), this.S(60), this.S(22));
        bar.SetBounds(px, this.S(44), w - px * 2, this.S(8));

        int by = this.S(66), bh = this.S(32), x = w - px;
        foreach (var b in new[] { copyCapBtn, revealBtn, openBtn })
        {
            if (!b.Visible) continue;
            b.Width = b.PreferredWidth();
            x -= b.Width;
            b.SetBounds(x, by, b.Width, bh);
            x -= this.S(6);
        }
        detailLbl.SetBounds(px, by, Math.Max(this.S(40), x - px - this.S(4)), bh);
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Options / URL helpers
    // ═════════════════════════════════════════════════════════════════════════

    private void SaveOptions()
    {
        settings.Save();
        RefreshOptionText();
    }

    private void RefreshOptionText()
    {
        bool webm = fmtSeg.SelectedIndex == 1;
        fmtDesc.Text = enhToggle.Checked
            ? (webm ? "Re-encoded to VP9 after upscaling" : "Re-encoded to H.264 after upscaling")
            : webm
                ? (settings.WebmForceVp9 ? "Re-encoded to VP9/Opus · plays almost anywhere" : "Original video kept · audio converted to Opus")
                : "Original quality · no re-encode, fastest";
        scaleSeg.Enabled = enhToggle.Checked;

        bool hasKey = !string.IsNullOrEmpty(settings.OpenAiApiKey);
        capDesc.Text = hasKey ? $"{settings.CaptionModel} writes a caption · saved as .txt"
                              : "Needs an OpenAI API key — add one in Settings";
        capDesc.ForeColor = !hasKey && capToggle.Checked ? C.Warning : C.TextMuted;
    }

    private static readonly Regex UrlRx = new(@"^https?://\S+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FbRx  = new(@"^https?://([a-z0-9-]+\.)*(facebook\.com|fb\.watch|fb\.com)/", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private void ValidateUrl()
    {
        string u = urlInput.Box.Text.Trim();
        bool ok = UrlRx.IsMatch(u);
        urlInput.Invalid = u.Length > 0 && !ok;
        if (cts == null) downloadBtn.Enabled = ok;

        if (u.Length == 0)       SetHint("Paste, drop, or press Ctrl+V anywhere · Enter to download", C.TextFaint);
        else if (!ok)            SetHint("That doesn't look like a link.", C.Warning);
        else if (!FbRx.IsMatch(u)) SetHint("Not a Facebook link — will try anyway (yt-dlp supports many sites).", C.TextMuted);
        else                     SetHint("Facebook link ✓", C.Success);
    }

    private void SetHint(string text, Color color) { urlHint.Text = text; urlHint.ForeColor = color; }

    private void SetUrl(string text, string? note = null)
    {
        urlInput.Box.Text = text.Trim();
        urlInput.Box.SelectionStart = urlInput.Box.TextLength;
        if (note != null && UrlRx.IsMatch(urlInput.Box.Text)) SetHint(note, C.AccentHov);
    }

    private string? lastAutoPasted;

    private void PasteFromClipboard(bool force)
    {
        string? clip = null;
        try { if (Clipboard.ContainsText()) clip = Clipboard.GetText().Trim(); }
        catch { /* clipboard busy */ }
        if (string.IsNullOrEmpty(clip)) return;

        if (force) { SetUrl(clip); return; }
        // Auto-fill only for Facebook links we haven't already offered.
        if (FbRx.IsMatch(clip) && clip != lastAutoPasted && string.IsNullOrWhiteSpace(urlInput.Box.Text))
        {
            lastAutoPasted = clip;
            SetUrl(clip, "Link pasted from clipboard — press Enter to download.");
        }
    }

    private void OpenSettings()
    {
        if (cts != null) return;
        using var dlg = new SettingsForm(settings, engine);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            RefreshOptionText();
            Log(LogLevel.Ok, "Settings saved.");
        }
    }

    private void CopyCaption()
    {
        if (string.IsNullOrEmpty(lastResult?.Caption)) return;
        try { Clipboard.SetText(lastResult.Caption); copyCapBtn.Text = "Copied"; copyCapBtn.Glyph = Glyph.Check; }
        catch { return; }
        LayoutStatus();
        var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += (_, _) => { t.Dispose(); copyCapBtn.Text = "Copy caption"; copyCapBtn.Glyph = Glyph.Copy; LayoutStatus(); };
        t.Start();
    }

    private void Shell(string file, string? args = null)
    {
        try
        {
            var psi = args == null ? new ProcessStartInfo(file) { UseShellExecute = true } : new ProcessStartInfo(file, args);
            Process.Start(psi);
        }
        catch (Exception ex) { Log(LogLevel.Error, ex.Message); }
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Download
    // ═════════════════════════════════════════════════════════════════════════

    private void Cancel()
    {
        if (cts == null || cts.IsCancellationRequested) return;
        cts.Cancel();
        stageLbl.Text = "Cancelling…";
        downloadBtn.Enabled = false;
    }

    private async Task StartDownload()
    {
        string url = urlInput.Box.Text.Trim();
        if (cts != null || !UrlRx.IsMatch(url)) { ValidateUrl(); return; }

        var req = new DownloadRequest(
            Url:          url,
            OutputDir:    settings.ResolvedOutputDir,
            Format:       settings.Format,
            Restore:      settings.Restore,
            Scale:        settings.Scale,
            EsrganModel:  settings.EsrganModel,
            Caption:      settings.Caption,
            ApiKey:       settings.OpenAiApiKey,
            CaptionModel: settings.CaptionModel,
            WebmForceVp9: settings.WebmForceVp9);

        cts = new CancellationTokenSource();
        lastResult = null;
        SetRunning(true);
        SetStatus("Starting…", "", 0, C.Accent, "");
        Log(LogLevel.Header, url);

        var progress = new Progress<ProgressInfo>(OnProgress);
        try
        {
            var res = await Task.Run(() => engine.RunAsync(req, progress, Log, cts.Token));
            lastResult = res;
            string meta = DownloadEngine.FormatBytes(res.Bytes);
            SetStatus("Saved", "", 100, C.Success, $"{Path.GetFileName(res.FilePath)}  ·  {meta}");
            Taskbar.Set(Handle, Taskbar.State.None);
            if (!ContainsFocus) FlashTaskbar();
            urlInput.Box.Clear();
            lastAutoPasted = url;
        }
        catch (OperationCanceledException)
        {
            Log(LogLevel.Warn, "Cancelled.");
            SetStatus("Cancelled", "", 0, C.Accent, "Nothing was saved.");
            Taskbar.Set(Handle, Taskbar.State.None);
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, ex.Message);
            SetStatus("Download failed", "", Math.Max(bar.Value, 4), C.Error, FriendlyError(ex));
            Taskbar.Set(Handle, Taskbar.State.Error, 100);
        }
        finally
        {
            cts.Dispose();
            cts = null;
            SetRunning(false);
        }
    }

    private void OnProgress(ProgressInfo p)
    {
        if (cts == null || cts.IsCancellationRequested) return;
        string title = p.Stage switch
        {
            Stage.Preparing   => "Preparing",
            Stage.Downloading => "Downloading",
            Stage.Enhancing   => "Enhancing",
            Stage.Encoding    => "Encoding",
            Stage.Captioning  => "Writing caption",
            _                 => "Finishing",
        };
        SetStatus(title, $"{p.Percent}%", p.Percent, C.Accent, p.Detail ?? detailLbl.Text);
        Taskbar.Set(Handle, Taskbar.State.Normal, p.Percent);
    }

    private void SetStatus(string stage, string pct, int value, Color barColor, string detail)
    {
        stageLbl.Text = stage;
        pctLbl.Text = pct;
        bar.FillColor = barColor;
        bar.Value = value;
        detailLbl.Text = detail;
        detailLbl.ForeColor = barColor == C.Error ? C.Error : C.TextMuted;
    }

    private void SetRunning(bool running)
    {
        downloadBtn.Text    = running ? "Cancel" : "Download";
        downloadBtn.Glyph   = running ? Glyph.Cancel : Glyph.Download;
        downloadBtn.Variant = running ? ButtonVariant.Danger : ButtonVariant.Primary;
        downloadBtn.Enabled = running || UrlRx.IsMatch(urlInput.Box.Text.Trim());

        urlInput.Box.ReadOnly = running;
        pasteBtn.Enabled = settingsBtn.Enabled = !running;
        foreach (Control c in new Control[] { fmtSeg, enhToggle, capToggle }) c.Enabled = !running;
        scaleSeg.Enabled = !running && enhToggle.Checked;

        bool done = !running && lastResult != null;
        openBtn.Visible = revealBtn.Visible = done;
        copyCapBtn.Visible = done && !string.IsNullOrEmpty(lastResult?.Caption);
        LayoutStatus();
        if (!running) ValidateUrl();
    }

    private static string FriendlyError(Exception ex)
    {
        string m = ex.Message;
        if (m.Contains("login", StringComparison.OrdinalIgnoreCase) || m.Contains("cookies", StringComparison.OrdinalIgnoreCase))
            return "This reel needs a logged-in session (private or restricted). See Activity for details.";
        if (m.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase))
            return "That link isn't a video yt-dlp recognises.";
        if (m.Contains("vulkan", StringComparison.OrdinalIgnoreCase) || m.Contains("realesrgan", StringComparison.OrdinalIgnoreCase))
            return "Real-ESRGAN failed — a Vulkan-capable GPU is required. Turn off Enhance.";
        if (ex is HttpRequestException)
            return "Network error while downloading tools. Check your connection.";
        int nl = m.IndexOf('\n');
        return nl > 0 ? m[..nl] : m;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindow(IntPtr hwnd, bool invert);
    private void FlashTaskbar() { try { FlashWindow(Handle, true); } catch { } }

    // ═════════════════════════════════════════════════════════════════════════
    // Logging — thread-safe enqueue, batched UI flush
    // ═════════════════════════════════════════════════════════════════════════

    private void Log(LogLevel level, string message) => logQueue.Enqueue((level, message));

    private void FlushLog()
    {
        if (logQueue.IsEmpty || logBox.IsDisposed) return;
        logBox.SuspendLayout();
        int n = 0;
        while (n++ < 400 && logQueue.TryDequeue(out var item))
        {
            var (level, msg) = item;
            Color col = level switch
            {
                LogLevel.Header => C.AccentHov,
                LogLevel.Ok     => C.Success,
                LogLevel.Warn   => C.Warning,
                LogLevel.Error  => C.Error,
                _               => C.TextFaint,
            };
            string line = level switch
            {
                LogLevel.Header => $"{(logBox.TextLength > 0 ? "\n" : "")}▸ {msg}",
                LogLevel.Ok     => $"✓ {msg}",
                LogLevel.Warn   => $"! {msg}",
                LogLevel.Error  => $"✕ {msg}",
                _               => $"  {msg}",
            };
            logBox.SelectionStart  = logBox.TextLength;
            logBox.SelectionLength = 0;
            logBox.SelectionColor  = col;
            logBox.AppendText(line + "\n");
        }
        int lines = logBox.GetLineFromCharIndex(logBox.TextLength);
        if (lines > MaxLogLines)
        {
            logBox.Select(0, logBox.GetFirstCharIndexFromLine(lines - MaxLogLines));
            logBox.ReadOnly = false; logBox.SelectedText = ""; logBox.ReadOnly = true;
        }
        logBox.ResumeLayout();
        logBox.SelectionStart = logBox.TextLength;
        logBox.ScrollToCaret();
    }
}
