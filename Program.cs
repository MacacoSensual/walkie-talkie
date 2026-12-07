namespace WalkieTalkie;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool updated = args.Contains("--updated", StringComparer.OrdinalIgnoreCase);

        // Only one copy per Windows session. After an update, wait for the old copy to close.
        using var mutex = new Mutex(false, @"Local\WalkieTalkie.SingleInstance");
        bool owned;
        try { owned = mutex.WaitOne(updated ? TimeSpan.FromSeconds(20) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned) return;

        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayApp(updated));
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { }
        }
    }
}
