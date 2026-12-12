using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
namespace DiskLens
{
    internal sealed class LogEntry
    {
        public string id, title, kind, group, path, method, result, message, restore;
        public long createdAt, before, after, freed, trash;
        public int number;
        public static string Location
        {
            get
            {
                return F.Join(Io.Base, "journal.jsonl");
            }
        }
        public static IEnumerable<LogEntry> Recent(int limit = 50)
        {
            if (!File.Exists(Location))
                return Enumerable.Empty<LogEntry>();
            var queue = new Queue<LogEntry>();
            foreach (var line in File.ReadLines(Location))
            {
                try
                {
                    var e = Io.Parse<LogEntry>(line);
                    if (e == null)
                        continue;
                    queue.Enqueue(e);
                    if (queue.Count > limit)
                        queue.Dequeue();
                }
                catch { }
            }
            return queue.Reverse().ToList();
        }
        public void Save()
        {
            Directory.CreateDirectory(Io.Base);
            if (!Win.Plain(Io.Base) || (File.Exists(Location) && (File.GetAttributes(Location) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Unsafe journal location");
            File.AppendAllText(Location, Io.Json(this) + Environment.NewLine, Io.Utf);
        }
    }
    internal sealed class Blocker
    {
        public string name, path;
        public int pid;
        public long start;
        public override string ToString()
        {
            return name + " · PID " + pid + "  " + path;
        }
        public static Blocker Find(Choice item)
        {
            var targets = item.action.paths.ToList();
            if ((item.Group.kind == "app" || item.Group.kind == "browser") && item.Group.path != null)
                targets.Add(item.Group.path);
            if (item.action.target != "" && item.action.tool != "")
                targets.Add(item.action.target);
            int self = Process.GetCurrentProcess().Id;
            bool verified = false;
            try
            {
                using (var query = new ManagementObjectSearcher("SELECT ProcessId,Name,ExecutablePath,CommandLine FROM Win32_Process"))
                using (var set = query.Get())
                {
                    foreach (ManagementObject p in set)
                        using (p)
                        {
                            int id = Convert.ToInt32(p["ProcessId"]);
                            if (id == self)
                            {
                                verified = true;
                                continue;
                            }
                            if (id <= 4)
                                continue;
                            string name = Path.GetFileNameWithoutExtension(Convert.ToString(p["Name"]));
                            string exe = Convert.ToString(p["ExecutablePath"]), args = Convert.ToString(p["CommandLine"]);
                            bool block = name != "" && (F.Eq(name, item.action.owner) || item.action.tool != "" && item.action.tool != "ollama" && F.Eq(name, item.action.tool));
                            if (!block)
                                foreach (string path in targets)
                                {
                                    if (path == null || path.Length <= 3)
                                        continue;
                                    if (exe != "" && F.Inside(exe, path) || args != "" && args.IndexOf(path, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        block = true;
                                        break;
                                    }
                                }
                            if (block)
                            {
                                long start = 0;
                                try
                                {
                                    using (var proc = Process.GetProcessById(id))
                                        start = proc.StartTime.ToFileTimeUtc();
                                }
                                catch { }
                                return new Blocker { name = name, path = exe, pid = id, start = start };
                            }
                        }
                }
            }
            catch { verified = false; }
            if (!verified)
                throw new IOException(L.T("无法核实运行中的进程，已跳过。", "Cannot verify running processes."));
            return null;
        }
        public bool Close(bool force)
        {
            try
            {
                if (start == 0 || string.IsNullOrEmpty(path) || F.Inside(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ||
                   F.Eq(name, "DiskLens") || F.Eq(name, "smd"))
                    return false;
                using (var p = Process.GetProcessById(pid))
                {
                    if (p.StartTime.ToFileTimeUtc() != start || !F.Eq(p.MainModule.FileName, path) || p.SessionId != Process.GetCurrentProcess().SessionId || p.MainWindowHandle == IntPtr.Zero)
                        return false;
                    if (force)
                        p.Kill();
                    else
                        p.CloseMainWindow();
                    return p.WaitForExit(4500);
                }
            }
            catch { return false; }
        }
    }
    internal sealed class StopItem : Exception
    {
        public StopItem(string msg) : base(msg) { }
    }
    internal sealed class Executor
    {
        readonly Rules rules;
        readonly CancellationToken token;
        readonly string scope;
        readonly HashSet<string> changedDatabases = new HashSet<string>(Io.CI);
        public Func<Blocker, bool> Prompt = null;
        public Action<Choice, LogEntry> Signal = null;
        public readonly List<LogEntry> Log = new List<LogEntry>();
        // Record actual operations, including the part of a multi-file item
        // that completed before a later failure or cancellation.
        internal readonly HashSet<Node> Removed = new();
        internal readonly HashSet<string> Touched = new(Io.CI);
        internal bool ExternalChanges;
        public string LogWarning;
        public Executor(Rules rules, string path, CancellationToken token)
        {
            this.rules = rules;
            scope = Io.Full(path);
            this.token = token;
        }
        static string T(string z, string e)
        {
            return L.T(z, e);
        }
        static void Require(bool condition, string message)
        {
            if (!condition)
                throw new StopItem(message);
        }
        void Safe(string p)
        {
            Require(p.Length > 3 && F.Eq(p, Io.Full(p)) && F.Inside(p, scope) && !F.Eq(scope, p) && !F.Inside(AppDomain.CurrentDomain.BaseDirectory, p), T("目标超出范围或包含程序自身。", "Outside the selected scope or contains this program."));
            Require(!F.Inside(p, Io.Base) && !F.Inside(Io.Base, p) && !F.Inside(p, rules.Store), T("程序数据受保护", "Protected data"));
            foreach (string bad in new[]{rules.Home,rules.Local,rules.Roaming,F.Dir(rules.Local),F.Dir(rules.Home),rules.Local+@"\Programs",rules.Local+@"\Packages",
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)})
                Require(!F.Eq(p, bad), T("受保护的根目录", "Protected root"));
            Require(Win.Plain(F.Dir(p)), T("父目录已更换或包含链接", "Parent is missing or linked"));
            for (string path = p; path.Length > 3; path = F.Dir(path))
            {
                string leaf = F.Leaf(path);
                Require(!rules.Block(leaf, path) && !leaf.EndsWith(".") && !leaf.EndsWith(" ") && !leaf.EndsWith(".photolibrary", StringComparison.OrdinalIgnoreCase) &&
                  !leaf.EndsWith(".photoslibrary", StringComparison.OrdinalIgnoreCase) && !F.Eq(leaf, "Microsoft Outlook") && !F.Eq(leaf, "Credentials") && !F.Eq(leaf, "Keychains") &&
                  !F.Eq(leaf, "Windows Mail") && !F.Eq(leaf, "Crypto") && !F.Eq(leaf, ".git") && !F.Eq(leaf, ".ssh"), T("受保护路径", "Protected path") + " " + path);
            }
        }
        static void Match(Node n, string p, bool changed = false)
        {
            Win.Info v;
            Require(Io.Identity(p, out v) && v.Id == n.Id && v.Created == n.Created && (changed || v.Write == n.Write && (n.IsDir || v.Size == n.Logical)) &&
                ((v.Attr & 16) != 0) == n.IsDir && (v.Attr & (4 | 0x4000 | Win.Bypass)) == 0, T("文件已变化或受保护", "Changed or protected") + " " + p);
        }
        void Verify(Node n, bool database)
        {
            string p = n.Path;
            Safe(p);
            Match(n, p, database && changedDatabases.Contains(p));
            Require(!n.Incomplete, T("包含未扫描的项目或链接", "Unscanned or linked children"));
            Require(Runner.GitSafe(p, false), T("Git 跟踪或无法核实", "Tracked by Git or unable to verify"));
            foreach (var x in n.All())
            {
                token.ThrowIfCancellationRequested();
                Require(!F.Eq(x.Name, ".git") && !x.Skipped && !x.Denied, T("含受保护项目", "Protected child"));
                if (x.IsDir)
                {
                    // No disk walk to rediscover the plan. Check each approved
                    // directory against its recorded children before any mutation.
                    Match(x, x.Path);
                    var expected = x.Children.Select(y => y.Name).ToHashSet(StringComparer.Ordinal);
                    foreach (var entry in Directory.EnumerateFileSystemEntries(x.Path))
                    {
                        token.ThrowIfCancellationRequested();
                        Require(expected.Remove(F.Leaf(entry)), T("目录中有新文件，请重新核对。", "Directory contents changed."));
                    }
                    Require(expected.Count == 0, T("目录内容已变化。", "Directory contents changed."));
                    continue;
                }
                string file = x.Path;
                Match(x, file, database && changedDatabases.Contains(file));
                if (database)
                {
                    Win.Info info;
                    Require(Io.Identity(file, out info) && info.Links == 1, T("数据库存在其他硬链接", "Database has additional links"));
                    continue;
                }
                if (x.Flags % 2 == 1)
                    continue;
                using (var h = Win.CreateFileW(@"\\?\" + file, 0x10080, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero))
                    Require(!h.IsInvalid, T("正在使用或没有权限", "In use or access denied") + " " + file);
            }
        }
        // Never follow a reparse point or enumerate an unapproved child while removing an artifact.
        void Delete(Node n)
        {
            token.ThrowIfCancellationRequested();
            string p = n.Path;
            if (n.IsDir && n.Kids != null)
                foreach (var child in n.Kids)
                    Delete(child);
            if (!Win.Plain(F.Dir(p)))
                throw new IOException(T("父目录发生变化", "Parent path changed"));
            using (var h = Win.CreateFileW(@"\\?\" + p, 0x10080, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            {
                Win.Info v;
                var final = new StringBuilder(32767);
                Require(!h.IsInvalid && Win.GetFileInformationByHandle(h, out v) && v.Id == n.Id && v.Created == n.Created && (n.IsDir || v.Size == n.Logical && v.Write == n.Write)
                 && (v.Attr & (4 | Win.Bypass | 0x4000)) == 0 && Win.GetFinalPathNameByHandleW(h, final, 32767, 0) > 0 && F.Eq(final.ToString(), @"\\?\" + p), T("目标被占用或已更换", "Changed or in use") + " " + p);
                if (!Win.SetFileInformationByHandle(h, 4, new byte[] { 1, 0, 0, 0 }, 4))
                    throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message + " " + p);
            }
            if (n.Kids != null)
                Removed.ExceptWith(n.Kids);
            Removed.Add(n);
        }
        void RecycleNode(Node n)
        {
            Recycle.Move(n.Path, token);
            Removed.Add(n);
        }
        void EnvironmentNote(Node n, LogEntry log)
        {
            var cfg = n.Find("pyvenv.cfg");
            if (cfg == null || cfg.Logical > 65536)
                return;
            var lines = new List<string> { "# " + n.Path, File.ReadAllText(cfg.Path), "# packages" };
            // Build a freeze-style inventory from local metadata without executing project code.
            var site = n.Find(@"Lib\site-packages");
            if (site != null)
                foreach (var d in site.Children.Where(x => x.IsDir && x.Name.EndsWith(".dist-info", StringComparison.OrdinalIgnoreCase)))
                {
                    var meta = d.Find("METADATA");
                    if (meta == null || meta.Skipped)
                        continue;
                    string name = null, version = null;
                    foreach (string line in File.ReadLines(meta.Path).Take(50))
                    {
                        if (line.StartsWith("Name: "))
                            name = line.Substring(6);
                        if (line.StartsWith("Version: "))
                            version = line.Substring(9);
                        if (name != null && version != null)
                            break;
                    }
                    if (name != null && version != null)
                        lines.Add(name + "==" + version);
                }
            string note = F.Join(Io.Base, @"environments\" + Io.Key(n.Path) + "-" + Io.Now + ".txt");
            Io.Atomic(note, f => { byte[] b = Io.Utf.GetBytes(string.Join(Environment.NewLine, lines)); f.Write(b, 0, b.Length); });
            log.restore += (log.restore == null ? "" : " · ") + note;
        }
        void Running(Choice c)
        {
            for (int i = 0; i < 12; i++)
            {
                token.ThrowIfCancellationRequested();
                var blocker = Blocker.Find(c);
                if (blocker == null)
                    return;
                if (Prompt == null || !Prompt(blocker))
                    throw new StopItem(T("正在使用 ", "In use by ") + blocker.ToString());
            }
            throw new StopItem(T("仍有进程占用", "Still in use"));
        }
        void Uninstall(Choice c)
        {
            var a = c.action;
            if (a.profile == "portable")
            {
                foreach (var n in c.Nodes)
                {
                    Match(n, n.Path);
                    RecycleNode(n);
                }
                return;
            }
            var app = Install.All().FirstOrDefault(x => F.Eq(x.RegistryPath, a.product));
            Require(app != null && app.Method() == a.profile && Io.Key(app.Uninstall) == a.target, T("卸载信息已变化", "Registration changed"));
            string exe, args = "";
            if (a.profile == "msi")
            {
                exe = F.Join(Environment.SystemDirectory, "msiexec.exe");
                args = "/x " + System.Text.RegularExpressions.Regex.Match(app.Uninstall, @"\{[a-fA-F0-9-]{36}\}").Value;
            }
            else
            {
                Require(a.profile == "native" && Win.Plain(app.Folder), T("请使用系统设置", "Use Windows Settings"));
                exe = Install.Exe(app.Uninstall);
                Win.Info v;
                Require(Io.Identity(exe, out v) && F.Inside(exe, app.Folder), T("卸载程序不可用", "Uninstaller unavailable"));
            }
            ExternalChanges = true;
            Touched.UnionWith(c.action.paths);
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = F.Dir(exe) }))
            {
                if (p == null)
                    throw new IOException("No uninstaller");
                while (!p.WaitForExit(200))
                    token.ThrowIfCancellationRequested();
                Require(p.ExitCode == 0 || p.ExitCode == 3010, T("卸载未完成", "Uninstaller did not finish"));
            }
            Require(!Install.All().Any(x => F.Eq(x.RegistryPath, a.product)), T("卸载仍在进行，未移除关联数据。", "Uninstall pending. User data retained."));
            foreach (var n in c.Nodes.Where(x => !F.Eq(x.Path, app.Folder) && Directory.Exists(x.Path)))
            {
                Verify(n, false);
                RecycleNode(n);
            }
        }
        Catalog current;
        void Perform(Choice c, LogEntry log)
        {
            Require(c.Enabled && c.Nodes != null, T("项目不可执行", "Item not actionable"));
            var a = c.action;
            if (a.op == "stage")
            {
                var result = new Vault(rules).Apply(c.Staging, Operation.Stage, null);
                Touched.UnionWith(result.ChangedPaths);
                log.message = result.Summary;
                if (result.Done == 0)
                    throw new StopItem(log.message);
                return;
            }
            bool database = a.op == "erase" && a.profile != "tabs";
            if (a.op == "uninstall")
                Require(!string.IsNullOrEmpty(a.product), T("应用身份缺失", "Missing application identity"));
            if (a.op != "tool" && a.op != "uninstall")
                Require(c.Nodes.Count > 0, T("没有目标", "No targets"));
            Running(c);
            if (c.Group.kind == "project")
            {
                Require(c.Group.Main != null && Win.Plain(c.Group.path), T("项目路径已变化。", "Project path changed."));
                foreach (var file in c.Group.Main.Children.Where(x => !x.IsDir && !x.Skipped && !x.Denied))
                    Match(file, file.Path);
                foreach (var n in c.Nodes.Where(n => n.IsDir && n.Name.ToLowerInvariant() is "dist" or "out" or "build" or "obj"))
                    Require(Runner.GitSafe(n.Path, true), T("目录已不再被 Git 忽略。", "No longer Git ignored."));
            }
            if (c.Layers != null)
                foreach (var layer in c.Layers)
                    Match(layer, layer.Path);
            foreach (var n in c.Nodes)
            {
                if (a.op == "uninstall" && a.profile != "portable" && F.Eq(n.Path, c.Group.path))
                {
                    Safe(n.Path);
                    Match(n, n.Path);
                    continue;
                }
                Verify(n, database);
            }
            if (a.profile == "venv" || a.profile == "combined")
                foreach (var n in c.Nodes)
                    EnvironmentNote(n, log);
            token.ThrowIfCancellationRequested();
            switch (a.op)
            {
                case "delete":
                    if (c.Group.kind == "media")
                    {
                        var video = c.Group == null ? null : current.Tree.Find(a.target);
                        Require(video != null && a.stamps.Last() == video.Mark(), T("关联成片不可用", "Matching video missing"));
                        Match(video, video.Path);
                    }
                    foreach (var n in c.Nodes)
                        Delete(n);
                    break;
                case "trash":
                    foreach (var n in c.Nodes)
                    {
                        Match(n, n.Path);
                        RecycleNode(n);
                    }
                    break;
                case "uninstall":
                    Uninstall(c);
                    break;
                case "tool":
                    if (a.profile == "combined")
                        foreach (var n in c.Nodes.Where(x => !F.Eq(x.Path, a.target)))
                            Delete(n);
                    ExternalChanges = true;
                    Touched.UnionWith(a.paths);
                    if (c.Layers != null)
                        Touched.UnionWith(c.Layers.Select(l => l.Path));
                    Tools.Execute(c, token);
                    break;
                case "erase":
                    if (a.profile == "tabs")
                    {
                        foreach (var n in c.Nodes)
                            Delete(n);
                        break;
                    }
                    foreach (var n in c.Nodes)
                    {
                        token.ThrowIfCancellationRequested();
                        Touched.Add(n.Path);
                        BrowserStore.Clear(n.Path, n == c.Nodes[0] ? a.profile : "sites");
                        changedDatabases.Add(n.Path);
                    }
                    break;
                default:
                    throw new StopItem("Unsupported operation");
            }
        }
        public void Run(IEnumerable<Choice> chosen, Catalog fresh)
        {
            Require(fresh.Tree != null && F.Eq(scope, fresh.root) && fresh.key == Io.VolKey(scope), T("磁盘身份已改变", "Volume changed"));
            current = fresh;
            var map = fresh.Items.ToDictionary(i => i.id);
            foreach (var old in chosen)
            {
                if (token.IsCancellationRequested)
                    break;
                var e = new LogEntry
                {
                    createdAt = Io.Now,
                    number = old.number,
                    id = old.id,
                    title = old.label,
                    group = old.Group.path,
                    path = old.path,
                    kind = old.Group.kind,
                    method = old.action.Description(),
                    before = Io.Free(scope),
                    restore = old.restore
                };
                if (Signal != null)
                    Signal(old, null);
                try
                {
                    Choice c;
                    Require(map.TryGetValue(old.id, out c) && c.Enabled && old.Signature() == c.Signature(), T("清单与当前磁盘状态不一致，请重新扫描。", "Plan changed. Rescan first."));
                    Require(!old.preselected || c.preselected, T("项目活动状态已变化，请重新核对。", "The suggestion changed. Review the current plan."));
                    Perform(c, e);
                    e.result = "done";
                    if (c.tier == 2 || c.action.op == "stage")
                        e.trash = c.estimate;
                }
                catch (StopItem skip) { e.result = "skipped"; e.message = skip.Message; }
                catch (OperationCanceledException) { e.result = "stopped"; e.message = T("已停止，已完成的步骤仍然生效。", "Stopped. Completed steps remain in effect."); }
                catch (Exception ex) { e.result = "failed"; e.message = ex.Message; }
                e.after = Io.Free(scope);
                e.freed = e.after < 0 || e.before < 0 ? 0 : Math.Max(0, e.after - e.before);
                Log.Add(e);
                try { e.Save(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    LogWarning = T("日志写入失败，后续操作已停止。", "Could not save the journal. Remaining actions stopped. ") + error.Message;
                }
                if (Signal != null)
                    Signal(old, e);
                if (token.IsCancellationRequested || LogWarning != null)
                    break;
            }
        }
    }
}
