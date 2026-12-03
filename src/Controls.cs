using System.Drawing.Drawing2D;

namespace ReelDownloader;

public enum ButtonVariant { Primary, Secondary, Ghost, Danger }

// ─────────────────────────────────────────────────────────────────────────────
// RoundedButton — owner-drawn button: variants, optional glyph, focus ring
// ─────────────────────────────────────────────────────────────────────────────
public class RoundedButton : Button
{
    private ButtonVariant _variant = ButtonVariant.Secondary;
    private string? _glyph;
    private bool _hov, _press;

    public int CornerRadius { get; set; } = 6;
    public ButtonVariant Variant { get => _variant; set { _variant = value; Invalidate(); } }
    /// <summary>Optional Segoe Fluent/MDL2 glyph drawn before the text.</summary>
    public string? Glyph { get => _glyph; set { _glyph = value; Invalidate(); } }

    public RoundedButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = F.BodySemi;
        UseMnemonic = false;
    }

    protected override void OnMouseEnter(EventArgs e) { _hov = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hov = _press = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _press = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _press = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; base.OnEnabledChanged(e); }

    /// <summary>Preferred width for the current text/glyph at current DPI.</summary>
    public int PreferredWidth()
    {
        int w = this.S(28);
        if (!string.IsNullOrEmpty(Text)) w += TextRenderer.MeasureText(Text, Font).Width;
        if (_glyph != null) w += TextRenderer.MeasureText(_glyph, F.Icon).Width + (string.IsNullOrEmpty(Text) ? 0 : this.S(2));
        return w;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        (Color bg, Color fg, Color? border) = _variant switch
        {
            ButtonVariant.Primary => (C.Accent, Color.White, (Color?)null),
            ButtonVariant.Danger  => (C.Error,  Color.White, null),
            ButtonVariant.Ghost   => (Parent?.BackColor ?? C.Bg, C.TextMuted, null),
            _                     => (C.Elevated, C.Text, C.Border),
        };
        if (!Enabled) { bg = C.Blend(bg, Parent?.BackColor ?? C.Bg, 0.45); fg = C.TextFaint; }
        else if (_press) bg = C.Shift(bg, -14);
        else if (_hov)   bg = _variant == ButtonVariant.Ghost ? C.Elevated : C.Shift(bg, 14);
        if (_hov && _variant == ButtonVariant.Ghost && Enabled) fg = C.Text;

        Ui.PaintRounded(g, this, bg, border, CornerRadius);

        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(C.AccentHov, this.S(2) * 0.75f);
            using var p = Ui.RoundRect(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), this.S(CornerRadius) - 1);
            g.DrawPath(ring, p);
        }

        // Content: [glyph] [text], centred
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        int gap = this.S(8);
        Size gs = _glyph != null ? TextRenderer.MeasureText(g, _glyph, F.Icon, Size.Empty, flags) : Size.Empty;
        Size ts = !string.IsNullOrEmpty(Text) ? TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags) : Size.Empty;
        int total = gs.Width + ts.Width + (gs.Width > 0 && ts.Width > 0 ? gap : 0);
        int x = Math.Max(this.S(6), (Width - total) / 2);
        int oy = _press ? 1 : 0;
        if (gs.Width > 0)
        {
            TextRenderer.DrawText(g, _glyph, F.Icon, new Rectangle(x, oy + 1, gs.Width, Height), fg, flags);
            x += gs.Width + gap;
        }
        if (ts.Width > 0)
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, oy, Width - x - this.S(6), Height), fg,
                flags | TextFormatFlags.EndEllipsis);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// ToggleSwitch — accessible on/off switch (Space / click)
// ─────────────────────────────────────────────────────────────────────────────
public class ToggleSwitch : Control
{
    private bool _checked, _hov;
    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
    }

    protected override void OnClick(EventArgs e) { Focus(); Checked = !Checked; base.OnClick(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnMouseEnter(EventArgs e) { _hov = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hov = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? C.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float h = this.S(20), w = this.S(36);
        var track = new RectangleF((Width - w) / 2f, (Height - h) / 2f, w, h);
        Color trackCol = _checked ? (_hov ? C.AccentHov : C.Accent) : (_hov ? C.BorderStrong : C.Elevated);
        if (!Enabled) trackCol = C.Blend(trackCol, C.Card, 0.5);
        using (var p = Ui.RoundRect(track, h / 2))
        {
            using var b = new SolidBrush(trackCol); g.FillPath(b, p);
            if (!_checked) { using var pen = new Pen(C.BorderStrong); g.DrawPath(pen, p); }
        }
        float d = h - this.S(6);
        float x = _checked ? track.Right - d - this.S(3) : track.X + this.S(3);
        using (var tb = new SolidBrush(Enabled ? Color.White : C.TextFaint))
            g.FillEllipse(tb, x, track.Y + this.S(3), d, d);

        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(C.AccentHov, 1.5f);
            using var p = Ui.RoundRect(RectangleF.Inflate(track, 2.5f, 2.5f), h / 2 + 2.5f);
            g.DrawPath(ring, p);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Segmented — pill-style single choice (click / ← →)
// ─────────────────────────────────────────────────────────────────────────────
public class Segmented : Control
{
    private string[] _items = [];
    private int _sel, _hov = -1;
    public event EventHandler? SelectedIndexChanged;

    public string[] Items { get => _items; set { _items = value; Invalidate(); } }
    public int SelectedIndex
    {
        get => _sel;
        set
        {
            value = Math.Clamp(value, 0, Math.Max(0, _items.Length - 1));
            if (_sel == value) return;
            _sel = value; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Segmented()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        TabStop = true;
        Font = F.Small;
        AccessibleRole = AccessibleRole.PageTabList;
    }

    public int PreferredWidth() =>
        _items.Sum(i => TextRenderer.MeasureText(i, Font).Width + this.S(22)) + this.S(6);

    private Rectangle Seg(int i)
    {
        int pad = this.S(3);
        int w = (Width - pad * 2) / Math.Max(1, _items.Length);
        return new Rectangle(pad + i * w, pad, i == _items.Length - 1 ? Width - pad * 2 - i * w : w, Height - pad * 2);
    }

    private int HitTest(Point p) { for (int i = 0; i < _items.Length; i++) if (Seg(i).Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e) { int h = HitTest(e.Location); if (h != _hov) { _hov = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { _hov = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); int h = HitTest(e.Location); if (h >= 0) SelectedIndex = h; base.OnMouseDown(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left)  { SelectedIndex--; e.Handled = true; }
        if (e.KeyCode == Keys.Right) { SelectedIndex++; e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.PaintRounded(g, this, C.Bg, C.Border, 7);
        for (int i = 0; i < _items.Length; i++)
        {
            var r = Seg(i);
            bool sel = i == _sel;
            if (sel || i == _hov)
            {
                using var p = Ui.RoundRect(r, this.S(5));
                using var b = new SolidBrush(sel ? (Enabled ? C.Elevated : C.Card) : C.Card);
                g.FillPath(b, p);
                if (sel) { using var pen = new Pen(C.BorderStrong); g.DrawPath(pen, p); }
            }
            Color fg = !Enabled ? C.TextFaint : sel ? C.Text : C.TextMuted;
            TextRenderer.DrawText(g, _items[i], sel ? F.Label : Font, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(C.AccentHov, 1.5f);
            using var p = Ui.RoundRect(new RectangleF(1, 1, Width - 3, Height - 3), this.S(7));
            g.DrawPath(ring, p);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// InputBox — rounded field hosting a borderless TextBox + optional accessory
// ─────────────────────────────────────────────────────────────────────────────
public class InputBox : Panel
{
    public TextBox Box { get; }
    private Control? _accessory;
    private bool _invalid;

    public bool Invalid { get => _invalid; set { _invalid = value; Invalidate(); } }

    public InputBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = C.Elevated;
        Box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor   = C.Elevated,
            ForeColor   = C.Text,
            Font        = F.Input,
        };
        Box.GotFocus  += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Controls.Add(Box);
        Cursor = Cursors.IBeam;
        Click += (_, _) => Box.Focus();
    }

    /// <summary>Control docked inside the right edge (e.g. a Paste button).</summary>
    public Control? Accessory
    {
        get => _accessory;
        set
        {
            if (_accessory != null) Controls.Remove(_accessory);
            _accessory = value;
            if (value != null) Controls.Add(value);
            PerformLayout();
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = this.S(12);
        int right = Width - this.S(6);
        if (_accessory != null)
        {
            int ah = Height - this.S(10);
            _accessory.SetBounds(right - _accessory.Width, (Height - ah) / 2, _accessory.Width, ah);
            right = _accessory.Left - this.S(6);
        }
        Box.SetBounds(pad, (Height - Box.PreferredHeight) / 2, Math.Max(10, right - pad), Box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        bool focus = Box.Focused;
        Color border = _invalid ? C.Warning : focus ? C.Accent : C.Border;
        Ui.PaintRounded(e.Graphics, this, C.Elevated, border, 8);
        if (focus || _invalid)
        {
            // soft outer glow ring
            using var pen = new Pen(Color.FromArgb(70, border), 3f);
            using var p = Ui.RoundRect(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), this.S(8) - 1);
            e.Graphics.DrawPath(pen, p);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Card — rounded surface panel
// ─────────────────────────────────────────────────────────────────────────────
public class Card : Panel
{
    public int Radius { get; set; } = 10;

    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = C.Card;
    }

    protected override void OnPaint(PaintEventArgs e) => Ui.PaintRounded(e.Graphics, this, C.Card, C.Border, Radius);
}

/// <summary>1-px horizontal rule.</summary>
public class Divider : Control
{
    public Divider() { BackColor = C.Border; Height = 1; TabStop = false; }
}

// ─────────────────────────────────────────────────────────────────────────────
// SmoothProgressBar — rounded track + fill with selectable colour
// ─────────────────────────────────────────────────────────────────────────────
public class SmoothProgressBar : Control
{
    private int _val;
    private Color _fill = C.Accent;

    public int Value { get => _val; set { value = Math.Clamp(value, 0, 100); if (value == _val) return; _val = value; Invalidate(); } }
    public Color FillColor { get => _fill; set { _fill = value; Invalidate(); } }

    public SmoothProgressBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.PaintRounded(g, this, C.Elevated, null, Height / 2);
        if (_val <= 0) return;
        float w = Math.Max(Height, (Width - 1) * _val / 100f);
        using var p = Ui.RoundRect(new RectangleF(0, 0, w, Height - 1), (Height - 1) / 2f);
        using var b = new SolidBrush(_fill);
        g.FillPath(b, p);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// HeaderPanel — app bar with mark, title and subtitle
// ─────────────────────────────────────────────────────────────────────────────
public class HeaderPanel : Panel
{
    public HeaderPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Top;
        BackColor = C.Bg;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(C.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int pad = this.S(20), sz = this.S(34);
        var badge = new Rectangle(pad, (Height - sz) / 2, sz, sz);
        using (var path = Ui.RoundRect(badge, this.S(9)))
        using (var b = new LinearGradientBrush(badge, C.AccentHov, C.Accent, 45f))
            g.FillPath(b, path);
        TextRenderer.DrawText(g, Glyph.Download, F.Icon, badge, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        int tx = badge.Right + this.S(12);
        int th = TextRenderer.MeasureText("Ag", F.Title).Height;
        int sh = TextRenderer.MeasureText("Ag", F.Small).Height;
        int ty = (Height - th - sh) / 2;
        TextRenderer.DrawText(g, "Reel Downloader", F.Title, new Point(tx, ty), C.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "Facebook reels, saved in original quality", F.Small, new Point(tx + 1, ty + th), C.TextMuted, TextFormatFlags.NoPadding);

        using var pen = new Pen(C.Border);
        g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}
