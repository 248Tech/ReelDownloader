namespace ReelDownloader;

public sealed class SettingsForm : Form
{
    private readonly AppSettings    settings;
    private readonly DownloadEngine engine;

    private readonly InputBox      folderInput = new();
    private readonly RoundedButton browseBtn   = new() { Text = "Browse", Font = F.Small, CornerRadius = 5 };
    private readonly InputBox      keyInput    = new();
    private readonly RoundedButton showBtn     = new() { Text = "Show", Font = F.Small, CornerRadius = 5 };
    private readonly InputBox      modelInput  = new();
    private readonly Segmented     esrganSeg   = new() { Items = ["Anime video", "General 4×", "Anime 4×"], AccessibleName = "Real-ESRGAN model" };
    private readonly Segmented     webmSeg     = new() { Items = ["Keep original (instant)", "Always VP9"], AccessibleName = "WebM video codec" };
    private readonly Label         ytdlpLbl    = Ui.MakeLabel("yt-dlp: checking…", F.Small, C.TextMuted);
    private readonly RoundedButton updateBtn   = new() { Text = "Update now", Glyph = Glyph.Refresh, Font = F.Small };
    private readonly RoundedButton saveBtn     = new() { Text = "Save", Variant = ButtonVariant.Primary };
    private readonly RoundedButton cancelBtn   = new() { Text = "Cancel" };

    private static readonly string[] EsrganModels = ["realesr-animevideov3", "realesrgan-x4plus", "realesrgan-x4plus-anime"];

    public SettingsForm(AppSettings settings, DownloadEngine engine)
    {
        this.settings = settings;
        this.engine   = engine;
        Build();
    }

    private void Build()
    {
        Text            = "Settings";
        AutoScaleMode   = AutoScaleMode.None;
        BackColor       = C.Bg;
        ForeColor       = C.Text;
        Font            = F.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition   = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        ClientSize      = new Size(this.S(500), this.S(500));

        int pad = this.S(22), w = ClientSize.Width - pad * 2, y = this.S(18);

        Label Section(string text)
        {
            var l = Ui.MakeLabel(text.ToUpperInvariant(), F.Label, C.TextFaint);
            l.BackColor = C.Bg; l.SetBounds(pad, y, w, this.S(18)); y += this.S(24);
            Controls.Add(l); return l;
        }
        Label Hint(string text)
        {
            var l = Ui.MakeLabel(text, F.Small, C.TextMuted);
            l.BackColor = C.Bg; l.SetBounds(pad + this.S(2), y, w, this.S(18)); y += this.S(26);
            Controls.Add(l); return l;
        }
        void Field(InputBox box, RoundedButton? acc)
        {
            if (acc != null) { acc.Width = acc.PreferredWidth(); box.Accessory = acc; }
            box.SetBounds(pad, y, w, this.S(40)); y += this.S(46);
            Controls.Add(box);
        }

        // ── Saving ────────────────────────────────────────────────────────────
        Section("Save to");
        folderInput.Box.ReadOnly = true;
        folderInput.Box.Text = settings.ResolvedOutputDir;
        Field(folderInput, browseBtn);
        Hint("Downloads, captions and enhanced copies all land here.");

        // ── WebM ──────────────────────────────────────────────────────────────
        y += this.S(6);
        Section("WebM video");
        webmSeg.SelectedIndex = settings.WebmForceVp9 ? 1 : 0;
        webmSeg.SetBounds(pad, y, w, this.S(34)); y += this.S(40);
        Controls.Add(webmSeg);
        Hint("Facebook sends AV1. Keeping it is lossless; VP9 plays on older devices.");

        // ── AI caption ────────────────────────────────────────────────────────
        y += this.S(6);
        Section("AI caption (optional)");
        keyInput.Box.UseSystemPasswordChar = true;
        keyInput.Box.PlaceholderText = "OpenAI API key  (sk-…)";
        keyInput.Box.Text = settings.OpenAiApiKey;
        keyInput.Box.AccessibleName = "OpenAI API key";
        Field(keyInput, showBtn);
        modelInput.Box.Text = settings.CaptionModel;
        modelInput.Box.PlaceholderText = "Model, e.g. gpt-4o or gpt-4o-mini";
        modelInput.Box.AccessibleName = "Caption model";
        Field(modelInput, null);
        Hint("Key is encrypted with your Windows account (DPAPI). Only one video frame is sent.");

        // ── Enhance ───────────────────────────────────────────────────────────
        y += this.S(6);
        Section("Enhance model");
        esrganSeg.SelectedIndex = Math.Max(0, Array.IndexOf(EsrganModels, settings.EsrganModel));
        esrganSeg.SetBounds(pad, y, w, this.S(34)); y += this.S(40);
        Controls.Add(esrganSeg);
        Hint("Anime video is fastest and supports 2×. The 4× models are sharper but slow.");

        // ── Tools ─────────────────────────────────────────────────────────────
        y += this.S(6);
        Section("Tools");
        updateBtn.Width = updateBtn.PreferredWidth();
        updateBtn.SetBounds(pad + w - updateBtn.Width, y - this.S(2), updateBtn.Width, this.S(30));
        ytdlpLbl.BackColor = C.Bg;
        ytdlpLbl.SetBounds(pad, y, w - updateBtn.Width - this.S(8), this.S(26));
        Controls.AddRange([ytdlpLbl, updateBtn]);
        y += this.S(44);

        // ── Buttons ───────────────────────────────────────────────────────────
        int bw = this.S(96), bh = this.S(36);
        cancelBtn.SetBounds(pad + w - bw, y, bw, bh);
        saveBtn.SetBounds(cancelBtn.Left - bw - this.S(8), y, bw, bh);
        Controls.AddRange([saveBtn, cancelBtn]);
        ClientSize = new Size(ClientSize.Width, y + bh + this.S(20));

        AcceptButton  = saveBtn;
        CancelButton  = cancelBtn;
        ActiveControl = saveBtn; // don't open with the read-only folder path selected

        browseBtn.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { InitialDirectory = folderInput.Box.Text, UseDescriptionForTitle = true, Description = "Save reels to" };
            if (dlg.ShowDialog(this) == DialogResult.OK) folderInput.Box.Text = dlg.SelectedPath;
        };
        showBtn.Click += (_, _) =>
        {
            keyInput.Box.UseSystemPasswordChar = !keyInput.Box.UseSystemPasswordChar;
            showBtn.Text = keyInput.Box.UseSystemPasswordChar ? "Show" : "Hide";
        };
        updateBtn.Click += async (_, _) => await UpdateYtDlp();
        saveBtn.Click   += (_, _) => Save();
        cancelBtn.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.UseDarkTitleBar(Handle);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        string? v = await engine.GetYtDlpVersionAsync(CancellationToken.None);
        if (!IsDisposed) ytdlpLbl.Text = v != null ? $"yt-dlp {v}  ·  auto-updates every few days" : "yt-dlp not installed yet — fetched on first download";
    }

    private async Task UpdateYtDlp()
    {
        updateBtn.Enabled = false;
        ytdlpLbl.Text = "Updating yt-dlp…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            string summary = await Task.Run(() => engine.UpdateYtDlpAsync((_, _) => { }, cts.Token));
            string? v = await engine.GetYtDlpVersionAsync(CancellationToken.None);
            if (!IsDisposed) ytdlpLbl.Text = v != null ? $"yt-dlp {v}  ·  {Trim(summary)}" : Trim(summary);
        }
        catch (Exception ex) { if (!IsDisposed) { ytdlpLbl.Text = $"Update failed: {ex.Message}"; ytdlpLbl.ForeColor = C.Error; } }
        finally { if (!IsDisposed) updateBtn.Enabled = true; }
    }

    private static string Trim(string s) => s.Length > 60 ? s[..60] + "…" : s;

    private void Save()
    {
        string folder = folderInput.Box.Text.Trim();
        settings.OutputDir    = string.Equals(folder, AppPaths.DefaultOutput, StringComparison.OrdinalIgnoreCase) ? "" : folder;
        settings.OpenAiApiKey = keyInput.Box.Text.Trim();
        settings.CaptionModel = string.IsNullOrWhiteSpace(modelInput.Box.Text) ? "gpt-4o" : modelInput.Box.Text.Trim();
        settings.EsrganModel  = EsrganModels[Math.Clamp(esrganSeg.SelectedIndex, 0, EsrganModels.Length - 1)];
        settings.WebmForceVp9 = webmSeg.SelectedIndex == 1;
        settings.Save();
        DialogResult = DialogResult.OK;
        Close();
    }
}
