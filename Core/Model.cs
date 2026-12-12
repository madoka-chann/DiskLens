using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Text.Json.Serialization;
namespace DiskLens
{
    public sealed class Step
    {
        public string op = "none", tool = "", target = "", profile = "", owner = "", toolHome = "", product = "";
        public string[] args = new string[0];
        public List<string> paths = new List<string>();
        public List<string> stamps = new List<string>();
        public Dictionary<string, long> sharedLayers;
        public string Description()
        {
            switch (op)
            {
                case "delete":
                    return L.T("删除可再生内容", "Remove rebuildable files");
                case "trash":
                    return L.T("移至回收站", "Move to Recycle Bin");
                case "tool":
                    return tool + " " + string.Join(" ", args.Select(Runner.Quote));
                case "erase":
                    return L.T("永久清除记录", "Erase records permanently");
                case "uninstall":
                    return L.T("卸载应用", "Uninstall");
                case "stage":
                    return L.T("移入暂存区", "Move to staging");
                default:
                    return L.T("仅指引", "Guide only");
            }
        }
    }
    public sealed class Choice
    {
        public int number, tier;
        public string id, label, path, restore, reason;
        public long bytes, estimate;
        public long? records;
        public bool estimateIsLowerBound, preselected;
        public List<string> warnings = new List<string>(), covers = new List<string>();
        public Step action = new Step();
        [JsonIgnore]
        public bool Enabled
        {
            get
            {
                return tier != 3 && action.op != "none";
            }
        }
        [JsonIgnore]
        public string TierName
        {
            get
            {
                return tier == 3 ? L.T("指引", "Guide") : action.op == "stage" ? L.T("可暂存", "Stage") : tier == 4 ? L.T("永久清除", "Erase") : tier == 2 ? L.T("进回收站", "Recycle") : L.T("可再生", "Rebuild");
            }
        }
        [JsonIgnore]
        public string Amount
        {
            get
            {
                return records.HasValue ? records.Value.ToString("N0") + L.T(" 条", " records") : F.Size(estimate) + (estimateIsLowerBound ? "+" : "");
            }
        }
        [JsonIgnore] public Group Group;
        internal List<Node> Nodes = new List<Node>();
        internal List<Entry> Staging = null;
        internal List<Node> Layers;
        internal string Signature()
        {
            return Io.Key(Io.Json(action) + "|" + bytes + "|" + path + "|" + restore + "|" + records + "|" + (Staging == null ? "" : string.Join("|", Staging.Select(e => e.Path + "@" + e.Id + "/" + e.Write))));
        }
    }
    public sealed class Group
    {
        public string id, kind, title, path, activitySource, detail, icon;
        public long bytes, lastActive;
        public List<Choice> items = new List<Choice>();
        [JsonIgnore]
        public long Reclaim
        {
            get
            {
                return Plan.Distinct(items).Sum(i => i.estimate);
            }
        }
        [JsonIgnore]
        public string Activity
        {
            get
            {
                return lastActive == 0 ? "" : Io.Date(lastActive) + "  ·  " + activitySource;
            }
        }
        internal Node Main;
    }
    public sealed class Catalog
    {
        public long createdAt, volumeTotal, volumeFree, scanned, files, folders, denied, skipped, duplicates;
        public int days = 30;
        public bool needsReview, numbersExpired;
        public string language, root, key;
        public List<Group> things = new List<Group>();
        public Dictionary<string, long> categories = new Dictionary<string, long>();
        public double seconds;
        [JsonIgnore]
        public IEnumerable<Choice> Items
        {
            get
            {
                return things.SelectMany(t => t.items);
            }
        }
        [JsonIgnore] public Dictionary<string, List<Choice>> Map = new Dictionary<string, List<Choice>>(Io.CI);
        internal DiskTree Tree;
        public void Wire(bool number)
        {
            Map.Clear();
            int j = 0;
            foreach (var g in things)
                foreach (var item in g.items)
                {
                    item.Group = g;
                    if (!item.Enabled)
                        continue;
                    if (number)
                        item.number = ++j;
                    foreach (var path in item.action.paths)
                    {
                        List<Choice> list;
                        if (!Map.TryGetValue(path, out list))
                            Map[path] = list = new List<Choice>();
                        list.Add(item);
                    }
                }
        }
        public static readonly string[] Order = { "project", "media", "devCache", "model", "app", "appData", "system", "largeFile", "browser", "game", "codex" };
    }
    internal sealed class Plan
    {
        public List<Choice> Items;
        public long Occupied, Estimate, Shared, Recycled;
        public static List<Choice> Distinct(IEnumerable<Choice> selected)
        {
            var list = selected.Where(x => x.Enabled).GroupBy(x => x.id).Select(g => g.First()).ToList();
            // A video used as evidence for removing a sequence must remain available.
            var exports = list.Where(i => i.Group?.kind == "media" && i.action.op == "delete").Select(i => i.action.target).ToArray();
            if (exports.Length != 0)
                list.RemoveAll(i => i.Group?.kind == "largeFile" && i.action.paths.Any(p => exports.Any(video => F.Inside(video, p))));
            var covered = new HashSet<string>(list.SelectMany(x => x.covers));
            var kept = new List<Choice>();
            foreach (var i in list.Where(t => !covered.Contains(t.id)).OrderByDescending(t => t.bytes))
            {
                if (i.action.op != "erase" && i.action.paths.Count > 0 && i.action.paths.All(p => kept.Any(k => k.action.op != "erase" && k.action.op != "stage" && k.action.paths.Any(root => F.Inside(p, root)))))
                    continue;
                kept.Add(i);
            }
            return kept.OrderBy(i => i.tier == 4 ? 0 : i.action.op == "uninstall" ? 1 : i.action.op == "delete" ? 2 : i.action.op == "tool" ? 3 : 4).ThenBy(i => i.number).ToList();
        }
        public Plan(IEnumerable<Choice> selected, DiskTree tree)
        {
            Items = Distinct(selected);
            var taken = new HashSet<Node>();
            var chosen = new HashSet<Node>(Items.Where(i => i.action.op != "stage" && i.action.op != "erase" && i.action.op != "tool").SelectMany(i => i.Nodes));
            foreach (var i in Items)
            {
                Occupied += i.bytes;
                if (i.tier == 2 || i.action.op == "stage")
                {
                    Recycled += i.estimate;
                    continue;
                }
                Estimate += i.estimate;
            }
            var layers = Items.Where(i => i.action.sharedLayers != null).SelectMany(i => i.action.sharedLayers).GroupBy(p => p.Key);
            foreach (var layer in layers)
            {
                int owners;
                if (int.TryParse(layer.Key.Split('/')[0], out owners) && owners == layer.Count())
                    Estimate += layer.First().Value;
            }
            if (tree != null && chosen.Count != 0 && chosen.Any(x => x.Shared))
            {
                foreach (var set in tree.Shared.Values)
                {
                    bool all = true, any = false;
                    foreach (var n in set)
                    {
                        bool found = false;
                        for (var p = n; p != null; p = p.Parent)
                            if (chosen.Contains(p))
                            {
                                found = true;
                                break;
                            }
                        any |= found;
                        all &= found;
                    }
                    if (!any)
                        continue;
                    if (!all)
                    {
                        Shared += set[0].Allocated;
                        continue;
                    }
                    Win.Info inf;
                    if (!Io.Identity(set[0].Path, out inf) || inf.Links != set.Count)
                        continue;
                    var owners = Items.Where(i => i.action.op != "stage" && i.Nodes.Any(n => set.Any(e => e.Inside(n)))).ToList();
                    if (owners.Count > 0 && owners.All(i => i.tier == 1) && taken.Add(set[0]))
                        Estimate += set[0].Allocated;
                }
            }
        }
    }
    internal static class Runner
    {
        public static string Quote(string s)
        {
            if (!string.IsNullOrEmpty(s) && s.IndexOfAny(new[] { ' ', '\t', '"', '&', '|', '<', '>', '(', ')' }) < 0)
                return s;
            return "\"" + Regex.Replace(Regex.Replace(s ?? "", "(\\\\*)\"", "$1$1\\\""), "(\\\\+)$", "$1$1") + "\"";
        }
        static readonly Dictionary<string, string> Found = new Dictionary<string, string>(Io.CI);
        public static string Find(string name)
        {
            if (!Regex.IsMatch(name, "^[a-zA-Z0-9_.-]+$"))
                return null;
            lock (Found)
            {
                string full;
                if (Found.TryGetValue(name, out full) && File.Exists(full))
                    return full;
                foreach (var part in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    try
                    {
                        string d = part.Trim().Trim('"');
                        if (d.Length < 3 || !Regex.IsMatch(d, @"^[A-Za-z]:\\"))
                            continue;
                        var file = F.Join(d, name + ".exe");
                        if (File.Exists(file))
                        {
                            Found[name] = file;
                            return file;
                        }
                    }
                    catch { }
                }
            }
            return null;
        }
        public static string Run(string exe, IEnumerable<string> args, string dir, int timeout, CancellationToken token, out int status)
        {
            status = -1;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                return "";
            using (var p = new Process())
            {
                try
                {
                    p.StartInfo = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
                    {
                        WorkingDirectory = dir ?? Environment.SystemDirectory,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        RedirectStandardInput = true,
                        StandardOutputEncoding = Io.Utf,
                        StandardErrorEncoding = Io.Utf
                    };
                    p.StartInfo.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
                    p.StartInfo.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "0";
                    p.StartInfo.EnvironmentVariables["HF_HUB_DISABLE_TELEMETRY"] = "1";
                    p.StartInfo.EnvironmentVariables["NO_COLOR"] = "1";
                    p.Start();
                    p.StandardInput.Close();
                    var o = p.StandardOutput.ReadToEndAsync();
                    var e = p.StandardError.ReadToEndAsync();
                    var sw = Stopwatch.StartNew();
                    while (!p.WaitForExit(75))
                    {
                        if (token.IsCancellationRequested || sw.ElapsedMilliseconds > timeout)
                        {
                            try
                            {
                                p.Kill();
                            }
                            catch { }
                            token.ThrowIfCancellationRequested();
                            return "timeout";
                        }
                    }
                    status = p.ExitCode;
                    if (!o.Wait(1000) || !e.Wait(1000))
                    {
                        status = -1;
                        return "timeout";
                    }
                    return (status == 0 ? o.Result : e.Result).Trim();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { return ex.Message; }
            }
        }
        public static string Query(string name, params string[] args)
        {
            int rc;
            var s = Run(Find(name), args, null, 6000, CancellationToken.None, out rc);
            return rc == 0 ? s : "";
        }
        public static string Repo(string file)
        {
            for (string p = F.Dir(file); ; p = F.Dir(p))
            {
                uint a = Win.GetFileAttributesW(@"\\?\" + F.Join(p, ".git"));
                if (a != uint.MaxValue)
                    return p;
                int err = Marshal.GetLastWin32Error();
                if (err != 2 && err != 3)
                    return "?";
                if (p.Length <= 3)
                    break;
            }
            return null;
        }
        public static bool GitSafe(string file, bool mustIgnore)
        {
            string repo = Repo(file);
            if (repo == null)
                return !mustIgnore;
            if (repo == "?")
                return false;
            string rel = file.Substring(repo.Length).TrimStart('\\').Replace('\\', '/');
            if (rel.StartsWith("-") || rel.Contains(":"))
                return false;
            string[] common = { "--no-optional-locks", "-c", "core.fsmonitor=false", "-c", "core.hooksPath=NUL", "-C", repo };
            int rc;
            var output = Run(Find("git"), common.Concat(new[] { "--literal-pathspecs", "ls-files", "-z", "--", rel }), null, 5000, CancellationToken.None, out rc);
            if (rc != 0 || output.Length != 0)
                return false;
            if (!mustIgnore)
                return true;
            Run(Find("git"), common.Concat(new[] { "check-ignore", "-q", "--", rel + "/" }), null, 5000, CancellationToken.None, out rc);
            return rc == 0;
        }
    }
    internal sealed class History
    {
        public class Day
        {
            public string date;
            public long free, capacity;
            public Dictionary<string, long> totals;
            public List<Record> records = new List<Record>();
        }
        public class Record
        {
            public string id, title, kind, path; public long bytes;
        }
        public static string FileFor(string key, string day)
        {
            return F.Join(Io.Base, @"days\" + key + "-" + day + ".json");
        }
        public static void Snap(Catalog c, string day = null)
        {
            if (day == null)
                day = DateTime.Now.ToString("yyyy-MM-dd");
            var d = new Day { date = day, free = c.volumeFree, capacity = c.volumeTotal, totals = c.categories };
            foreach (var g in c.things)
                if (g.kind != "system")
                    d.records.Add(new Record { id = g.id, kind = g.kind, title = g.title, path = g.path, bytes = g.bytes });
            Io.Save(FileFor(c.key, day), d);
        }
        public static List<Day> Read(string key)
        {
            string dir = F.Join(Io.Base, "days");
            if (!Directory.Exists(dir))
                return new List<Day>();
            return Directory.GetFiles(dir, key + "-*.json").OrderBy(p => p).Select(p => Io.Load<Day>(p)).Where(x => x != null).ToList();
        }
        public class Diff
        {
            public Record row; public long before, after; public string change;
        }
        public static List<Diff> Changes(Day today, Day previous)
        {
            var before = (previous == null ? Enumerable.Empty<Record>() : previous.records).GroupBy(i => i.id).ToDictionary(g => g.Key, g => g.First());
            var after = today.records.GroupBy(i => i.id).ToDictionary(g => g.Key, g => g.First());
            var rows = new List<Diff>();
            foreach (var key in before.Keys.Union(after.Keys))
            {
                Record a, b;
                before.TryGetValue(key, out a);
                after.TryGetValue(key, out b);
                long from = a == null ? 0 : a.bytes, to = b == null ? 0 : b.bytes;
                rows.Add(new Diff { row = b ?? a, before = from, after = to, change = previous == null ? "—" : a == null ? L.T("新出现", "New") : b == null ? L.T("已不在", "Gone") : from == to ? "—" : (to > from ? "+" : "−") + F.Size(Math.Abs(to - from)) });
            }
            return rows.OrderByDescending(x => Math.Abs(x.after - x.before)).ToList();
        }
    }
}
