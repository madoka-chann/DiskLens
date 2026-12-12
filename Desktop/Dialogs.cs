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
namespace DiskLens;

internal sealed partial class Desk
{
    sealed class Dialog
    {
        internal Window Win;
        internal Desk ui;
        internal StackPanel Body = new StackPanel(), Actions = H();
        internal Dialog(Desk ui, string title, int width = 650)
        {
            this.ui = ui;
            Win = new Window
            {
                Title = title,
                Width = width,
                MaxHeight = Math.Min(790, Math.Max(515, ui.W.Height - 45)),
                FontFamily = ui.W.FontFamily,
                FontSize = 14,
                Foreground = ui.B("Ink"),
                Background = ui.B("Canvas"),
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ShowInTaskbar = false
            };
            var root = new DockPanel();
            Win.Content = new Border { Background = ui.B("Canvas"), Padding = new Thickness(24), Child = root };
            Actions.HorizontalAlignment = HorizontalAlignment.Right;
            Actions.Margin = M(0, 16);
            DockPanel.SetDock(Actions, Dock.Bottom);
            Put(root, Actions);
            var heading = ui.Txt(title, 21, "Ink", true);
            heading.Margin = M(0, 0, 0, 13);
            Top(root, heading);
            Body.Margin = M(0, 0, 10);
            Put(root, new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            Win.KeyDown += delegate (object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                    Win.Close();
            };
        }
        public void Text(string s, double size = 14, string color = "Ink", bool bold = false)
        {
            Margin(Body, ui.Txt(s, size, color, bold, true), M(0, 5, 0, 4));
        }
        public void Lines(IEnumerable<string> values)
        {
            var text = new TextBox
            {
                Text = string.Join(Environment.NewLine, values),
                IsReadOnly = true,
                Background = ui.B("Subtle"),
                Foreground = ui.B("Muted"),
                Padding = new Thickness(10),
                BorderThickness = new Thickness(0),
                FontSize = 12.5,
                TextWrapping = TextWrapping.NoWrap,
                MaxHeight = 205
            };
            Margin(Body, text, M(0, 6, 0, 7));
        }
        public Button Add(string title, Action click, string style = "outline")
        {
            var b = ui.Button(title, click, style);
            b.Margin = M(8);
            Put(Actions, b);
            return b;
        }
        public void Cancel(string label = null)
        {
            var b = Add(label ?? T("取消", "Cancel"), () => Win.Close());
            b.IsCancel = true;
        }
        public Task Show(Window parent = null)
        {
            ui.lastDialog = this;
            if (ui.testing)
            {
                Win.ShowActivated = false;
                Win.WindowStartupLocation = WindowStartupLocation.Manual;
                Win.Position = new PixelPoint(-16000, -16000);
            }
            return Win.ShowDialog(parent ?? ui.W);
        }
    }
    Dialog lastDialog;
    void Notice(string msg)
    {
        var d = new Dialog(this, "DiskLens");
        d.Text(msg);
        d.Cancel(T("关闭", "Close"));
        d.Show();
    }
    async Task<bool> Question(string msg, Window parent = null, bool danger = false)
    {
        var d = new Dialog(this, "DiskLens");
        d.Text(msg);
        d.Cancel();
        bool yes = false;
        d.Add(T("继续", "Continue"), () => { yes = true; d.Win.Close(); }, danger ? "danger" : "primary");
        await d.Show(parent);
        return yes;
    }
    void Details()
    {
        if (data == null || cleaning)
            return;
        var d = new Dialog(this, T("扫描详情", "Scan details"));
        d.Text(data.root, 17, "Accent", true);
        d.Text(F.Size(data.scanned) + "    ·    " + data.files.ToString("N0") + T(" 个文件    ·    ", " files    ·    ") + data.folders.ToString("N0") + T(" 个目录", " directories"));
        d.Text(T("同一磁盘的硬链接按文件 ID 去重。重复项 ", "Hard links counted by file ID. Duplicates ") + data.duplicates.ToString("N0") + T("，跳过 ", " · skipped ") + data.skipped.ToString("N0") + T("，无法读取 ", " · unavailable ") + data.denied.ToString("N0"));
        d.Text(T("索引包含受限目录以外的可读文件。卷影副本、文件系统元数据、系统目录、云端占位符、链接和不可读路径会使扫描结果与磁盘实际占用不同。", "The index covers readable files. Snapshots, filesystem metadata, system directories, placeholders, links and inaccessible entries account for differences."));
        if (data.Tree.Errors.Count > 0)
            d.Lines(data.Tree.Errors);
        d.Text(T("上次识别  ", "Last recognized  ") + Io.Date(data.createdAt) + "  ·  " + data.seconds.ToString("F2") + " s", 13, "Muted");
        d.Cancel(T("关闭", "Close"));
        d.Show();
    }
    void SelectionSheet(Choice focus = null)
    {
        var choices = Picks();
        if (choices.Count == 0)
            return;
        var d = new Dialog(this, T("跨分类清单", "Selected items"), 720);
        var state = new HashSet<string>(selected);
        Control mark = null;
        foreach (var group in choices.GroupBy(c => c.Group))
        {
            d.Text(Label(group.Key.kind) + "  /  " + group.Key.title, 14, "Accent", true);
            foreach (var c in group)
            {
                var line = new DockPanel();
                var cb = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
                cb.Click += delegate
                {
                    if (cb.IsChecked == true)
                        state.Add(c.id);
                    else
                        state.Remove(c.id);
                };
                Margin(line, cb, M(2, 0, 10));
                Right(line, Txt(c.Amount, 13, "Ink", true));
                var s = new StackPanel();
                Put(s, Txt(c.label, 14, "Ink", true));
                Put(s, Txt(c.path, 12, "Muted"));
                Put(line, s);
                var border = Box(line, c == focus ? "Soft" : "Card", 9, 8);
                Margin(d.Body, border, M(0, 3, 0, 4));
                if (c == focus)
                    mark = border;
            }
        }
        if (mark != null)
            d.Win.Opened += delegate
            {
                mark.BringIntoView();
            };
        d.Cancel();
        d.Add(T("应用选择", "Apply"), () => { selected.Clear(); selected.UnionWith(state); d.Win.Close(); Paint(true); }, "primary");
        d.Show();
    }
    internal async void ConfirmPlan()
    {
        if (cleaning || working || showingResult || data == null)
            return;
        var reviewed = data;
        var plan = new Plan(Picks(), data.Tree);
        if (plan.Items.Count == 0)
            return;
        bool critical = plan.Items.Any(i => i.tier == 4 || i.action.op == "uninstall");
        var d = new Dialog(this, T("核对清理计划", "Review cleanup plan"), 768);
        d.Text(T("预计直接释放 ", "Immediate release ") + F.Size(plan.Estimate) + T("   ·   回收站 ", "   ·   Recycle ") + F.Size(plan.Recycled), 19, "Ink", true);
        d.Text(demo ? T("演示模式，所有操作模拟执行。", "Demo only. No files will be changed.") :
          T("直接删除、卸载或清除记录可能无法撤销。程序将逐项复核。回收站里的文件仍占用空间。", "Deletion, uninstall and record erasure may be irreversible. Items are checked before each step. Recycled files still take space."), 13, "Warn");
        if (plan.Shared > 0)
            d.Text(T("仍有其他硬链接的空间  ", "Still shared  ") + F.Size(plan.Shared), 13, "Muted");
        foreach (var group in plan.Items.GroupBy(i => i.tier == 4 ? "erase" : i.action.op))
        {
            string title = group.Key == "tool" ? T("运行工具命令", "Run cleanup tools") : group.Key == "erase" ? T("永久清除浏览器记录", "Permanently erase browser data") : group.First().action.Description();
            d.Text(title + "   ·   " + group.Count(), 15, "Accent", true);
            foreach (var c in group)
            {
                var p = new StackPanel();
                var line = new DockPanel();
                Right(line, Txt(c.Amount, 13, "Ink", true));
                Put(line, Txt(c.Group.title + "   /   " + c.label, 14, "Ink", true));
                Put(p, line);
                if (c.action.op == "tool")
                    Put(p, Txt(c.action.Description(), 13, "Accent", false, true));
                if (c.action.paths.Count <= 3)
                    foreach (string s in c.action.paths)
                        Put(p, Txt(s, 12.5, "Muted", false, true));
                else
                {
                    var all = new Expander { Header = T("查看全部路径", "Show all paths") + "   ·   " + c.action.paths.Count, Foreground = B("Muted"), FontSize = 13 };
                    all.Content = Txt(string.Join("\n", c.action.paths), 12.5, "Muted", false, true);
                    Put(p, all);
                }
                foreach (var warning in c.warnings)
                    Put(p, Txt(warning, 12.5, "Warn", false, true));
                if (c.restore != null)
                    Put(p, Txt("↺  " + c.restore, 12.5, "Muted", false, true));
                Margin(d.Body, Box(p, "Subtle", 11, 9), M(0, 4, 0, 5));
            }
        }
        var check = new CheckBox { Content = critical ? T("已核对卸载或隐私条目，了解操作不可撤销", "I reviewed destructive operations and understand they cannot be undone") : T("已核对以上操作和路径", "I reviewed the listed steps and paths") };
        Margin(d.Body, check, M(0, 14, 0, 5));
        bool confirmed = false;
        d.Cancel();
        var button = d.Add(demo ? T("模拟清理", "Simulate") : T("确认清理", "Clean up"), () => { confirmed = true; d.Win.Close(); }, critical ? "danger" : "primary");
        button.IsEnabled = false;
        check.Click += delegate
        {
            button.IsEnabled = check.IsChecked == true;
        };
        await d.Show();
        if (confirmed && (reviewed != data || refreshing || working))
            Notice(T("清单已更新，请重新核对所选项目。", "The report changed. Review your selection again."));
        else if (confirmed)
            RunPlan(plan);
    }
    bool Ask(Blocker b)
    {
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var d = new Dialog(this, T("文件正在使用", "Item in use"));
            d.Text(b.ToString(), 14, "Ink", true);
            d.Text(T("请保存工作。强制退出可能丢失尚未保存的数据。只允许退出当前会话的普通窗口程序。", "Save work first. Forcing an app to quit may lose unsaved work. Only regular desktop apps in your session can be closed."), 14, "Warn");
            bool ok = false;
            d.Cancel(T("跳过此项", "Skip item"));
            d.Add(T("重试", "Retry"), () => { ok = true; d.Win.Close(); });
            d.Add(T("退出并继续", "Quit and retry"), () => { ok = b.Close(false); d.Win.Close(); });
            d.Add(T("强制退出并继续", "Force quit and retry"), async () =>
            {
                if (await Question(T("确定要强制退出此进程吗？", "Force this process to quit?"), d.Win, true))
                {
                    ok = b.Close(true);
                    d.Win.Close();
                }
            }, "danger");
            await d.Show();
            return ok;
        }).GetAwaiter().GetResult();
    }
    async void RunPlan(Plan plan)
    {
        if (cleaning)
            return;
        cleaning = true;
        // Keep independent volumes and their live trackers. Overlapping views
        // of this root must not serve a pre-cleanup selection.
        foreach (var s in sessions.ToArray())
            if (s != active && (F.Inside(path, s.Root) || F.Inside(s.Root, path)))
                Forget(s);
        active.Cancel.Cancel();
        var cancel = active.Cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var before = demo ? data.volumeFree : Io.Free(path);
        var clock = Stopwatch.StartNew();
        Sidebar();
        El<StackPanel>("Bottom").IsEnabled = false;
        El<Border>("PlanPanel").IsVisible = false;
        El<Grid>("MapHost").IsVisible = false;
        El<ScrollViewer>("Viewer").IsVisible = true;
        Main.Children.Clear();
        Bar.Children.Clear();
        El<ScrollViewer>("Viewer").ScrollToHome();
        Text("Heading").Text = T("正在清理", "Cleaning up");
        var stop = Button(T("停止", "Stop"), () => cancel.Cancel(), "danger");
        Put(Bar, stop);
        var panel = new DockPanel();
        var ring = new Grid { Width = 134, Height = 134, Margin = M(0, 0, 24) };
        Put(ring, new Ellipse { Stroke = B("Stroke"), StrokeThickness = 10 });
        var free = Txt("0 B", 17, "Ink", true);
        free.HorizontalAlignment = HorizontalAlignment.Center;
        Put(ring, free);
        Put(panel, ring);
        var summary = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var headline = Txt(T("正在复核清单…", "Revalidating plan…"), 20, "Ink", true);
        Put(summary, headline);
        var details = Txt(T("清理前可用 ", "Available before ") + F.Size(before), 13, "Muted", false, true);
        Margin(summary, details, M(0, 6));
        Put(panel, summary);
        Margin(Main, Box(panel, "Card", 18, 15, true), M(0, 9, 0, 16));
        var labels = new Dictionary<string, TextBlock>();
        var messages = new Dictionary<string, TextBlock>();
        foreach (var i in plan.Items)
        {
            var row = new StackPanel();
            var top = new DockPanel();
            var state = Txt(T("等待", "Waiting"), 13, "Muted", true);
            labels.Add(i.id, state);
            Right(top, state);
            Put(top, Txt(i.Group.title + "  ·  " + i.label, 14, "Ink", true));
            Put(row, top);
            var msg = Txt(i.action.Description(), 12.5, "Muted", false, true);
            messages.Add(i.id, msg);
            Margin(row, msg, M(0, 4));
            Margin(Main, Box(row, "Subtle", 12, 8), M(0, 0, 0, 6));
        }
        int done = 0, ok = 0;
        long recycled = 0, freed = 0;
        Action<Choice, LogEntry> signal = (choice, e) =>
        {
            var label = labels[choice.id];
            if (e == null)
            {
                label.Text = T("清理中", "Running");
                label.Foreground = B("Accent");
                label.BringIntoView();
                return;
            }
            if (e.result == "done")
                ok++;
            label.Text = e.result == "done" ? T("完成", "Done") : e.result == "skipped" ? T("跳过", "Skipped") : e.result == "stopped" ? T("停止", "Stopped") : T("失败", "Failed");
            label.Foreground = B(e.result == "done" ? "Ok" : "Warn");
            messages[choice.id].Text = e.message ?? (e.method + "   ·   " + F.Size(e.freed));
            var seg = new Polyline { Points = new Points(), Stroke = B(L.Color(choice.Group.kind)), StrokeThickness = 10 };
            int samples = Math.Max(2, 180 / plan.Items.Count);
            for (int j = 0; j <= samples; j++)
            {
                double a = (done + j / (double)samples) * 2 * Math.PI / plan.Items.Count - Math.PI / 2;
                seg.Points.Add(new Point(67 + 62 * Math.Cos(a), 67 + 62 * Math.Sin(a)));
            }
            Put(ring, seg);
            done++;
            recycled += e.trash;
            freed = demo ? freed + e.freed : Math.Max(0, e.after - before);
            free.Text = F.Size(freed);
            headline.Text = done + " / " + plan.Items.Count;
        };
        string error = null;
        try
        {
            if (demo)
            {
                foreach (var c in plan.Items)
                {
                    if (token.IsCancellationRequested)
                        break;
                    signal(c, null);
                    await Task.Delay(220);
                    Demo.Complete(data, c);
                    signal(c, new LogEntry { result = "done", freed = c.tier == 1 ? c.estimate : 0, trash = c.tier == 2 ? c.estimate : 0, method = c.action.Description() });
                }
            }
            else
            {
                var e = NewEngine(token);
                var run = new Executor(rules, path, token) { Prompt = Ask, Signal = (x, y) => Dispatcher.UIThread.Invoke(new Action(() => signal(x, y))) };
                var source = data;
                var watcher = live;
                active.Report = await Task.Run(() => e.Clean(source, plan.Items, run, watcher));
                active.LastCheckpoint = Io.Now;
                error = run.LogWarning;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; data.needsReview = data.Tree.NeedsReview = true; }
        clock.Stop();
        Text("Heading").Text = token.IsCancellationRequested ? T("已停止", "Stopped") : T("清理结果", "Results");
        headline.Text = ok + T(" 项完成   ·   ", " done   ·   ") + (done - ok) + T(" 项未完成   ·   ", " incomplete   ·   ") + (plan.Items.Count - done) + T(" 项未运行", " pending");
        details.Text = error ?? (T("可用空间 ", "Available ") + F.Size(before) + " → " + F.Size(demo ? before + freed : Io.Free(path)) + "   ·   " + T("回收站 ", "Recycled ") + F.Size(recycled) + "   ·   " + clock.Elapsed.TotalSeconds.ToString("F1") + " s");
        selected.Clear();
        perDrive.Clear();
        Bar.Children.Clear();
        active.Cancel = new CancellationTokenSource();
        active.LastRefresh = Io.Now;
        cleaning = false;
        showingResult = true;
        UpdateTray();
        Put(Bar, Button(T("完成", "Done"), () =>
        {
            showingResult = showPlan = false;
            El<StackPanel>("Bottom").IsEnabled = true;
            expanded.Clear();
            mapPath = query = "";
            page = "overview";
            Display();
        }, "primary"));
        Status(error == null ? T("清单已更新，点击完成返回概览。", "List updated. Click Done for the overview.") : error, error != null);
        if (!demo && data.files >= 100000)
            _ = ReleaseOldIndex();
        El<ScrollViewer>("Viewer").ScrollToHome();
    }
}
