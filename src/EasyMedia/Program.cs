using System.Windows;

namespace EasyMedia;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--uninstall"))
        {
            Autostart.Set(false);
            return 0;
        }

        using var mutex = new Mutex(true, "easymedia-single-instance", out bool first);
        if (!first) return 0;

        var cfg = Config.Load();
        Autostart.Set(cfg.Autostart);
        PotPlayerTweaks.Apply(cfg);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write(e.Exception);
            e.Handled = true; // stay available
        };

        var panel = new PanelWindow(cfg, new Browser(cfg.Roots));
        using var hotkey = new Hotkey(cfg.Hotkey, panel.OnHotkey);
        panel.Hotkey = hotkey;
        if (cfg.FirstRun) panel.ShowSetup();
        app.Run();
        panel.Shutdown();
        return 0;
    }
}
