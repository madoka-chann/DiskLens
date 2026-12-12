using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.Automation;
using Arc = TKCode.Arc;
using CheckBox = TKCode.Arc.Checkbox;
using Path = System.IO.Path;
using Window = Avalonia.Controls.Window;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
namespace DiskLens;

internal sealed partial class Desk
{
    internal async void RunUiTests(IClassicDesktopStyleApplicationLifetime desktop)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "test-output");
        Directory.CreateDirectory(folder);
        string prefix = !demo ? "local-" : L.En ? "en-" : "zh-";
        var log = Path.Combine(folder, prefix + "ui.txt");
        File.WriteAllText(log, "");
        void Write(string message)
        {
            File.AppendAllText(log, message + Environment.NewLine);
        }
        async Task Capture(Window w, string key)
        {
            await Task.Delay(210);
            var root = (Control)w.Content;
            w.UpdateLayout();
            var size = root.Bounds.Size;
            if (size.Width < 290 || size.Height < 105)
                throw new Exception("Invalid size " + key + " " + size);
            var surface = new PixelSize((int)size.Width, (int)size.Height);
            using var shot = new RenderTargetBitmap(surface, new Vector(96, 96));
            shot.Render(root);
            shot.Save(Path.Combine(folder, prefix + key + ".png"), new PngBitmapEncoderOptions());
            Write("PASS " + key + " " + surface);
        }
        async Task DialogCheck(string key, Action show)
        {
            lastDialog = null;
            show();
            await Task.Delay(150);
            var dialog = lastDialog ?? throw new Exception("Missing " + key);
            await Capture(dialog.Win, key);
            if (key == "confirm" && dialog.Actions.Children.OfType<Button>().Last().IsEnabled)
                throw new Exception("Confirmation enabled before review");
            if (key == "settings" && !dialog.Body.GetVisualDescendants().OfType<Arc.Switch>().Any())
                throw new Exception("Missing Arc switch");
            dialog.Win.Close();
        }
        try
        {
            var sample = new byte[] { 1, 2, 3, 4 };
            var asset = new Updater.Asset { name = "smd.exe", size = sample.Length, browser_download_url = Project + "/releases/download/v2.0.0/smd.exe", digest = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(sample)) };
            Updater.Validate(sample, asset, "v2.0.0", "smd.exe");
            sample[0] = 9;
            bool refused = false;
            try
            {
                Updater.Validate(sample, asset, "v2.0.0", "smd.exe");
            }
            catch (InvalidDataException) { refused = true; }
            if (!refused)
                throw new Exception("Altered update accepted");
            Write("PASS update digest");
            var args = Environment.GetCommandLineArgs();
            if (!demo && args.Contains("--open"))
            {
                var elapsed = Stopwatch.StartNew();
                while (working && elapsed.Elapsed.TotalSeconds < 120)
                    await Task.Delay(100);
                if (working || active.FullScan)
                    throw new Exception("Opening a location started a scan");
                if (data == null)
                {
                    if (!Main.GetVisualDescendants().OfType<Button>().Any())
                        throw new Exception("No manual scan button");
                    Write("PASS waiting for explicit scan");
                }
                else
                {
                    if (data.Tree.Root == null)
                        throw new Exception("Invalid saved index");
                    Write("PASS existing index opens without a scan");
                }
                Write("UI PASS");
                desktop.Shutdown(0);
                return;
            }
            int other = Array.IndexOf(args, "--switch-test");
            if (!demo && other >= 0)
            {
                await CheckSwitching(Io.Full(args[other + 1]), Write);
                Write("UI PASS");
                desktop.Shutdown(0);
                return;
            }
            var start = DateTime.UtcNow;
            while (data == null)
            {
                if ((DateTime.UtcNow - start).TotalSeconds > 120)
                    throw new TimeoutException();
                await Task.Delay(100);
            }
            if (!demo && Environment.GetCommandLineArgs().Contains("--refresh-test"))
            {
                var sampleFolder = F.Join(path, "Users");
                var small = data.Tree.Root.Dirs().FirstOrDefault(n => n.Files is > 10 and < 350 && n.Path != sampleFolder);
                if (small == null)
                    throw new Exception("No patch candidate");
                string branch = small.Path;
                small = null;
                for (int i = 0; i < 4; i++)
                {
                    await Task.Delay(3700);
                    using var process = Process.GetCurrentProcess();
                    Write($"Refresh {i}   working set {process.WorkingSet64 >> 20} MiB   managed {GC.GetTotalMemory(false) >> 20} MiB");
                    if (i == 3)
                        break;
                    var previous = new WeakReference(data.Tree);
                    Refresh([branch]);
                    while (refreshing)
                        await Task.Delay(120);
                    if (ReferenceEquals(previous.Target, data.Tree))
                        throw new Exception("No new index");
                }
            }
            foreach (string key in new[] { "overview", "project", "media", "devCache", "model", "largeFile", "app", "appData", "browser", "files", "all", "system", "map", "timeline", "journal", "game", "codex", "extra" })
            {
                Navigate(key);
                if (key == "project" && data.things.FirstOrDefault(g => g.kind == "project") is Group g)
                {
                    expanded.Add(g.id);
                    Paint();
                }
                await Capture(W, key);
            }
            Navigate("overview");
            if (demo)
            {
                int before = Picks().Count;
                var first = Picks().First();
                Toggle(first, false);
                Navigate("media");
                Navigate("devCache");
                if (Picks().Count != before - 1)
                    throw new Exception("Selection lost between pages");
                Toggle(first, true);
                Navigate("project");
                find.Text = "Aurora";
                await Task.Delay(100);
                if (VisibleGroups().Single().title != "Aurora Notes")
                    throw new Exception("Search filter");
                Navigate("map");
                Drill(data.Tree.Root.Kids.First());
                if (Focus().Parent != data.Tree.Root)
                    throw new Exception("Map drill down");
                Drill(data.Tree.Root);
                Navigate("overview");
                Write("PASS selection, search and map drill-down");
            }
            await DialogCheck("settings", Preferences);
            await DialogCheck("details", Details);
            if (Picks().Count > 0)
            {
                await DialogCheck("confirm", ConfirmPlan);
                await DialogCheck("selection", () => SelectionSheet());
            }
            W.Width = 990;
            W.Height = 645;
            await Capture(W, "compact");
            if (demo)
            {
                var original = data;
                var selection = selected.ToArray();
                ClickDrive(@"C:\");
                if (data != original || working)
                    throw new Exception("Repeated drive click restarted the scan");
                ClickDrive(@"D:\");
                await Capture(W, "external");
                ClickDrive(@"C:\");
                if (data != original || !selected.SetEquals(selection))
                    throw new Exception("Drive results or selection lost");
                Write("PASS repeat click and switch back");
                RunPlan(new Plan(Picks(), data.Tree));
                await Task.Delay(1700);
                if (cleaning)
                    throw new Exception("Simulation did not finish");
                await Capture(W, "result");
                var done = Bar.Children.OfType<Button>().Single();
                done.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                if (working || data != original || showingResult || data.Items.Any(i => selection.Contains(i.id)) ||
                    data.categories.Values.Sum() != data.scanned || page != "overview")
                    throw new Exception("Done did not retain the adjusted report");
                Write("PASS Done shows remaining items without a scan");
            }
            Write("UI PASS");
            desktop.Shutdown(0);
        }
        catch (Exception ex) { Write(ex.ToString()); desktop.Shutdown(1); }
    }
    void ClickDrive(string root)
    {
        var button = El<StackPanel>("Sidebar").Children.OfType<Button>()
            .Single(b => F.Eq(b.Tag as string, root));
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    }

    async Task CheckSwitching(string otherRoot, Action<string> write)
    {
        prefs.Watch = true;
        var first = active;
        var pending = first.Worker ?? throw new Exception("Expected pending scan");
        void Choose(string root)
        {
            if (root.Length == 3)
                ClickDrive(root);
            else
                Scan(root, false);
            if (working && !active.FullScan && active.Report == null)
                Scan(root, true);
        }
        Choose(first.Root);
        if (active.Worker != pending)
            throw new Exception("Repeated click restarted the initial scan");
        Choose(otherRoot);
        var second = active;
        var next = second.Worker;
        Choose(first.Root);
        if (first == second || next == null || active.Worker != pending || pending.Token.IsCancellationRequested)
            throw new Exception("Initial scan was not resumed");
        Choose(otherRoot);
        if (active.Worker != next || next.Token.IsCancellationRequested)
            throw new Exception("Second scan was not resumed");
        write("PASS repeated clicks and switching during initial scans");
        var elapsed = Stopwatch.StartNew();
        while (first.Worker != null || second.Worker != null)
        {
            if (elapsed.Elapsed.TotalSeconds > 240)
                throw new TimeoutException("Initial scans");
            await Task.Delay(100);
        }
        if (active != second || data == null || first.Report == null)
            throw new Exception("Background completion replaced the active volume");
        write($"PASS both reports ready in {elapsed.Elapsed.TotalSeconds:F1} s");
        var reports = new[] { first.Report, second.Report };
        var watchers = new[] { first.Watcher, second.Watcher };
        var stamps = reports.Select(r => File.GetLastWriteTimeUtc(r.Tree.IndexFile)).ToArray();
        var ids = selected.ToArray();
        selected.Clear();
        var timings = new List<double>();
        for (int i = 0; i < 10; i++)
        {
            int pos = i % 2;
            elapsed.Restart();
            Choose(reports[pos].root);
            W.UpdateLayout();
            timings.Add(elapsed.Elapsed.TotalMilliseconds);
            if (working || data != reports[pos] || live != watchers[pos] || !F.Eq(Text("PathText").Text, path) ||
                Text("Heading").Text != Label("overview") || pos == 1 && selected.Count != 0)
                throw new Exception("Index, label or selection changed");
            await Task.Delay(45);
        }
        if (!stamps.SequenceEqual(reports.Select(r => File.GetLastWriteTimeUtc(r.Tree.IndexFile))))
            throw new Exception("Switching rewrote an index");
        selected.UnionWith(ids);
        write($"PASS 10 switches, no rebuilds, mean {timings.Average():F1} ms, max {timings.Max():F1} ms through layout");
        var branch = data.Tree.Root.Dirs().FirstOrDefault(n => n.Parent != null && n.Files is > 0 and < 100 && !n.Incomplete);
        if (branch != null)
        {
            Refresh([branch.Path]);
            Choose(first.Root);
            while (second.Refreshing)
                await Task.Delay(100);
            if (data != reports[0] || second.Report == reports[1])
                throw new Exception("Inactive refresh changed the current drive or was discarded");
            Choose(second.Root);
            if (working || data != second.Report)
                throw new Exception("Refreshed report was not reused");
            write("PASS background refresh updates only its own volume");
        }
        var current = data;
        Scan(path, true);
        if (!working)
            throw new Exception("Explicit rescan ignored");
        Stop();
        if (working || data != current)
            throw new Exception("Stop failed to restore the previous result");
        write("PASS explicit rescan and stop");
    }
}
