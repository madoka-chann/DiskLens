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
using TKCode.Arc.Icons.Lucide;
namespace DiskLens;

public partial class Shell : Window
{
    public Shell()
    {
        InitializeComponent();
    }
}
internal class Settings
{
    public string Language = "zh", Appearance = "system";
    public bool HideTaskbar = false, Tray = true, Activity = true, Browsers = true, Watch = true, Automatic = false, Download = false, Preselect = true;
    public int Days = 30;
    public long Checked;
    public static string FilePath
    {
        get
        {
            return F.Join(Io.Base, "preferences.json");
        }
    }
    public static Settings Read()
    {
        return Io.Load<Settings>(FilePath) ?? new Settings();
    }
    public void Save()
    {
        Io.Save(FilePath, this);
    }
    public bool Dark()
    {
        if (Appearance != "system")
            return Appearance == "dark";
        return Convert.ToInt32(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)) == 0;
    }
    public void Locale()
    {
        L.En = !(Language == "zh" || Language == "system" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh");
    }
}
internal sealed partial class Desk
{
    internal Window W;
    public bool Started;
    Settings prefs;
    bool demo, dark, closed, working, refreshing, cleaning, exit, testing;
    readonly Rules rules = new Rules();
    internal Catalog data;
    string page = "overview", path = "", query = "", status = "", sort = "size", mapPath = "", currentDevices = "";
    int seq;
    long lastRefresh;
    long lastCheckpoint;
    CancellationTokenSource cancel = new CancellationTokenSource();
    Engine engine;
    Live live;
    TrayIcon tray;
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(340) };
    readonly HashSet<string> selected = new HashSet<string>(), expanded = new HashSet<string>();
    readonly Dictionary<string, IBrush> brushes = new Dictionary<string, IBrush>();
    readonly Dictionary<string, HashSet<string>> perDrive = new Dictionary<string, HashSet<string>>(Io.CI);
    readonly Dictionary<string, Button> nav = new Dictionary<string, Button>();

    bool reverse = true, showPlan;
    int tick;
    internal T El<T>(string name) where T : Control
    {
        return W.FindControl<T>(name);
    }
    StackPanel Main
    {
        get
        {
            return El<StackPanel>("Page");
        }
    }
    DockPanel PlanBar
    {
        get
        {
            return El<DockPanel>("PlanBar");
        }
    }
    StackPanel Bar
    {
        get
        {
            return El<StackPanel>("Actions");
        }
    }
    TextBlock Text(string id)
    {
        return El<TextBlock>(id);
    }
    static string T(string zh, string en)
    {
        return L.T(zh, en);
    }
    IBrush B(string name)
    {
        IBrush b;
        if (brushes.TryGetValue(name, out b))
            return b;
        b = Brush.Parse(name);
        return brushes[name] = b;
    }
    void Theme()
    {
        dark = prefs.Dark();
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Application.Current.RequestedThemeVariant = W.RequestedThemeVariant = variant;
        Arc.ArcTheme.Apply(t => t.Appearance(dark ? Arc.ArcAppearance.Dark : Arc.ArcAppearance.Light).Accent(Color.Parse("#2864DD")));
        Action<string, string, string> add = (key, light, night) => Application.Current.Resources[key] = brushes[key] = B(dark ? night : light);
        add("Ink", "#182437", "#E6EBF5");
        add("Muted", "#647286", "#A5B4CA");
        add("Rail", "#F5F7FA", "#171D29");
        add("Canvas", "#FFFFFF", "#101621");
        add("Subtle", "#F4F6F9", "#1D2635");
        add("Card", "#FAFBFD", "#202A3B");
        add("Stroke", "#E3E9F0", "#303D51");
        add("Accent", "#255FDD", "#88B2FF");
        add("Soft", "#E8F0FF", "#253D62");
        add("Warn", "#A65E17", "#F3BC73");
        add("Ok", "#008568", "#55DDC1");
        add("Danger", "#BD4140", "#FFA598");
    }
    static Thickness M(double l = 0, double t = 0, double r = 0, double b = 0)
    {
        return new Thickness(l, t, r, b);
    }
    static Thickness Pad(double horizontal, double vertical)
    {
        return M(horizontal, vertical, horizontal, vertical);
    }
    TextBlock Txt(string s, double size = 14, string color = "Ink", bool bold = false, bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = s ?? "",
            Foreground = B(color),
            FontSize = size,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        if (wrap)
            t.LineHeight = size * 1.5;
        return t;
    }
    static readonly Cursor Hand = new Cursor(StandardCursorType.Hand);
    static void Tip(Control c, object label)
    {
        ToolTip.SetTip(c, label);
    }
    Control Glyph(string value, string color = "Muted", double size = 16)
    {
        var icon = value switch
        {
            "overview" => LucideIconKind.House,
            "project" => LucideIconKind.FolderGit2,
            "media" => LucideIconKind.Clapperboard,
            "model" => LucideIconKind.BrainCircuit,
            "devCache" => LucideIconKind.PackageOpen,
            "largeFile" => LucideIconKind.FileBox,
            "game" => LucideIconKind.Gamepad2,
            "browser" => LucideIconKind.Globe,
            "app" => LucideIconKind.LayoutGrid,
            "appData" => LucideIconKind.FolderCog,
            "system" => LucideIconKind.HardDrive,
            "map" => LucideIconKind.PanelsTopLeft,
            "timeline" => LucideIconKind.ChartSpline,
            "journal" => LucideIconKind.History,
            "settings" => LucideIconKind.Settings2,
            "files" => LucideIconKind.FolderOpen,
            "extra" => LucideIconKind.ListChecks,
            "all" => LucideIconKind.Files,
            "codex" => LucideIconKind.Terminal,
            "classic" => LucideIconKind.ArchiveRestore,
            "\uE76C" => LucideIconKind.ChevronRight,
            "\uE76B" => LucideIconKind.ChevronLeft,
            "\uE70D" => LucideIconKind.ChevronDown,
            "\uE8B7" => LucideIconKind.FolderOpen,
            "\uEDA2" => LucideIconKind.HardDrive,
            "\uE946" => LucideIconKind.Info,
            "\uE8CB" => LucideIconKind.ArrowUpDown,
            "\uE896" => LucideIconKind.Download,
            "\uE8DA" => LucideIconKind.FolderOpen,
            "\uE71A" => LucideIconKind.Square,
            "\uE72C" => LucideIconKind.RefreshCw,
            "\uE8A5" => LucideIconKind.File,
            _ => LucideIconKind.Folder
        };
        return new LucideIcon { Kind = icon, Width = size, Height = size, Foreground = B(color), VerticalAlignment = VerticalAlignment.Center };
    }
    static void Put(Panel parent, Control child)
    {
        parent.Children.Add(child);
    }
    static void Right(DockPanel p, Control element)
    {
        DockPanel.SetDock(element, Dock.Right);
        p.Children.Add(element);
    }
    static void Top(DockPanel p, Control element)
    {
        DockPanel.SetDock(element, Dock.Top);
        p.Children.Add(element);
    }
    static void Margin(Panel p, Control child, Thickness margin)
    {
        child.Margin = margin;
        p.Children.Add(child);
    }
    static StackPanel H()
    {
        return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    }
    Border Box(Control child, string color = "Card", int pad = 15, int radius = 13, bool outline = false)
    {
        return new Border
        {
            Child = child,
            Padding = new Thickness(pad),
            Background = B(color),
            CornerRadius = new CornerRadius(radius),
            BorderBrush = B("Stroke"),
            BorderThickness = new Thickness(outline ? 1 : 0)
        };
    }
    Button Button(object title, Action handler, string style = "", string hint = null)
    {

        bool simple = title is string && style != "";
        Button b;
        if (simple)
        {
            var variant = style switch
            {
                "danger" => Arc.ButtonVariant.Danger,
                "primary" => Arc.ButtonVariant.Primary,
                "outline" => Arc.ButtonVariant.Secondary,
                _ => Arc.ButtonVariant.Text
            };
            b = new Arc.Button { Variant = variant, Size = style == "link" ? Arc.ControlSize.Small : Arc.ControlSize.Medium, Content = title };
        }
        else
        {
            b = new Button { Content = title, Background = B(style == "outline" ? "Canvas" : "Transparent"), BorderBrush = B(style == "outline" ? "Stroke" : "Transparent"), CornerRadius = new CornerRadius(9), Padding = Pad(11, 7), FontSize = 13.5, Foreground = B("Ink"), Cursor = Hand, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Classes.Add("plain");
        }
        if (hint != null)
        {
            Tip(b, hint);
            AutomationProperties.SetName(b, hint);
        }
        b.Click += delegate
        {
            handler();
        };
        return b;
    }
    Button IconButton(string icon, string label, Action handler)
    {
        var b = Button(Glyph(icon, "Ink", 16), handler, "outline", label);
        b.Width = 36;
        b.Height = 35;
        b.Padding = Pad(3, 3);
        b.Margin = M(6);
        return b;
    }
    static string Icon(string k) => k;
    string Label(string k)
    {
        switch (k)
        {
            case "overview":
                return T("概览", "Overview");
            case "map":
                return T("全盘方块图", "Disk map");
            case "timeline":
                return T("时间线", "Timeline");
            case "journal":
                return T("操作日志", "Journal");
            case "files":
                return T("目录浏览", "Folders");
            case "settings":
                return T("设置", "Settings");
            case "classic":
                return T("缓存暂存与还原", "Staging & restore");
            case "extra":
                return T("待你决定", "For review");
            case "all":
                return T("全部大文件", "All large files");
            default:
                return L.Cat(k);
        }
    }
    public Desk(Settings prefs, bool demo, bool testing = false)
    {
        this.prefs = prefs;
        this.demo = demo;
        this.testing = testing;
        prefs.Locale();
        W = new Shell();
        Theme();
        if (testing)
        {
            W.ShowInTaskbar = false;
            W.ShowActivated = false;
            W.WindowStartupLocation = WindowStartupLocation.Manual;
            W.Position = new PixelPoint(-16000, -16000);
        }
        else if (W.Screens.Primary is { } screen)
        {
            W.Width = Math.Min(W.Width, screen.WorkingArea.Width / screen.Scaling - 12);
            W.Height = Math.Min(W.Height, screen.WorkingArea.Height / screen.Scaling - 16);
        }
        El<Button>("Details").Click += delegate
        {
            Details();
        };
        timer.Tick += delegate
        {
            Tick();
        };
        W.Closing += delegate (object o, WindowClosingEventArgs e)
        {
            if (cleaning)
            {
                e.Cancel = true;
                return;
            }
            if (tray != null && !exit && !testing)
            {
                e.Cancel = true;
                W.Hide();
                return;
            }
            closed = true;
            cancel.Cancel();
            timer.Stop();
            if (live != null)
                live.Dispose();
            DropTray();
            if (pendingUpdate != null)
                try
                {
                    Updater.Apply(pendingUpdate);
                }
                catch (Exception ex) { e.Cancel = true; closed = false; exit = false; pendingUpdate = null; timer.Start(); RestoreWindow(); Error(ex); }
        };
        W.PropertyChanged += (_, evt) =>
        {
            if (evt.Property != Window.WindowStateProperty)
                return;
            if (tray != null && prefs.HideTaskbar && W.WindowState == WindowState.Minimized)
                W.Hide();
            if (tray != null && tray.Menu != null)
                UpdateTray();
        };
        W.KeyDown += delegate (object s, KeyEventArgs e)
        {
            if (cleaning && e.Key == Key.Escape)
            {
                cancel.Cancel();
                e.Handled = true;
                return;
            }
            if (cleaning)
                return;
            if (e.Key == Key.F5 || e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control)
            {
                Scan(path, true);
                e.Handled = true;
            }
            if (e.Key == Key.Escape && working)
            {
                Stop();
                e.Handled = true;
            }
            if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control)
            {
                Preferences();
                e.Handled = true;
            }
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                if (find != null)
                {
                    find.Focus();
                }
                e.Handled = true;
            }
        };
    }
    public void Start(string location)
    {
        Started = true;
        Chrome();
        timer.Start();
        if (demo)
        {
            path = @"C:\";
            Load(Demo.Make(), false);
            return;
        }
        if (!testing && prefs.Tray)
            MakeTray();
        currentDevices = Devices();
        Scan(location, false);
        if (!testing && prefs.Automatic && Io.Now - prefs.Checked >= 86400)
            CheckUpdate(false);
    }
    void Chrome()
    {
        Text("Brand").Text = T("磁盘透视", "DiskLens");
        var version = typeof(Desk).Assembly.GetName().Version.ToString(3);
        Text("Version").Text = (demo ? T("演示模式", "Demo") : T("DiskLens", "Windows")) + "   /   " + version;
        W.Title = (L.En ? "DiskLens" : "磁盘透视 · DiskLens") + "  " + version + (demo ? T("  ·  演示", "  ·  Demo") : "");
        El<Button>("Details").Content = T("扫描详情", "Scan details");
        var foot = El<StackPanel>("Bottom");
        foot.Children.Clear();
        var row = new DockPanel();
        var settings = Button("", Preferences);
        settings.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var title = new DockPanel();
        Margin(title, Glyph(Icon("settings")), M(0, 0, 10));
        Put(title, Txt(Label("settings"), 13.5));
        settings.Content = title;
        var help = IconButton("\uE946", T("说明", "Help"), () => Help());
        Right(row, help);
        Put(row, settings);
        Put(foot, row);
    }
    static string Devices()
    {
        return string.Join("|", Io.Drives().Select(d => d.Name));
    }
    void Tick()
    {
        if (closed || demo)
            return;
        if (++tick % 12 == 0 && !cleaning)
        {
            string current = Devices();
            if (current != currentDevices)
            {
                var added = current.Split('|').Except(currentDevices.Split('|')).ToArray();
                currentDevices = current;
                if (!Directory.Exists(path))
                {
                    Scan(Io.Os, false);
                    return;
                }
                Sidebar();
                if (added.Length > 0 && added[0].Length == 3 && !working && !refreshing)
                {
                    string root = added[0];
                    Task.Run(() => { try { new Engine(rules, CancellationToken.None) { Activity = false, Browsers = false, Apps = false }.Build(root, true, true); } catch { } });
                }
            }
        }
        if (cleaning)
            return;
        if (data != null && tray != null && tick % 18 == 0)
        {
            long free = Io.Free(data.root);
            if (free >= 0 && free != data.volumeFree)
            {
                data.volumeFree = free;
                UpdateTray();
            }
        }
        if (working && engine != null && engine.Tree != null)
        {
            var t = engine.Tree;
            Status(string.Format(T("正在扫描  ·  {0:N0} 个文件  ·  {1}    {2}", "Scanning  ·  {0:N0} files  ·  {1}    {2}"), t.Files, F.Size(t.Bytes), t.Current), true);
            return;
        }
        int delay = W.IsActive ? 25 : W.IsVisible && W.WindowState != WindowState.Minimized ? 90 : 240;
        if (!working && !refreshing && live != null && live.Running && prefs.Watch && Io.Now - lastRefresh >= delay && tick % 4 == 0)
        {
            var changes = live.Take();
            if (changes.Length > 0)
                Refresh(changes);
        }
    }
    void Status(string s, bool pending = false)
    {
        status = s;
        Text("Status").Text = s;
        Tip(Text("Status"), s);
        El<Avalonia.Controls.Shapes.Ellipse>("StatusDot").Fill = B(pending ? "#E3A549" : "#2ABB8B");
    }
    void Ready()
    {
        if (data == null)
            return;
        var title = demo ? T("演示数据", "Demo") : live != null && live.Running ? T("实时", "Live") : T("未跟踪", "Not tracking");
        Status(title + "    ·    " + Io.Date(data.createdAt) + "    ·    " + data.files.ToString("N0") + T(" 个文件", " files") + "    ·    " + F.Size(data.scanned) + "    ·    " + T("已跳过 ", "Skipped ") + (data.denied + data.skipped).ToString("N0"));
    }
    void Stop()
    {
        seq++;
        cancel.Cancel();
        working = refreshing = false;
        Bar.Children.Clear();
        if (data != null)
        {
            path = data.root;
            Paint();
        }
        else
        {
            Sidebar();
            Toolbar();
            Main.Children.Clear();
            Put(Main, Txt(T("扫描已停止。请选择磁盘或文件夹。", "Scan stopped. Choose a folder or disk.")));
        }
        Status(T("已停止", "Stopped"), true);
    }
    Engine NewEngine(CancellationToken ct)
    {
        return new Engine(rules, ct) { Days = prefs.Days, Activity = prefs.Activity, Browsers = prefs.Browsers };
    }
    public async void Scan(string dest, bool force)
    {
        if (cleaning)
            return;
        if (demo)
        {
            path = dest;
            page = "overview";
            Load(Demo.Make(dest), false);
            return;
        }
        if (string.IsNullOrEmpty(dest))
            dest = Io.Os;
        int revision = ++seq;
        cancel.Cancel();
        cancel = new CancellationTokenSource();
        var ct = cancel.Token;
        if (live != null)
        {
            live.Dispose();
            live = null;
        }
        bool same = data != null && F.Eq(dest, data.root);
        if (!same)
        {
            if (data != null)
                perDrive[data.root] = new HashSet<string>(selected);
            selected.Clear();
            expanded.Clear();
            page = "overview";
            mapPath = "";
            query = "";
        }
        path = dest;
        working = true;
        refreshing = false;
        engine = NewEngine(ct);
        var worker = engine;
        Sidebar();
        Toolbar();
        Main.Children.Clear();
        PlanBar.Children.Clear();
        El<Border>("PlanPanel").IsVisible = false;
        El<Grid>("MapHost").IsVisible = false;
        El<ScrollViewer>("Viewer").IsVisible = true;
        var box = new StackPanel { MaxWidth = 520, Margin = M(0, 124, 0, 0) };
        var large = new Arc.ProgressRing { IsIndeterminate = true, Width = 44, Height = 44, Foreground = B("Accent") };
        large.HorizontalAlignment = HorizontalAlignment.Center;
        Put(box, large);
        var text = Txt(T("正在分析磁盘", "Indexing disk"), 23, "Ink", true);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        Margin(box, text, M(0, 16, 0, 14));

        var msg = Txt(T("只读扫描，可随时停止或切换磁盘", "Read-only scan. Stop or change disk at any time."), 13, "Muted");
        msg.HorizontalAlignment = HorizontalAlignment.Center;
        Margin(box, msg, M(0, 12));
        Put(Main, box);
        Status(T("正在载入索引…", "Loading index…"), true);
        try
        {
            var r = await Task.Run(() => worker.Build(dest, force, true, old => Dispatcher.UIThread.Post(new Action(() =>
            {
                if (revision != seq || !working)
                    return;
                text.Text = T("正在补齐最新改动", "Catching up");
                msg.Text = T("上次扫描 ", "Previous scan ") + Io.Date(old.createdAt) + "  ·  " + F.Size(old.scanned);
            }))));
            if (closed || seq != revision)
                return;
            working = false;
            engine = null;
            lastCheckpoint = Io.Now;
            Load(r, same);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (closed || revision != seq)
                return;
            working = false;
            Stop();
            Error(e);
        }
    }
    async void Refresh(string[] changes)
    {
        if (data == null || cleaning || working || refreshing || demo)
            return;
        int id = seq;
        refreshing = true;
        var root = data.root;
        var snapshot = data.Tree;
        bool checkpoint = Io.Now - lastCheckpoint >= 300;
        var e = NewEngine(cancel.Token);
        Status(T("正在更新变化的目录…", "Refreshing changed folders…"), true);
        try
        {
            var fresh = await Task.Run(() =>
            {
                var cursor = Changes.Cursor(root);
                if (changes.Any(p => F.Eq(p, root)))
                    return e.Build(root, true, true);
                var sw = Stopwatch.StartNew();
                var tree = snapshot.ForPatch(e.Token);
                tree.Patch(changes, 6, e.Token);
                var c = e.Catalog(tree);
                c.seconds = sw.Elapsed.TotalSeconds;
                c.createdAt = tree.Stamp;
                e.Persist(c, cursor, checkpoint);
                return c;
            });
            snapshot = null;
            if (id != seq || closed || cleaning)
                return;
            if (checkpoint)
                lastCheckpoint = Io.Now;
            refreshing = false;
            Load(fresh, true);
        }
        catch (Exception ex) { if (id == seq) { refreshing = false; lastRefresh = Io.Now; Status(T("实时更新暂停，请按 F5。", "Live refresh paused. Press F5. ") + ex.Message, true); } }
    }
    internal void Load(Catalog report, bool same)
    {
        data = report;
        path = report.root;
        lastRefresh = Io.Now;
        if (!same)
        {
            selected.Clear();
            HashSet<string> previousIds;
            if (perDrive.TryGetValue(path, out previousIds))
                selected.UnionWith(previousIds);
            else if (prefs.Preselect)
                selected.UnionWith(data.Items.Where(i => i.preselected).Select(i => i.id));
        }
        selected.IntersectWith(data.Items.Where(i => i.Enabled).Select(i => i.id));
        if (!demo && prefs.Watch && (live == null || !same))
        {
            if (live != null)
                live.Dispose();
            live = new Live(report.Tree);
        }
        Ready();
        Paint(same);
        UpdateTray();
        if (!demo && report.files >= 100000)
            _ = ReleaseOldIndex(seq);
    }
    async Task ReleaseOldIndex(int revision)
    {
        // Let navigation, thumbnail tasks and the scan state machine release references.
        await Task.Delay(2400);
        if (closed || revision != seq || working || refreshing || cleaning)
            return;
        if (GC.GetGCMemoryInfo().TotalCommittedBytes < 256L * 1024 * 1024)
            return;
        await Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true));
    }
    public void Error(Exception ex)
    {
        Status(ex.GetBaseException().Message, true);
        if (testing)
            throw new InvalidOperationException("UI", ex);
        Notice(ex.GetBaseException().Message);
    }
    internal void Navigate(string to)
    {
        if (cleaning || working)
            return;
        if (page != to)
            query = "";
        page = to;
        showPlan = false;
        expanded.Clear();
        Paint();
    }
    internal void Paint(bool retain = false)
    {
        if (data == null)
            return;
        UpdateTray();
        var viewer = El<ScrollViewer>("Viewer");
        double offset = retain ? viewer.Offset.Y : 0;

        Sidebar();
        Toolbar();
        Content();
        Selection();
        viewer.Offset = new Vector(0, offset);

    }
    void Content()
    {
        Main.Children.Clear();
        El<Grid>("MapHost").Children.Clear();
        bool map = page == "map";
        El<Grid>("MapHost").IsVisible = map;
        El<ScrollViewer>("Viewer").IsVisible = !map;
        switch (page)
        {
            case "overview":
                Overview();
                break;
            case "map":
                Map();
                break;
            case "files":
                Files(false);
                break;
            case "all":
                Files(true);
                break;
            case "timeline":
                Timeline();
                break;
            case "journal":
                Journal();
                break;
            default:
                Category();
                break;
        }
    }
    void Sidebar()
    {
        nav.Clear();
        var rail = El<StackPanel>("Sidebar");
        rail.Children.Clear();
        Action<string> heading = s => Margin(rail, Txt(s, 11.5, "Muted", true), M(11, 10, 0, 4));
        Action<string> link = key =>
        {
            string k = key;
            bool on = page == k && !working;
            string color = on ? "White" : Catalog.Order.Contains(k) ? L.Color(k) : "Accent";
            var line = new DockPanel();
            Margin(line, Glyph(Icon(k), color, 15), M(0, 0, 10));
            if (data != null && !working && Catalog.Order.Contains(k))
            {
                var groups = data.things.Where(x => x.kind == k).ToList();
                long bytes = groups.Sum(g => k == "app" || k == "appData" || k == "codex" || k == "game" || k == "system" ? g.bytes : g.Reclaim);
                var badge = Txt(k == "browser" ? groups.Count.ToString() : bytes > 0 ? F.Size(bytes) : "", 11.5, on ? "White" : "Muted");
                Right(line, badge);
            }
            Put(line, Txt(Label(k), 13.5, on ? "White" : "Ink", on));
            var b = Button(line, () => Navigate(k));
            b.Height = 32;
            AutomationProperties.SetName(b, Label(k));
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = Pad(10, 0);
            if (on)
                b.Background = B("#2D63DA");
            b.IsEnabled = !working && !cleaning;
            nav[k] = b;
            Put(rail, b);
        };
        link("overview");
        heading(T("可以清理", "CLEAN UP"));
        foreach (string k in new[] { "project", "media", "devCache", "model", "largeFile", "app", "appData" })
            link(k);
        heading(T("隐私", "PRIVACY"));
        link("browser");
        heading(T("透视", "EXPLORE"));
        foreach (string k in new[] { "map", "timeline", "files", "all", "system", "journal" })
            link(k);
        heading(T("本机资源", "LOCAL RESOURCES"));
        link("game");
        link("codex");
        heading(T("磁盘", "DISKS"));
        foreach (string d in demo ? new[] { @"C:\", @"D:\" } : Io.Drives().Select(x => x.Name))
        {
            string drive = d;
            bool on = F.Inside(path, drive);
            var row = new DockPanel();
            Margin(row, Glyph("\uEDA2", on ? "Accent" : "Muted", 15), M(0, 0, 9));
            long space = demo ? (drive[0] == 'C' ? 108L << 30 : 850L << 30) : Io.Free(drive);
            Right(row, Txt(F.Size(space), 12, on ? "Accent" : "Muted"));
            Put(row, Txt(drive.Substring(0, 2) + T("  可用", "  free"), 13, on ? "Accent" : "Ink", on));
            var b = Button(row, () => Scan(drive, false));
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Height = 31;
            b.Padding = Pad(10, 0);
            b.IsEnabled = !cleaning;
            if (on)
                b.Background = B("Soft");
            Put(rail, b);
        }
    }
    Arc.SearchField find;
    void Toolbar()
    {
        Bar.Children.Clear();
        find = null;
        string title = working ? T("扫描", "Scanning") : Label(page);
        Text("Heading").Text = title;
        Text("PathText").Text = path;
        Tip(Text("PathText"), path);
        if (!working && data != null && page != "overview" && page != "map" && page != "timeline")
        {
            find = new Arc.SearchField { Text = query, Placeholder = T("搜索名称或路径", "Search…"), Width = 210, Margin = M(0, 0, 6) };
            Put(Bar, find);
            var current = find;
            find.TextChanged += delegate
            {
                if (find != current || working || cleaning)
                    return;
                query = find.Text ?? "";
                Content();
                El<ScrollViewer>("Viewer").ScrollToHome();
            };
        }
        if (!working && data != null)
        {
            if (page != "map" && page != "timeline" && page != "overview" && page != "journal")
            {
                var sortBtn = IconButton("\uE8CB", T("排序", "Sort"), () => { });
                var menu = new ContextMenu();
                foreach (string key in new[] { "size", "date", "name" })
                {
                    string field = key;
                    var item = new MenuItem { Header = (sort == key ? (reverse ? "↓  " : "↑  ") : "") + (field == "size" ? T("大小", "Size") : field == "name" ? T("名称", "Name") : T("日期", "Date")) };
                    item.Click += delegate
                    {
                        reverse = sort == field ? !reverse : field != "name";
                        sort = field;
                        Toolbar();
                        Content();
                    };
                    menu.Items.Add(item);
                }
                sortBtn.Click += delegate
                {
                    menu.Open(sortBtn);
                };
                Put(Bar, sortBtn);
            }
            if (!demo)
                Put(Bar, IconButton("\uE896", T("导出 CSV", "Export CSV"), Export));
        }
        if (!demo)
        {
            var folder = IconButton("\uE8DA", T("选择文件夹", "Select folder"), ChooseFolder);
            Put(Bar, folder);
            var disk = Button(path.Length >= 2 ? path.Substring(0, 2) + "  ▾" : "…", () => { }, "outline");
            disk.Margin = M(6);
            disk.Height = 35;
            disk.Click += delegate
            {
                var menu = new ContextMenu();
                foreach (var d in Io.Drives())
                {
                    string drive = d.Name;
                    var m = new MenuItem { Header = drive + "   " + F.Size(d.AvailableFreeSpace) + " / " + F.Size(d.TotalSize) };
                    m.Click += delegate
                    {
                        Scan(drive, false);
                    };
                    menu.Items.Add(m);
                }
                menu.Open(disk);
            };
            Put(Bar, disk);
        }
        Put(Bar, IconButton(working ? "\uE71A" : "\uE72C", working ? T("停止", "Stop") : T("重新扫描", "Rescan"), () => { if (working) Stop(); else Scan(path, true); }));
    }
    async void ChooseFolder()
    {
        var picked = await W.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("选择本地文件夹", "Choose a local folder") });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is string dest)
            Scan(dest, false);
    }
}
