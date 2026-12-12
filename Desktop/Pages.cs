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
    readonly Dictionary<string, int> limits = new Dictionary<string, int>();
    List<Choice> Picks()
    {
        return data.Items.Where(i => i.Enabled && selected.Contains(i.id)).ToList();
    }
    void Toggle(Choice c, bool on)
    {
        if (!c.Enabled)
            return;
        if (on)
        {
            foreach (var other in Picks())
            {
                var frames = c.Group.kind == "media" ? c : other;
                var video = frames == c ? other : c;
                if (frames.Group.kind == "media" && frames.action.op == "delete" && video.Group.kind == "largeFile" &&
                    video.action.paths.Any(p => F.Inside(frames.action.target, p)))
                    selected.Remove(other.id);
            }
            foreach (var i in data.Items.Where(x => c.covers.Contains(x.id) || x.covers.Contains(c.id)))
                selected.Remove(i.id);
            selected.Add(c.id);
        }
        else
            selected.Remove(c.id);
    }
    void Selection()
    {
        PlanBar.Children.Clear();
        if (data == null)
            return;
        var plan = new Plan(Picks(), data.Tree);
        bool has = plan.Items.Count > 0 && !working && !cleaning;
        El<Border>("PlanPanel").IsVisible = has;
        if (!has)
            return;
        Right(PlanBar, Button(T("清理…", "Clean up…"), ConfirmPlan, page == "overview" ? "outline" : "primary"));
        var clear = Button(T("全部取消", "Clear all"), () => { selected.Clear(); Paint(true); });
        clear.Margin = M(0, 0, 8);
        Right(PlanBar, clear);
        var selectedBtn = Button(T("已选 " + plan.Items.Count + " 项  ▴", "Selected " + plan.Items.Count + "  ▴"), () => SelectionSheet(), "link");
        selectedBtn.Margin = M(0, 0, 15);
        Put(PlanBar, selectedBtn);
        string txt = T("预计直接释放  ", "Estimated release  ") + F.Size(plan.Estimate);
        if (plan.Recycled > 0)
            txt += T("     回收站  ", "     Recycle  ") + F.Size(plan.Recycled);
        Put(PlanBar, Txt(txt, 14, "Ink", true));
    }
    void Section(string name, string sub = null)
    {
        var panel = new DockPanel();
        if (sub != null)
            Right(panel, Txt(sub, 12.5, "Muted"));
        Put(panel, Txt(name, 17, "Ink", true));
        Margin(Main, panel, M(0, 16, 0, 11));
    }
    List<KeyValuePair<string, long>> Capacity()
    {
        var groups = data.categories.ToList();
        if (path.Length == 3)
        {
            long reserved = Math.Max(0, data.volumeTotal - data.volumeFree - data.scanned);
            if (reserved > 0)
                groups.Add(new KeyValuePair<string, long>("reserved", reserved));
            groups.Add(new KeyValuePair<string, long>("free", data.volumeFree));
        }
        return groups.Where(x => x.Value > 0).OrderBy(x => x.Key == "free" ? 2 : x.Key == "reserved" ? 1 : 0).ThenByDescending(x => x.Value).ToList();
    }
    string Part(string key)
    {
        return key == "free" ? T("可用", "Available") : key == "reserved" ? T("未扫描", "Unscanned") : L.Cat(key);
    }
    string ColorOf(string key)
    {
        return key == "free" ? dark ? "#394558" : "#E5EBF4" : key == "reserved" ? "#8993A6" : L.Color(key);
    }
    Grid Stripe(int height)
    {
        var grid = new Grid { Height = height };
        int col = 0;
        double sum = Capacity().Sum(p => (double)p.Value);
        foreach (var slice in Capacity())
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(slice.Value / sum, GridUnitType.Star) });
            string key = slice.Key;
            var block = new Border { Background = B(ColorOf(key)), Margin = M(0, 0, 1) };
            Tip(block, Part(key) + "  " + F.Size(slice.Value) + "  " + (slice.Value / sum).ToString("P1"));
            Grid.SetColumn(block, col++);
            Put(grid, block);
            block.Cursor = Hand;
            block.Tapped += delegate
            {
                Navigate(key == "reserved" || key == "free" ? "system" : key == "other" ? "files" : key);
            };
        }
        grid.SizeChanged += delegate
        {
            grid.Clip = new RectangleGeometry { Rect = new Rect(0, 0, grid.Bounds.Width, height), RadiusX = 6, RadiusY = 6 };
        };
        return grid;
    }
    void Overview()
    {
        var hero = new DockPanel();
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var str in new[] { T("磁盘容量   ", "Capacity   ") + F.Size(data.volumeTotal), T("已经使用   ", "Used   ") + F.Size(Math.Max(0, data.volumeTotal - data.volumeFree)), T("本次扫描   ", "Scanned   ") + F.Size(data.scanned) })
        {
            var label = Txt(str, 13, "Muted");
            label.HorizontalAlignment = HorizontalAlignment.Right;
            Margin(info, label, M(0, 2));
        }
        Right(hero, info);
        var left = new StackPanel();
        Put(left, Txt(T("可用空间", "Available space"), 14, "Muted", true));
        var free = H();
        string[] parts = F.Size(data.volumeFree).Split(' ');
        Put(free, Txt(parts[0], 49, "Ink", true));
        Margin(free, Txt(parts[1], 23, "Muted", true), M(8, 17, 0, 0));
        Put(left, free);
        Put(hero, left);
        Margin(Main, hero, M(0, 6, 0, 10));
        Put(Main, Stripe(17));
        var legend = new WrapPanel();
        foreach (var slice in Capacity())
        {
            string key = slice.Key;
            var line = H();
            Margin(line, new Ellipse { Fill = B(ColorOf(key)), Width = 9, Height = 9 }, M(0, 0, 6));
            Put(line, Txt(Part(key), 12.5, "Muted"));
            Margin(line, Txt(F.Size(slice.Value), 12.5, "Ink", true), M(5));
            Margin(legend, line, M(0, 6, 19, 1));
        }
        Margin(Main, legend, M(0, 5, 0, 17));
        var plan = new Plan(Picks(), data.Tree);
        var quick = new DockPanel();
        var quickAction = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var go = Button(plan.Items.Count > 0 ? T("核对并清理…", "Review & clean…") : T("选中推荐项", "Select suggested"), () =>
        {
            if (plan.Items.Count > 0)
                ConfirmPlan();
            else
            {
                foreach (var i in data.Items.Where(c => c.preselected))
                    Toggle(i, true);
                Paint(true);
            }
        }, "primary");
        go.IsEnabled = plan.Items.Count > 0 || data.Items.Any(x => x.preselected);
        Put(quickAction, go);
        if (plan.Items.Count > 0)
            Margin(quickAction, Button((showPlan ? T("收起清单", "Collapse") : T("查看所选", "Review")) + "  ·  " + plan.Items.Count, () => { showPlan = !showPlan; Paint(true); }, "link"), M(0, 6));
        Right(quick, quickAction);
        var desc = new StackPanel();
        Put(desc, Txt(T("按当前选择，预计直接释放", "Estimated release from selection"), 14, "Muted", true));
        Put(desc, Txt(F.Size(plan.Estimate), 32, "Ink", true));
        var extra = data.Items.Where(x => x.Enabled && !selected.Contains(x.id) && x.Group.kind != "app" && x.tier != 4).ToList();
        long opt = Plan.Distinct(extra).Sum(x => x.estimate);
        string explain = T("回收站内的文件仍占空间。勾选后还需确认。", "Recycled files still occupy space. Confirm before cleaning.");
        Put(desc, Txt(explain, 12.8, "Muted", false, true));
        if (opt >= 1000000000)
        {
            var more = Button(T("另有 " + F.Size(opt) + " 等你决定  →", F.Size(opt) + " more to review  →"), () => Navigate("extra"), "link");
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Padding = Pad(0, 3);
            Put(desc, more);
        }
        Put(quick, desc);
        Margin(Main, Box(quick, "Soft", 19, 16), M(0, 0, 0, 4));
        if (showPlan)
            foreach (var group in plan.Items.GroupBy(c => c.Group))
                GroupRow(group.Key, group.ToList(), true);
        Section(T("分类", "Categories"), T("点击卡片查看条目与恢复方法", "Select a card for details and restore steps"));
        var cards = new UniformGrid { Columns = 3, Margin = M(-5, -4, -5, -4) };
        foreach (string cat in new[] { "project", "media", "devCache", "model", "largeFile", "app", "appData", "browser", "game", "codex", "system", "map" })
        {
            string k = cat;
            var groups = data.things.Where(x => x.kind == k).ToList();
            var stack = new StackPanel();
            var line = new DockPanel();
            Margin(line, Glyph(Icon(k), L.Color(k), 16), M(0, 0, 8));
            Right(line, Glyph("\uE76C", "Muted", 11));
            Put(line, Txt(Label(k), 14, "Ink", true));
            Put(stack, line);
            long bytes = groups.Sum(g => new[] { "app", "appData", "game", "codex", "system" }.Contains(k) ? g.bytes : g.Reclaim);
            long records = groups.SelectMany(g => g.items).Sum(i => i.records ?? 0);
            string count = k == "browser" ? records.ToString("N0") + T(" 条", " records") : k == "map" ? F.Size(data.scanned) : F.Size(bytes);
            Margin(stack, Txt(count, 23, "Ink", true), M(0, 5, 0, 2));
            string subtitle = groups.Count + T(" 组", " groups");
            int picked = groups.SelectMany(x => x.items).Count(i => selected.Contains(i.id));
            if (picked > 0)
                subtitle += T("  ·  已选 " + picked + " 项", "  ·  " + picked + " selected");
            else if (k == "app" || k == "appData" || k == "game" || k == "codex" || k == "system")
                subtitle += T("  ·  总占用", "  ·  occupied");
            else if (k == "browser")
                subtitle += T("  ·  手动选择", "  ·  manual only");
            else
                subtitle += T("  ·  可处理", "  ·  reviewable");
            if (k == "map")
                subtitle = T("按面积查看占用", "Explore by area");
            Put(stack, Txt(subtitle, 12.2, "Muted"));
            var b = Button(stack, () => Navigate(k));
            b.Background = B("Subtle");
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = Pad(15, 12);
            b.Margin = new Thickness(5);
            Put(cards, b);
        }
        Put(Main, cards);
        Section(T("空间说明", "Space accounting"));
        foreach (var g in data.things.Where(g => g.kind == "system"))
        {
            var row = new DockPanel();
            Right(row, Txt(F.Size(g.bytes), 14, "Ink", true));
            Put(row, Txt(g.title, 14, "Ink", true));
            Margin(Main, row, M(0, 0, 0, 3));
            Margin(Main, Txt(g.items[0].reason, 13, "Muted", false, true), M(0, 0, 0, 10));
        }
    }
    bool Search(params string[] values)
    {
        return string.IsNullOrWhiteSpace(query) || values.Any(v => v != null && v.IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
    }
    IEnumerable<Group> VisibleGroups()
    {
        var visible = data.things.Where(g => page == "extra" ? g.kind != "app" && g.items.Any(i => i.Enabled && i.tier != 4 && !selected.Contains(i.id)) : g.kind == page)
             .Where(g => Search(g.title, g.path, g.detail) || g.items.Any(i => Search(i.label, i.path, i.reason)));
        if (sort == "name")
            return reverse ? visible.OrderByDescending(g => g.title) : visible.OrderBy(g => g.title);
        Func<Group, long> field = g => sort == "date" ? g.lastActive : g.bytes;
        return reverse ? visible.OrderByDescending(field) : visible.OrderBy(field);
    }
    void Empty(string msg)
    {
        var stack = new StackPanel { Margin = M(20, 68, 20, 32) };
        var glyph = Glyph("\uE8B7", "Muted", 32);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        Put(stack, glyph);
        var text = Txt(msg, 14, "Muted", false, true);
        text.TextAlignment = TextAlignment.Center;
        Margin(stack, text, M(0, 14));
        Put(Main, stack);
    }
    void Category()
    {
        var groups = VisibleGroups().ToList();
        bool guide = page == "app" || page == "appData" || page == "system" || page == "codex" || page == "game";
        long amount = groups.Sum(g => guide ? g.bytes : g.Reclaim);
        var head = new DockPanel();
        var controls = H();
        if (page == "app")
            Put(controls, Button(T("Windows 应用设置", "Installed apps"), InstalledApps, "outline"));
        if (page == "project" || page == "media" || page == "devCache")
        {
            var sug = Button(T("勾选推荐", "Suggested"), () => { foreach (var i in groups.SelectMany(g => g.items).Where(x => x.preselected)) Toggle(i, true); Paint(true); }, "outline");
            Put(controls, sug);
        }
        bool all = groups.Count > 0 && groups.All(g => expanded.Contains(g.id));
        Margin(controls, Button(all ? T("全部收起", "Collapse all") : T("全部展开", "Expand all"), () =>
        {
            foreach (var g in groups)
            {
                expanded.Remove(g.id);
                expanded.Remove("-" + g.id);
                expanded.Add(all ? "-" + g.id : g.id);
            }
            Paint(true);
        }, "outline"), M(8));
        Right(head, controls);
        var left = new StackPanel();
        Put(left, Txt((guide ? T("总占用", "Occupied") : T("可处理空间", "Reviewable space")) + "   ·   " + groups.Count + T(" 组", " groups"), 14, "Muted", true));
        Put(left, Txt(F.Size(amount), 32, "Ink", true));
        Put(head, left);
        Margin(Main, head, M(0, 8, 0, 9));
        string sub = page == "browser" ? T("需要退出浏览器。记录按条数显示，永久清除不会进入回收站。不会清除密码、书签、地址或银行卡。", "Quit the browser first. Erasure is permanent. Passwords, bookmarks, addresses and cards are kept.") :
          page == "app" ? T("优先使用注册的 Windows 卸载程序。只清缓存时保留应用和设置。", "Uses registered Windows uninstallers. Cache cleaning leaves the app and settings.") :
          page == "project" ? T("按清单和版本库识别项目。" + prefs.Days + " 天没有活动为沉睡，最近 7 天改过的产物不会预选。", "Projects sleep after " + prefs.Days + " days. Recent artifacts are not preselected.") :
          page == "media" ? T("至少 300 张编号图片和 50 MB。检查编号缺口、尺寸、相机信息及成片帧数。", "Sequences require 300 frames and 50 MB. Numbering, dimensions, camera metadata and video frame counts are checked.") :
          page == "largeFile" ? T("安装包从 20 MB 起，其他文件从 100 MB 起。每组列出最大的 50 项。个人文件进入回收站。", "Installers ≥20 MB, other files ≥100 MB. Up to 50 per type. Personal files go to Recycle Bin.") :
          page == "devCache" ? T("优先运行工具自带的清理命令。带 + 的估计值不计仍在共享的部分。", "Use the owning tool first. A + marks a conservative estimate.") :
          page == "model" ? T("模型默认不勾选。下载量可能很大，私有权重请先备份。", "Models are opt-in. Back up private weights and consider download costs.") :
          T("点击分组查看明细和处理建议。右键可以在资源管理器中定位。", "Open groups for details and advice. Right-click to reveal in Explorer.");
        Margin(Main, Txt(sub, 13, "Muted", false, true), M(0, 0, 0, 16));
        if (groups.Count == 0)
        {
            Empty(query != "" ? T("没有匹配项", "No match") : page == "browser" && !prefs.Browsers ? T("浏览器统计已关闭，可在设置中启用。", "Browser counts disabled in Settings.") : T("此扫描范围内未发现对应项目。", "No items in this scope."));
            return;
        }
        int cap;
        string key = "groups|" + path + "|" + page;
        if (!limits.TryGetValue(key, out cap))
            cap = 40;
        foreach (var g in groups.Take(cap))
        {
            var list = g.items.Where(i => page != "extra" || i.Enabled && i.tier != 4 && !selected.Contains(i.id)).ToList();
            GroupRow(g, list, !string.IsNullOrWhiteSpace(query) || groups.Count == 1 && list.Count <= 8);
        }
        if (groups.Count > cap)
            Put(Main, Button(T("再显示 40 组", "Load another 40 groups") + "  ·  " + cap + " / " + groups.Count, () => { limits[key] = cap + 40; Paint(true); }, "outline"));
    }
    void GroupRow(Group g, List<Choice> choices, bool autoOpen)
    {
        var shell = new StackPanel();
        var head = new DockPanel { LastChildFill = true };
        var actionable = choices.Where(i => i.Enabled).ToList();
        var covers = new HashSet<string>(actionable.Where(i => selected.Contains(i.id)).SelectMany(i => i.covers));
        int count = actionable.Count(i => selected.Contains(i.id) || covers.Contains(i.id));
        if (actionable.Count > 0)
        {
            var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, IsChecked = count == 0 ? (bool?)false : count == actionable.Count ? true : (bool?)null };
            Tip(check, T("选择整组", "Toggle group"));
            check.Click += delegate
            {
                bool pick = count == 0;
                foreach (var c in actionable.OrderBy(i => i.covers.Count))
                    Toggle(c, pick);
                Paint(true);
            };
            Margin(head, check, M(1, 0, 4));
        }
        else
            Margin(head, Glyph(Icon(g.kind), L.Color(g.kind), 18), M(2, 0, 12));
        bool open = expanded.Contains(g.id) || autoOpen && !expanded.Contains("-" + g.id);
        if (!demo && !string.IsNullOrWhiteSpace(g.icon))
            Margin(head, Thumb(g.icon, 32), M(8, 10, 4, 0));
        var row = new DockPanel();
        var arrow = Glyph(open ? "\uE70D" : "\uE76C", "Muted", 12);
        arrow.Margin = M(16, 0, 3);
        Right(row, arrow);
        var sizes = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        long estimate = Plan.Distinct(choices).Sum(i => i.estimate);
        long records = choices.Sum(i => i.records ?? 0);
        var amount = Txt(records > 0 ? records.ToString("N0") + T(" 条", " records") : F.Size(g.kind == "app" || actionable.Count == 0 ? g.bytes : estimate), 16, "Ink", true);
        amount.HorizontalAlignment = HorizontalAlignment.Right;
        Put(sizes, amount);
        if (estimate != g.bytes && actionable.Count > 0 && g.kind != "app")
            Put(sizes, Txt(T("占用 ", "On disk ") + F.Size(g.bytes), 12, "Muted"));
        Right(row, sizes);
        var label = new StackPanel { Margin = M(0, 0, 11, 0) };
        var title = Txt(g.title, 15, "Ink", true);
        Tip(title, g.title);
        Put(label, title);
        string activity = string.Join("  ·  ", new[] { g.detail, g.Activity }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (activity != "")
        {
            var detail = Txt(activity, 12.5, "Muted");
            Tip(detail, activity);
            Margin(label, detail, M(0, 3));
        }
        if (!string.IsNullOrEmpty(g.path))
        {
            var pathLabel = Txt(g.path, 12, "Muted");
            Tip(pathLabel, g.path);
            Margin(label, pathLabel, M(0, 2));
        }
        Put(row, label);
        var expand = Button(row, () =>
        {
            if (page == "overview")
            {
                Navigate(g.kind);
                expanded.Add(g.id);
                Paint();
                return;
            }
            if (open)
            {
                expanded.Remove(g.id);
                expanded.Add("-" + g.id);
            }
            else
            {
                expanded.Add(g.id);
                expanded.Remove("-" + g.id);
            }
            Paint(true);
        });
        expand.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        expand.Padding = Pad(6, 7);
        Put(head, expand);
        Put(shell, head);
        if (!demo && g.path != null)
            Context(head, g.path);
        if (open)
        {
            int limit;
            string key = "items|" + g.id;
            if (!limits.TryGetValue(key, out limit))
                limit = 35;
            foreach (var c in choices.Take(limit))
                ChoiceRow(shell, c);
            if (choices.Count > limit)
                Put(shell, Button(T("再显示 35 项", "Load another 35 items") + "  ·  " + limit + " / " + choices.Count, () => { limits[key] = limit + 35; Paint(true); }, "link"));
        }
        Margin(Main, Box(shell, "Card", 10, 12, true), M(0, 0, 0, 9));
    }
    void ChoiceRow(StackPanel shell, Choice c)
    {
        Put(shell, new Border { Background = B("Stroke"), Height = 1, Margin = M(4, 5, 4, 5) });
        var row = new DockPanel { Margin = M(2, 6, 4, 6) };
        if (c.Enabled)
        {
            var check = new CheckBox { IsChecked = selected.Contains(c.id), VerticalAlignment = VerticalAlignment.Top };
            Tip(check, c.label);
            check.Click += delegate
            {
                Toggle(c, check.IsChecked == true);
                Paint(true);
            };
            Margin(row, check, M(0, 3, 9));
        }
        if (c.Group.kind == "largeFile" && !demo)
            Margin(row, Thumb(c.path, 54), M(0, 0, 10, 0));
        var right = new StackPanel();
        if (c.Enabled)
        {
            var amount = Txt(c.Amount, 14, "Ink", true);
            amount.HorizontalAlignment = HorizontalAlignment.Right;
            Put(right, amount);
        }
        if (c.action.paths.Count > 0 && !demo)
        {
            var details = Button(T("详情", "Details"), () => Preview(c.Nodes.Count > 0 ? c.Nodes[0] : data.Tree.Find(c.path), c), "link");
            details.HorizontalAlignment = HorizontalAlignment.Right;
            Put(right, details);
        }
        Right(row, right);
        var col = new StackPanel { Margin = M(0, 0, 12, 0) };
        var line = new DockPanel();
        var badge = Box(Txt(c.TierName, 11.5, c.tier == 4 ? "Danger" : c.tier == 2 ? "Warn" : c.tier == 1 ? "Ok" : "Muted", true), "Subtle", 3, 5);
        Margin(line, badge, M(0, 0, 8, 0));
        var name = Txt(c.label, 14, "Ink", true);
        Tip(name, c.label);
        Put(line, name);
        Put(col, line);
        Margin(col, Txt(c.reason, 13, "Muted", false, true), M(0, 3, 0, 0));
        if (c.restore != null)
            Put(col, Txt("↺  " + c.restore, 12.5, "Accent", false, true));
        if (c.action.op == "tool")
            Put(col, Txt(c.action.Description(), 12.5, "Muted", false, true));
        if (c.action.op == "uninstall" || c.action.paths.Count > 1)
            foreach (var p in c.action.paths.Take(5))
            {
                var text = Txt(p, 12, "Muted");
                Tip(text, p);
                Margin(col, text, M(0, 3));
            }
        if (c.action.paths.Count > 5)
            Put(col, Txt("… " + c.action.paths.Count + T(" 个路径", " paths"), 12, "Muted"));
        foreach (var warning in c.warnings)
            Put(col, Txt("⚠  " + warning, 12.5, "Warn", false, true));
        Put(row, col);
        Put(shell, row);
        if (!demo && c.path != null)
            Context(row, c.path, c);
    }
    void Journal()
    {
        var logs = demo ? Demo.Log() : LogEntry.Recent().ToList();
        Section(T("最近的操作", "Recent actions"), T("最多 50 条", "Last 50"));
        if (logs.Count == 0)
            Empty(T("尚未进行清理。每次执行会记录结果、空间变化和恢复方法。", "No actions yet. Results and restore information will appear here."));
        foreach (var e in logs.Where(x => Search(x.title, x.path, x.group, x.kind, x.method, x.result)))
        {
            var panel = new StackPanel();
            var head = new DockPanel();
            Right(head, Txt(F.Size(e.freed), 16, "Ink", true));
            Put(head, Txt(e.title, 15, "Ink", true));
            Put(panel, head);
            Margin(panel, Txt(Io.Date(e.createdAt) + "  ·  " + e.method + "  ·  " + e.result, 13, e.result == "done" ? "Ok" : "Warn"), M(0, 5));
            if (e.path != null)
                Put(panel, Txt(e.path, 12, "Muted", false, true));
            if (e.message != null)
                Put(panel, Txt(e.message, 13, "Muted", false, true));
            if (e.restore != null)
                Put(panel, Txt("↺  " + e.restore, 13, "Accent", false, true));
            if (e.trash > 0)
                Put(panel, Txt(T("移至回收站 ", "Recycled ") + F.Size(e.trash), 13, "Muted"));
            Margin(Main, Box(panel), M(0, 0, 0, 9));
        }
    }
    async void Export()
    {
        var save = await W.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "DiskLens-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }],
            ShowOverwritePrompt = true
        });
        if (save?.TryGetLocalPath() is not string name)
            return;
        var sb = new StringBuilder();
        Action<object[]> line = cells => sb.AppendLine(string.Join(",", cells.Select(x => Report.Cell(Convert.ToString(x)))));
        if (page == "timeline")
        {
            line(new object[] { "date", "kind", "name", "path", "allocated", "free" });
            foreach (var day in History.Read(data.key))
                foreach (var row in day.records)
                    line(new object[] { day.date, row.kind, row.title, row.path, row.bytes, day.free });
        }
        else if (page == "files" || page == "all" || page == "map")
        {
            line(new object[] { "name", "path", "allocated", "modified", "shared", "skipped" });
            foreach (var n in FileRows(page == "all"))
                line(new object[] { n.Name, n.Path, n.Size, Io.Date(n.Modified), n.Shared, n.Incomplete });
        }
        else
        {
            line(new object[] { "kind", "group", "number", "item", "path", "bytes", "estimate", "selected", "reason", "action", "restore", "warnings" });
            foreach (var g in page == "overview" ? data.things : VisibleGroups())
                foreach (var c in g.items)
                    line(new object[] { g.kind, g.title, c.number, c.label, c.path, c.bytes, c.estimate, selected.Contains(c.id), c.reason, c.action.Description(), c.restore, string.Join(" ", c.warnings) });
        }
        File.WriteAllText(name, sb.ToString(), new UTF8Encoding(true));
        Status(T("已导出  ", "Exported  ") + name);
    }
}
