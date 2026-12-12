using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.ComponentModel;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskLens
{
    public enum Kind
    {
        Cache, Dev, Model, Media, Game, Codex, Large, Other, Directory, Vault
    }
    public static class F
    {
        public const long MB = 1048576;
        public static readonly string[] Labels = { "应用缓存", "开发环境", "AI 模型", "视频与帧序列", "游戏资源", "Codex", "大文件", "其他文件", "目录浏览", "暂存区" };
        public static readonly string[] Ink = { "#008679", "#4365D8", "#8653CA", "#C27221", "#C84E72", "#2587BA", "#526581", "#687789", "#21669B", "#008679" };
        public static readonly string[] Tint = { "#DDF5EE", "#E9EEFF", "#F2EAFE", "#FFF1DD", "#FFE7EF", "#E2F4FF", "#E7EDF5", "#EFF2F6", "#E3F2FA", "#DDF5EE" };
        public static readonly string[] Palette = { "#16AE96", "#5576E6", "#9965D9", "#F1AA46", "#DD6587", "#3AA3DC", "#526581", "#D1DCE6" };
        public static readonly string[] Icons = { "\uE74D", "\uE943", "\uE950", "\uE714", "\uE7FC", "\uE756", "\uE8A5", "\uE8DA", "\uE8DA", "\uE7B8" };
        public static bool Eq(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        public static bool Inside(string path, string parent)
        {
            return Eq(parent, path) || path.StartsWith(parent.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);
        }
        public static string Size(long b)
        {
            double v = b;
            int i = 0;
            while (v >= 1024 && i < 4)
            {
                v /= 1024;
                i++;
            }
            return v.ToString(i == 0 ? "0" : v >= 100 ? "0.#" : v >= 10 ? "0.#" : "0.##", CultureInfo.InvariantCulture) + " " + new[] { "B", "KiB", "MiB", "GiB", "TiB" }[i];
        }
        public static string Join(string root, string name)
        {
            return root.EndsWith("\\") ? root + name : root + "\\" + name;
        }
        public static string Leaf(string p)
        {
            int i = p.LastIndexOf('\\');
            return i == p.Length - 1 ? p : p.Substring(i + 1);
        }
        public static string Dir(string p)
        {
            int i = p.LastIndexOf('\\');
            return i > 2 ? p.Substring(0, i) : p.Substring(0, 3);
        }
        public static string Ext(string name)
        {
            int i = name.LastIndexOf('.');
            return i >= 0 ? name.Substring(i).ToLowerInvariant() : "";
        }
        public static string Root(string p)
        {
            if (string.IsNullOrEmpty(p) || !Regex.IsMatch(p, @"^[a-zA-Z]:\\") || p.IndexOf(':', 2) >= 0)
                throw new IOException("请选择本机磁盘上的文件夹。");
            p = Path.GetFullPath(p);
            return p.Length > 3 ? p.TrimEnd('\\') : p;
        }
        public static string Date(long t)
        {
            return t <= 0 || t > 2650467743999999999L ? "未知" : DateTime.FromFileTimeUtc(t).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        }
    }
    public sealed class Entry
    {
        public string Path, Key;
        public long Id, Bytes, Length, Write, Created;
        public string Display
        {
            get
            {
                return F.Size(Bytes) + "   ·   " + F.Date(Write) + "    " + Path;
            }
        }
    }
    public class Row : INotifyPropertyChanged
    {
        public Kind Kind;
        public string Full
        {
            get; set;
        }
        public string Title
        {
            get; set;
        }
        public string Note, Recover;
        public bool Folder;
        public long Bytes, Length, Count, Write;
        public List<Entry> Entries;
        bool chosen;
        public bool Selected
        {
            get
            {
                return chosen;
            }
            set
            {
                if (chosen == value)
                    return;
                chosen = value;
                if (PropertyChanged != null)
                    PropertyChanged(this, new PropertyChangedEventArgs("Selected"));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        public bool CanPick
        {
            get
            {
                return Entries != null && Entries.Count != 0;
            }
        }
        public string CanShow
        {
            get
            {
                return CanPick ? "Visible" : "Collapsed";
            }
        }
        public string Subtitle
        {
            get
            {
                return Full;
            }
        }
        public string Color
        {
            get
            {
                return F.Ink[(int)Kind];
            }
        }
        public string Bg
        {
            get
            {
                return F.Tint[(int)Kind];
            }
        }
        public string Glyph
        {
            get
            {
                return Folder || Kind != Kind.Directory ? F.Icons[(int)Kind] : "\uE8A5";
            }
        }
        public string Value
        {
            get
            {
                return F.Size(Bytes);
            }
        }
        public string Label
        {
            get
            {
                return Kind == Kind.Vault ? "已暂存" : CanPick ? "可暂存" : Kind == Kind.Directory ? (Folder ? "文件夹" : "文件") : F.Labels[(int)Kind];
            }
        }
        public string StateColor
        {
            get
            {
                return CanPick ? "#007963" : "#5A697F";
            }
        }
        public string StateBg
        {
            get
            {
                return CanPick ? "#DDF6EA" : "#F0F3F8";
            }
        }
        public string Modified
        {
            get
            {
                return F.Date(Write).Split(' ')[0];
            }
        }
        public string Extra
        {
            get
            {
                return Count.ToString("N0") + " 个文件   ·   最近修改 " + F.Date(Write);
            }
        }
        public Row(Kind k, string title, string p, bool folder, string note, string recover)
        {
            Kind = k;
            Title = title;
            Full = p;
            Folder = folder;
            Note = note;
            Recover = recover;
        }
        public void Add(long b, long l, long w, long n)
        {
            Bytes += b;
            Length += l;
            Write = Math.Max(Write, w);
            Count += n;
        }
        public void Add(Entry e)
        {
            if (Entries == null)
                Entries = new List<Entry>();
            Entries.Add(e);
            Add(e.Bytes, e.Length, e.Write, 1);
        }
    }
    public class Report
    {
        public string Root;
        public long Files, Folders, Bytes, Linked, Protected, Denied;
        public double Seconds;
        public DateTime When;
        public List<string> Reasons = new List<string>();
        public List<Row> Items = new List<Row>(), Children = new List<Row>(), Big = new List<Row>();
        public void Skip(string p, bool error)
        {
            if (error)
                Denied++;
            else
                Protected++;
            if (Reasons.Count < 100)
                Reasons.Add((error ? "无法读取   " : "规则跳过   ") + p);
        }
        public static string Cell(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            if (Regex.IsMatch(s, @"^\s*[=+@-]"))
                s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        public static void Csv(string path, IEnumerable<Row> rows, bool replace)
        {
            using (var fs = new FileStream(path, replace ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new UTF8Encoding(true)))
            {
                w.WriteLine("类别,名称,完整路径,占用字节,逻辑字节,文件数,最近修改,处理方式,建议,恢复方法");
                foreach (var x in rows)
                    w.WriteLine(string.Join(",", Cell(F.Labels[(int)x.Kind]), Cell(x.Title), Cell(x.Full), x.Bytes, x.Length, x.Count, Cell(F.Date(x.Write)), x.CanPick ? x.Label : "仅查看", Cell(x.Note), Cell(x.Recover)));
            }
        }
    }
    public static class Win
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct Info
        {
            public uint Attr;
            public long Created, Access, Write;
            public uint Serial, SizeHi, SizeLo, Links, IndexHi, IndexLo;
            public long Id
            {
                get
                {
                    return ((long)IndexHi << 32) | IndexLo;
                }
            }
            public long Size
            {
                get
                {
                    return ((long)SizeHi << 32) | SizeLo;
                }
            }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr attrs, uint how, uint flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle h, int type, byte* buf, int len);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint GetFileAttributesW(string path);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle h, int type, byte[] data, int len);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint len, uint flags);
        public const uint Bypass = 0x400 | 0x1000 | 0x40000 | 0x400000;
        public static bool Plain(string path)
        {
            for (; ; )
            {
                uint a = GetFileAttributesW(@"\\?\" + path);
                if ((a & Bypass) != 0 || (a & 16) == 0)
                    return false;
                if (path.Length <= 3)
                    return true;
                path = F.Dir(path);
            }
        }
        public static SafeFileHandle OpenDir(string p)
        {
            return CreateFileW(@"\\?\" + p, 1, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        }
    }
    public sealed class Rules
    {
        public readonly string Local, Home, Roaming, Store;
        static readonly string WindowsRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        public readonly Dictionary<string, string> Caches = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Ban = new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        ".git",".svn",".hg",".ssh",".gnupg",".aws",".azure","$Recycle.Bin","System Volume Information","WindowsApps",
        "OneDrive","Dropbox","iCloudDrive","iCloud Drive","Google Drive","My Drive","Windows Mail","Credentials","Microsoft Outlook","PrivateKeys","BaiduSyncdisk","Recovery","$WinREAgent","$WINDOWS.~BT","Config.Msi","System32","WinSxS"
    };
        public Rules() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)) { }
        internal Rules(string local, string home, string roaming)
        {
            Local = local;
            Home = home;
            Roaming = roaming;
            Store = Local + @"\DiskLens\Vault";
            Caches.Add(Local + @"\pip\cache\http-v2", "pip 下载缓存");
            Caches.Add(Local + @"\pip\cache\http", "pip 下载缓存");
            Caches.Add(Local + @"\npm-cache\_cacache\content-v2", "npm 包缓存");
            Caches.Add(Local + @"\npm-cache\_logs", "npm 运行日志");
            Caches.Add(Local + @"\NuGet\v3-cache", "NuGet 下载缓存");
            Caches.Add(Local + @"\D3DSCache", "DirectX 着色器缓存");
            Caches.Add(Local + @"\NVIDIA\DXCache", "NVIDIA 着色器缓存");
            Caches.Add(Local + @"\NVIDIA\GLCache", "NVIDIA OpenGL 缓存");
            Caches.Add(Local + @"\Temp", "临时文件");
            Caches.Add(Local + @"\CrashDumps", "崩溃转储");
            foreach (string name in new[] { @"Google\Chrome\User Data\Default", @"Microsoft\Edge\User Data\Default", @"Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache\Roaming\Codex\web\Codex\Default" })
            {
                string product = name.StartsWith("Google") ? "Chrome" : name.StartsWith("Microsoft") ? "Edge" : "Codex";
                Caches.Add(F.Join(Local, name) + @"\Cache\Cache_Data", product + " 网页缓存");
            }
        }
        public bool Block(string name, string p)
        {
            return Ban.Contains(name) || new[] { ".photoslibrary", ".photolibrary", ".musiclibrary", ".imovielibrary", ".fcpbundle", ".tvlibrary", ".c9r", ".c9s" }.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)) || name.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase) || F.Eq(p, Local + @"\DiskLens") ||
                F.Eq(p, WindowsRoot) ||
                F.Eq(name, "Keychains") || F.Eq(name, "Windows.old");
        }
        public void Validate(string path)
        {
            if (!Win.Plain(path))
                throw new IOException("路径不可读，或包含链接、挂载点、云端占位符。请选择本地目录。");
            for (string p = path; p.Length > 3; p = F.Dir(p))
                if (Block(F.Leaf(p), p))
                    throw new IOException("已保护的目录不参与扫描。");
            DriveInfo d = new DriveInfo(path.Substring(0, 1));
            if ((d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) || !F.Eq(d.DriveFormat, "NTFS"))
                throw new IOException("此版本支持本地 NTFS 磁盘。");
        }
        public string Allowed(string p)
        {
            if (p.Length > 250 || p.IndexOf(':', 2) >= 0 || p.IndexOfAny(new[] { '\r', '\n', '\t', '/', '\"' }) >= 0)
                return null;
            foreach (var c in Caches)
            {
                if (!F.Inside(p, c.Key) || p.Length <= c.Key.Length + 1)
                    continue;
                string rel = p.Substring(c.Key.Length + 1);
                if (rel.Split('\\').Any(x => x.Length == 0 || x.EndsWith(".") || x.EndsWith(" ") || Ban.Contains(x)))
                    return null;
                if (c.Value == "临时文件")
                    return Regex.IsMatch(rel, @"(?i)^[^\\]+\.(tmp|dmp|etl|log)$") ? c.Key : null;
                if (c.Value == "崩溃转储")
                    return Regex.IsMatch(rel, @"(?i)^[^\\]+\.dmp$") ? c.Key : null;
                if (c.Value.StartsWith("pip"))
                    return Regex.IsMatch(rel, @"^[a-f0-9](\\[a-f0-9]){4}\\[a-f0-9]{56,64}(\.body)?$") ? c.Key : null;
                if (c.Value == "npm 包缓存")
                    return Regex.IsMatch(rel, @"^sha(512|256|1)\\[0-9a-f]{2}\\[0-9a-f]{2}\\[a-f0-9]{36,124}$") ? c.Key : null;
                if (c.Value == "npm 运行日志")
                    return Regex.IsMatch(rel, @"^[^\\]+-debug-\d+\.log$") ? c.Key : null;
                if (c.Value.Contains("网页"))
                    return Regex.IsMatch(rel, @"^(f_[0-9a-f]{6,8}|[0-9a-f]{16}_[0-9s])$") ? c.Key : null;
                if (c.Value.Contains("着色器"))
                    return Regex.IsMatch(rel, @"(?i)^[a-f0-9\\_-]+\.(bin|toc|nvph|nvc|nvgl|cache)$") ? c.Key : null;
                if (c.Value.Contains("NuGet"))
                    return Regex.IsMatch(rel, @"(?i)^[^\\]+\\[^\\]+\.dat$") ? c.Key : null;
            }
            return null;
        }
        public bool InProject(string file)
        {
            for (string d = F.Dir(file); d.Length > 3; d = F.Dir(d))
            {
                uint a = Win.GetFileAttributesW(@"\\?\" + F.Join(d, ".git"));
                if (a != uint.MaxValue)
                    return true;
                int status = Marshal.GetLastWin32Error();
                if (status != 2 && status != 3)
                    return true;
            }
            return false;
        }
        public bool Candidate(Entry e)
        {
            return e.Bytes > 0 && e.Id != 0 && e.Write > 0 && e.Created > 0 &&
                Math.Max(e.Write, e.Created) < DateTime.UtcNow.AddDays(-7).ToFileTimeUtc() && Allowed(e.Path) != null;
        }
    }
}
