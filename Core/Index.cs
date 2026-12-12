using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DiskLens
{
    internal static class L
    {
        public static bool En = false;
        public static string T(string zh, string en)
        {
            return En ? en : zh;
        }
        public static string Cat(string key)
        {
            switch (key)
            {
                case "project":
                    return T("项目", "Projects");
                case "media":
                    return T("作品", "Media");
                case "devCache":
                    return T("开发缓存", "Dev caches");
                case "model":
                    return T("模型", "Models");
                case "app":
                    return T("应用", "Apps");
                case "appData":
                    return T("应用数据", "App data");
                case "system":
                    return T("系统", "System");
                case "largeFile":
                    return T("大文件", "Large files");
                case "browser":
                    return T("浏览器", "Browsers");
                case "game":
                    return T("游戏资源", "Games");
                case "codex":
                    return T("AI 工作区", "AI workspace");
                case "other":
                    return T("其他", "Other");
                default:
                    return key;
            }
        }
        public static string Color(string k)
        {
            switch (k)
            {
                case "project":
                    return "#4A7BF5";
                case "media":
                    return "#F3A347";
                case "devCache":
                    return "#21A989";
                case "model":
                    return "#9961D9";
                case "app":
                    return "#428EA8";
                case "appData":
                    return "#BC7A5B";
                case "browser":
                    return "#0DA4BD";
                case "largeFile":
                    return "#667B99";
                case "system":
                    return "#7C8894";
                case "codex":
                    return "#129A9E";
                case "game":
                    return "#D56590";
                default:
                    return "#ABBACB";
            }
        }
    }
    internal static class Io
    {
        public static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
        public static readonly UTF8Encoding Utf = new UTF8Encoding(false);
        public static readonly string Os = Path.GetPathRoot(Environment.SystemDirectory);
        public static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static string Base = Local + @"\DiskLens\State";
        public static string Key(string str)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Utf.GetBytes(str.ToUpperInvariant())), 0, 14).Replace("-", "").ToLowerInvariant();
        }
        public static long Now
        {
            get
            {
                return (DateTime.UtcNow.Ticks - 621355968000000000L) / 10000000L;
            }
        }
        public static long Unix(long fileTime)
        {
            return Math.Max(0, fileTime / 10000000L - 11644473600L);
        }
        public static string Date(long unix)
        {
            return unix < 0 || unix > 253402300799 ? "—" : unix == 0 ? "—" : F.Date((unix + 11644473600L) * 10000000L);
        }
        public static int Age(long unix)
        {
            return unix <= 0 ? 0 : (int)Math.Max(0, (Now - unix) / 86400L);
        }
        public static string Full(string p)
        {
            if (p == "~")
                p = Home;
            if (p.StartsWith(@"~\") || p.StartsWith("~/"))
                p = Home + p.Substring(1);
            if (p.Length == 2 && p[1] == ':')
                p += @"\";
            return F.Root(Path.GetFullPath(p));
        }
        static readonly JsonSerializerOptions JsonSettings = new() { IncludeFields = true, MaxDepth = 80, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        public static string Json(object v)
        {
            return JsonSerializer.Serialize(v, JsonSettings);
        }
        public static T Parse<T>(string json)
        {
            return JsonSerializer.Deserialize<T>(json, JsonSettings);
        }
        public static T Load<T>(string file) where T : class
        {
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length > 128 * 1024 * 1024)
                    return null;
                return Parse<T>(File.ReadAllText(file, Utf));
            }
            catch { return null; }
        }
        public static void Save(string file, object data)
        {
            string s = Json(data);
            Atomic(file, f => { byte[] b = Utf.GetBytes(s); f.Write(b, 0, b.Length); });
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileExW(string from, string to, uint flags);
        public static void Atomic(string path, Action<FileStream> writer)
        {
            string dir = Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            if (!Win.Plain(dir))
                throw new IOException(L.T("索引路径包含链接。", "Linked storage directory."));
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072))
                    writer(f);
                for (int i = 0; ; i++)
                {
                    if (MoveFileExW(@"\\?\" + tmp, @"\\?\" + path, 9))
                        break;
                    int code = Marshal.GetLastWin32Error();
                    if (i >= 4)
                        throw new IOException(Path.GetFileName(path) + " · " + new System.ComponentModel.Win32Exception(code).Message);
                    Thread.Sleep(25 * (i + 1));
                }
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        public static long Free(string p)
        {
            try
            {
                return new DriveInfo(p.Substring(0, 1)).AvailableFreeSpace;
            }
            catch { return -1; }
        }
        public static bool Identity(string path, out Win.Info inf)
        {
            using (var h = Win.CreateFileW(@"\\?\" + path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            {
                inf = new Win.Info();
                return !h.IsInvalid && Win.GetFileInformationByHandle(h, out inf) && (inf.Attr & Win.Bypass) == 0;
            }
        }
        public static string VolKey(string p)
        {
            Win.Info info;
            if (!Identity(p, out info))
                throw new IOException(L.T("路径不可访问", "Cannot access path") + "  " + p);
            return info.Serial.ToString("x8") + "-" + Key(p);
        }
        public static IEnumerable<DriveInfo> Drives()
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                bool ok = false;
                try
                {
                    ok = (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady && d.TotalSize > 0;
                }
                catch { }
                if (ok)
                    yield return d;
            }
        }
    }
    internal sealed class Node
    {
        public Node Parent;
        public string Name;
        public List<Node> Kids;
        public long Id, Allocated, Logical, Write, Created;
        public long Size, Newest, Files;
        public uint Flags;
        public bool Skipped, Denied, Shared, Incomplete;
        public string Category;
        public bool IsDir
        {
            get
            {
                return (Flags & 16) != 0;
            }
        }
        public string Path
        {
            get
            {
                return Parent == null ? Name : F.Join(Parent.Path, Name);
            }
        }
        public string Ext
        {
            get
            {
                return F.Ext(Name);
            }
        }
        public long Modified
        {
            get
            {
                return Io.Unix(Newest);
            }
        }
        public IEnumerable<Node> Children
        {
            get
            {
                return Kids ?? Enumerable.Empty<Node>();
            }
        }
        public bool Inside(Node n)
        {
            for (var p = this; p != null; p = p.Parent)
                if (p == n)
                    return true;
            return false;
        }
        public Node Child(string name)
        {
            if (Kids != null)
                foreach (var k in Kids)
                    if (F.Eq(k.Name, name))
                        return k;
            return null;
        }
        public Node Find(string suffix)
        {
            var n = this;
            foreach (string s in suffix.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                n = n.Child(s);
                if (n == null || n.Skipped)
                    return null;
            }
            return n;
        }
        public bool Has(params string[] names)
        {
            if (Kids != null)
                foreach (var c in Kids)
                    foreach (var name in names)
                        if (F.Eq(c.Name, name))
                            return true;
            return false;
        }
        public IEnumerable<Node> All()
        {
            Stack<Node> stack = new Stack<Node>();
            stack.Push(this);
            while (stack.Count > 0)
            {
                Node n = stack.Pop();
                yield return n;
                if (n.Kids != null)
                    for (int i = n.Kids.Count - 1; i >= 0; i--)
                        stack.Push(n.Kids[i]);
            }
        }
        public IEnumerable<Node> Dirs()
        {
            return All().Where(c => c.IsDir && !c.Skipped && !c.Denied);
        }
        internal Node Copy(Node parent, CancellationToken token)
        {
            var result = (Node)MemberwiseClone();
            result.Parent = parent;
            if (Kids == null)
                return result;
            token.ThrowIfCancellationRequested();
            result.Kids = new List<Node>(Kids.Count);
            foreach (var child in Kids)
                result.Kids.Add(child.Copy(result, token));
            return result;
        }
        public string Kind
        {
            get
            {
                for (Node i = this; i != null; i = i.Parent)
                    if (i.Category != null)
                        return i.Category;
                return "other";
            }
        }
        public string Mark()
        {
            // Include each descendant, independent of the enumeration order.
            long stamp = 0;
            if (IsDir)
                unchecked
                {
                    foreach (var n in All())
                    {
                        long hash = n.Id;
                        hash = hash * 397 ^ n.Created;
                        hash = hash * 397 ^ n.Write;
                        hash = hash * 397 ^ n.Logical;
                        hash = hash * 397 ^ n.Flags;
                        hash = hash * 397 ^ (n.Parent == null ? 0 : n.Parent.Id);
                        foreach (var ch in n.Name)
                            hash = hash * 397 ^ ch;
                        stamp += hash;
                    }
                }
            return string.Join("/", Id, Created, Write, Newest, Logical, Size, Files, Flags, stamp);
        }
    }
    internal sealed class DiskTree
    {
        public Node Root;
        public string Location, Key, FileSystem;
        public long Folders, Files, Bytes, Skipped, Denied, Duplicates, Stamp, Capacity, Free;
        public double Seconds;
        public bool Cached, External;
        public List<string> Errors = new List<string>();
        public volatile string Current;
        public readonly Rules Rules;
        internal Dictionary<long, List<Node>> Shared = new Dictionary<long, List<Node>>();
        public DiskTree(Rules r)
        {
            Rules = r;
        }
        // Share immutable strings, keeping the graph displayed by the UI unchanged.
        public DiskTree ForPatch(CancellationToken token)
        {
            var copy = new DiskTree(Rules);
            copy.Init(Location);
            if (copy.Key != Key || !Io.Identity(Location, out var current) ||
                current.Id != Root.Id || current.Created != Root.Created)
                throw new IOException(L.T("卷或根目录已变化，请重新扫描。", "Volume or root changed. Rescan."));
            copy.Root = Root.Copy(null, token);
            return copy;
        }
        public string IndexFile
        {
            get
            {
                return F.Join(Io.Base, "index-" + Key + ".bin");
            }
        }
        public string ReportFile
        {
            get
            {
                return F.Join(Io.Base, "report-" + Key + ".json");
            }
        }
        public Node Find(string p)
        {
            if (string.IsNullOrEmpty(p) || Root == null || !F.Inside(p, Location))
                return null;
            return Root.Find(p.Substring(Location.Length));
        }
        public void Init(string root)
        {
            Location = Io.Full(root);
            if (!Win.Plain(Location))
                throw new IOException(L.T("路径不可用或包含链接。", "Folder unavailable or linked."));
            for (string d = Location; d.Length > 3; d = F.Dir(d))
                if (Block(d))
                    throw new IOException(L.T("受保护目录", "Protected path") + "  " + d);
            var drive = new DriveInfo(Location.Substring(0, 1));
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
                throw new IOException(L.T("只支持本地磁盘", "Local disks only"));
            External = drive.DriveType == DriveType.Removable || DeviceInfo.IsUsb(Location);
            FileSystem = drive.DriveFormat;
            Capacity = drive.TotalSize;
            Free = drive.AvailableFreeSpace;
            Key = Io.VolKey(Location);
        }
        public bool Block(string p)
        {
            return F.Eq(p, Io.Base) || Rules.Block(F.Leaf(p), p) || F.Eq(p, Rules.Home + @"\AppData\Roaming\Microsoft\Credentials") ||
                   F.Eq(p, Rules.Home + @"\AppData\Local\Microsoft\Credentials") || F.Eq(p, Rules.Home + @"\AppData\Roaming\Microsoft\Protect");
        }
        private class Job
        {
            public Node N; public string Path; public int Depth;
        }
        private void Missing(Node n, string p, bool denied)
        {
            n.Denied = denied;
            n.Skipped = !denied;
            if (denied)
                Interlocked.Increment(ref Denied);
            else
                Interlocked.Increment(ref Skipped);
            if (Errors.Count < 100)
                lock (Errors)
                    if (Errors.Count < 100)
                        Errors.Add((denied ? "!  " : "–  ") + p);
        }
        // Win32 FILE_ID_BOTH_DIR_INFO stores names inline after a fixed 104-byte header.
        unsafe void Enumerate(Job j, byte[] data, Action<Job> add, CancellationToken cancel)
        {
            Node folder = j.N;
            if (j.Depth >= 240 || j.Path.Length > 32000)
            {
                Missing(folder, j.Path, true);
                return;
            }
            if ((Interlocked.Increment(ref Folders) & 127) == 1)
                Current = j.Path;
            using (var h = Win.OpenDir(j.Path))
            {
                Win.Info info;
                if (h.IsInvalid || !Win.GetFileInformationByHandle(h, out info) || (info.Attr & Win.Bypass) != 0 || (info.Attr & 16) == 0)
                {
                    Missing(folder, j.Path, true);
                    return;
                }
                folder.Id = info.Id;
                folder.Write = info.Write;
                folder.Created = info.Created;
                folder.Flags = info.Attr;
                var nodes = folder.Kids = new List<Node>();
                long bytes = 0, files = 0;
                fixed (byte* ptr = data)
                    while (true)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!Win.GetFileInformationByHandleEx(h, 10, ptr, data.Length))
                        {
                            int error = Marshal.GetLastWin32Error();
                            if (error != 18 && error != 38)
                                Missing(folder, j.Path, true);
                            break;
                        }
                        for (int pos = 0; pos <= data.Length - 104;)
                        {
                            byte* v = ptr + pos;
                            int next = *(int*)v, len = *(int*)(v + 60);
                            if (len < 2 || (len & 1) != 0 || len > data.Length - 104 - pos)
                            {
                                Missing(folder, j.Path, true);
                                break;
                            }
                            string name = new string((char*)(v + 104), 0, len / 2);
                            pos = next > 0 && next <= data.Length - pos ? pos + next : data.Length;
                            if (name == "." || name == "..")
                                continue;
                            var n = new Node { Parent = folder, Name = name, Flags = *(uint*)(v + 56), Id = *(long*)(v + 96), Write = *(long*)(v + 24), Created = *(long*)(v + 8) };
                            nodes.Add(n);
                            if ((n.Flags & Win.Bypass) != 0 || name.EndsWith(".") || name.EndsWith(" ") || F.Eq(name, ".git"))
                            {
                                Missing(n, F.Join(j.Path, name), false);
                                continue;
                            }
                            if (n.IsDir)
                            {
                                string path = F.Join(j.Path, name);
                                if (Block(path))
                                {
                                    Missing(n, path, false);
                                    continue;
                                }
                                add(new Job { N = n, Path = path, Depth = j.Depth + 1 });
                            }
                            else
                            {
                                n.Allocated = *(long*)(v + 48);
                                n.Logical = *(long*)(v + 40);
                                if (n.Allocated < 0 || n.Logical < 0)
                                {
                                    n.Logical = n.Allocated = 0;
                                    Missing(n, F.Join(j.Path, name), true);
                                    continue;
                                }
                                files++;
                                bytes += n.Allocated;
                            }
                        }
                    }
                Interlocked.Add(ref Files, files);
                Interlocked.Add(ref Bytes, bytes);
            }
        }
        public DiskTree Scan(string path, int threads, CancellationToken cancel)
        {
            var watch = Stopwatch.StartNew();
            Init(path);
            Root = new Node { Name = Location, Flags = 16 };
            Stamp = Io.Now;
            threads = threads <= 0 ? Math.Min(12, Math.Max(Environment.ProcessorCount, 2)) : Math.Min(64, threads);
            using (var q = new BlockingCollection<Job>())
            {
                int pending = 1;
                q.Add(new Job { Path = Location, N = Root });
                var work = new Thread[threads];
                Exception failure = null;
                for (int i = 0; i < threads; i++)
                {
                    work[i] = new Thread(delegate ()
                    {
                        try
                        {
                            var buf = new byte[65536];
                            foreach (var j in q.GetConsumingEnumerable(cancel))
                            {
                                try
                                {
                                    Enumerate(j, buf, k => { Interlocked.Increment(ref pending); q.Add(k); }, cancel);
                                }
                                finally { if (Interlocked.Decrement(ref pending) == 0) q.CompleteAdding(); }
                            }
                        }
                        catch (Exception e) { Interlocked.CompareExchange(ref failure, e, null); q.CompleteAdding(); }
                    })
                    {
                        IsBackground = true,
                        Name = "DiskLens index " + i
                    };
                    work[i].Start();
                }
                foreach (var t in work)
                    t.Join();
                cancel.ThrowIfCancellationRequested();
                if (failure != null)
                    throw failure;
            }
            if (Root.Denied)
                throw new IOException(L.T("无法读取目录", "Cannot enumerate directory") + " " + Location);
            Recompute(cancel);
            Seconds = watch.Elapsed.TotalSeconds;
            return this;
        }
        public void Recompute(CancellationToken token)
        {
            Shared.Clear();
            Duplicates = 0;
            var seen = new Dictionary<long, Node>();
            Sum(Root, seen, token);
            Bytes = Root.Size;
            Files = Root.Files;
            foreach (var list in Shared.Values)
                foreach (var n in list)
                    for (var p = n; p != null && !p.Shared; p = p.Parent)
                        p.Shared = true;
        }
        void Sum(Node n, Dictionary<long, Node> seen, CancellationToken token)
        {
            n.Shared = false;
            n.Incomplete = n.Skipped || n.Denied;
            n.Newest = n.Write;
            if (!n.IsDir)
            {
                n.Files = n.Incomplete ? 0 : 1;
                n.Size = n.Allocated;
                if (n.Id == 0 || n.Incomplete || !F.Eq(FileSystem, "NTFS"))
                    return;
                Node old;
                if (!seen.TryGetValue(n.Id, out old))
                {
                    seen[n.Id] = n;
                    return;
                }
                List<Node> links;
                if (!Shared.TryGetValue(n.Id, out links))
                    Shared[n.Id] = links = new List<Node> { old };
                links.Add(n);
                n.Size = 0;
                Duplicates++;
                return;
            }
            token.ThrowIfCancellationRequested();
            n.Logical = n.Files = n.Size = 0;
            if (n.Kids == null)
                return;
            foreach (var c in n.Kids)
            {
                Sum(c, seen, token);
                n.Size += c.Size;
                n.Files += c.Files;
                n.Logical += c.Logical;
                n.Newest = Math.Max(n.Newest, c.Newest);
                n.Incomplete |= c.Incomplete;
            }
        }
        // Patch only changed subtrees. Replacement is performed on a detached tree before publishing.
        public void Patch(IEnumerable<string> paths, int threads, CancellationToken token)
        {
            var todo = new HashSet<Node>();
            foreach (string path in paths)
            {
                if (!F.Inside(path, Location))
                    continue;
                var p = path;
                Node dir = Find(p);
                while ((dir == null || !dir.IsDir || dir.Skipped || dir.Denied || !Directory.Exists(p)) && p.Length > Location.Length)
                {
                    p = F.Dir(p);
                    dir = Find(p);
                }
                if (dir != null)
                    todo.Add(dir);
            }
            foreach (var n in todo.Where(x => !todo.Any(a => x != a && x.Inside(a))).ToArray())
            {
                token.ThrowIfCancellationRequested();
                var branch = new DiskTree(Rules).Scan(n.Path, threads, token);
                if (n.Parent == null)
                {
                    Root = branch.Root;
                }
                else
                {
                    branch.Root.Parent = n.Parent;
                    branch.Root.Name = n.Name;
                    n.Parent.Kids[n.Parent.Kids.IndexOf(n)] = branch.Root;
                }
            }
            Recompute(token);
            Errors.Clear();
            Folders = Skipped = Denied = 0;
            foreach (var n in Root.All())
            {
                if (n.IsDir && !n.Skipped)
                    Folders++;
                if (n.Skipped)
                    Skipped++;
                if (n.Denied)
                    Denied++;
                if (Errors.Count < 100 && (n.Denied || n.Skipped))
                    Errors.Add((n.Denied ? "!  " : "–  ") + n.Path);
            }
            Free = Io.Free(Location);
            Stamp = Io.Now;
            Cached = false;
        }
        public void Save()
        {
            Io.Atomic(IndexFile, f =>
            {
                using (var z = new DeflateStream(f, CompressionLevel.Fastest, true))
                using (var w = new BinaryWriter(new BufferedStream(z, 262144), Io.Utf))
                {
                    w.Write(0x534d4404);
                    w.Write(Key);
                    w.Write(Stamp);
                    w.Write(Seconds);
                    w.Write(Folders);
                    w.Write(Denied);
                    w.Write(Skipped);
                    w.Write(Errors.Count);
                    foreach (var s in Errors)
                        w.Write(s);
                    WriteNode(w, Root);
                }
            });
        }
        void WriteNode(BinaryWriter w, Node n)
        {
            w.Write(n.Name);
            w.Write(n.Flags);
            w.Write(n.Id);
            w.Write(n.Created);
            w.Write(n.Write);
            w.Write(n.Skipped);
            w.Write(n.Denied);
            if (!n.IsDir)
            {
                w.Write(n.Allocated);
                w.Write(n.Logical);
                return;
            }
            w.Write(n.Kids == null ? 0 : n.Kids.Count);
            if (n.Kids != null)
                foreach (var c in n.Kids)
                    WriteNode(w, c);
        }
        Node ReadNode(BinaryReader r, Node parent, int depth)
        {
            if (depth > 242)
                throw new InvalidDataException();
            string name = r.ReadString();
            if (parent == null ? !F.Eq(name, Location) : name.Length == 0 || name.Length > 512 || name == "." || name == ".." || name.IndexOfAny(Invalid) >= 0)
                throw new InvalidDataException();
            var n = new Node { Name = name, Parent = parent, Flags = r.ReadUInt32(), Id = r.ReadInt64(), Created = r.ReadInt64(), Write = r.ReadInt64(), Skipped = r.ReadBoolean(), Denied = r.ReadBoolean() };
            if (!n.IsDir)
            {
                n.Allocated = r.ReadInt64();
                n.Logical = r.ReadInt64();
                return n;
            }
            int count = r.ReadInt32();
            if (count < 0 || count > 8000000)
                throw new InvalidDataException();
            n.Kids = new List<Node>(Math.Min(8192, count));
            for (int i = 0; i < count; i++)
                n.Kids.Add(ReadNode(r, n, depth + 1));
            return n;
        }
        static readonly char[] Invalid = { '/', '\\', ':', '\0' };
        public bool Load(string path, CancellationToken token)
        {
            try
            {
                Init(path);
                using (var stream = new FileStream(IndexFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 131072))
                using (var z = new DeflateStream(stream, CompressionMode.Decompress))
                using (var r = new BinaryReader(new BufferedStream(z, 262144), Io.Utf))
                {
                    if (r.ReadInt32() != 0x534d4404 || r.ReadString() != Key)
                        return false;
                    Stamp = r.ReadInt64();
                    Seconds = r.ReadDouble();
                    Folders = r.ReadInt64();
                    Denied = r.ReadInt64();
                    Skipped = r.ReadInt64();
                    int count = r.ReadInt32();
                    if (count < 0 || count > 100)
                        return false;
                    for (int i = 0; i < count; i++)
                        Errors.Add(r.ReadString());
                    Root = ReadNode(r, null, 0);
                }
                Win.Info cur;
                if (!Io.Identity(path, out cur) || Root.Id != cur.Id || Root.Created != cur.Created)
                    return false;
                Recompute(token);
                Cached = true;
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch { return false; }
        }
    }
}
