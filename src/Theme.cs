using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ReelDownloader;

/// <summary>Colour tokens (zinc + indigo, dark).</summary>
internal static class C
{
    public static readonly Color Bg          = Color.FromArgb(  9,   9,  11); // zinc-950
    public static readonly Color Card        = Color.FromArgb( 21,  21,  24); // between 900/950
    public static readonly Color Elevated    = Color.FromArgb( 34,  34,  38); // inputs, secondary buttons
    public static readonly Color ElevatedHov = Color.FromArgb( 44,  44,  50);
    public static readonly Color Border      = Color.FromArgb( 39,  39,  42); // zinc-800
    public static readonly Color BorderStrong= Color.FromArgb( 63,  63,  70); // zinc-700
    public static readonly Color Text        = Color.FromArgb(244, 244, 245); // zinc-100
    public static readonly Color TextMuted   = Color.FromArgb(161, 161, 170); // zinc-400
    public static readonly Color TextFaint   = Color.FromArgb(113, 113, 122); // zinc-500

    public static readonly Color Accent      = Color.FromArgb( 99, 102, 241); // indigo-500
    public static readonly Color AccentHov   = Color.FromArgb(129, 140, 248); // indigo-400
    public static readonly Color AccentSoft  = Color.FromArgb( 40,  41,  84);
    public static readonly Color Success     = Color.FromArgb( 34, 197,  94); // green-500
    public static readonly Color Warning     = Color.FromArgb(245, 158,  11); // amber-500
    public static readonly Color Error       = Color.FromArgb(239,  68,  68); // red-500

    public static Color Shift(Color c, int amt) => Color.FromArgb(c.A,
        Math.Clamp(c.R + amt, 0, 255), Math.Clamp(c.G + amt, 0, 255), Math.Clamp(c.B + amt, 0, 255));

    public static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

/// <summary>Shared fonts — created once, never disposed (app lifetime).</summary>
internal static class F
{
    public static readonly Font Body     = new("Segoe UI", 9.75f);
    public static readonly Font BodySemi = new("Segoe UI Semibold", 9.75f);
    public static readonly Font Small    = new("Segoe UI", 8.75f);
    public static readonly Font Label    = new("Segoe UI Semibold", 8.75f);
    public static readonly Font Title    = new("Segoe UI Semibold", 12.5f);
    public static readonly Font Button   = new("Segoe UI Semibold", 10.5f);
    public static readonly Font Input    = new("Segoe UI", 10.5f);
    public static readonly Font Mono     = Pick(["Cascadia Mono", "Cascadia Code", "Consolas"], 8.75f);
    public static readonly Font Icon     = Pick(["Segoe Fluent Icons", "Segoe MDL2 Assets"], 10.5f);
    public static readonly Font IconBig  = new(Icon.FontFamily, 14f);

    private static Font Pick(string[] names, float size)
    {
        using var col = new InstalledFontCollection();
        var set = new HashSet<string>(col.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var n in names) if (set.Contains(n)) return new Font(n, size);
        return new Font(FontFamily.GenericMonospace, size);
    }
}

/// <summary>Segoe Fluent / MDL2 glyphs (same code points in both fonts).</summary>
internal static class Glyph
{
    public const string Settings = "";
    public const string Paste    = "";
    public const string Download = "";
    public const string Cancel   = "";
    public const string Folder   = "";
    public const string Play     = "";
    public const string Copy     = "";
    public const string Clear    = "";
    public const string Check    = "";
    public const string Refresh  = "";
}

internal static class Ui
{
    /// <summary>Scale a 96-DPI pixel value to the control's current DPI.</summary>
    public static int S(this Control c, int px) => (int)Math.Round(px * c.DeviceDpi / 96f);

    public static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        if (d <= 0.5f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X,         r.Y,          d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y,          d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d,   0, 90);
        p.AddArc(r.X,         r.Bottom - d, d, d,  90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Fills the control with its parent's colour, then a rounded shape — no WinForms transparency (slow + flickery).</summary>
    public static void PaintRounded(Graphics g, Control c, Color fill, Color? border, int radius)
    {
        g.Clear(c.Parent?.BackColor ?? C.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, c.Width - 1.5f, c.Height - 1.5f);
        using var path = RoundRect(r, c.S(radius));
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        if (border is Color bc) { using var pen = new Pen(bc, 1f); g.DrawPath(pen, path); }
    }

    public static Label MakeLabel(string text, Font font, Color color) => new()
    {
        Text = text, Font = font, ForeColor = color, AutoSize = false,
        AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
    };

    /// <summary>Simple rendered app icon (no .ico asset required).</summary>
    public static Icon MakeAppIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var path = RoundRect(new RectangleF(2, 2, 60, 60), 14);
            using var b = new LinearGradientBrush(new Rectangle(0, 0, 64, 64), C.AccentHov, C.Accent, 45f);
            g.FillPath(b, path);
            using var f = new Font(F.Icon.FontFamily, 26f, GraphicsUnit.Pixel);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(Glyph.Download, f, Brushes.White, new RectangleF(0, 3, 64, 64), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}

internal static class Native
{
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    /// <summary>Dark scrollbars for a scrollable control (Win10 1809+).</summary>
    public static void UseDarkScrollbars(Control c)
    {
        void Apply() { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }
        if (c.IsHandleCreated) Apply();
        c.HandleCreated += (_, _) => Apply();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dark title bar on Windows 10 20H1+ / 11. Silently ignored elsewhere.</summary>
    public static void UseDarkTitleBar(IntPtr hwnd)
    {
        try
        {
            int on = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
            int caption = ColorTranslator.ToWin32(C.Bg); // DWMWA_CAPTION_COLOR (Win11)
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
        }
        catch { }
    }
}

/// <summary>Taskbar button progress (ITaskbarList3). No-op if unavailable.</summary>
internal static class Taskbar
{
    public enum State { None = 0, Indeterminate = 1, Normal = 2, Error = 4, Paused = 8 }

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool full);
        void SetProgressValue(IntPtr hwnd, ulong done, ulong total);
        void SetProgressState(IntPtr hwnd, State state);
    }

    [ComImport, Guid("56fdf344-fd6d-11d0-958a-006097c9a090"), ClassInterface(ClassInterfaceType.None)]
    private class TaskbarInstance { }

    private static ITaskbarList3? _tb;
    private static bool _failed;

    private static ITaskbarList3? Get()
    {
        if (_tb != null || _failed) return _tb;
        try { _tb = (ITaskbarList3)new TaskbarInstance(); _tb.HrInit(); }
        catch { _failed = true; _tb = null; }
        return _tb;
    }

    public static void Set(IntPtr hwnd, State state, int pct = 0)
    {
        try
        {
            var tb = Get();
            if (tb == null) return;
            tb.SetProgressState(hwnd, state);
            if (state is State.Normal or State.Error or State.Paused)
                tb.SetProgressValue(hwnd, (ulong)Math.Clamp(pct, 0, 100), 100);
        }
        catch { }
    }
}
