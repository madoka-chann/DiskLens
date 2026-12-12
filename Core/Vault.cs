using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskLens
{
    public enum Operation
    {
        Stage, Restore, Erase
    }
    public sealed class Outcome
    {
        public int Done, Miss; public long Total;
        public List<string> Messages = new List<string>();
        internal readonly List<string> ChangedPaths = new();
        public string Summary
        {
            get
            {
                return string.Format("完成 {0:N0} 个文件（{1}），跳过 {2:N0} 个。", Done, F.Size(Total), Miss);
            }
        }
    }
    public sealed class Vault
    {
        readonly Rules rules;
        public string Root
        {
            get
            {
                return rules.Store;
            }
        }
        public Vault(Rules r)
        {
            rules = r;
        }
        public string Warning = "";
        string Held(string key)
        {
            return F.Join(Root, key + ".hold");
        }
        // One append-only manifest per batch. A row is durable before its file is renamed.
        static string Line(Entry e)
        {
            return string.Join("\t", e.Key, e.Id, e.Bytes, e.Length, e.Write, e.Created, Convert.ToBase64String(Encoding.UTF8.GetBytes(e.Path)));
        }
        Entry Parse(string line)
        {
            string[] a = line.Split('\t');
            Guid g;
            if (a.Length != 7 || !Guid.TryParseExact(a[0], "N", out g))
                throw new FormatException();
            var e = new Entry { Key = a[0], Id = long.Parse(a[1]), Bytes = long.Parse(a[2]), Length = long.Parse(a[3]), Write = long.Parse(a[4]), Created = long.Parse(a[5]), Path = Encoding.UTF8.GetString(Convert.FromBase64String(a[6])) };
            if (!F.Eq(e.Path, F.Root(e.Path)) || !rules.Candidate(e))
                throw new FormatException();
            return e;
        }
        public List<Row> Read()
        {
            var rows = new List<Row>();
            Warning = "";
            if (!Directory.Exists(Root))
                return rows;
            if (!Win.Plain(Root))
                throw new IOException("暂存目录包含链接或不可访问。");
            var all = new HashSet<string>(Directory.GetFiles(Root, "*.hold").Select(p => Path.GetFileNameWithoutExtension(p)), StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.GetFiles(Root, "*.tsv").OrderByDescending(x => x))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;
                var map = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadLines(file))
                {
                    try
                    {
                        var e = Parse(line);
                        if (!all.Remove(e.Key))
                            continue;
                        string root = rules.Allowed(e.Path);
                        Row x;
                        if (!map.TryGetValue(root, out x))
                        {
                            x = new Row(Kind.Vault, rules.Caches[root] + "  ·  " + File.GetCreationTime(file).ToString("MM-dd HH:mm"), root, true,
                                "暂存文件仍占用原磁盘空间。还原时会检查原位置，若同名文件已出现则跳过，不覆盖新文件。", "永久删除不会进入回收站。若还需使用，请选择还原。");
                            rows.Add(x);
                            map[root] = x;
                        }
                        x.Add(e);
                    }
                    catch (Exception) { Warning = "有无法解析的暂存记录，已保留对应文件。"; }
                }
            }
            if (all.Count > 0)
                Warning = all.Count + " 个暂存文件与索引不匹配，已保留。请检查 " + Root;
            return rows;
        }
        static bool Same(SafeFileHandle h, string path, Entry e)
        {
            Win.Info v;
            if (!Win.GetFileInformationByHandle(h, out v) || v.Links != 1 || v.Id != e.Id || v.Size != e.Length || v.Write != e.Write || v.Created != e.Created ||
                (v.Attr & (Win.Bypass | 1 | 4 | 16 | 0x4000)) != 0)
                return false;
            StringBuilder sb = new StringBuilder(1024);
            uint n = Win.GetFinalPathNameByHandleW(h, sb, 1024, 0);
            return n > 0 && n < 1024 && F.Eq(sb.ToString(), @"\\?\" + path);
        }
        static void ByHandle(SafeFileHandle h, string to)
        {
            byte[] buffer;
            if (to == null)
            {
                buffer = new byte[] { 1, 0, 0, 0 };
            }
            else
            {
                // x64 FILE_RENAME_INFO. No replacement, no cross-volume fallback.
                byte[] name = Encoding.Unicode.GetBytes(to);
                buffer = new byte[24 + name.Length];
                Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, buffer, 16, 4);
                Buffer.BlockCopy(name, 0, buffer, 20, name.Length);
            }
            if (!Win.SetFileInformationByHandle(h, to == null ? 4 : 3, buffer, buffer.Length))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        static void ProtectParents(string p, List<SafeFileHandle> locks)
        {
            for (string d = F.Dir(p); d.Length > 3; d = F.Dir(d))
            {
                var h = Win.CreateFileW(@"\\?\" + d, 0x80, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                locks.Add(h);
                Win.Info info;
                if (h.IsInvalid || !Win.GetFileInformationByHandle(h, out info) || (info.Attr & Win.Bypass) != 0 || (info.Attr & 16) == 0)
                    throw new IOException("目录不存在、被占用或包含链接");
            }
        }
        public Outcome Apply(IEnumerable<Entry> entries, Operation op, Action<int> progress)
        {
            var result = new Outcome();
            if (op == Operation.Stage)
            {
                if (!Win.Plain(rules.Local))
                    throw new IOException("用户缓存路径不可用。");
                string parent = F.Dir(Root);
                Directory.CreateDirectory(parent);
                if (!Win.Plain(parent))
                    throw new IOException("暂存路径异常。");
                Directory.CreateDirectory(Root);
            }
            if (!Win.Plain(Root))
                throw new IOException("暂存路径不可用。");
            var prefix = F.Join(Root, DateTime.Now.ToString("yyyyMMdd_HHmmss_") + Guid.NewGuid().ToString("N"));
            using (var log = new StreamWriter(new FileStream(prefix + "." + op + ".log", FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(true)))
            using (var manifest = op == Operation.Stage ? new StreamWriter(new FileStream(prefix + ".tsv", FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) : null)
            {
                foreach (var e in entries)
                {
                    List<SafeFileHandle> locks = new List<SafeFileHandle>();
                    string message;
                    try
                    {
                        if (!rules.Candidate(e) || !F.Eq(e.Path, F.Root(e.Path)))
                            throw new IOException("不符合暂存条件");
                        if (op == Operation.Stage && rules.InProject(e.Path))
                            throw new IOException("文件位于项目中或无法复核目录");
                        if (op == Operation.Stage)
                            e.Key = Guid.NewGuid().ToString("N");
                        Guid guid;
                        if (!Guid.TryParseExact(e.Key, "N", out guid))
                            throw new IOException("索引错误");
                        string held = Held(e.Key);
                        string from = op == Operation.Stage ? e.Path : held;
                        string to = op == Operation.Erase ? null : op == Operation.Restore ? e.Path : held;
                        ProtectParents(from, locks);
                        if (to != null)
                            ProtectParents(to, locks);
                        using (var h = Win.CreateFileW(@"\\?\" + from, 0x10080, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero))
                        {
                            if (h.IsInvalid)
                                throw new IOException("文件被占用、缺失或权限不足");
                            if (!Same(h, from, e))
                                throw new IOException("文件已变化、受保护或存在硬链接");
                            if (op == Operation.Stage)
                            {
                                manifest.WriteLine(Line(e));
                                manifest.Flush();
                                ((FileStream)manifest.BaseStream).Flush(true);
                            }
                            ByHandle(h, to);
                        }
                        result.Done++;
                        if (op != Operation.Erase)
                            result.ChangedPaths.Add(e.Path);
                        result.Total += e.Bytes;
                        message = "完成";
                    }
                    catch (Exception ex)
                    {
                        message = "跳过 · " + ex.Message;
                        result.Miss++;
                        if (result.Messages.Count < 30)
                            result.Messages.Add(message + "   " + e.Path);
                    }
                    log.WriteLine(DateTime.Now.ToString("s") + "\t" + message + "\t" + e.Path);
                    if (progress != null)
                        progress(result.Done + result.Miss);
                }
            }
            return result;
        }
    }
}
