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
using Avalonia.Input.Platform;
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
using System.Runtime.InteropServices;
using BitmapSource = Avalonia.Media.Imaging.Bitmap;
namespace DiskLens;

internal sealed partial class Desk
{
    [StructLayout(LayoutKind.Sequential)]
    struct ThumbSize
    {
        public int x, y;
    }
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IThumbnail
    {
        void GetImage(ThumbSize size, uint options, out IntPtr result);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IThumbnail item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr v);
    static BitmapSource ShellImage(string p, int size)
    {
        IntPtr h = IntPtr.Zero;
        IThumbnail factory = null;
        try
        {
            if (!File.Exists(p) || !Win.Plain(F.Dir(p)) || (Win.GetFileAttributesW(@"\\?\" + p) & Win.Bypass) != 0)
                return null;
            var guid = typeof(IThumbnail).GUID;
            SHCreateItemFromParsingName(p, IntPtr.Zero, ref guid, out factory);
            factory.GetImage(new ThumbSize { x = size, y = size }, 0, out h);
            using var bmp = System.Drawing.Image.FromHbitmap(h);
            using var buffer = new MemoryStream();
            bmp.Save(buffer, System.Drawing.Imaging.ImageFormat.Png);
            buffer.Position = 0;
            return new BitmapSource(buffer);
        }
        catch { return null; }
        finally { if (h != IntPtr.Zero) DeleteObject(h); if (factory != null) Marshal.ReleaseComObject(factory); }
    }
    static System.Threading.SemaphoreSlim imageSlots = new System.Threading.SemaphoreSlim(3);
    readonly Dictionary<string, BitmapSource> thumbs = new Dictionary<string, BitmapSource>(Io.CI);
    Control Thumb(string p, int size)
    {
        var host = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top };
        var fallback = Glyph("\uE8A5", "Muted", size * .4);
        fallback.HorizontalAlignment = HorizontalAlignment.Center;
        Put(host, fallback);
        if (demo || testing || p == null)
            return host;
        bool started = false;
        Action load = async delegate
        {
            if (started || !host.IsVisible)
                return;
            var position = host.TranslatePoint(new Point(), W) ?? default;
            if (position.Y + size < 0 || position.Y > W.Bounds.Height)
                return;
            started = true;
            try
            {
                BitmapSource source;
                string key = p + "|" + size;
                if (!thumbs.TryGetValue(key, out source))
                {
                    await imageSlots.WaitAsync();
                    try
                    {
                        source = await Task.Run(() => ShellImage(p, Math.Min(320, size * 2)));
                    }
                    finally { imageSlots.Release(); }
                    if (thumbs.Count > 180)
                        thumbs.Clear();
                    thumbs[key] = source;
                }
                if (source != null)
                {
                    host.Children.Clear();
                    Put(host, new Image { Source = source, Stretch = Stretch.Uniform });
                }
            }
            catch { }
        };
        host.Loaded += delegate
        {
            load();
        };
        EventHandler<ScrollChangedEventArgs> scrolled = delegate
        {
            load();
        };
        var viewer = El<ScrollViewer>("Viewer");
        viewer.ScrollChanged += scrolled;
        host.Unloaded += delegate
        {
            viewer.ScrollChanged -= scrolled;
        };
        return host;
    }
    async void CopyPath(string p)
    {
        if (W.Clipboard != null)
            await W.Clipboard.SetTextAsync(p);
    }
    void Locate(string p)
    {
        if (demo || p == null)
            return;
        if (!Directory.Exists(p) && !File.Exists(p))
        {
            Status(T("路径已变化，请重新扫描。", "Path changed. Rescan first."), true);
            return;
        }
        if (!F.Eq(p, Io.Full(p)) || p.Contains("\""))
            return;
        Process.Start(new ProcessStartInfo(F.Join(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), (p.Length == 3 ? "" : "/select,") + "\"" + p + "\"") { UseShellExecute = false });
    }
    Choice Related(Node n)
    {
        if (n == null || data == null)
            return null;
        List<Choice> list;
        if (!data.Map.TryGetValue(n.Path, out list))
            return null;
        return list.OrderBy(i => i.tier).FirstOrDefault();
    }
    void AddPick(Choice c)
    {
        if (c == null || !c.Enabled)
            return;
        Toggle(c, true);
        Selection();
        SelectionSheet(c);
    }
    void Context(Control owner, string p, Choice c = null)
    {
        if (demo || string.IsNullOrEmpty(p))
            return;
        var menu = new ContextMenu();
        Action<string, Action> add = (s, a) => { var item = new MenuItem { Header = s }; item.Click += delegate { a(); }; menu.Items.Add(item); };
        add(T("在资源管理器中显示", "Show in Explorer"), () => Locate(p));
        add(T("复制路径", "Copy path"), () => CopyPath(p));
        if (c != null && c.Enabled)
            add(T("加入清理…  ", "Add to cleanup…  ") + c.label, () => AddPick(c));
        owner.ContextMenu = menu;
    }
    void Preview(Node n, Choice specific = null)
    {
        if (n == null && specific == null)
            return;
        var item = specific ?? Related(n);
        string p = n != null ? n.Path : item.path;
        var dlg = new Dialog(this, T("项目预览", "Preview"), 660);
        var header = new DockPanel();
        if (n != null && !n.IsDir)
            Margin(header, Thumb(p, 100), M(0, 0, 18));
        var stack = new StackPanel();
        Put(stack, Txt(n == null ? item.label : n.Parent == null ? F.Leaf(n.Name) : n.Name, 19, "Ink", true, true));
        Put(stack, Txt(F.Size(n != null ? n.Size : item.bytes), 27, "Ink", true));
        if (n != null)
            Put(stack, Txt(T("最近修改  ", "Modified  ") + Io.Date(n.Modified) + (n.Shared ? T("  ·  共享硬链接", "  ·  Hard links") : ""), 13, "Muted"));
        Put(header, stack);
        Put(dlg.Body, header);
        dlg.Text(p, 13, "Muted");
        if (item != null)
        {
            dlg.Text(item.Group.title + "  ·  " + item.label, 15, "Accent", true);
            dlg.Text(item.reason);
            if (item.restore != null)
                dlg.Text("↺  " + item.restore, 13, "Accent");
            foreach (var warning in item.warnings)
                dlg.Text(warning, 13, "Warn");
            if (item.action.paths.Count > 1)
                dlg.Lines(item.action.paths);
        }
        else
            dlg.Text(T("没有与此路径完全匹配的清理条目。请在资源管理器中核对。", "No cleanup item matches this exact path. Review it in Explorer."));
        if (!demo && n != null && !n.IsDir)
        {
            try
            {
                var accessed = File.GetLastAccessTime(p);
                if (accessed.Year > 1980)
                    dlg.Text(T("上次访问（可能由后台程序触发）  ", "Last access (may be a background process)  ") + accessed.ToString("yyyy-MM-dd HH:mm"), 13, "Muted");
                string ads = p + ":Zone.Identifier";
                if (File.Exists(p) && !n.Skipped && Win.Plain(F.Dir(p)))
                {
                    using (var file = Win.CreateFileW(@"\\?\" + ads, 0x80000000, 7, IntPtr.Zero, 3, 0x200000, IntPtr.Zero))
                    {
                        if (!file.IsInvalid)
                            using (var fs = new FileStream(file, FileAccess.Read))
                            {
                                byte[] buf = new byte[4096];
                                string extra = Io.Utf.GetString(buf, 0, fs.Read(buf, 0, buf.Length));
                                var m = System.Text.RegularExpressions.Regex.Match(extra, @"(?mi)^HostUrl=(https?://[^\s]+)");
                                Uri uri;
                                if (m.Success && Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out uri))
                                    dlg.Text(T("下载来源  ", "Source  ") + uri.Host, 13, "Muted");
                            }
                    }
                }
            }
            catch { }
        }
        dlg.Cancel(T("关闭", "Close"));
        if (!demo)
        {
            dlg.Add(T("复制路径", "Copy path"), () => CopyPath(p));
            dlg.Add(T("打开位置", "Reveal"), () => Locate(p));
        }
        if (item != null && item.Enabled)
            dlg.Add(T("加入清理…", "Add to cleanup…"), () => { dlg.Win.Close(); AddPick(item); }, "primary");
        dlg.Show();
    }
    Node Focus()
    {
        var n = data.Tree.Find(mapPath);
        return n != null && n.IsDir ? n : data.Tree.Root;
    }
    void Drill(Node n)
    {
        if (!n.IsDir || n.Skipped || n.Denied || n.Kids == null || n.Kids.Count == 0)
        {
            Preview(n);
            return;
        }
        mapPath = n.Path;
        query = "";
        if (find != null)
            find.Text = "";
        Content();
        El<ScrollViewer>("Viewer").ScrollToHome();
    }
    WrapPanel Crumbs(Node n)
    {
        var row = new WrapPanel();
        var list = new Stack<Node>();
        for (var p = n; p != null; p = p.Parent)
            list.Push(p);
        foreach (var f in list)
        {
            Node node = f;
            if (row.Children.Count > 0)
                Margin(row, Glyph("\uE76C", "Muted", 11), M(5, 0, 5));
            var btn = Button(node.Name, () => Drill(node), "link");
            Tip(btn, node.Path);
            Put(row, btn);
        }
        return row;
    }
    IEnumerable<Node> FileRows(bool all)
    {
        var n = Focus();
        IEnumerable<Node> nodes = all ? data.Tree.Root.All().Where(x => !x.IsDir && x.Size >= 100 * F.MB) : n.Children;
        if (!string.IsNullOrWhiteSpace(query))
            nodes = nodes.Where(x => Search(x.Name, x.Path));
        if (sort == "name")
            return reverse ? nodes.OrderByDescending(x => x.Name) : nodes.OrderBy(x => x.Name);
        Func<Node, long> field = x => sort == "date" ? x.Modified : x.Size;
        return reverse ? nodes.OrderByDescending(field) : nodes.OrderBy(field);
    }
    void Files(bool all)
    {
        Node focus = Focus();
        if (!all)
            Margin(Main, Crumbs(focus), M(0, 4, 0, 10));
        var files = FileRows(all).ToList();
        var sum = files.Sum(x => x.Size);
        Section(all ? T("已扫描的全部大文件", "All files ≥ 100 MiB") : F.Size(focus.Size), files.Count.ToString("N0") + T(" 项", " items"));
        if (all)
            Margin(Main, Txt(T("此视图也包含应用、游戏及依赖目录中的大文件，只对有对应条目的文件提供清理操作。", "Includes application files and dependencies. Only recognized entries have actions."), 13, "Muted", false, true), M(0, 0, 0, 12));
        if (files.Count == 0)
            Empty(T("无匹配项", "No match"));
        int limit;
        string key = page + "|" + focus.Path;
        if (!limits.TryGetValue(key, out limit))
            limit = 100;
        foreach (var n in files.Take(limit))
        {
            Node node = n;
            var line = new DockPanel();
            var icon = Glyph(n.IsDir ? "\uE8B7" : "\uE8A5", ColorOf(n.Kind), 18);
            Margin(line, icon, M(2, 0, 14));
            Right(line, Glyph(n.IsDir ? "\uE76C" : "\uE946", "Muted", 13));
            var size = Txt(n.Skipped ? T("已跳过", "Skipped") : n.Denied ? T("无权限", "Denied") : F.Size(n.Size), 14, "Ink", true);
            size.Width = 110;
            size.TextAlignment = TextAlignment.Right;
            size.Margin = M(10, 0, 18);
            Right(line, size);
            var bar = new Grid { Width = 103, Height = 7, Background = B("Subtle") };
            var fill = new Border { Background = B(ColorOf(n.Kind)), HorizontalAlignment = HorizontalAlignment.Left, Width = sum == 0 ? 0 : 103 * n.Size / (double)sum };
            Put(bar, fill);
            Right(line, bar);
            var left = new StackPanel { Margin = M(0, 0, 12) };
            Put(left, Txt(n.Name + (n.Shared ? T("  ·  共享", "  ·  shared") : ""), 14, "Ink", true));
            Put(left, Txt(all ? n.Path : Io.Date(n.Modified) + "  ·  " + L.Cat(n.Kind), 12, "Muted"));
            Put(line, left);
            var b = Button(line, () => Drill(node));
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Tip(b, n.Path);
            Context(b, n.Path, Related(n));
            Put(Main, b);
            Put(Main, new Border { Height = 1, Background = B("Stroke") });
        }
        if (files.Count > limit)
            Put(Main, Button(T("再显示 100 项", "Load another 100"), () => { limits[key] = limit + 100; Paint(true); }, "outline"));
    }
    void Map()
    {
        var n = Focus();
        var host = El<Grid>("MapHost");
        var panel = new DockPanel();
        Put(host, panel);
        var crumbs = Crumbs(n);
        crumbs.Margin = M(0, 0, 0, 8);
        Top(panel, crumbs);
        var legend = new WrapPanel();
        foreach (var x in Capacity().Where(i => i.Key != "free" && i.Key != "reserved"))
        {
            var row = H();
            Margin(row, new Ellipse { Fill = B(ColorOf(x.Key)), Width = 8, Height = 8 }, M(0, 0, 5));
            Put(row, Txt(Part(x.Key), 12, "Muted"));
            Margin(legend, row, M(0, 3, 14, 4));
        }
        legend.Margin = M(0, 0, 0, 9);
        Top(panel, legend);
        var footer = Txt(T("点击进入目录或查看文件，右击可定位与加入清理。", "Open a tile to explore. Right-click to reveal or add a cleanup item."), 12, "Muted");
        footer.Margin = M(0, 9);
        DockPanel.SetDock(footer, Dock.Bottom);
        Put(panel, footer);
        var canvas = new Canvas { ClipToBounds = true, Background = B("Subtle") };
        Put(panel, canvas);
        var nodes = n.Children.Where(x => x.Size > 0).OrderByDescending(x => x.Size).ToList();
        if (nodes.Count > 160)
        {
            var other = new Node { Name = T("其余 ", "Other ") + (nodes.Count - 159), Size = nodes.Skip(159).Sum(x => x.Size), Flags = 16, Category = "other" };
            nodes = nodes.Take(159).Concat(new[] { other }).ToList();
        }
        canvas.SizeChanged += delegate
        {
            canvas.Children.Clear();
            if (nodes.Count == 0)
            {
                Margin(canvas, Txt(T("目录为空或受保护", "Empty or protected folder"), 16, "Muted"), M(20, 20));
                return;
            }
            Tiles(canvas, nodes, 0, nodes.Count, new Rect(0, 0, canvas.Bounds.Width, canvas.Bounds.Height), footer);
        };
    }
    void Tiles(Canvas canvas, List<Node> nodes, int first, int count, Rect area, TextBlock footer)
    {
        if (count == 0 || area.Width < 3 || area.Height < 3)
            return;
        if (count == 1)
        {
            var n = nodes[first];
            var stack = new StackPanel { Margin = new Thickness(8) };
            if (area.Width > 58 && area.Height > 32)
            {
                string ink = n.Kind is "other" or "media" or "devCache" ? "#102033" : "White";
                Put(stack, Txt(n.Name, area.Width > 195 ? 16 : 12.5, ink, true));
                if (area.Height > 57)
                    Margin(stack, Txt(F.Size(n.Size), 13, ink), M(0, 2));
            }
            var tile = new Border
            {
                Width = area.Width - 2,
                Height = area.Height - 2,
                Child = stack,
                ClipToBounds = true,
                CornerRadius = new CornerRadius(5),
                Cursor = Hand,
                Background = B(ColorOf(n.Kind)),
                Opacity = first % 2 == 0 ? .97 : .85
            };
            Tip(tile, n.Name + "  ·  " + F.Size(n.Size));
            Canvas.SetLeft(tile, area.X + 1);
            Canvas.SetTop(tile, area.Y + 1);
            tile.PointerEntered += delegate
            {
                tile.Opacity = 1;
                footer.Text = n.Path + "   ·   " + F.Size(n.Size);
            };
            tile.PointerExited += delegate
            {
                tile.Opacity = first % 2 == 0 ? .97 : .85;
            };
            tile.Tapped += delegate
            {
                if (n.Parent == null)
                    Navigate("files");
                else
                    Drill(n);
            };
            if (n.Parent != null)
                Context(tile, n.Path, Related(n));
            Put(canvas, tile);
            return;
        }
        long sum = 0, total = 0;
        for (int i = first; i < first + count; i++)
            total += nodes[i].Size;
        int split = 0;
        while (split < count - 1 && (split == 0 || Math.Abs(total * .5 - (sum + nodes[first + split].Size)) < Math.Abs(total * .5 - sum)))
            sum += nodes[first + split++].Size;
        bool wide = area.Width > area.Height;
        double cut = (wide ? area.Width : area.Height) * sum / total;
        var a = wide ? new Rect(area.X, area.Y, cut, area.Height) : new Rect(area.X, area.Y, area.Width, cut);
        var b = wide ? new Rect(area.X + cut, area.Y, Math.Max(0, area.Width - cut), area.Height) : new Rect(area.X, area.Y + cut, area.Width, Math.Max(0, area.Height - cut));
        Tiles(canvas, nodes, first, split, a, footer);
        Tiles(canvas, nodes, first + split, count - split, b, footer);
    }
    string activeDay = "";
    void Timeline()
    {
        var days = demo ? Demo.Days(data) : History.Read(data.key);
        if (days.Count == 0)
        {
            Empty(T("扫描完成后会保存第一条记录。", "Complete a scan to create a snapshot."));
            return;
        }
        int i = days.FindIndex(d => d.date == activeDay);
        if (i < 0)
            i = days.Count - 1;
        var target = days[i];
        int index = i;
        Section(T("每日占用", "Daily usage"), days.Count + T(" 天记录   ·   每天保留最新一次", " days · latest snapshot per day"));
        var wrap = new StackPanel();
        var header = new WrapPanel();
        foreach (var kind in days.SelectMany(d => d.totals.Keys).Distinct())
        {
            var pair = H();
            Margin(pair, new Ellipse { Width = 9, Height = 9, Fill = B(ColorOf(kind)) }, M(0, 0, 6));
            Put(pair, Txt(Part(kind), 12, "Muted"));
            Margin(header, pair, M(0, 0, 14, 6));
        }
        Put(wrap, header);
        int stride = days.Count > 30 ? Math.Max(0, Math.Min(index - 15, days.Count - 30)) : 0;
        var range = days.Skip(stride).Take(30).ToList();
        double max = Math.Max(1, range.Max(d => (double)d.totals.Values.Sum()));
        var grid = new UniformGrid { Rows = 1, Height = 165 };
        foreach (var d in range)
        {
            var strip = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            foreach (var value in d.totals.OrderBy(x => x.Key))
                if (value.Value > 0)
                {
                    var part = new Border { Background = B(ColorOf(value.Key)), Height = 140 * value.Value / max };
                    Tip(part, d.date + "  " + Part(value.Key) + "  " + F.Size(value.Value));
                    Put(strip, part);
                }
            strip.MaxWidth = 60;
            var b = Button(strip, () => { activeDay = d.date; Paint(true); });
            b.Padding = Pad(2, 5);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.VerticalContentAlignment = VerticalAlignment.Bottom;
            if (d.date == target.date)
                b.Background = B("Soft");
            Put(grid, b);
        }
        Put(wrap, grid);
        var caption = new DockPanel();
        Right(caption, Txt(range.Last().date, 12, "Muted"));
        Put(caption, Txt(range.First().date, 12, "Muted"));
        Put(wrap, caption);
        Margin(wrap, Txt(T("可用空间  ", "Available  ") + F.Size(target.free), 13, "Accent", true), M(0, 11, 0, 5));
        var line = new Canvas { Height = 53, ClipToBounds = true };
        line.SizeChanged += delegate
        {
            line.Children.Clear();
            var poly = new Polyline { Points = new Points(), Stroke = B("Accent"), StrokeThickness = 2.2 };
            long min = range.Min(d => d.free), hi = range.Max(d => d.free);
            for (int j = 0; j < range.Count; j++)
            {
                var d = range[j];
                double x = (j + .5) * line.Bounds.Width / range.Count, y = hi == min ? 25 : 46 - 38 * (d.free - min) / (double)(hi - min);
                poly.Points.Add(new Point(x, y));
                var dot = new Ellipse { Fill = B(d.date == target.date ? "Ok" : "Accent"), Width = 8, Height = 8, Cursor = Hand };
                Tip(dot, d.date + "  " + F.Size(d.free));
                dot.Tapped += delegate
                {
                    activeDay = d.date;
                    Paint(true);
                };
                Canvas.SetLeft(dot, x - 4);
                Canvas.SetTop(dot, y - 4);
                Put(line, dot);
            }
            line.Children.Insert(0, poly);
        };
        Put(wrap, line);
        Put(Main, Box(wrap, "Card", 15, 14, true));
        var bar = new DockPanel();
        var prev = IconButton("\uE76B", T("前一天", "Previous"), () => { activeDay = days[index - 1].date; Paint(true); });
        prev.IsEnabled = i > 0;
        var next = IconButton("\uE76C", T("下一天", "Next"), () => { activeDay = days[index + 1].date; Paint(true); });
        next.IsEnabled = i + 1 < days.Count;
        Right(bar, next);
        Right(bar, prev);
        Put(bar, Txt(target.date + (i == 0 ? T("  ·  首次记录", "  ·  First snapshot") : T("  对比  ", "  vs  ") + days[i - 1].date), 16, "Ink", true));
        Margin(Main, bar, M(0, 18, 0, 10));
        foreach (var group in History.Changes(target, i == 0 ? null : days[i - 1]).GroupBy(d => d.row.kind))
        {
            var block = new StackPanel();
            string k = group.Key;
            var headerButton = Button(Label(k) + "    " + group.Count() + "   " + (expanded.Contains("-" + k) ? "▸" : "▾"), () =>
            {
                if (!expanded.Add("-" + k))
                    expanded.Remove("-" + k);
                Paint(true);
            }, "link");
            headerButton.HorizontalAlignment = HorizontalAlignment.Left;
            Put(block, headerButton);
            if (!expanded.Contains("-" + k))
            {
                foreach (var diff in group.Take(expanded.Contains(k) ? int.MaxValue : 5))
                {
                    var row = new DockPanel();
                    var change = Txt(diff.change, 13, diff.change == "—" ? "Muted" : diff.after > diff.before ? "Warn" : "Ok", true);
                    change.Width = 110;
                    change.TextAlignment = TextAlignment.Right;
                    Right(row, change);
                    Right(row, Txt(F.Size(diff.after), 13.5, "Ink", true));
                    var name = Txt(diff.row.title, 13, "Muted");
                    Tip(name, diff.row.path);
                    Put(row, name);
                    Margin(block, row, M(6, 5, 9, 3));
                }
                if (group.Count() > 5 && !expanded.Contains(k))
                    Put(block, Button(T("还有 ", "Show ") + (group.Count() - 5) + T(" 个…", " more…"), () => { expanded.Add(k); Paint(true); }, "link"));
            }
            Margin(Main, Box(block, "Card", 11, 11, true), M(0, 0, 0, 9));
        }
    }
}
