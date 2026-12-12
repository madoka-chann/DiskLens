using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Globalization;
using System.Text;
namespace DiskLens
{
    internal static class Smd
    {
        static Dictionary<string, string> opt = new Dictionary<string, string>();
        static List<string> pos = new List<string>();
        static string T(string zh, string en)
        {
            return L.T(zh, en);
        }
        static string Get(string k, string def = "")
        {
            string v;
            return opt.TryGetValue(k, out v) ? v : def;
        }
        static int Int(string k, int def, int max = 999999)
        {
            int i;
            if (!opt.ContainsKey(k))
                return def;
            if (!int.TryParse(opt[k], out i) || i < 1 || i > max)
                throw new ArgumentException(k);
            return i;
        }
        static List<int> Numbers(string key, List<Choice> choices)
        {
            var nums = new List<int>();
            if (!opt.ContainsKey(key))
                return nums;
            foreach (var s in opt[key].Split(','))
            {
                int value;
                if (!int.TryParse(s, out value) || value < 1 || !choices.Any(c => c.number == value && c.Enabled))
                    throw new ArgumentException(T("无效编号 ", "Unknown item ") + s);
                nums.Add(value);
            }
            return nums;
        }
        static void Parse(string[] args)
        {
            string[] switches = { "--yes", "--json", "--keep-app", "--rescan", "-v", "--verbose", "--help", "--no-activity", "--no-browsers" };
            string[] values = { "--days", "--add", "--remove", "--select", "--threads", "-n", "--root" };
            for (int i = 1; i < args.Length; i++)
            {
                string key = args[i];
                if (!key.StartsWith("-"))
                {
                    pos.Add(key);
                    continue;
                }
                if (opt.ContainsKey(key))
                    throw new ArgumentException(key);
                if (switches.Contains(key))
                {
                    opt[key] = "1";
                    continue;
                }
                if (!values.Contains(key) || i + 1 >= args.Length || args[i + 1].StartsWith("-"))
                    throw new ArgumentException(key);
                opt[key] = args[++i];
            }
        }
        static string Resolve(string input)
        {
            return Io.Full(input.Replace('/', '\\'));
        }
        static string Scope(string fallback)
        {
            return Resolve(Get("--root", fallback));
        }
        static string WakeLine(string project, string file, string instruction)
        {
            string cmd = instruction.Split(new[] { " · " }, StringSplitOptions.None)[0];
            if (!System.Text.RegularExpressions.Regex.IsMatch(cmd, @"^(npm|pnpm|yarn|bun|poetry|uv|py|dotnet|cargo|mvn|swift|cmake|flutter|\.\\gradlew\.bat)\s"))
                return "REM " + cmd;
            string location = string.IsNullOrEmpty(file) ? project : F.Dir(file);
            if (!F.Inside(location, project) || location.Contains("%") || location.Contains("!") || cmd.Contains("%") || cmd.Contains("!"))
                return "REM " + project + "   " + cmd;
            return "cd /d \"" + location + "\" && " + cmd;
        }
        static void Help()
        {
            Console.WriteLine(T("磁盘透视 · smd   只读预演，只有加 --yes 才执行", "DiskLens · smd   Dry run unless --yes is present"));
            Console.WriteLine(T("首次使用请运行 smd things <路径> --rescan，之后默认读取索引。", "Run smd things <path> --rescan once. Later commands reuse the index."));
            foreach (string cmd in new[]{"things [path] [-v] [--json] [--days 30] [--rescan]","reclaim [path] [--select 1,2] [--add 3,5] [--remove 4] [--yes]",
          "hibernate <project> [--yes]","wake <project>","apps [--json]","uninstall <app> [--keep-app] [--yes]","journal [--json]",
          "top [folder] [-n 20]","scan [folders...] [--threads 8]","bench [folder]","help"})
                Console.WriteLine("  smd " + cmd);
            Console.WriteLine(T("通用选项  --root <路径>  --no-activity  --no-browsers  ·  SMD_HOME / SMD_LANG=zh|en", "Options  --root <path>  --no-activity  --no-browsers  ·  SMD_HOME / SMD_LANG=zh|en"));
        }
        static void Print(Catalog c)
        {
            if (c.needsReview)
                Console.WriteLine(T("部分变化未核实，需要时请用 --rescan 手动重扫。", "Some changes are unverified. Use --rescan when needed."));
            Console.WriteLine(c.root + "   " + F.Size(c.scanned) + "   " + c.files.ToString("N0") + T(" 个文件", " files"));
            var plan = new Plan(c.Items.Where(x => x.preselected), c.Tree);
            Console.WriteLine(T("预选可释放 ", "Suggested ") + F.Size(plan.Estimate) + "   " + plan.Items.Count + T(" 项", " items"));
            foreach (var cat in c.things.GroupBy(g => g.kind))
            {
                Console.WriteLine("\n━━ " + L.Cat(cat.Key) + "   " + F.Size(cat.Sum(g => g.bytes)));
                bool all = opt.ContainsKey("-v") || opt.ContainsKey("--verbose");
                foreach (var group in cat.Take(all ? int.MaxValue : 10))
                {
                    Console.WriteLine("  " + group.title + "   " + F.Size(group.bytes) + "   " + group.detail + "   " + group.Activity + "   " + group.path);
                    foreach (var i in group.items.Take(all ? int.MaxValue : 8))
                    {
                        Console.WriteLine("    " + (i.Enabled ? i.number.ToString().PadLeft(4) + (i.preselected ? " [x] " : " [ ] ") : "         ") + i.TierName + "  " + i.label + "   " + i.Amount);
                        Console.WriteLine("        " + i.reason + (i.restore == null ? "" : "   ↺ " + i.restore));
                        foreach (var warning in i.warnings)
                            Console.WriteLine("        ! " + warning);
                    }
                }
                if (cat.Count() > 10 && !all)
                    Console.WriteLine("  … " + T("加 -v 显示全部", "Use -v for all items"));
            }
        }
        static int Execute(Engine engine, Catalog c, IEnumerable<Choice> selected)
        {
            var plan = new Plan(selected, c.Tree);
            bool json = opt.ContainsKey("--json");
            if (!json)
            {
                foreach (var item in plan.Items)
                {
                    Console.WriteLine(item.number + "  " + item.Group.title + "  " + item.label + "  " + item.action.Description() + "  " + item.Amount);
                    foreach (var p in item.action.paths)
                        Console.WriteLine("   " + p);
                    foreach (var m in item.warnings)
                        Console.WriteLine("   ! " + m);
                    if (!string.IsNullOrEmpty(item.restore))
                        Console.WriteLine("   ↺ " + item.restore);
                }
                Console.WriteLine(T("预计直接释放 ", "Estimated immediate release ") + F.Size(plan.Estimate) + "   " + T("回收站 / 暂存 ", "Recycle / stage ") + F.Size(plan.Recycled));
            }
            if (!opt.ContainsKey("--yes") || plan.Items.Count == 0)
            {
                if (json)
                    Console.WriteLine(Io.Json(new
                    {
                        dryRun = true,
                        items = plan.Items,
                        estimate = plan.Estimate,
                        recycle = plan.Recycled
                    }));
                else
                    Console.WriteLine(T("仅预演。核对无误后加 --yes 执行。", "Dry run. Add --yes only after review."));
                return 0;
            }
            // Always derive actions from the index and the recognizer, never
            // execute command arguments from the persisted JSON report.
            var fresh = engine.Build(c.root, false, false);
            var ex = new Executor(engine.Rules, c.root, engine.Token);
            long before = Io.Free(c.root);
            ex.Signal = (i, e) => { if (!json && e != null) Console.WriteLine(i.number + " " + e.result + "  " + F.Size(e.freed) + "  " + e.message); };
            engine.Clean(fresh, plan.Items, ex);
            if (ex.LogWarning != null)
                Console.Error.WriteLine(ex.LogWarning);
            long after = Io.Free(c.root);
            if (json)
                Console.WriteLine(Io.Json(new
                {
                    dryRun = false,
                    before,
                    after,
                    log = ex.Log
                }));
            else
                Console.WriteLine(F.Size(before) + " → " + F.Size(after));
            return engine.Token.IsCancellationRequested ? 130 : ex.LogWarning != null || ex.Log.Any(e => e.result != "done") ? 1 : 0;
        }
        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = Io.Utf;
            string lang = Environment.GetEnvironmentVariable("SMD_LANG") ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            L.En = !lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            using (var stop = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (s, e) => { if (!stop.IsCancellationRequested) { e.Cancel = true; stop.Cancel(); } };
                try
                {
                    string custom = Environment.GetEnvironmentVariable("SMD_HOME");
                    if (!string.IsNullOrWhiteSpace(custom))
                        Io.Base = Resolve(custom);
                    Parse(args);
                    string cmd = args.Length > 0 ? args[0] : "help";
                    if (cmd == "--version")
                    {
                        Console.WriteLine("smd " + typeof(Smd).Assembly.GetName().Version.ToString(3));
                        return 0;
                    }
                    if (cmd == "help" || cmd == "--help" || opt.ContainsKey("--help"))
                    {
                        Help();
                        return 0;
                    }
                    if (cmd != "reclaim" && new[] { "--select", "--add", "--remove" }.Any(opt.ContainsKey) ||
                        cmd != "uninstall" && opt.ContainsKey("--keep-app") ||
                        opt.ContainsKey("--yes") && cmd != "uninstall" && cmd != "reclaim" && cmd != "hibernate")
                        throw new ArgumentException(T("操作与参数不匹配", "Options do not match action"));
                    var engine = new Engine(new Rules(), stop.Token) { Days = Int("--days", 30, 36500), Threads = Int("--threads", 8, 64), Activity = !opt.ContainsKey("--no-activity"), Browsers = !opt.ContainsKey("--no-browsers") };
                    var json = opt.ContainsKey("--json");
                    string first = pos.FirstOrDefault();
                    if (cmd != "scan" && pos.Count > 1)
                        throw new ArgumentException("path");
                    if (cmd == "journal")
                    {
                        var list = LogEntry.Recent();
                        if (json)
                            Console.WriteLine(Io.Json(list));
                        else
                            foreach (var x in list)
                                Console.WriteLine(Io.Date(x.createdAt) + "  " + x.result + "  " + x.method + "  " + F.Size(x.freed) + "  " + x.title + "  " + x.message + (x.restore == null ? "" : "   ↺ " + x.restore));
                        return 0;
                    }
                    if (cmd == "bench" || cmd == "scan")
                    {
                        var paths = pos.Count > 0 ? pos.Select(Resolve).ToList() : new List<string> { Scope(cmd == "bench" && Directory.Exists(Io.Home + @"\workspace") ? Io.Home + @"\workspace" : Io.Os) };
                        var results = new List<object>();
                        foreach (string path in paths)
                            foreach (int threads in cmd == "bench" ? new[] { 4, 8, 16, 32 } : new[] { engine.Threads })
                            {
                                var cur = Changes.Cursor(path);
                                var t = new DiskTree(engine.Rules).Scan(path, threads, stop.Token);
                                if (cmd == "scan" && pos.Count == 0)
                                {
                                    t.Save();
                                    if (cur != null)
                                        Io.Save(t.IndexFile + ".cursor", cur);
                                }
                                long unseen = path.Length == 3 ? Math.Max(0, t.Capacity - t.Free - t.Bytes) : 0;
                                if (json)
                                    results.Add(new
                                    {
                                        path,
                                        threads,
                                        files = t.Files,
                                        folders = t.Folders,
                                        bytes = t.Bytes,
                                        seconds = t.Seconds,
                                        unseen,
                                        duplicates = t.Duplicates
                                    });
                                else
                                    Console.WriteLine("{0}   {1}   {2:N0} files   {3} threads   {4:F2}s   " + T("未扫描 {5}", "unseen {5}"), path, F.Size(t.Bytes), t.Files, threads, t.Seconds, F.Size(unseen));
                            }
                        if (json)
                            Console.WriteLine(Io.Json(results));
                        return 0;
                    }
                    if (cmd == "top")
                    {
                        string path = Resolve(first ?? Get("--root", Io.Home));
                        var tree = new DiskTree(engine.Rules);
                        if (!tree.Load(Scope(Path.GetPathRoot(path)), stop.Token) && !tree.Load(path, stop.Token))
                            throw new IOException(T("请先运行 smd scan 或 smd things。", "Run smd scan or smd things first."));
                        Node n = tree.Find(path);
                        if (n == null)
                            throw new IOException("Not indexed");
                        var rows = n.Children.OrderByDescending(x => x.Size).Take(Int("-n", 20)).Select(x => new { path = x.Path, bytes = x.Size, shared = x.Shared, denied = x.Denied, skipped = x.Skipped, sparse = (x.Flags & 512) != 0 });
                        if (json)
                            Console.WriteLine(Io.Json(rows));
                        else
                            foreach (var x in rows)
                                Console.WriteLine(F.Size(x.bytes) + "   " + x.path + (x.shared ? " [shared]" : "") + (x.denied ? " [denied]" : "") + (x.skipped ? " [skipped]" : "") + (x.sparse ? " [sparse]" : ""));
                        return 0;
                    }
                    if (!new[] { "things", "apps", "reclaim", "hibernate", "wake", "uninstall" }.Contains(cmd))
                        throw new ArgumentException(cmd);
                    bool project = cmd == "hibernate" || cmd == "wake";
                    if ((project || cmd == "uninstall") && first == null)
                        throw new ArgumentException(cmd + " <name>");
                    string root = Scope(project ? Resolve(first) : cmd == "uninstall" ? Io.Os : first ?? Io.Os);
                    if (cmd == "wake")
                    {
                        string path = Resolve(first);
                        var previous = LogEntry.Recent(10000).Where(e => e.kind == "project" && e.result == "done" && F.Eq(e.group, path) && !string.IsNullOrWhiteSpace(e.restore));
                        var commands = previous.Select(e => WakeLine(path, e.path, e.restore)).Distinct().ToList();
                        var current = engine.Last(root, false) ?? new Catalog();
                        foreach (var item in current.things.Where(t => t.kind == "project" && F.Eq(t.path, path)).SelectMany(g => g.items))
                            if (item.tier == 1 && !string.IsNullOrEmpty(item.restore))
                                commands.Add(WakeLine(path, item.path, item.restore));
                        if (commands.Count == 0)
                            throw new IOException(T("没有恢复记录。", "No restore instructions."));
                        if (json)
                            Console.WriteLine(Io.Json(commands.Distinct().ToArray()));
                        else
                            foreach (string cmdLine in commands.Distinct())
                                Console.WriteLine(cmdLine);
                        return 0;
                    }
                    var catalog = cmd == "things" || cmd == "apps" || opt.ContainsKey("--rescan") ? null : engine.Last(root);
                    if ((catalog == null || catalog.numbersExpired) && cmd == "reclaim" && new[] { "--select", "--add", "--remove" }.Any(opt.ContainsKey))
                        throw new IOException(T("编号已失效。请先运行 smd things。", "Item numbers expired. Run smd things first."));
                    if (catalog == null)
                    {
                        try { catalog = engine.Build(root, opt.ContainsKey("--rescan"), true); }
                        catch (IndexRequired)
                        {
                            throw new IOException(T("没有可用索引，请先运行 smd things <路径> --rescan。", "No usable index. Run smd things <path> --rescan first."));
                        }
                    }
                    if (cmd == "reclaim" && catalog.Tree == null)
                    {
                        var snapshot = new DiskTree(engine.Rules);
                        if (snapshot.Load(root, engine.Token) && snapshot.Stamp == catalog.createdAt)
                        {
                            catalog.Tree = snapshot;
                            foreach (var entry in catalog.Items)
                                entry.Nodes = entry.action.paths.Select(snapshot.Find).Where(x => x != null).ToList();
                        }
                    }
                    if (cmd == "things")
                    {
                        if (json)
                            Console.WriteLine(Io.Json(catalog));
                        else
                            Print(catalog);
                        return 0;
                    }
                    if (cmd == "reclaim")
                    {
                        var arr = catalog.Items.Where(x => x.Enabled).ToList();
                        var numbers = new HashSet<int>(opt.ContainsKey("--select") ? Numbers("--select", arr) : arr.Where(x => x.preselected).Select(x => x.number));
                        numbers.UnionWith(Numbers("--add", arr));
                        numbers.ExceptWith(Numbers("--remove", arr));
                        return Execute(engine, catalog, arr.Where(x => numbers.Contains(x.number)));
                    }
                    if (project)
                    {
                        string path = Resolve(first);
                        var g = catalog.things.FirstOrDefault(t => t.kind == "project" && F.Eq(t.path, path));
                        if (g == null)
                            throw new IOException(T("找不到完全匹配的项目根目录。", "Exact project root not found."));
                        return Execute(engine, catalog, g.items.Where(i => i.tier == 1));
                    }
                    var apps = catalog.things.Where(g => g.kind == "app").OrderByDescending(g => g.bytes).ToList();
                    if (cmd == "apps")
                    {
                        if (json)
                            Console.WriteLine(Io.Json(apps));
                        else
                            foreach (var a in apps)
                                Console.WriteLine(F.Size(a.bytes) + "   " + a.title + "  " + a.path + "  " + a.Activity + "  " + F.Size(a.items.Where(i => i.tier == 1).Sum(i => i.bytes)));
                        return 0;
                    }
                    var matches = apps.Where(g => F.Eq(g.title, first) || F.Eq(g.path, first) || g.path != null && F.Eq(F.Leaf(g.path), first)).ToArray();
                    if (matches.Length != 1)
                        throw new IOException(T("请指定唯一的应用名或完整路径。", "Specify one exact app name or path."));
                    var chosen = matches[0].items.Where(i => i.Enabled && i.tier == (opt.ContainsKey("--keep-app") ? 1 : 2)).ToArray();
                    if (chosen.Length == 0)
                        throw new IOException(T("该应用需使用 Windows 设置管理，或没有独立缓存。", "Use Windows Settings for this app, or no cache was found."));
                    return Execute(engine, catalog, chosen);
                }
                catch (OperationCanceledException) { return 130; }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 2; }
            }
        }
    }
}
