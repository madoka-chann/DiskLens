using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace DiskLens
{
    // Non-elevated NTFS change journal if the volume grants access. No journal is created or modified.
    internal static class Changes
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inLength, byte[] output, int outLength, out int returned, IntPtr overlapped);
        [StructLayout(LayoutKind.Sequential)]
        struct FileId
        {
            public int Size, Type;
            public long Id, High;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeFileHandle OpenFileById(SafeFileHandle hint, ref FileId id, uint access, uint share, IntPtr security, uint flags);
        static string ResolveName(SafeFileHandle hint, long id, string parent)
        {
            var key = new FileId { Size = Marshal.SizeOf<FileId>(), Id = id };
            using var file = OpenFileById(hint, ref key, 0x80, 7, IntPtr.Zero, 0x02200000);
            if (file.IsInvalid)
                return null;
            var output = new StringBuilder(512);
            uint count = Win.GetFinalPathNameByHandleW(file, output, (uint)output.Capacity, 0);
            if (count >= output.Capacity && count < 32768)
            {
                output.EnsureCapacity((int)count + 1);
                count = Win.GetFinalPathNameByHandleW(file, output, (uint)output.Capacity, 0);
            }
            if (count == 0 || count >= output.Capacity)
                return null;
            var path = output.ToString();
            if (!path.StartsWith(@"\\?\") || !F.Eq(F.Dir(path.Substring(4)), parent))
                return null;
            return F.Leaf(path);
        }
        static SafeFileHandle Open(string root)
        {
            return Win.CreateFileW(@"\\?\" + root.Substring(0, 3), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        }
        public static long[] Cursor(string root)
        {
            using (var h = Open(root))
            {
                int read;
                var data = new byte[128];
                if (h.IsInvalid || !DeviceIoControl(h, 0x900f4, null, 0, data, data.Length, out read, IntPtr.Zero) || read < 32)
                    return null;
                return new[] { BitConverter.ToInt64(data, 0), BitConverter.ToInt64(data, 16), BitConverter.ToInt64(data, 8) };
            }
        }
        public static HashSet<string> Since(DiskTree t, long[] old, long[] now, CancellationToken token)
        {
            if (old == null || now == null || old.Length < 2 || old[0] != now[0] || old[1] < now[2] || old[1] > now[1])
                return null;
            var paths = new HashSet<string>(Io.CI);
            if (now[1] == old[1])
                return paths;
            var dirs = t.Root.Dirs().GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());
            var newDirs = new Dictionary<long, string>();
            using (var h = Open(t.Location))
            {
                if (h.IsInvalid)
                    return null;
                long start = old[1];
                var input = new byte[48];
                var data = new byte[262144];
                Buffer.BlockCopy(BitConverter.GetBytes(0x8000B3FFu), 0, input, 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(now[0]), 0, input, 32, 8);
                input[40] = input[42] = 2;
                int pages = 0, lookups = 0;
                var resolved = new Dictionary<(long, long), string>();
                while (start < now[1])
                {
                    token.ThrowIfCancellationRequested();
                    int length;
                    if (++pages > 256)
                        return null;
                    Buffer.BlockCopy(BitConverter.GetBytes(start), 0, input, 0, 8);
                    if (!DeviceIoControl(h, 0x903ab, input, 48, data, data.Length, out length, IntPtr.Zero) || length < 8)
                    {
                        System.Diagnostics.Trace.WriteLine("journal " + Marshal.GetLastWin32Error());
                        return null;
                    }
                    long next = BitConverter.ToInt64(data, 0);
                    if (next <= start)
                        return null;
                    start = next;
                    for (int off = 8; off < length;)
                    {
                        if (length - off < 60 || BitConverter.ToUInt16(data, off + 4) != 2)
                            return null;
                        int len = BitConverter.ToInt32(data, off), size = BitConverter.ToUInt16(data, off + 56), index = BitConverter.ToUInt16(data, off + 58);
                        if (len < 60 || off + len > length || size > 0 && (index < 60 || index + size > len))
                            return null;
                        long parentId = BitConverter.ToInt64(data, off + 16);
                        if (newDirs.TryGetValue(parentId, out var parentPath) || dirs.TryGetValue(parentId, out _))
                        {
                            parentPath ??= dirs[parentId].Path;
                            if ((size & 1) != 0)
                                return null;
                            long id = BitConverter.ToInt64(data, off + 8);
                            string file;
                            if (size == 0)
                            {
                                // A restricted journal can omit names. Check prior links
                                // and resolve the exact file by ID, never enumerate the parent.
                                if (dirs.TryGetValue(parentId, out var existing))
                                    foreach (var child in existing.Children.Where(c => c.Id == id && !c.Skipped))
                                        paths.Add(child.Path);
                                if (!resolved.TryGetValue((parentId, id), out file))
                                {
                                    if (++lookups > 4096)
                                        return null;
                                    resolved[(parentId, id)] = file = ResolveName(h, id, parentPath);
                                }
                                if (file == null)
                                {
                                    if ((BitConverter.ToUInt32(data, off + 40) & 0x1200) == 0)
                                        t.NeedsReview = true;
                                    off += len;
                                    continue;
                                }
                            }
                            else
                                file = Encoding.Unicode.GetString(data, off + index, size);
                            if (file is "." or ".." || file.IndexOfAny(['\\', '/', ':', '\0']) >= 0)
                                return null;
                            string path = F.Join(parentPath, file);
                            if (!t.Block(path) && !F.Inside(path, Io.Base))
                            {
                                paths.Add(path);
                                if ((BitConverter.ToUInt32(data, off + 52) & 16) != 0)
                                    newDirs[id] = path;
                            }
                            if (paths.Count > 8192)
                                return null;
                        }
                        off += len;
                    }
                }
            }
            return paths;
        }
    }
    internal sealed class Live : IDisposable
    {
        FileSystemWatcher watcher;
        HashSet<string> dirty = new HashSet<string>(Io.CI);
        readonly object gate = new object();
        readonly DiskTree t;
        long first, last; bool overflow;
        public bool Running
        {
            get
            {
                return watcher != null && watcher.EnableRaisingEvents;
            }
        }
        public Live(DiskTree t)
        {
            // A watcher only needs volume scope and exclusion rules. Holding the initial
            // snapshot here would keep every node on the first scan alive indefinitely.
            this.t = new DiskTree(t.Rules) { Location = t.Location };
            if (t.External)
                return;
            try
            {
                watcher = new FileSystemWatcher(t.Location) { IncludeSubdirectories = true, InternalBufferSize = 65536, NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
                watcher.Created += On;
                watcher.Deleted += On;
                watcher.Changed += On;
                watcher.Renamed += delegate (object s, RenamedEventArgs e)
                {
                    Queue(e.OldFullPath);
                    Queue(e.FullPath);
                };
                watcher.Error += delegate
                {
                    lock (gate)
                    {
                        overflow = true;
                        first = last = Io.Now;
                    }
                };
                watcher.EnableRaisingEvents = true;
            }
            catch { Dispose(); }
        }
        void On(object sender, FileSystemEventArgs e)
        {
            Queue(e.FullPath);
        }
        void Queue(string path)
        {
            if (F.Inside(path, Io.Base) || F.Inside(path, t.Rules.Local + @"\DiskLens") || F.Inside(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
                return;
            for (var d = F.Dir(path); d.Length > 3; d = F.Dir(d))
                if (t.Block(d))
                    return;
            lock (gate)
            {
                if (dirty.Count >= 8192)
                    overflow = true;
                else
                    dirty.Add(path);
                last = Io.Now;
                if (first == 0)
                    first = last;
            }
        }
        public string[] Take(bool immediate = false)
        {
            lock (gate)
            {
                if (first == 0 || !immediate && Io.Now - first < 25 && Io.Now - last < 3)
                    return new string[0];
                if (overflow)
                    dirty.Add(t.Location);
                string[] list = dirty.ToArray();
                overflow = false;
                first = last = 0;
                dirty.Clear();
                return list;
            }
        }
        public void Dispose()
        {
            if (watcher != null)
            {
                watcher.Dispose();
                watcher = null;
            }
        }
    }
    internal sealed class IndexRequired : IOException
    {
        public IndexRequired() : base(L.T("没有可用索引，请手动扫描。", "No usable index. Start a scan.")) { }
    }
    internal sealed partial class Engine
    {
        internal readonly Rules Rules;
        internal readonly CancellationToken Token;
        public DiskTree Tree;
        public bool Activity = true, Browsers = true, Apps = true, Recovered;
        public int Threads = 8, Days = 30;
        public Engine(Rules rules, CancellationToken token)
        {
            Rules = rules;
            Token = token;
        }
        public Catalog Catalog(DiskTree t, Catalog previous = null)
        {
            Tree = t;
            return new Recognizer(t, Days, Token).Run(Activity, Browsers, Apps, previous);
        }
        public Catalog Build(string path, bool force, bool save, Action<Catalog> preview = null)
        {
            path = Io.Full(path);
            var cursor = Changes.Cursor(path);
            var stamp = new DiskTree(Rules);
            stamp.Init(path);
            string changes = stamp.IndexFile + ".cursor";
            DiskTree t = Tree = stamp;
            Recovered = false;
            bool checkpoint = force;
            if (force)
            {
                t.Scan(path, Threads, Token);
            }
            else
            {
                if (!File.Exists(t.IndexFile) || !t.Load(path, Token))
                    throw new IndexRequired();
                Recovered = true;
                bool wasIncomplete = t.NeedsReview;
                var paths = Changes.Since(t, Io.Load<long[]>(changes), cursor, Token);
                if (paths == null)
                    t.NeedsReview = true;
                else if (paths.Count > 0)
                {
                    if (preview != null)
                    {
                        var previous = Last(path, false);
                        if (previous != null)
                            preview(previous);
                    }
                    t.Patch(paths, Token);
                }
                checkpoint = paths?.Count > 0 || wasIncomplete != t.NeedsReview;
            }
            var fresh = Catalog(t);
            fresh.createdAt = t.Stamp;
            if (save)
                Persist(fresh, cursor, checkpoint);
            return fresh;
        }
        public void Persist(Catalog report, long[] cursor = null, bool saveIndex = true)
        {
            var t = report.Tree;
            Token.ThrowIfCancellationRequested();
            if (t == null)
                return;
            if (t.Location.Length == 3 || !F.Inside(Io.Base, t.Location))
            {
                // The cursor must describe the last persisted index, never a newer report.
                if (saveIndex)
                {
                    Io.Save(t.IndexFile + ".cursor", new long[0]);
                    t.Save();
                }
                Io.Save(t.ReportFile, report);
                History.Snap(report);
                if (saveIndex && cursor != null)
                    Io.Save(t.IndexFile + ".cursor", cursor);
            }
        }
        public Catalog Last(string p, bool withinHour = true)
        {
            var tree = new DiskTree(Rules);
            tree.Init(p);
            var r = Io.Load<Catalog>(tree.ReportFile);
            if (r == null || !F.Eq(r.root, tree.Location) || r.key != tree.Key || withinHour && (r.createdAt > Io.Now || Io.Now - r.createdAt >= 3600) || r.language != (L.En ? "en" : "zh"))
                return null;
            r.Wire(false);
            return r;
        }
        public static void Invalidate(Catalog c)
        {
            string path = F.Join(Io.Base, "report-" + Io.VolKey(c.root) + ".json");
            if (File.Exists(path) && Win.Plain(Io.Base) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                File.Delete(path);
        }
    }
}
