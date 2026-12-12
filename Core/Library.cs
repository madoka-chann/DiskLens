using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
using System.Management;

namespace DiskLens
{
    internal sealed partial class Recognizer
    {
        static string FromEnv(string name, string fallback)
        {
            string s = Environment.GetEnvironmentVariable(name);
            try
            {
                return string.IsNullOrWhiteSpace(s) ? fallback : Io.Full(s);
            }
            catch { return fallback; }
        }
        Node At(string path)
        {
            Node n = tree.Find(path);
            return n == null || n.Denied || n.Skipped ? null : n;
        }
        void Model(Node n, string title, string vendor, bool recycle)
        {
            if (n == null || n.Size <= 0 || reserved.Contains(n))
                return;
            var g = Add("model", title, n, vendor);
            var c = Offer(g, "repository", vendor, new[] { n }, recycle ? "trash" : "delete",
              recycle ? T("本地权重可能无法重新获取。", "Local weights may be irreplaceable.") : T("已下载的模型仓库，使用时需要重新下载。", "Downloaded repository. It will need to be downloaded again."),
              recycle ? T("从回收站还原", "Restore from the Recycle Bin") : T("在原工具中重新下载", "Download again using the same tool"));
            if (vendor == "Hugging Face" && Runner.Find("hf") != null && Regex.IsMatch(n.Name, @"^(models|datasets)--[\w.-]+--[\w.-]+$"))
            {
                c.action.op = "tool";
                c.action.tool = "hf";
                c.action.args = new[] { "cache", "rm", (n.Name.StartsWith("models--") ? "model/" : "dataset/") + title, "--cache-dir", n.Parent.Path, "--yes" };
            }
            reserved.Add(n);
        }
        void Models()
        {
            string h = rules.Home;
            string hub = FromEnv("HF_HUB_CACHE", FromEnv("HF_HOME", h + @"\.cache\huggingface") + @"\hub");
            Node hf = At(hub);
            if (hf != null)
                foreach (var repo in hf.Children.Where(n => n.IsDir && (n.Name.StartsWith("models--") || n.Name.StartsWith("datasets--"))))
                    Model(repo, Regex.Replace(repo.Name, @"^(models|datasets)--", "").Replace("--", "/"), "Hugging Face", false);
            foreach (var pair in new[] { new[] { FromEnv("MODELSCOPE_CACHE", h + @"\.cache\modelscope\hub"), "ModelScope" }, new[] { h + @"\.lmstudio\models", "LM Studio" } })
            {
                var root = At(pair[0]);
                if (root == null)
                    continue;
                if (pair[1] == "ModelScope" && root.Child("models") != null)
                    root = root.Child("models");
                foreach (var vendor in root.Children.Where(n => n.IsDir && !n.Name.StartsWith(".")))
                    foreach (var repo in vendor.Children.Where(n => n.IsDir && !n.Name.StartsWith(".")))
                        Model(repo, vendor.Name + "/" + repo.Name, pair[1], pair[1] == "LM Studio");
            }
            var ol = At(FromEnv("OLLAMA_MODELS", h + @"\.ollama\models"));
            if (ol != null && ol.Child("manifests") != null)
            {
                var g = Add("model", "Ollama", ol);
                reserved.Add(ol);
                var layers = new Dictionary<Node, int>();
                foreach (Node manifest in ol.Child("manifests").All().Where(n => !n.IsDir && !n.Skipped && n.Logical < 2 * 1024 * 1024))
                {
                    try
                    {
                        var parts = manifest.Path.Substring(ol.Child("manifests").Path.Length + 1).Split('\\');
                        if (parts.Length < 4)
                            continue;
                        string tag = string.Join("/", parts.Skip(1).Take(parts.Length - 2)) + ":" + parts.Last();
                        if (tag.StartsWith("library/"))
                            tag = tag.Substring(8);
                        if (!Regex.IsMatch(tag, @"^[\w][\w./:-]+$") || tag.Contains(".."))
                            continue;
                        string source = File.ReadAllText(manifest.Path);
                        var blobs = Regex.Matches(source, "\"digest\"\\s*:\\s*\"(sha256:[a-f0-9]{64})\"").Cast<Match>()
                           .Select(m => ol.Find(@"blobs\" + m.Groups[1].Value.Replace(':', '-'))).Where(n => n != null).Distinct().ToList();
                        if (blobs.Count == 0)
                            continue;
                        bool available = Runner.Find("ollama") != null;
                        var c = Offer(g, "ollama", tag, new[] { manifest }, available ? "tool" : "none", T("共用的模型层仅计一次。", "Shared model layers count once."), "ollama pull " + tag);
                        c.action.tool = "ollama";
                        c.action.args = new[] { "rm", tag };
                        c.Layers = blobs;
                        c.bytes = blobs.Sum(b => b.Size);
                        foreach (var b in blobs)
                        {
                            int count;
                            layers.TryGetValue(b, out count);
                            layers[b] = count + 1;
                        }
                        if (!available)
                            c.warnings.Add(T("未找到 Ollama。", "Ollama is unavailable."));
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                foreach (var i in g.items)
                {
                    i.estimate = i.Enabled ? i.Layers.Where(b => layers[b] == 1).Sum(b => b.Size) : 0;
                    i.estimateIsLowerBound = i.estimate < i.bytes;
                    i.action.sharedLayers = i.Layers.Where(b => layers[b] > 1).ToDictionary(b => layers[b] + "/" + b.Name, b => b.Size);
                    i.action.stamps.AddRange(i.Layers.Select(b => b.Mark()));
                }
            }
            foreach (var n in dirs)
            {
                if (n.Size == 0 || Excluded(n))
                    continue;
                if (F.Eq(n.Name, "local-models") || F.Eq(n.Name, "weights") && n.Parent != null && F.Eq(n.Parent.Name, "assets") ||
                  F.Eq(n.Name, "models") && n.Parent != null && Regex.IsMatch(n.Parent.Name, @"(?i)^(rvc-studio|capswriter|flowocr|comfyui|stable-diffusion|paddleocr|whisper)") && n.All().Any(v => !v.IsDir && WeightExt.Contains(v.Ext)))
                {
                    string source = Title(n.Parent != null && F.Eq(n.Parent.Name, "assets") && n.Parent.Parent != null ? n.Parent.Parent : n.Parent ?? n);
                    var g = Add("model", source + " · " + n.Name, n);
                    Guide(g, T("模型和索引可能由多个工具使用。请在原软件中检查权重和路径后再迁移。", "Inspect weights and paths in the host app before moving shared models."));
                    reserved.Add(n);
                }
            }
        }
        static readonly string[] TypicalCaches = { "Cache", "Code Cache", "GPUCache", "GrShaderCache", "DawnCache", "ShaderCache", "Logs", "Crashpad", "CachedData", "CacheStorage" };
        void DevCaches()
        {
            var h = rules.Home;
            var l = rules.Local;
            string uv = FromEnv("UV_CACHE_DIR", l + @"\uv\cache");
            Cache(uv, "uv", "uv", "cache prune", true);
            var uvG = report.things.FirstOrDefault(g => g.kind == "devCache" && g.title == "uv");
            if (uvG != null && uvG.items[0].action.op == "tool")
            {
                var i = uvG.items[0];
                i.estimate = 0;
                i.estimateIsLowerBound = true;
                i.preselected = true;
                var all = Offer(uvG, "full", T("全部 uv 缓存", "Entire uv cache"), new[] { uvG.Main }, "tool", T("会丢失所有离线安装缓存。", "All offline packages in this cache will be lost."), T("uv 将重新下载需要的包。", "uv downloads packages as needed."));
                all.action.tool = "uv";
                all.action.args = new[] { "cache", "clean", "--cache-dir", uv };
                all.action.target = uv;
                all.covers.Add(i.id);
            }
            string npm = FromEnv("npm_config_cache", l + @"\npm-cache");
            Cache(npm + @"\_cacache", "npm", "npm", "cache clean --force", true);
            var npx = At(npm + @"\_npx");
            if (npx != null)
            {
                var g = Add("devCache", "npx", npx);
                reserved.Add(npx);
                foreach (var n in npx.Children.Where(n => n.IsDir && n.Size > 0))
                {
                    string title = n.Name;
                    try
                    {
                        var json = n.Child("package.json");
                        if (json != null && !json.Skipped && json.Logical < 50000)
                        {
                            var m = Regex.Match(File.ReadAllText(json.Path), "\"dependencies\"\\s*:\\s*\\{\\s*\"([@\\w./-]+)\"");
                            if (m.Success)
                                title = m.Groups[1].Value;
                        }
                    }
                    catch { }
                    Offer(g, "npx", title, new[] { n }, "delete", T("npx 下载的临时包。", "Package downloaded by npx."), T("再次调用 npx 时重新下载", "Redownloaded on the next npx invocation"), true);
                }
            }
            Cache(FromEnv("PIP_CACHE_DIR", l + @"\pip\cache"), "pip", "pip", "cache purge", true);
            Cache(FromEnv("YARN_CACHE_FOLDER", l + @"\Yarn\Cache"), "Yarn", "yarn", "cache clean", true);
            foreach (string pn in new[] { l + @"\pnpm\store", FromEnv("PNPM_HOME", l + @"\pnpm") + @"\store", tree.Location.Substring(0, 3) + ".pnpm-store" }.Distinct(Io.CI))
                Cache(pn, "pnpm", "pnpm", "store prune", true);
            Cache(h + @"\.bun\install\cache", "Bun", "bun", "pm cache rm", true);
            Cache(FromEnv("CARGO_HOME", h + @"\.cargo") + @"\registry", "Cargo registry", null, null, false);
            Cache(h + @"\.cache\puppeteer", "Puppeteer", null, null, false);
            Cache(l + @"\ms-playwright", "Playwright", null, null, false);
            Cache(l + @"\NuGet\v3-cache", "NuGet", "dotnet", "nuget locals http-cache --clear", true);
            Cache(l + @"\D3DSCache", "DirectX shader cache", null, null, false);
            Cache(l + @"\NVIDIA\DXCache", "NVIDIA DXCache", null, null, false);
            Cache(h + @"\.gradle\caches", "Gradle", null, null, false);
            var studio = At(l + @"\Microsoft\VisualStudio");
            if (studio != null)
                foreach (var instance in studio.Children.Where(x => x.IsDir && !x.Incomplete && Regex.IsMatch(x.Name, @"^\d+\.\d+_")))
                {
                    Cache(instance.Path + @"\ComponentModelCache", "Visual Studio · " + instance.Name, null, null, false);
                }
            var avds = At(FromEnv("ANDROID_AVD_HOME", h + @"\.android\avd"));
            if (avds != null)
                foreach (var item in avds.Children.Where(x => x.IsDir && x.Ext == ".avd" && x.Has("config.ini") && !x.Skipped))
                {
                    var g = Add("devCache", "Android · " + item.Name, item);
                    reserved.Add(item);
                    var config = avds.Child(Path.GetFileNameWithoutExtension(item.Name) + ".ini");
                    if (config == null || Io.Age(item.Modified) < 180)
                    {
                        Guide(g, T("在 Android Studio 的 Device Manager 中管理模拟器。", "Manage using Android Studio Device Manager."));
                        continue;
                    }
                    var c = Offer(g, "avd", T("半年未改动的模拟器", "Emulator unchanged for six months"), new[] { item, config }, "trash",
                        T("模拟器和配置都将移入回收站，包含应用、快照与数据。", "Includes apps, snapshots and user data. The profile and configuration will be recycled."),
                        T("从回收站还原目录与配置文件", "Restore both the directory and configuration"));
                    c.action.owner = "emulator";
                }
            if (Runner.Find("docker") != null && At(l + @"\Docker") != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST")))
            {
                var stats = Runner.Query("docker", "system", "df", "--format", "{{.Type}}|{{.Reclaimable}}");
                var g = Add("devCache", "Docker", null, null, "docker");
                g.path = l + @"\Docker";
                foreach (var entry in stats.Split('\n'))
                {
                    var m = Regex.Match(entry, @"^(Build Cache|Images)\|([\d.]+)\s*([KMGT]?B)");
                    if (!m.Success)
                        continue;
                    double value;
                    if (!double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
                        continue;
                    int scale = Array.IndexOf(new[] { "B", "KB", "MB", "GB", "TB" }, m.Groups[3].Value.ToUpperInvariant());
                    if (scale < 0)
                        continue;
                    long size = (long)(value * Math.Pow(1000, scale));
                    if (size <= 0)
                        continue;
                    bool build = m.Groups[1].Value == "Build Cache";
                    var i = Offer(g, build ? "build" : "images", build ? T("构建缓存", "Build cache") : T("悬空镜像", "Dangling images"), new Node[0], "tool", T("仅处理构建缓存或悬空镜像，不删除容器。", "Only build cache or dangling images, never containers."), T("重新构建或拉取镜像", "Rebuild or pull the image"));
                    i.bytes = size;
                    i.estimate = build ? size : 0;
                    i.preselected = true;
                    i.action.tool = "docker";
                    i.action.args = new[] { build ? "builder" : "image", "prune", "-f" };
                    g.bytes += size;
                }
            }
        }
        void Cache(string path, string title, string tool, string args, bool pick)
        {
            var n = At(path);
            if (n == null || !n.IsDir || n.Size < 50000000 || reserved.Contains(n))
                return;
            var g = Add("devCache", title, n);
            reserved.Add(n);
            bool exists = tool != null && Tools.Available(tool);
            bool defaults = F.Inside(path, rules.Local) || F.Inside(path, rules.Home + @"\.cache") || F.Inside(path, rules.Home + @"\.bun") || F.Inside(path, rules.Home + @"\.cargo") || F.Inside(path, rules.Home + @"\.gradle");
            string op = exists ? "tool" : defaults ? "delete" : "none";
            if (tool == "bun" && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BUN_INSTALL")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_CACHE_HOME"))))
                op = "none";
            var c = Offer(g, "cache", title + " · " + T("缓存", "Cache"), new[] { n }, op,
               op == "none" ? T("自定义位置，请在工具中检查缓存目录。", "Custom location. Check the path in the owning tool.") :
               exists ? T("运行工具自带的清理命令。", "Use the tool's cleanup command.") : T("可重新生成或下载。", "Can be rebuilt or downloaded."),
               T("再次使用时重新下载或生成", "Recreated when used again"), pick);
            if (op == "tool")
            {
                c.action.tool = tool;
                c.action.args = args.Split(' ');
                c.action.target = path;
                if (tool == "pnpm")
                {
                    c.estimate = 0;
                    c.estimateIsLowerBound = true;
                }
                if (tool == "npm")
                    c.action.args = c.action.args.Concat(new[] { "--cache", F.Dir(path) }).ToArray();
                if (tool == "pip" || tool == "uv" || tool == "yarn")
                    c.action.args = c.action.args.Concat(new[] { "--cache-dir", path }).ToArray();
            }
        }
        void Combine()
        {
            var uv = report.Items.FirstOrDefault(i => i.id.StartsWith("devCache-full:") && i.action.tool == "uv");
            if (uv == null || !uv.Nodes[0].Shared)
                return;
            var envs = report.Items.Where(i => i.action.profile == "venv" && i.Nodes.Any(n => n.Shared) && Io.Age(i.Group.lastActive) >= days && i.Nodes.All(n => Io.Age(n.Modified) >= 7 && !n.Incomplete)).ToList();
            if (envs.Count == 0)
                return;
            var chosen = envs.SelectMany(c => c.Nodes).Concat(uv.Nodes).ToArray();
            long bonus = 0;
            foreach (var links in tree.Shared.Values)
                if (links.Any(n => n.Inside(uv.Nodes[0])) && links.Any(n => !n.Inside(uv.Nodes[0])) && links.All(n => chosen.Any(p => n.Inside(p))))
                    bonus += links[0].Allocated;
            if (bonus < 50000000)
                return;
            var combo = Offer(uv.Group, "combined", T("uv 与沉睡环境", "uv and sleeping environments"), chosen, "tool",
              T("共享硬链接需一起移除，额外可释放 ", "Removing both sides of hard links may release another ") + F.Size(bonus), string.Join(" / ", envs.Select(i => i.restore).Distinct()));
            combo.action.tool = "uv";
            combo.action.profile = "combined";
            combo.action.target = uv.path;
            combo.action.args = new[] { "cache", "clean", "--cache-dir", uv.path };
            combo.estimate += bonus;
            combo.covers.Add(uv.id);
            combo.covers.AddRange(uv.covers);
            combo.covers.AddRange(envs.Select(i => i.id));
            combo.preselected = envs.All(i => i.preselected) && Io.Age(uv.Nodes[0].Modified) >= 7;
            if (combo.preselected)
                foreach (var i in report.Items.Where(x => combo.covers.Contains(x.id)))
                    i.preselected = false;
        }
        void OtherKinds()
        {
            foreach (Node n in dirs)
            {
                if (n.Parent == null || n.Size < 1000000 || Excluded(n))
                    continue;
                string par = Title(n.Parent).ToLowerInvariant(), name = n.Name.ToLowerInvariant();
                if (par == ".codex" || par == ".claude" || par == ".cursor" || name == "codex-runtimes" || name.StartsWith("openai.codex") && par == "packages" ||
                    par == "codex" && (F.Inside(n.Path, rules.Local) || F.Inside(n.Path, rules.Home + @"\Documents")))
                {
                    var g = Add("codex", n.Name, n);
                    // Workspaces may contain ordinary projects with their own lock files.
                    if (!F.Inside(n.Path, rules.Home + @"\Documents"))
                        reserved.Add(n);
                    Guide(g, T("会话、插件、运行环境或工程产物。先确认没有任务依赖这些内容。", "Sessions, plugins, runtimes or deliverables. Verify dependencies first."));
                    continue;
                }
                if (par == "common" && n.Path.IndexOf(@"\steamapps\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   new[] { "game", "games", "gamed", "wegameapps", "xboxgames" }.Contains(par) && !new[] { "steam", "wegameapps" }.Contains(name) ||
                   name == "streamingassets" || name == "paks" && par == "content")
                {
                    var g = Add("game", n.Name, n);
                    Guide(g, T("请用游戏启动器迁移、修复或卸载。存档、模组及自制素材请先备份。", "Use the launcher to move, verify or uninstall. Back up saves and mods."));
                    if (!IsProject(n))
                        reserved.Add(n);
                }
            }
        }
        static string FileKind(Node n)
        {
            string ext = n.Ext;
            if (new[] { ".exe", ".msi", ".msix", ".appx", ".iso", ".img", ".cab", ".dmg", ".pkg", ".xip", ".ipsw" }.Contains(ext))
                return T("安装包和映像", "Installers and images");
            if (new[] { ".vhd", ".vhdx", ".vmdk", ".qcow2", ".vdi", ".ova", ".ovf" }.Contains(ext))
                return T("虚拟机", "Virtual machines");
            if (MediaExt.Contains(ext))
                return T("视频与音频", "Video and audio");
            if (WeightExt.Contains(ext))
                return T("模型权重", "Model weights");
            if (new[] { ".rar", ".zip", ".7z", ".tar", ".gz", ".bz2", ".xz", ".zst" }.Contains(ext))
                return T("压缩包", "Archives");
            return T("其他大文件", "Other large files");
        }
        bool InsideSoftware(Node n)
        {
            for (Node p = n.Parent; p != null; p = p.Parent)
            {
                if (UnderUserData(p) || p.Name.StartsWith(".") || F.Eq(p.Name, "PortableApps") ||
                  F.Eq(p.Name, "Soft") && p.Parent == tree.Root || F.Eq(p.Name, "WindowsApps") || p.Has("vault.cryptomator"))
                    return true;
            }
            return false;
        }
        void Large()
        {
            var groups = new Dictionary<string, Group>();
            var candidates = new List<Node>();
            foreach (var n in tree.Root.All())
            {
                if (n.Size < 20000000 || n.Skipped || n.Denied || n == tree.Root || Excluded(n))
                    continue;
                if (n.IsDir)
                {
                    if (!InsideSoftware(n) && (n.Has("model_index.json") || n.Has("config.json") && n.Children.Any(x => WeightExt.Contains(x.Ext))))
                    {
                        if (n.Size >= 100000000)
                        {
                            candidates.Add(n);
                            reserved.Add(n);
                        }
                    }
                    continue;
                }
                if (n.Size < 100000000 && FileKind(n) != T("安装包和映像", "Installers and images"))
                    continue;
                if ((n.Flags & 4) != 0 || n.Ext == ".sys" || n.Ext == ".c9r" || n.Ext == ".c9s")
                    continue;
                bool skip = InsideSoftware(n);
                for (Node p = n.Parent; p != null; p = p.Parent)
                {
                    if (UnderUserData(p) || p.Name.StartsWith(".") || p.Name.EndsWith(".c9r") || p.Has("vault.cryptomator") || F.Eq(p.Name, "$RECYCLE.BIN") ||
                      (p.Name == "bin" && p.Parent != null && p.Parent.Has("build.ps1")))
                    {
                        skip = true;
                        break;
                    }
                }
                if (!skip)
                    candidates.Add(n);
            }
            foreach (var n in candidates.OrderByDescending(x => x.Size))
            {
                cancel.ThrowIfCancellationRequested();
                if (!Runner.GitSafe(n.Path, false))
                    continue;
                string category = n.IsDir ? T("模型权重", "Model weights") : FileKind(n);
                Group g;
                if (!groups.TryGetValue(category, out g))
                {
                    g = Add("largeFile", category, null);
                    groups[category] = g;
                }
                g.bytes += n.Size;
                if (g.items.Count >= 50)
                {
                    g.detail = T("显示最大的 50 项", "Largest 50 shown");
                    continue;
                }
                var c = Offer(g, "file", Title(n), new[] { n }, "trash", T("个人文件，请核实用途和备份。修改时间 ", "Personal file. Check backups and usage. Modified ") + Io.Date(n.Modified), T("在回收站中还原", "Restore from Recycle Bin"));
                if (category == T("安装包和映像", "Installers and images"))
                {
                    var name = Regex.Replace(Path.GetFileNameWithoutExtension(n.Name), @"(?i)[\s._\-]*(setup|installer|install|x64|x86|win|[0-9]).*$", "").Trim();
                    if (name.Length >= 3 && report.things.Any(a => a.kind == "app" && a.title.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
                        c.reason += T("。检测到同名应用。", " Matching app installed.");
                }
                if (n.Category == null)
                    n.Category = "largeFile";
            }
        }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct Bin
        {
            public int size; public long bytes, count;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBinW(string root, ref Bin info);
        void SystemInfo()
        {
            if (tree.Location.Length != 3)
                return;
            var box = new Bin { size = Marshal.SizeOf(typeof(Bin)) };
            if (SHQueryRecycleBinW(tree.Location, ref box) == 0)
            {
                var g = Add("system", T("回收站", "Recycle Bin"), null, box.count + T(" 个项目", " items"), "recycle");
                g.bytes = box.bytes;
                Guide(g, T("移到回收站的文件仍然占用空间，清空前请检查其他文件。", "Recycled files still occupy space. Review the bin before emptying."));
            }
            var snapshots = DeviceInfo.ShadowInfo(tree.Location);
            if (snapshots != null)
            {
                var group = Add("system", T("Windows 卷影副本", "Volume Shadow Copy"), null, snapshots, "vss");
                Guide(group, T("可在系统保护设置中核对还原点。其空间已计入系统占用。", "Review restore points in System Protection. Space is included in reserved storage."));
            }
            var os = Add("system", T("未扫描与系统占用", "Unscanned and reserved"), null, null, "unseen");
            os.bytes = Math.Max(0, tree.Capacity - tree.Free - tree.Bytes - Math.Max(0, box.bytes));
            Guide(os, T("包括受保护的目录、权限不足、还原点、卷影副本和文件系统元数据。", "Includes protected directories, inaccessible files, restore points, snapshots and metadata."));
            foreach (var name in new[] { "pagefile.sys", "swapfile.sys", "hiberfil.sys" })
            {
                Node n = tree.Root.Child(name);
                if (n == null)
                    continue;
                var sys = Add("system", name, n);
                Guide(sys, T("由 Windows 管理的虚拟内存或休眠文件。请勿手动删除。", "Managed by Windows for paging or hibernation. Do not remove manually."));
            }
        }
    }
}
