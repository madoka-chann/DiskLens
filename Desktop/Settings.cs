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
    const string Project = "https://github.com/madoka-chann/DiskLens";
    string pendingUpdate;
    void Help()
    {
        var d = new Dialog(this, T("磁盘透视 · 使用说明", "DiskLens · Help"), 670);
        d.Text(T("从概览开始", "Getting started"), 16, "Accent", true);
        d.Text(T("选择盘符或文件夹。F5 或 Ctrl+R 重新扫描，Ctrl+F 搜索，Ctrl+, 打开设置。点击分组可展开内容。右键可定位文件。", "Choose a drive or folder. F5 or Ctrl+R refreshes. Ctrl+F searches. Ctrl+, opens Settings. Expand groups or right-click to reveal a file."));
        d.Text(T("首次使用请点击「开始扫描」。以后直接打开本地索引，清理后按执行结果更新。变更记录不全时会提示，请按需手动重扫。", "Click Start scan once. Future visits open the saved index. Cleanup updates it from completed actions. If events are missing, rescan manually when needed."));
        d.Text(T("核对清理范围", "Review what will change"), 16, "Accent", true);
        d.Text(T("扫描不会删除文件。推荐项只用于预览，必须在核对页确认才执行。可再生内容可能直接删除，个人文件去系统回收站。浏览器记录一旦清除无法还原。若需先暂存旧缓存，请从设置打开暂存工具。", "Scanning never deletes files. Suggestions require confirmation. Rebuildable items may be deleted directly. Personal files are recycled. Browser erasure cannot be undone. Open the staging tool in Settings to preserve old caches first."));
        d.Text(T("本机数据与时间线", "Storage and timeline"), 16, "Accent", true);
        d.Text(T("索引、报告、操作日志与每日快照仅存本机。浏览器仅统计记录行数，活动信号只保留项目日期和来源。切换语言会刷新显示。按目录名和扩展名推断的类别可能不准确。", "Indexes, activity sources, reports and snapshots stay local. Browser counts never include individual entries. Categories inferred from names and extensions may be imperfect."));
        d.Text(T("参考 SuckMyDisk v0.10.2 的 Windows 实现。", "Windows implementation inspired by SuckMyDisk v0.10.2."), 13, "Muted");
        d.Cancel(T("关闭", "Close"));
        if (!demo)
            d.Add(T("项目主页", "Project"), () => OpenUrl(Project));
        d.Show();
    }
    static void OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
    void InstalledApps()
    {
        if (!demo)
            OpenUrl("ms-settings:appsfeatures");
    }
    static string BinDir
    {
        get
        {
            return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        }
    }
    static bool HasBin(string path)
    {
        return (path ?? "").Split(';').Any(p => F.Eq(p.Trim('"').TrimEnd('\\'), BinDir));
    }
    async void LinkTool()
    {
        var raw = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
        bool installed = HasBin(raw);
        if (!File.Exists(F.Join(BinDir, "smd.exe")))
            throw new IOException(T("请把 smd.exe 放在应用旁边。", "Place smd.exe next to the application."));
        var text = (installed ? T("从用户 PATH 移除该目录？", "Remove the folder from your user PATH?") : T("将该目录添加到用户 PATH？", "Add this folder to your user PATH?")) + "\n\n" + BinDir;
        if (!await Question(text))
            return;
        string next = installed ? string.Join(";", raw.Split(';').Where(x => !F.Eq(x.Trim('"').TrimEnd('\\'), BinDir))) : raw.TrimEnd(';') + ";" + BinDir;
        Environment.SetEnvironmentVariable("Path", next, EnvironmentVariableTarget.User);
        Status(T("请在新的终端打开 smd。", "Open smd from a new terminal."));
    }
    void Preferences()
    {
        if (cleaning || showingResult || demo && working)
            return;
        var d = new Dialog(this, T("设置", "Settings"), 680);
        var draft = Io.Parse<Settings>(Io.Json(prefs));
        Action<string, string[], int, Action<int>> options = (label, choices, idx, assign) =>
        {
            var row = new DockPanel();
            var controls = H();
            for (int i = 0; i < choices.Length; i++)
            {
                int k = i;
                var radio = new RadioButton { Content = choices[i], IsChecked = i == idx, Foreground = B("Ink"), GroupName = label, Margin = M(14, 0, 4), VerticalContentAlignment = VerticalAlignment.Center };
                radio.IsCheckedChanged += delegate
                {
                    if (radio.IsChecked == true)
                        assign(k);
                };
                Put(controls, radio);
            }
            Right(row, controls);
            Put(row, Txt(label, 14, "Ink", true));
            Margin(d.Body, row, M(0, 9, 0, 9));
        };
        Action<string, bool, Action<bool>> option = (label, value, assign) =>
        {
            var cb = new Arc.Switch { IsChecked = value };
            AutomationProperties.SetName(cb, label);
            var row = new DockPanel();
            Right(row, cb);
            Put(row, Txt(label, 13.5, "Ink", false, true));
            cb.Click += delegate
            {
                assign(cb.IsChecked == true);
            };
            Margin(d.Body, row, M(0, 4, 0, 4));
        };
        var langs = new[] { "system", "zh", "en" };
        var themes = new[] { "system", "light", "dark" };
        options(T("显示语言", "Language"), new[] { T("跟随系统", "System"), "简体中文", "English" }, Array.IndexOf(langs, draft.Language), i => draft.Language = langs[i]);
        options(T("外观", "Appearance"), new[] { T("跟随系统", "System"), T("浅色", "Light"), T("深色", "Dark") }, Array.IndexOf(themes, draft.Appearance), i => draft.Appearance = themes[i]);
        if (!demo || testing)
        {
            d.Text(T("窗口和索引", "Window and index"), 15, "Accent", true);
            option(T("关闭窗口后留在托盘", "Keep running in the tray on close"), draft.Tray, v => draft.Tray = v);
            option(T("最小化时隐藏任务栏图标", "Hide taskbar icon when minimized"), draft.HideTaskbar, v => draft.HideTaskbar = v);
            option(T("自动跟踪文件变化", "Keep the index up to date"), draft.Watch, v => draft.Watch = v);
            option(T("根据项目会话路径和终端目录记录估计活跃度", "Estimate activity from session paths and shell directory changes"), draft.Activity, v => draft.Activity = v);
            option(T("统计浏览器记录条数，不读取记录内容", "Count browser rows without reading entries"), draft.Browsers, v => draft.Browsers = v);
            option(T("预选建议的可再生项目，执行仍需再次确认", "Preselect suggested rebuildable items. Confirmation is still required."), draft.Preselect, v => draft.Preselect = v);
            options(T("沉睡门槛", "Sleep after"), new[] { "14 d", "30 d", "60 d", "90 d" }, Array.IndexOf(new[] { 14, 30, 60, 90 }, draft.Days), i => draft.Days = new[] { 14, 30, 60, 90 }[i]);
            d.Text(T("版本更新", "Updates"), 15, "Accent", true);
            option(T("每天向 GitHub 检查此项目的更新", "Check this repository on GitHub daily"), draft.Automatic, v => draft.Automatic = v);
            option(T("自动下载验证通过的更新，在退出时安装", "Download verified updates and install on exit"), draft.Download, v => draft.Download = v);
        }
        if (!demo)
        {
            d.Text(T("命令行和数据", "Command line and storage"), 15, "Accent", true);
            bool installed = HasBin(Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User));
            var resolved = Runner.Find("smd");
            if (resolved != null && !F.Eq(resolved, F.Join(BinDir, "smd.exe")))
                d.Text(T("检测到另一个 smd  ·  ", "Another smd on PATH  ·  ") + resolved, 12.5, "Warn");
            d.Text(Io.Base, 12.5, "Muted");
            var tools = new WrapPanel();
            Action<string, Action> tool = (title, go) => { var button = Button(title, go, "outline"); Margin(tools, button, M(0, 4, 7, 4)); };
            tool(installed ? T("移除 smd", "Unlink smd") : T("安装 smd", "Install smd"), () => { d.Win.Close(); LinkTool(); });
            tool(T("检查更新", "Check updates"), () => { d.Win.Close(); CheckUpdate(true); });
            tool(T("打开索引位置", "Show storage"), () => { if (Directory.Exists(Io.Base)) Locate(Io.Base); });
            tool(Label("classic"), () => { d.Win.Close(); Staging(); });
            tool(T("演示模式", "Demo"), () => Launch("--demo"));
            Put(d.Body, tools);
        }
        d.Cancel();
        d.Add(T("应用", "Apply"), () =>
        {
            d.Win.Close();
            bool rebuild = prefs.Activity != draft.Activity || prefs.Browsers != draft.Browsers || prefs.Language != draft.Language || prefs.Days != draft.Days;
            bool pre = prefs.Preselect != draft.Preselect;
            bool watch = prefs.Watch != draft.Watch;
            prefs = draft;
            prefs.Locale();
            Theme();
            Chrome();
            if (!demo)
            {
                prefs.Save();
                if (prefs.Tray && !testing)
                    MakeTray();
                else
                    DropTray();
            }
            if (rebuild || demo)
            {
                ForgetOthers();
                Forget(active);
                Scan(path, false);
                return;
            }
            if (pre)
                perDrive.Clear();
            foreach (var session in sessions)
            {
                if (watch)
                {
                    session.Watcher?.Dispose();
                    session.Watcher = prefs.Watch && session.Worker == null && session.Report != null
                        ? new Live(session.Report.Tree) : null;
                }
                if (pre && session.Report != null)
                {
                    session.Selected.Clear();
                    if (prefs.Preselect)
                        session.Selected.UnionWith(session.Report.Items.Where(i => i.preselected).Select(i => i.id));
                }
            }
            if (!working && data != null)
                Display(true);
        }, "primary");
        d.Show();
    }
    static void Launch(string args)
    {
        Process.Start(new ProcessStartInfo(Environment.ProcessPath, args) { WorkingDirectory = BinDir, UseShellExecute = false });
    }
    void RestoreWindow()
    {
        W.Show();
        W.WindowState = WindowState.Normal;
        W.Activate();
    }
    void DropTray()
    {
        if (tray != null)
        {
            tray.IsVisible = false;
            tray.Dispose();
            tray = null;
        }
    }
    void MakeTray()
    {
        if (tray != null || demo || testing)
            return;
        tray = new TrayIcon { Icon = W.Icon, ToolTipText = "DiskLens", IsVisible = true };
        tray.Clicked += delegate
        {
            ShowTrayPanel();
        };
        UpdateTray();
    }
    Window popup;
    void ShowTrayPanel()
    {
        if (data == null || cleaning)
        {
            RestoreWindow();
            return;
        }
        if (popup != null && popup.IsVisible)
        {
            popup.Close();
            return;
        }
        var p = popup = new Window
        {
            Width = 370,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowDecorations = WindowDecorations.None,
            Topmost = true,
            ShowInTaskbar = false,
            CanResize = false,
            FontFamily = W.FontFamily,
            Background = B("Canvas")
        };
        var body = new StackPanel { Spacing = 12 };
        p.Content = Box(body, "Canvas", 20, 12, true);
        Put(body, Txt(path.Substring(0, 2) + T("  可用空间", "  available"), 14, "Muted", true));
        Put(body, Txt(F.Size(Io.Free(path)), 31, "Ink", true));
        Put(body, Stripe(13));
        Put(body, Txt(T("当前预计直接释放  ", "Selected for release  ") + F.Size(new Plan(Picks(), data.Tree).Estimate), 14, "Ink"));
        Put(body, Button(T("打开磁盘透视", "Open DiskLens"), () => { p.Close(); RestoreWindow(); }, "primary"));
        if (pendingUpdate != null)
            Put(body, Button(T("重启并安装 ", "Restart and install ") + pendingUpdate, () => { p.Close(); exit = true; W.Close(); }, "outline"));
        var bounds = W.Screens.Primary;
        p.Opened += delegate
        {
            if (bounds != null)
                p.Position = new PixelPoint(bounds.WorkingArea.Right - (int)((p.Width + 16) * bounds.Scaling), bounds.WorkingArea.Bottom - (int)((p.Bounds.Height + 16) * bounds.Scaling));
        };
        p.Deactivated += delegate
        {
            if (p.IsVisible)
                p.Close();
        };
        p.Show();
        p.Activate();
    }
    void UpdateTray()
    {
        if (tray == null)
            return;
        string summary = data == null ? "DiskLens" : path + "   " + F.Size(data.volumeFree) + T(" 可用", " free");
        tray.ToolTipText = summary;
        var menu = new NativeMenu();
        void Entry(string label, Action action)
        {
            var i = new NativeMenuItem(label);
            i.Click += delegate
            {
                action();
            };
            menu.Items.Add(i);
        }
        Entry(summary, RestoreWindow);
        if (data != null)
            Entry(T("已选可释放  ", "Selected  ") + F.Size(new Plan(Picks(), data.Tree).Estimate), () => { RestoreWindow(); if (!cleaning && !working) SelectionSheet(); });
        menu.Items.Add(new NativeMenuItemSeparator());
        Entry(T("打开磁盘透视", "Open DiskLens"), RestoreWindow);
        Entry(T("重新扫描", "Rescan"), () => { if (!cleaning) Scan(path, true); });
        Entry(T("设置", "Settings"), () => { RestoreWindow(); Preferences(); });
        Entry(T("退出", "Quit"), () => { if (cleaning) { RestoreWindow(); return; } exit = true; W.Close(); });
        tray.Menu = menu;
    }
    async void CheckUpdate(bool manual)
    {
        if (testing || demo || cleaning)
            return;
        try
        {
            string version = await Task.Run(() => Updater.Check());
            prefs.Checked = Io.Now;
            prefs.Save();
            if (version == null)
            {
                if (manual)
                    Notice(T("没有可用的新版本。", "No newer release."));
                return;
            }
            bool get = manual ? await Question(T("发现新版本，下载并验证？", "New version. Download and verify?") + "\n" + version) : prefs.Download;
            if (get)
            {
                pendingUpdate = await Task.Run(() => Updater.Fetch(version));
                Status(T("更新已验证，将在退出时安装。", "Verified update ready to install on exit."));
                if (manual && !working && !cleaning && await Question(T("立即重新打开并更新？", "Restart to update now?")))
                {
                    exit = true;
                    W.Close();
                }
            }
            else
                Status(T("有更新  ·  ", "Update available  ·  ") + version);
        }
        catch (Exception e) { if (manual) Notice(e.GetBaseException().Message); }
    }
    internal async void Staging()
    {
        if (testing || demo || cleaning)
            return;
        var d = new Dialog(this, Label("classic"), 730);
        var vault = new Vault(rules);
        d.Text(T("只处理白名单中的旧缓存。暂存不释放空间，还原时不会覆盖同名文件。", "Only eligible old caches are staged. Restore never overwrites files. Staging does not release space."));
        var pending = Txt(T("正在核对…", "Checking…"), 14, "Muted");
        Put(d.Body, pending);
        bool busy = false;
        d.Win.Closing += (_, e) => e.Cancel = busy;
        var open = d.Show();
        try
        {
            var stored = await Task.Run(() => vault.Read());
            if (open.IsCompleted)
                return;
            pending.Text = T("暂存区", "Staged") + "   ·   " + F.Size(stored.Sum(g => g.Bytes));
            void Pick(Row row, bool held)
            {
                var block = new StackPanel();
                var line = new DockPanel();
                var checks = H();
                void Commit(string title, Operation operation)
                {
                    var button = Button(title, async () =>
                    {
                        if (busy || !await Question(title + "   " + row.Count + T(" 项", " files") + "   " + F.Size(row.Bytes) + "\n" + row.Full, d.Win, operation == Operation.Erase))
                            return;
                        busy = true;
                        d.Body.IsEnabled = false;
                        Outcome result;
                        try
                        {
                            result = await Task.Run(() => vault.Apply(row.Entries, operation, null));
                        }
                        finally { busy = false; d.Body.IsEnabled = true; }
                        d.Win.Close();
                        Notice(T(result.Summary, "Done " + result.Done + "   Skipped " + result.Miss) + "\n" + string.Join("\n", result.Messages.Take(6)));
                        if (!working && data != null)
                        {
                            if (result.ChangedPaths.Count != 0)
                                Refresh(result.ChangedPaths.ToArray());
                            else
                                Display(true);
                        }
                    }, operation == Operation.Erase ? "danger" : "outline");
                    Margin(checks, button, M(6));
                }
                if (held)
                {
                    Commit(T("还原", "Restore"), Operation.Restore);
                    Commit(T("永久删除", "Erase"), Operation.Erase);
                }
                else
                    Commit(T("暂存", "Stage"), Operation.Stage);
                Right(line, checks);
                Put(line, Txt((L.En ? F.Leaf(row.Full) : row.Title) + "   ·   " + F.Size(row.Bytes), 14, "Ink", true));
                Put(block, line);
                Put(block, Txt(row.Full, 12, "Muted", false, true));
                var exp = new Expander { Header = T("核对文件", "Review files") + "   " + row.Count, HorizontalAlignment = HorizontalAlignment.Stretch };
                exp.Expanding += delegate
                {
                    exp.Content = new TextBox { Text = string.Join("\n", row.Entries.Select(x => x.Display)), IsReadOnly = true, MaxHeight = 165 };
                };
                Put(block, exp);
                Margin(d.Body, Box(block), M(0, 5, 0, 7));
            }
            foreach (var row in stored)
                Pick(row, true);
            if (vault.Warning != "")
                d.Text(vault.Warning, 13, "Warn");
            var prompt = Txt(T("正在查找可暂存的缓存…", "Looking for eligible caches…"), 14, "Muted", true);
            Margin(d.Body, prompt, M(0, 16, 0, 6));
            var groups = await Task.Run(() =>
            {
                var found = new List<Row>();
                foreach (string root in rules.Caches.Keys.Where(Directory.Exists))
                {
                    try
                    {
                        found.AddRange(new Scan(rules, CancellationToken.None).Run(root).Items.Where(x => x.CanPick));
                    }
                    catch (IOException) { }
                }
                return found;
            });
            if (open.IsCompleted)
                return;
            prompt.Text = T("可暂存", "Available to stage") + "   ·   " + F.Size(groups.Sum(g => g.Bytes));
            foreach (var row in groups)
                Pick(row, false);
            d.Cancel(T("关闭", "Close"));
        }
        catch (Exception e) { if (!open.IsCompleted) { d.Win.Close(); Notice(e.Message); } }
    }
}
