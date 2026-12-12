using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using TKCode.Arc;

namespace DiskLens;

internal sealed class DiskLensApp : Application
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--report")
        {
            if (!args[2].EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || File.Exists(args[2]))
                return 3;
            try
            {
                var report = new Scan(new Rules(), default).Run(args[1]);
                Report.Csv(args[2], report.Items, false);
                return 0;
            }
            catch { return 1; }
        }
        var app = AppBuilder.Configure<DiskLensApp>().UsePlatformDetect()
            .UseArc(arc => arc.UseArcControls().WithTheme(t => t.Appearance(ArcAppearance.System)));
        return app.StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
    }
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string[] args = desktop.Args ?? [];
            bool test = args.Contains("--ui-test");
            bool demo = args.Contains("--demo") || test && !args.Contains("--scan") && !args.Contains("--open");
            if (test)
                Io.Base = Path.Combine(AppContext.BaseDirectory, "test-output", "state");
            var prefs = demo ? new Settings { Language = "zh", Appearance = "light" } : Settings.Read();
            if (args.Contains("--en"))
                prefs.Language = "en";
            if (args.Contains("--zh"))
                prefs.Language = "zh";
            if (args.Contains("--dark"))
                prefs.Appearance = "dark";
            if (test)
                prefs.Automatic = prefs.Tray = prefs.Watch = prefs.Browsers = prefs.Activity = false;
            var ui = new Desk(prefs, demo, test);
            desktop.MainWindow = ui.W;
            int pos = Array.IndexOf(args, "--scan");
            bool explicitScan = pos >= 0 && pos + 1 < args.Length;
            if (!explicitScan)
                pos = Array.IndexOf(args, "--open");
            string root = pos >= 0 && pos + 1 < args.Length ? Io.Full(args[pos + 1]) : Io.Os;
            ui.W.Opened += delegate
            {
                if (ui.Started)
                    return;
                ui.Start(root, !demo && explicitScan);
                if (test)
                    ui.RunUiTests(desktop);
                else if (args.Contains("--classic"))
                    ui.Staging();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
