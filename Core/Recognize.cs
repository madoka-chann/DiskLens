using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
namespace DiskLens
{
    internal sealed partial class Recognizer
    {
        readonly DiskTree tree;
        readonly Rules rules;
        readonly Catalog report;
        readonly CancellationToken cancel;
        readonly int days;
        List<Node> dirs;
        readonly HashSet<Node> reserved = new HashSet<Node>();
        readonly Dictionary<Node, Group> projects = new Dictionary<Node, Group>();
        readonly Dictionary<string, long> activity = new Dictionary<string, long>(Io.CI);
        readonly Dictionary<string, string> evidence = new Dictionary<string, string>(Io.CI);
        readonly Dictionary<string, long> claude = new Dictionary<string, long>(Io.CI);
        internal static readonly HashSet<string> MediaExt = new HashSet<string>(".mp4 .mov .m4v .avi .flv .webm .mpg .mkv .wmv .mxf .m2ts .mts .mp3 .wav .aiff .ogg .flac .opus .aac .m4a .wma".Split());
        internal static readonly HashSet<string> WeightExt = new HashSet<string>(".safetensors .gguf .pt .pth .ckpt .binmodel .onnx .ggml .tflite .pdmodel .pdiparams .sft .mlmodel .pb .caffemodel".Split());
        static readonly HashSet<string> Artifacts = new HashSet<string>("obj node_modules .venv .next .nuxt .gradle .turbo .svelte-kit .parcel-cache .angular .dart_tool .build target build dist out".Split(), Io.CI);
        static readonly HashSet<string> PyCaches = new HashSet<string>("__pycache__ .mypy_cache .pytest_cache .ruff_cache".Split(), Io.CI);
        static readonly HashSet<string> Markers = new HashSet<string>(".git package.json pyproject.toml Cargo.toml go.mod Package.swift pom.xml build.gradle build.gradle.kts settings.gradle setup.py Gemfile pubspec.yaml CMakeLists.txt requirements.txt".Split(), Io.CI);
        static bool Dotnet(Node n)
        {
            return n.Children.Any(x => !x.IsDir && (x.Ext == ".csproj" || x.Ext == ".vbproj" || x.Ext == ".fsproj" || x.Ext == ".sln" || x.Ext == ".slnx"));
        }
        public static bool IsProject(Node n)
        {
            return Dotnet(n) || n.Children.Any(x => Markers.Contains(x.Name) || x.Name.EndsWith(".xcodeproj", StringComparison.OrdinalIgnoreCase));
        }
        public Recognizer(DiskTree t, int after, CancellationToken token)
        {
            tree = t;
            rules = t.Rules;
            days = after;
            cancel = token;
            report = new Catalog { createdAt = Io.Now, volumeTotal = t.Capacity, volumeFree = t.Free, scanned = t.Bytes, files = t.Files, folders = t.Folders, denied = t.Denied, skipped = t.Skipped, duplicates = t.Duplicates, days = days, language = L.En ? "en" : "zh", root = t.Location, key = t.Key, Tree = t };
        }
        static string T(string zh, string en)
        {
            return L.T(zh, en);
        }
        static string Title(Node n)
        {
            return n.Parent == null ? F.Leaf(n.Path) : n.Name;
        }
        static string Addr(string key, string path)
        {
            return key + ":" + Io.Key(path);
        }
        Group Add(string kind, string title, Node n, string extra = null, string token = null)
        {
            var g = new Group { kind = kind, title = title, Main = n, path = n == null ? null : n.Path, detail = extra, bytes = n == null ? 0 : n.Size };
            g.id = Addr(kind, token ?? g.path ?? title);
            if (n != null)
            {
                g.lastActive = n.Modified;
                g.activitySource = T("文件改动", "File changes");
                if (n.Category == null)
                    n.Category = kind;
            }
            report.things.Add(g);
            return g;
        }
        internal static long Independent(Node n)
        {
            if (!n.Shared)
                return n.Size;
            long sum = n.Size;
            foreach (var f in n.All())
                if (!f.IsDir && f.Shared && f.Size != 0)
                    sum -= f.Size;
            return Math.Max(0, sum);
        }
        Choice Offer(Group g, string key, string label, IEnumerable<Node> roots, string op, string reason, string restore, bool pick = false)
        {
            var nodes = roots.Where(x => x != null).Distinct().ToList();
            var c = new Choice
            {
                Group = g,
                id = Addr(g.kind + "-" + key, g.id + "|" + (nodes.Count == 0 ? "" : nodes[0].Path)),
                label = label,
                restore = restore,
                reason = reason,
                tier = op == "none" ? 3 : op == "erase" ? 4 : op == "trash" || op == "uninstall" ? 2 : 1,
                preselected = pick,
                Nodes = nodes
            };
            c.action.op = op;
            c.path = nodes.Count == 0 ? g.path : nodes[0].Path;
            foreach (Node x in nodes)
            {
                c.action.paths.Add(x.Path);
                c.action.stamps.Add(x.Mark());
                c.bytes += x.Size;
                c.estimate += Independent(x);
                c.estimateIsLowerBound |= x.Shared;
                if (x.Category == null)
                    x.Category = g.kind;
            }
            if (op == "none" || op == "erase")
                c.estimate = 0;
            if (c.estimateIsLowerBound)
                c.warnings.Add(T("存在硬链接。共享部分不计入单项可释放空间。", "Hard links detected. Shared data is excluded from this estimate."));
            if (nodes.Any(x => x.Incomplete) && op != "none")
            {
                c.warnings.Add(T("包含跳过项或链接，执行前会重新检查。", "Skipped paths or links require a fresh check."));
                c.preselected = false;
            }
            if (op != "none" && op != "erase" && nodes.Any(x => Io.Age(x.Modified) < 7))
            {
                c.preselected = false;
                c.warnings.Add(T("最近 7 天内有改动，请先确认用途。", "Modified within seven days. Verify before cleaning."));
            }
            if (c.estimate == 0)
                c.preselected = false;
            g.items.Add(c);
            return c;
        }
        Choice Guide(Group g, string msg)
        {
            return Offer(g, "guide", T("管理建议", "How to manage"), new Node[0], "none", msg, null);
        }
        bool Excluded(Node n)
        {
            for (var p = n; p != null; p = p.Parent)
                if (reserved.Contains(p))
                    return true;
            return false;
        }
        Dictionary<string, Group> previousApps;
        public Catalog Run(bool activitySignals = true, bool browsers = true, bool apps = true, Catalog previous = null)
        {
            report.needsReview = tree.NeedsReview;
            Stopwatch sw = Stopwatch.StartNew();
            dirs = tree.Root.Dirs().ToList();
            foreach (Node n in tree.Root.All())
                n.Category = null;
            if (previous != null)
            {
                // An index delta must not rediscover session histories and Prefetch files.
                previousApps = previous.things.Where(g => g.kind == "app").DistinctBy(g => g.id).ToDictionary(g => g.id);
                if (activitySignals)
                    foreach (var group in previous.things.Where(g => g.kind == "project" && g.activitySource != T("文件改动", "File changes")))
                        Signal(group.path, group.lastActive, group.activitySource);
            }
            else if (activitySignals)
                Signals();
            if (!tree.External)
            {
                Models();
                DevCaches();
                if (apps)
                    Applications();
                if (browsers)
                    Browsers();
                OtherKinds();
            }
            cancel.ThrowIfCancellationRequested();
            ProjectWalk(tree.Root, null, null);
            foreach (var g in projects.Values)
                FinishProject(g);
            Frames();
            if (!tree.External)
                Large();
            var renders = report.things.Where(t => t.kind == "media").SelectMany(t => t.items)
                .Where(c => c.action.op == "delete").Select(c => c.action.target).ToHashSet(Io.CI);
            foreach (var output in report.things.Where(t => t.kind == "largeFile").SelectMany(t => t.items).Where(c => renders.Contains(c.path)))
            {
                output.warnings.Add(T("这份成片与一组渲染帧匹配。请保留至少一份。", "Matches a frame sequence. Keep at least one copy."));
            }
            SystemInfo();
            report.things = report.things.Where(g => g.items.Count > 0 || g.kind == "app").OrderBy(g => Array.IndexOf(Catalog.Order, g.kind)).ThenByDescending(g => g.bytes).ThenBy(g => g.id, StringComparer.Ordinal).ToList();
            Combine();
            SumKinds(tree.Root, "other");
            report.seconds = sw.Elapsed.TotalSeconds + tree.Seconds;
            report.Wire(true);
            return report;
        }
        void SumKinds(Node n, string category)
        {
            if (n.Category != null)
                category = n.Category;
            if (n.IsDir)
            {
                if (n.Kids != null)
                    foreach (var k in n.Kids)
                        SumKinds(k, category);
                return;
            }
            long old;
            report.categories.TryGetValue(category, out old);
            report.categories[category] = old + n.Size;
        }
        void Signal(string path, long when, string name)
        {
            if (string.IsNullOrWhiteSpace(path) || when <= 0)
                return;
            try
            {
                path = Io.Full(path);
                long old;
                if (activity.TryGetValue(path, out old) && when <= old)
                    return;
                activity[path] = when;
                evidence[path] = name;
            }
            catch { }
        }
        static IEnumerable<string> LocalFiles(string root, string pattern, int levels)
        {
            if (!Win.Plain(root))
                yield break;
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(root, pattern);
                dirs = levels == 0 ? new string[0] : Directory.GetDirectories(root);
            }
            catch { yield break; }
            foreach (var file in files)
                if ((Win.GetFileAttributesW(@"\\?\" + file) & Win.Bypass) == 0)
                    yield return file;
            foreach (var sub in dirs)
                foreach (var file in LocalFiles(sub, pattern, levels - 1))
                    yield return file;
        }
        void Signals()
        {
            string home = rules.Home;
            try
            {
                foreach (string f in LocalFiles(home + @"\.codex\sessions", "*.jsonl", 4))
                {
                    cancel.ThrowIfCancellationRequested();
                    long when = Io.Unix(File.GetLastWriteTimeUtc(f).ToFileTimeUtc());
                    if (Io.Age(when) > Math.Max(365, days))
                        continue;
                    try
                    {
                        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            var buf = new byte[8192];
                            int len = fs.Read(buf, 0, buf.Length);
                            string header = Io.Utf.GetString(buf, 0, len).Split('\n')[0];
                            var m = Regex.Match(header, "\"cwd\"\\s*:\\s*(\"(?:[^\"\\\\]|\\\\.)*\")");
                            if (m.Success)
                                Signal(Io.Parse<string>(m.Groups[1].Value), when, "Codex");
                        }
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            string basePath = home + @"\.claude\projects";
            try
            {
                if (Win.Plain(basePath))
                    foreach (string d in Directory.GetDirectories(basePath))
                    {
                        long newest = LocalFiles(d, "*.jsonl", 1).Select(f => Io.Unix(File.GetLastWriteTimeUtc(f).ToFileTimeUtc())).DefaultIfEmpty(0).Max();
                        if (newest != 0)
                            claude[F.Leaf(d).Trim('-')] = newest;
                    }
            }
            catch { }
            foreach (string f in new[] { home + @"\.zsh_history", home + @"\.local\share\fish\fish_history", rules.Roaming + @"\Microsoft\Windows\PowerShell\PSReadLine\ConsoleHost_history.txt" })
            {
                if (!File.Exists(f) || !Win.Plain(F.Dir(f)) || (File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0)
                    continue;
                try
                {
                    string pending = null;
                    long date = Io.Unix(File.GetLastWriteTimeUtc(f).ToFileTimeUtc());
                    foreach (var line in File.ReadLines(f))
                    {
                        var match = Regex.Match(line, @"(?i)^(?:: (\d+):\d+;|- cmd: )?(?:cd|set-location|pushd)\s+(?:/d )?(.+?)\s*$");
                        if (match.Success)
                        {
                            var p = match.Groups[2].Value.Trim('"', '\'');
                            if (!Path.IsPathRooted(p) && !p.StartsWith("~"))
                                continue;
                            if (line.StartsWith("- cmd: "))
                            {
                                pending = p;
                                continue;
                            }
                            long t;
                            Signal(p, long.TryParse(match.Groups[1].Value, out t) ? t : date, match.Groups[1].Success ? "zsh" : T("PowerShell 历史文件日期", "PowerShell history file date"));
                        }
                        else if (pending != null && line.TrimStart().StartsWith("when:"))
                        {
                            long t;
                            if (long.TryParse(line.Split(':').Last().Trim(), out t))
                                Signal(pending, t, "fish");
                            pending = null;
                        }
                    }
                }
                catch { }
            }
        }
        bool UnderUserData(Node n)
        {
            if (n.Parent == null)
                return false;
            if (F.Eq(n.Name, "AppData") || F.Eq(n.Name, "Program Files") || F.Eq(n.Name, "Program Files (x86)") || F.Eq(n.Name, "ProgramData"))
                return true;
            return n.Name.StartsWith(".") && F.Eq(n.Parent.Path, rules.Home);
        }
        void ProjectWalk(Node dir, Group owning, Node root)
        {
            cancel.ThrowIfCancellationRequested();
            if (reserved.Contains(dir) || UnderUserData(dir) || tree.External && dir.Parent == tree.Root && dir.Name.StartsWith("."))
                return;
            if (owning != null && (Artifacts.Contains(dir.Name) || PyCaches.Contains(dir.Name) || dir.Has("pyvenv.cfg")))
            {
                if (Artifact(dir, owning, root))
                {
                    reserved.Add(dir);
                    return;
                }
            }
            if (F.Eq(dir.Name, "node_modules") || F.Eq(dir.Name, ".venv") || F.Eq(dir.Name, "site-packages"))
                return;
            if ((dir.Has(".git") || owning == null && IsProject(dir)) && !F.Eq(dir.Path, rules.Home) && dir.Path.Length > 3)
            {
                root = dir;
                owning = Add("project", Title(dir), dir);
                projects[dir] = owning;
                owning.lastActive = 0;
                owning.activitySource = T("文件改动", "File changes");
            }
            if (dir.Kids == null)
                return;
            foreach (var c in dir.Kids)
            {
                if (c.IsDir && !c.Skipped && !c.Denied)
                    ProjectWalk(c, owning, root);
                else if (owning != null)
                    owning.lastActive = Math.Max(owning.lastActive, Io.Unix(c.Write));
            }
        }
        bool Artifact(Node dir, Group g, Node root)
        {
            var parent = dir.Parent;
            string n = dir.Name.ToLowerInvariant();
            bool js = parent.Has("package.json");
            Func<string, bool> has = name => { for (Node p = parent; p != null; p = p.Parent) { if (p.Has(name)) return true; if (p == root) break; } return false; };
            bool weak = false;
            string how = null, reason = null;
            if (PyCaches.Contains(n))
            {
                var item = g.items.FirstOrDefault(i => i.id.StartsWith("project-python:"));
                if (item == null)
                    item = Offer(g, "python", T("Python 缓存", "Python caches"), new[] { dir }, "delete", T("字节码和静态检查缓存", "Bytecode and lint caches"), T("下次运行时生成", "Recreated at runtime"), true);
                else
                {
                    item.Nodes.Add(dir);
                    item.action.paths.Add(dir.Path);
                    item.action.stamps.Add(dir.Mark());
                    item.bytes += dir.Size;
                    item.estimate += Independent(dir);
                    item.preselected &= Io.Age(dir.Modified) >= 7 && !dir.Incomplete;
                    dir.Category = "project";
                }
                return true;
            }
            if (n == "node_modules" && js)
            {
                how = has("pnpm-lock.yaml") ? "pnpm install" : has("bun.lock") || has("bun.lockb") ? "bun install" : has("yarn.lock") ? "yarn install" : has("package-lock.json") || has("npm-shrinkwrap.json") ? "npm ci" : "npm install";
                weak = how == "npm install";
                reason = T("JavaScript 依赖", "JavaScript dependencies");
            }
            else if (dir.Has("pyvenv.cfg"))
            {
                string v = Runner.Quote(dir.Name);
                how = has("uv.lock") ? "uv sync" : has("poetry.lock") ? "poetry install" : has("pyproject.toml") ? "uv sync" : "py -m venv " + v + (has("requirements.txt") ? " && " + Runner.Quote(dir.Name + @"\Scripts\python.exe") + " -m pip install -r requirements.txt" : "");
                weak = !has("uv.lock") && !has("poetry.lock");
                reason = T("Python 虚拟环境", "Python virtual environment");
            }
            else if (n == "target" && (parent.Has("Cargo.toml", "pom.xml") || dir.Has("CACHEDIR.TAG")))
                how = parent.Has("pom.xml") ? "mvn package" : "cargo build";
            else if (js && new[] { ".next", ".nuxt", ".turbo", ".svelte-kit", ".parcel-cache", ".angular" }.Contains(n))
                how = "npm run build";
            else if (n == "obj" && Dotnet(parent) && dir.Has("project.assets.json") && Runner.GitSafe(dir.Path, true))
                how = "dotnet build";
            else if (n == ".build" && parent.Has("Package.swift"))
                how = "swift build";
            else if (n == ".gradle" && parent.Has("build.gradle", "settings.gradle", "build.gradle.kts", "settings.gradle.kts"))
                how = @".\gradlew.bat build";
            else if (n == ".dart_tool" && parent.Has("pubspec.yaml"))
                how = "flutter pub get";
            else if (new[] { "build", "dist", "out" }.Contains(n) && IsProject(parent) && dir.Size >= 1000000)
            {
                if (dir.All().Any(x => !x.IsDir && MediaExt.Contains(x.Ext)) || !Runner.GitSafe(dir.Path, true))
                    return false;
                how = js ? "npm run build" : parent.Has("CMakeLists.txt") ? "cmake --build build" : parent.Has("build.gradle", "build.gradle.kts") ? @".\gradlew.bat build" : T("运行项目的原构建命令", "Run the original build command");
            }
            else
                return false;
            if (dir.Size < 1000000 && !dir.Shared)
                return true;
            if (!Runner.GitSafe(dir.Path, false))
                return true;
            var c = Offer(g, "artifact", dir.Path.Substring(root.Path.Length + 1), new[] { dir }, "delete", reason ?? T("项目构建产物", "Project build output"), how, !weak);
            if (weak)
                c.warnings.Add(T("没有锁文件，重建后的依赖版本可能不同。", "No lockfile. Versions may change."));
            if (dir.Has("pyvenv.cfg"))
                c.action.profile = "venv";
            return true;
        }
        void FinishProject(Group g)
        {
            if (g.lastActive == 0)
                g.lastActive = Io.Unix(g.Main.Write);
            foreach (var pair in activity)
            {
                if (pair.Value <= g.lastActive || !F.Inside(pair.Key, g.path))
                    continue;
                if (projects.Values.Any(p => p != g && p.path.Length > g.path.Length && F.Inside(pair.Key, p.path)))
                    continue;
                g.lastActive = pair.Value;
                g.activitySource = evidence[pair.Key];
            }
            string k = Regex.Replace(g.path, @"[^\p{L}\p{Nd}]", "-").Trim('-');
            foreach (var hit in claude)
                if (hit.Value > g.lastActive && (F.Eq(k, hit.Key) || hit.Key.StartsWith(k + "-", StringComparison.OrdinalIgnoreCase)))
                {
                    g.lastActive = hit.Value;
                    g.activitySource = "Claude Code";
                }
            int age = Io.Age(g.lastActive);
            g.detail = age >= days ? T("沉睡 " + age + " 天", "Asleep for " + age + " days") : T("活跃项目", "Active project");
            g.items.RemoveAll(i => i.bytes < 1000000 && !i.estimateIsLowerBound);
            foreach (var choice in g.items)
                choice.preselected &= age >= days;
            if (g.items.Count == 0)
            {
                g.Main.Category = null;
                return;
            }
            if (g.items.Sum(i => i.bytes) < 20000000)
                foreach (var i in g.items)
                    i.preselected = false;
        }
    }
}
