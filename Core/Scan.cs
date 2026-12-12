using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiskLens
{
    public sealed class Scan
    {
        readonly Rules rules;
        readonly CancellationToken token;
        readonly HashSet<long> seen = new HashSet<long>();
        readonly byte[] data = new byte[65536];
        readonly Dictionary<string, bool> projectCheck = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Row> picks = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
        readonly long cutoff = DateTime.UtcNow.AddDays(-7).ToFileTimeUtc();
        readonly HashSet<string> videos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Row> frames = new List<Row>();
        static readonly Regex frameName = new Regex(@"(?i)^(.*?)(\d{4,})\.(png|jpg|jpeg|tiff?|exr|webp|bmp)$", RegexOptions.Compiled);
        static readonly HashSet<string> movie = new HashSet<string>(".mp4 .webm .avi .mov .mkv .m4v .flv .wmv .mxf .mts .ts .mpg .m2ts".Split());
        static readonly HashSet<string> weight = new HashSet<string>(".safetensors .gguf .ckpt .pt .pth .onnx .ggml .tflite .pdmodel .pdiparams .sft .mlmodel .pb .caffemodel".Split());
        static readonly HashSet<string> assets = new HashSet<string>(".pak .unity3d .bundle .ab .vpk .ucas .utoc .assetbundle .assets .rpf".Split());
        public Report R = new Report();
        public volatile string Current;
        public Scan(Rules rules, CancellationToken token)
        {
            this.rules = rules;
            this.token = token;
        }
        public Report Run(string path)
        {
            var sw = Stopwatch.StartNew();
            path = F.Root(path);
            rules.Validate(path);
            R.Root = path;
            Current = path;
            Tot rest;
            var all = Walk(path, 0, null, null, out rest);
            seen.Clear();
            R.Bytes = all.B;
            if (R.Folders == 0 && R.Denied != 0)
                throw new IOException("无法读取所选目录，请检查权限。");
            foreach (var x in frames)
            {
                string f = x.Full;
                bool output = videos.Contains(f) || videos.Contains(F.Dir(f)) || videos.Contains(Regex.Replace(f, @"(?i)[_\-. ]?(frames?|images?|render|序列帧|帧)$", ""));
                if (output)
                    x.Note = "同级或上级找到同名视频，可能已有成片。文件名无法证明视频完整，请对照时长、分辨率和导出版本。";
            }
            R.Items.AddRange(picks.Values);
            R.Items.Sort(Compare);
            R.Big.Sort(Compare);
            R.Children.Sort(Compare);
            sw.Stop();
            R.Seconds = sw.Elapsed.TotalSeconds;
            R.When = DateTime.Now;
            return R;
        }
        static int Compare(Row a, Row b)
        {
            return b.Bytes.CompareTo(a.Bytes);
        }
        struct Tot
        {
            public long B, L, N, W;
            public void Add(long b, long l, long n, long w)
            {
                B += b;
                L += l;
                N += n;
                if (w > W)
                    W = w;
            }
            public void Merge(Tot a)
            {
                Add(a.B, a.L, a.N, a.W);
            }
            public void To(Row x)
            {
                x.Add(B, L, W, N);
            }
        }
        static string App(string p)
        {
            string s = p;
            for (int i = 0; i < 4 && s.Length > 3; i++, s = F.Dir(s))
            {
                string n = F.Leaf(s);
                if (n.StartsWith("RVC", StringComparison.OrdinalIgnoreCase) || n.StartsWith("CapsWriter", StringComparison.OrdinalIgnoreCase) || n.StartsWith("FlowOCR", StringComparison.OrdinalIgnoreCase))
                    return n;
            }
            return F.Leaf(F.Dir(p));
        }
        static string Advice(Kind k)
        {
            switch (k)
            {
                case Kind.Model:
                    return "可能包含已下载的模型、转换权重或自己的训练成果。仅凭扩展名无法判断能否重新获取。先核对推理软件中的实际模型路径。";
                case Kind.Media:
                    return "可能是原片、剪辑素材或导出成片。先核对剪辑工程的素材引用，再考虑归档到其他磁盘。";
                case Kind.Game:
                    return "游戏本体、解包资源或项目素材可能被启动器和工程引用。优先使用启动器的迁移、卸载或校验功能。";
                case Kind.Codex:
                    return "可能包括对话、附件、运行环境、扩展或任务产物。请保留会话和配置，仅在确认用途后归档旧任务。";
                case Kind.Dev:
                    return "此目录可能由开发工具生成。先确认项目依赖清单、锁文件和本地改动，最近修改时间不能代表最后使用时间。";
                case Kind.Cache:
                    return "该目录可能包含应用缓存或日志。近期文件、来源不明的文件及不符合暂存规则的内容仅作统计。优先使用应用自己的管理入口。";
                case Kind.Large:
                    return "单个文件的磁盘占用达到 100 MiB。请核对用途与备份，避免移走系统文件、应用文件或仍在使用的资源。";
                default:
                    return "按本次扫描可访问的文件统计。受保护、不可读的路径和链接不会计入。";
            }
        }
        static string Recovery(Kind k)
        {
            switch (k)
            {
                case Kind.Model:
                    return "公开权重通常可从原仓库重新下载。私有权重、训练检查点和索引应先备份。";
                case Kind.Game:
                    return "商店资源通常可重新下载。自制素材、模组和存档需要独立备份。";
                case Kind.Media:
                    return "只有完整保留源素材、工程和导出参数时，才可能重新渲染。";
                case Kind.Codex:
                    return "任务文件和会话记录可能无法重建。请先在其他位置保留副本。";
                case Kind.Cache:
                    return "部分缓存可由程序再次生成，日志和临时文件未必能恢复。";
                default:
                    return "无法自动判断是否有备份。这里只提供查看和定位。";
            }
        }
        static Row Group(Kind k, string title, string p, string note = null, string how = null)
        {
            return new Row(k, title, p, true, note ?? Advice(k), how ?? Recovery(k));
        }
        Row Identify(string p, string name)
        {
            string n = name.ToLowerInvariant(), parent = F.Leaf(F.Dir(p)), par = parent.ToLowerInvariant();
            string title;
            if (rules.Caches.TryGetValue(p, out title))
                return Group(title.StartsWith("Codex") ? Kind.Codex : Kind.Cache, title + " · 仅统计", p, Advice(Kind.Cache), Recovery(Kind.Cache));
            if (n == "node_modules" || n == ".venv" || n == ".next" || n == ".nuxt" || n == ".gradle" || n == ".m2" || n == ".pnpm-store" ||
              (n == "venv" && File.Exists(p + @"\pyvenv.cfg")) || (n == "target" && File.Exists(F.Dir(p) + @"\Cargo.toml")) ||
              (n == ".build" && File.Exists(F.Dir(p) + @"\Package.swift")) || (n == "packages" && par == ".nuget"))
            {
                string how = n == "node_modules" ? "先检查锁文件。使用 package-lock.json 的项目可在项目目录中运行 npm ci。pnpm 或 Yarn 项目请用原包管理器。" :
                    n.EndsWith("venv") ? "有 uv.lock 时可在项目目录运行 uv sync。其他环境请先导出依赖，再用原 Python 版本重建。" :
                    n == "target" ? "在包含 Cargo.toml 的项目目录运行 cargo build，生成目标与原构建参数有关。" :
                    "通常可由原构建或依赖安装命令生成。先检查自定义脚本、私有依赖与配置。";
                return Group(Kind.Dev, parent + "  ·  " + name, p, null, how);
            }
            if (n == "cache" && par == "uv")
                return Group(Kind.Cache, "uv 包缓存", p, "uv 可能与虚拟环境共享硬链接。扫描大小不代表可回收空间。", "关闭安装任务后，可在终端使用 uv cache prune 清理未使用的缓存。");
            if ((n == "wheels" && par == "cache") || n == "_npx" || n == "index-v5" && par == "_cacache" || n == "_cacache" && !F.Eq(p, rules.Local + @"\npm-cache\_cacache"))
                return Group(Kind.Cache, App(p) + " · " + name, p);
            if (n == "huggingface" || n == "modelscope" || n == ".ollama" || n == ".lmstudio" || n == ".modelscope" ||
               n == "local-models" || n == "weights" && par == "assets" || n == "models" && Regex.IsMatch(p, @"(?i)flowocr|capswriter|rvc-studio|comfyui|stable-diffusion|ollama|lm studio|whisper|paddleocr|invokeai"))
                return Group(Kind.Model, (n == "weights" || n == "models" ? App(p) + " · " : "") + name, p);
            if (par == ".codex" || par == "codex" && F.Inside(p, rules.Local + @"\Packages\OpenAI.Codex_2p2nqsd0c76g0") && n != "default" || par == "codex" && p.StartsWith(rules.Home + @"\Documents\", StringComparison.OrdinalIgnoreCase) ||
              par == "codex" && F.Inside(p, rules.Local + @"\OpenAI") || n.StartsWith("openai.codexprimaryruntime.") ||
              n == "codex-runtimes" || n == "codex" && par == "roaming" && !F.Inside(p, rules.Local))
            {
                bool cache = n == "cache" || n == "tmp" || n == ".tmp";
                return Group(Kind.Codex, "Codex  ·  " + name, p, cache ? "Codex 缓存与临时工作区可能被当前会话引用。关闭任务并核对内容后再处理。" : null);
            }
            if (par == "common" && p.IndexOf(@"\steamapps\", StringComparison.OrdinalIgnoreCase) >= 0 || (par == "game" || par == "gamed" || par == "games") && n != "steam" && n != "wegameapps" || par == "wegameapps" || par == "xboxgames" ||
              n == "punishing gray raven" || n == "streamingassets" || n == "paks" && par == "content" || n == "shadercache" && par == "steamapps")
                return Group(Kind.Game, name, p);
            if ((n == "cache" || n == "code cache" || n == "gpucache" || n == "cachestorage" || n == "cacheddata" || n == "cachedextensions" || n == "crashpad") &&
               (F.Inside(p, rules.Local) || F.Inside(p, rules.Roaming)) && !F.Inside(p, rules.Local + @"\Packages\OpenAI.Codex_2p2nqsd0c76g0") &&
               !F.Eq(p, rules.Local + @"\pip\cache") && !F.Inside(p, rules.Local + @"\Google\Chrome\User Data\Default\Cache") && !F.Inside(p, rules.Local + @"\Microsoft\Edge\User Data\Default\Cache"))
                return Group(Kind.Cache, parent + "  ·  " + name, p);
            return null;
        }
        static Row Folder(string p)
        {
            return Group(Kind.Directory, F.Leaf(p), p);
        }
        static Row FileRow(string name, string p, Kind kind, long b, long l, long w)
        {
            var x = new Row(kind, name, p, false, Advice(kind), Recovery(kind));
            x.Add(b, l, w, 1);
            if (p.Length > 3 && F.Dir(p).Length == 3 && (F.Eq(name, "hiberfil.sys") || F.Eq(name, "pagefile.sys") || F.Eq(name, "swapfile.sys")))
            {
                x.Note = "这是 Windows 管理的系统文件。请保留原位置，不要在资源管理器中手动删除或改名。";
                x.Recover = "这里只显示系统文件占用，程序不会修改电源或虚拟内存设置。";
            }
            return x;
        }
        void Record(Row x)
        {
            if (x.Bytes > 0)
                R.Items.Add(x);
        }
        void Remainder(Tot t, string p, bool folder)
        {
            if (t.B == 0)
                return;
            var x = Group(Kind.Other, F.Leaf(p) + (folder ? "  ·  其余文件" : ""), p, "此处只统计该路径下尚未单独列出的文件。切换到目录浏览可查看目录的完整已扫描占用。");
            x.Folder = folder;
            t.To(x);
            Record(x);
        }
        unsafe Tot Walk(string p, int depth, Row outer, string cache, out Tot rest)
        {
            rest = new Tot();
            token.ThrowIfCancellationRequested();
            Tot total = new Tot(), other = new Tot(), game = new Tot(), smallvideo = new Tot();
            if (depth > 200 || p.Length > 32000)
            {
                R.Skip(p, true);
                return total;
            }
            if ((R.Folders & 63) == 0)
                Current = p;
            string leaf = F.Leaf(p);
            Row group = outer ?? Identify(p, leaf);
            if (rules.Caches.ContainsKey(p))
                cache = p;
            else if (depth == 0)
                cache = rules.Caches.Keys.FirstOrDefault(x => F.Inside(p, x));
            List<string> dirs = null;
            Dictionary<string, Tot> sequences = null;
            using (var h = Win.OpenDir(p))
            {
                if (h.IsInvalid)
                {
                    R.Skip(p, true);
                    return total;
                }
                Win.Info info;
                if (!Win.GetFileInformationByHandle(h, out info) || (info.Attr & Win.Bypass) != 0)
                {
                    R.Skip(p, true);
                    return total;
                }
                R.Folders++;
                fixed (byte* ptr = data)
                {
                    while (true)
                    {
                        if (!Win.GetFileInformationByHandleEx(h, 10, ptr, data.Length))
                        {
                            int code = Marshal.GetLastWin32Error();
                            if (code != 18 && code != 38)
                                R.Skip(p, true);
                            break;
                        }
                        token.ThrowIfCancellationRequested();
                        // FILE_ID_BOTH_DIR_INFO, offsets per Win32 x64 ABI.
                        for (int off = 0; off <= data.Length - 104;)
                        {
                            byte* q = ptr + off;
                            int advance = *(int*)q, n = *(int*)(q + 60);
                            if (n < 2 || n > data.Length - 104 - off || n % 2 != 0)
                            {
                                R.Skip(p, true);
                                break;
                            }
                            string name = new string((char*)(q + 104), 0, n / 2);
                            off = advance > 0 && advance <= data.Length - off ? off + advance : data.Length;
                            if (name == "." || name == "..")
                                continue;
                            uint attr = *(uint*)(q + 56);
                            if ((attr & Win.Bypass) != 0 || name.EndsWith(".") || name.EndsWith(" "))
                            {
                                R.Skip(F.Join(p, name), false);
                                continue;
                            }
                            if ((attr & 16) != 0)
                            {
                                string path = F.Join(p, name);
                                if (rules.Block(name, path))
                                {
                                    R.Skip(path, false);
                                    continue;
                                }
                                if (dirs == null)
                                    dirs = new List<string>();
                                dirs.Add(path);
                                continue;
                            }
                            long id = *(long*)(q + 96), b = *(long*)(q + 48), l = *(long*)(q + 40), w = *(long*)(q + 24), created = *(long*)(q + 8);
                            if (id != 0 && !seen.Add(id))
                            {
                                R.Linked++;
                                continue;
                            }
                            if (b < 0 || l < 0)
                            {
                                R.Skip(F.Join(p, name), true);
                                continue;
                            }
                            total.Add(b, l, 1, w);
                            R.Files++;
                            if (depth == 0 && (b > 0 || l > 0))
                                R.Children.Add(FileRow(name, F.Join(p, name), Kind.Directory, b, l, w));
                            bool large = b >= 100 * F.MB;
                            if (large)
                                R.Big.Add(FileRow(name, F.Join(p, name), Kind.Large, b, l, w));
                            if (cache != null && b > 0 && w < cutoff && created < cutoff && (attr & (1 | 4 | 0x4000)) == 0)
                            {
                                Entry e = new Entry { Path = F.Join(p, name), Id = id, Bytes = b, Length = l, Write = w, Created = created };
                                bool project;
                                if (!projectCheck.TryGetValue(p, out project))
                                    projectCheck[p] = project = rules.InProject(e.Path);
                                if (!project && rules.Candidate(e))
                                {
                                    Row target;
                                    if (!picks.TryGetValue(cache, out target))
                                    {
                                        string label = rules.Caches[cache];
                                        target = Group(label.StartsWith("Codex") ? Kind.Codex : Kind.Cache, label + "  ·  7 天以上", cache,
                                          "仅列出符合路径和文件名规则的旧文件。请先退出相关应用。执行前逐个复查时间、占用状态与硬链接。暂存仍占用原盘空间。",
                                          "可在暂存区还原到原位置。缓存通常会重新下载或生成，日志与转储不会自动恢复。");
                                        picks[cache] = target;
                                    }
                                    target.Add(e);
                                    continue;
                                }
                            }
                            if (group != null)
                            {
                                group.Add(b, l, w, 1);
                                continue;
                            }
                            string ext = F.Ext(name);
                            if (b > 0 && weight.Contains(ext) && (b >= F.MB || ext == ".safetensors" || ext == ".gguf" || ext == ".onnx"))
                            {
                                Record(FileRow(name, F.Join(p, name), Kind.Model, b, l, w));
                                continue;
                            }
                            if (movie.Contains(ext) && (ext != ".ts" || b > 4 * F.MB))
                            {
                                videos.Add(F.Join(p, name.Substring(0, name.Length - ext.Length)));
                                if (b >= F.MB)
                                    Record(FileRow(name, F.Join(p, name), Kind.Media, b, l, w));
                                else
                                    smallvideo.Add(b, l, 1, w);
                                continue;
                            }
                            if (assets.Contains(ext))
                            {
                                game.Add(b, l, 1, w);
                                continue;
                            }
                            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".exr" || ext == ".webp" || ext == ".bmp" || ext == ".tif" || ext == ".tiff")
                            {
                                var m = frameName.Match(name);
                                if (m.Success)
                                {
                                    if (sequences == null)
                                        sequences = new Dictionary<string, Tot>();
                                    string key = m.Groups[1].Value + "*" + ext;
                                    Tot t;
                                    sequences.TryGetValue(key, out t);
                                    t.Add(b, l, 1, w);
                                    sequences[key] = t;
                                    continue;
                                }
                            }
                            if (large)
                            {
                                Record(FileRow(name, F.Join(p, name), Kind.Large, b, l, w));
                                continue;
                            }
                            other.Add(b, l, 1, w);
                        }
                    }
                }
            }
            if (sequences != null)
                foreach (var pair in sequences)
                {
                    Tot t = pair.Value;
                    if (t.N < 30)
                    {
                        other.Merge(t);
                        continue;
                    }
                    Row x = Group(Kind.Media, "疑似帧序列  ·  " + leaf + "  /  " + pair.Key, p,
                      "发现至少 30 张具有相同前缀的连续编号格式图片。未匹配到同名成片，可能是原始图片或中间素材。请先检查工程。");
                    t.To(x);
                    Record(x);
                    frames.Add(x);
                }
            if (game.B >= F.MB)
            {
                Row x = Group(Kind.Game, leaf + "  ·  资源包", p);
                game.To(x);
                Record(x);
            }
            else
                other.Merge(game);
            if (smallvideo.B >= F.MB)
            {
                Row x = Group(Kind.Media, leaf + "  ·  短视频文件", p);
                smallvideo.To(x);
                Record(x);
            }
            else
                other.Merge(smallvideo);
            if (depth == 0)
                Remainder(other, p, true);
            else
                rest.Merge(other);
            if (dirs != null)
                foreach (string d in dirs)
                {
                    Tot unassigned;
                    Tot sub = Walk(d, depth + 1, group, cache, out unassigned);
                    total.Merge(sub);
                    if (depth == 0)
                    {
                        Row child = Folder(d);
                        sub.To(child);
                        R.Children.Add(child);
                        Remainder(unassigned, d, true);
                    }
                    else
                        rest.Merge(unassigned);
                }
            if (group != null && outer == null)
                Record(group);
            return total;
        }
    }
}
