namespace ReelDownloader;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // ── Global crash handlers ──────────────────────────────────────────────

        // Catches exceptions thrown on background threads
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            string detail = (e.ExceptionObject as Exception)?.ToString()
                         ?? e.ExceptionObject?.ToString()
                         ?? "Unknown error";
            WriteCrashLog(detail);
            MessageBox.Show(
                $"An unexpected error occurred:\n\n{FirstLine(detail)}\n\nDetails were written to crash.log.",
                "Reel Downloader — Crash",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        // Catches exceptions thrown on the UI thread
        Application.ThreadException += (_, e) =>
        {
            string detail = e.Exception?.ToString() ?? "Unknown thread exception";
            WriteCrashLog(detail);
            MessageBox.Show(
                $"UI error:\n\n{FirstLine(detail)}\n\nDetails were written to crash.log.",
                "Reel Downloader — Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        // ── Launch ─────────────────────────────────────────────────────────────

        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args.FirstOrDefault(a => a.StartsWith("http", StringComparison.OrdinalIgnoreCase))));
        }
        catch (Exception ex)
        {
            string detail = ex.ToString();
            WriteCrashLog(detail);
            MessageBox.Show(
                $"Startup failed:\n\n{FirstLine(detail)}\n\nDetails were written to crash.log.",
                "Reel Downloader — Startup Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static void WriteCrashLog(string detail)
    {
        try
        {
            string path = AppPaths.CrashLog;
            string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{detail}\n\n{new string('-', 80)}\n\n";
            File.AppendAllText(path, entry);
        }
        catch { /* best-effort */ }
    }

    private static string FirstLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? s;
}
