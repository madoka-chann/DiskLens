using System;
using System.Linq;
using System.Collections.Generic;
namespace DiskLens
{
    internal static class Demo
    {
        static string T(string z, string e)
        {
            return L.T(z, e);
        }
        public static Catalog Make(string path = @"C:\")
        {
            bool external = path[0] == 'D';
            var t = new DiskTree(new Rules()) { Root = new Node { Name = path, Flags = 16, Kids = new List<Node>() }, Location = path, External = external };
            var r = new Catalog { Tree = t, root = path, createdAt = Io.Now, volumeTotal = external ? 1800L << 30 : 1000L << 30, volumeFree = external ? 850L << 30 : 108L << 30, files = 1284275, folders = 98472, duplicates = 4201, skipped = 135, denied = 31, seconds = 4.12 };
            Func<Node, string, long, string, bool, Node> child = (parent, name, gb, kind, isDir) =>
            {
                var n = new Node { Name = name, Category = kind, Parent = parent, Size = gb << 30, Flags = (uint)(isDir ? 16 : 0), Kids = isDir ? new List<Node>() : null, Files = isDir ? 1084 : 1, Newest = DateTime.UtcNow.AddDays(-42).ToFileTimeUtc() };
                parent.Kids.Add(n);
                return n;
            };
            Action<string, string, string, long, string, bool, string, string> add = (kind, name, item, gb, op, pick, reason, recover) =>
            {
                var n = child(t.Root, name, gb, kind, true);
                var a = child(n, item, Math.Max(1, gb * 3 / 4), kind, kind != "largeFile");
                child(n, T("保留文件", "Keep"), gb - gb * 3 / 4, kind, true);
                var g = new Group { kind = kind, title = name, id = "demo:" + name, path = n.Path, bytes = n.Size, Main = n, lastActive = Io.Now - (pick ? 64 : 3) * 86400, activitySource = kind == "project" ? "Claude Code" : T("文件改动", "File changes") };
                if (kind == "project")
                    g.detail = pick ? T("沉睡 64 天", "Asleep 64 days") : T("活跃项目", "Active project");
                var c = new Choice
                {
                    Group = g,
                    id = "demo:" + name + ":" + item,
                    label = item,
                    path = a.Path,
                    restore = recover,
                    reason = reason,
                    preselected = pick,
                    tier = op == "none" ? 3 : op == "erase" ? 4 : op == "trash" || op == "uninstall" ? 2 : 1,
                    estimate = op == "none" || op == "erase" ? 0 : a.Size,
                    bytes = a.Size
                };
                c.action.op = op;
                c.action.paths.Add(a.Path);
                c.Nodes.Add(a);
                if (op == "erase")
                    c.records = 18721;
                if (op == "tool")
                {
                    c.action.tool = "uv";
                    c.action.args = new[] { "cache", "prune" };
                }
                if (!pick && op != "none")
                    c.warnings.Add(T("请核对内容后手动选择。", "Review manually before selecting."));
                g.items.Add(c);
                r.things.Add(g);
                long old;
                r.categories.TryGetValue(kind, out old);
                r.categories[kind] = old + n.Size;
            };
            add("project", "Aurora Notes", "node_modules", 17, "delete", true, T("可以按锁文件重新安装的依赖。", "Reinstall from the lockfile."), "pnpm install");
            add("project", "Frame Studio", ".venv", 9, "delete", true, T("Python 虚拟环境", "Python environment"), "uv sync");
            add("project", "Pixel Garden", "target", 13, "delete", false, T("Rust 构建产物", "Rust build output"), "cargo build");
            add("media", T("雨季片尾", "Rainfall"), "frames", 42, "delete", true, T("已找到相同帧数的成片。", "Final video has a matching frame count."), T("从工程重新渲染", "Render from source"));
            add("media", T("山谷延时", "Valley time-lapse"), "sequence", 22, "trash", false, T("未找到对应的成片。", "No matching export."), T("从回收站还原", "Restore from Recycle Bin"));
            if (!external)
            {
                add("devCache", "uv", "uv cache prune", 31, "tool", true, T("只清理未引用的缓存。", "Prune unused cached entries."), "uv sync");
                add("devCache", "npm", "_cacache", 11, "delete", true, T("可以重新下载。", "Downloaded again on demand."), "npm install");
                add("model", "Hugging Face", "sample-model", 76, "delete", false, T("模型缓存", "Downloaded model"), T("重新下载", "Download again"));
                add("largeFile", T("视频与音频", "Video and audio"), "master.mov", 91, "trash", false, T("核对源素材与成片。", "Review originals and exports."), T("从回收站还原", "Restore from Recycle Bin"));
                add("app", "Sketchbox", T("卸载", "Uninstall"), 44, "uninstall", false, T("应用及关联的数据", "App and related data"), T("重新安装", "Reinstall"));
                add("appData", T("编辑器草稿", "Editor drafts"), "Drafts", 57, "none", false, T("请使用应用内的存储管理。", "Use storage management inside the app."), null);
                add("browser", "Edge · Default", T("浏览记录", "Browsing history"), 3, "erase", false, T("永久清除访问记录", "Permanently remove visits"), null);
                add("codex", "AI Studio", "workspace", 14, "none", false, T("备份需要的任务文件。", "Back up task outputs."), null);
                add("game", T("游戏库", "Game library"), "Library", 194, "none", false, T("在启动器中迁移。", "Move from the launcher."), null);
                add("system", "Windows", "System", 60, "none", false, T("由系统管理。", "Managed by Windows."), null);
            }
            long remaining = (r.volumeTotal - r.volumeFree - r.categories.Values.Sum()) >> 30;
            var other = child(t.Root, T("文档和素材", "Documents and assets"), remaining, "other", true);
            child(other, "Drafts", remaining / 3, "other", true);
            child(other, "Clips.zip", remaining - remaining / 3, "other", false);
            r.categories["other"] = other.Size;
            t.Root.Size = t.Bytes = r.scanned = r.categories.Values.Sum();
            r.Wire(true);
            return r;
        }
        public static void Complete(Catalog report, Choice choice)
        {
            var group = choice.Group;
            group.items.Remove(choice);
            if (group.items.Count == 0)
                report.things.Remove(group);
            foreach (var n in choice.Nodes)
            {
                n.Parent.Kids.Remove(n);
                n.Parent.Size -= n.Size;
                report.categories[group.kind] -= n.Size;
                report.scanned -= n.Size;
                report.files -= n.Files;
            }
            if (choice.tier == 1)
                report.volumeFree += choice.estimate;
            report.Tree.Bytes = report.Tree.Root.Size = report.scanned;
            report.Wire(true);
        }
        public static List<History.Day> Days(Catalog c)
        {
            var list = new List<History.Day>();
            for (int i = 19; i >= 0; i--)
            {
                var day = new History.Day { date = DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd"), capacity = c.volumeTotal, totals = c.categories.ToDictionary(x => x.Key, x => (long)(x.Value * (1 - .009 * i + .028 * Math.Sin(i + x.Key.Length)))) };
                day.free = day.capacity - day.totals.Values.Sum();
                foreach (var g in c.things)
                    day.records.Add(new History.Record { id = g.id, path = g.path, title = g.title, kind = g.kind, bytes = (long)(g.bytes * (1 - .009 * i + .028 * Math.Sin(i + g.kind.Length))) });
                list.Add(day);
            }
            return list;
        }
        public static List<LogEntry> Log()
        {
            return new List<LogEntry> { new LogEntry { title = "Aurora Notes · node_modules", createdAt = Io.Now - 86400, result = "done", freed = 3212345678L, method = "npm", restore = "npm ci" } };
        }
    }
}
