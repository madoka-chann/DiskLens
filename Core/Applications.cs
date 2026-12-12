using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using Microsoft.Win32;
namespace DiskLens
{
    internal sealed class Install
    {
        public string Title, Folder, Uninstall, RegistryPath, Publisher, Icon;
        public long Estimate;
        static string Value(RegistryKey k, string name)
        {
            return Convert.ToString(k.GetValue(name, "")).Trim();
        }
        public static string Exe(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return "";
            var m = Regex.Match(s.Trim(), @"(?i)^""?([a-z]:\\[^""]+?\.exe)(?:""|,|\s|$)");
            return m.Success ? m.Groups[1].Value : "";
        }
        public string Method()
        {
            if (RegistryPath == null)
                return "portable";
            if (Regex.IsMatch(Uninstall, @"(?i)^(?:msiexec(?:\.exe)?|""?[A-Z]:\\Windows\\System32\\msiexec\.exe""?)\s+/[ix]\s*\{[a-f0-9-]{36}\}(\s|$)"))
                return "msi";
            string exe = Exe(Uninstall);
            if (!string.IsNullOrEmpty(Folder) && exe != "" && F.Inside(exe, Folder) && Regex.IsMatch(F.Leaf(exe), @"(?i)^(unins(tall(er)?)?[_\d -]*|uninstall [^\\]+|uninst)\.exe$") && File.Exists(exe))
                return "native";
            return "settings";
        }
        public static List<Install> All()
        {
            var result = new List<Install>();
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (var prefix in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                {
                    try
                    {
                        using (var baseKey = hive.OpenSubKey(prefix))
                        {
                            if (baseKey == null)
                                continue;
                            foreach (string sub in baseKey.GetSubKeyNames())
                            {
                                try
                                {
                                    using (var k = baseKey.OpenSubKey(sub))
                                    {
                                        if (k == null || Value(k, "SystemComponent") == "1")
                                            continue;
                                        string title = Value(k, "DisplayName");
                                        if (title.Length == 0 || title.Length > 256 || title.StartsWith("DiskLens", StringComparison.OrdinalIgnoreCase))
                                            continue;
                                        string folder = Environment.ExpandEnvironmentVariables(Value(k, "InstallLocation")).Trim('"').TrimEnd('\\');
                                        string uninstall = Value(k, "UninstallString"), icon = Exe(Value(k, "DisplayIcon"));
                                        if (string.IsNullOrEmpty(folder) && !string.IsNullOrEmpty(icon))
                                            folder = F.Dir(icon);
                                        if (string.IsNullOrEmpty(folder) && Exe(uninstall) != "")
                                            folder = F.Dir(Exe(uninstall));
                                        if (!Regex.IsMatch(folder, @"^[A-Za-z]:\\"))
                                            folder = "";
                                        if (folder.Length > 0)
                                        {
                                            folder = Io.Full(folder);
                                            if (folder.Length < 5 || F.Inside(folder, Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ||
                                               F.Inside(AppDomain.CurrentDomain.BaseDirectory, folder) || F.Eq(folder, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) ||
                                               F.Eq(folder, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))
                                                folder = "";
                                        }
                                        long size;
                                        long.TryParse(Value(k, "EstimatedSize"), out size);
                                        result.Add(new Install { Title = title, Folder = folder, RegistryPath = k.Name, Uninstall = uninstall, Publisher = Value(k, "Publisher"), Icon = icon, Estimate = Math.Max(0, size * 1024) });
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            return result.GroupBy(x => x.Title + "|" + x.Folder, Io.CI).Select(g => g.First()).ToList();
        }
    }
    internal sealed partial class Recognizer
    {
        static readonly HashSet<string> Ambiguous = new HashSet<string>("Microsoft|Adobe|Google|Code|Python|Java|Node|Windows|OpenAI|NVIDIA|Intel|AMD|Steam|Packages|Programs|Temp|Common Files|Application|Current|Update|Apps|DiscordCanary|User Data|Tools|Bin|Local|Roaming|Data|Tencent".Split('|'), Io.CI);
        static string Friendly(string name)
        {
            return Regex.Replace(name, @"(?i)\s+(v?\d+(\.\d+)+.*|version\s+.*|\((?:x64|x86|64-bit|32-bit|user|machine).*)$", "").Trim();
        }
        static string DataAdvice(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "wechat":
                case "weixin":
                case "xwechat":
                    return T("在微信设置的存储空间中管理聊天文件和缓存。", "Use Storage in WeChat settings for chat files and cache.");
                case "chrome":
                case "edge":
                case "brave-browser":
                case "firefox":
                case "mozilla":
                case "google":
                    return T("在浏览器的隐私设置中管理网站数据，或逐项检查浏览器列表。", "Use the browser's privacy settings or review individual entries in Browsers.");
                case "docker":
                case "docker desktop":
                    return T("在 Docker Desktop 中管理镜像、卷和构建缓存。不要手动删除虚拟磁盘。", "Use Docker Desktop to manage images, volumes and build cache. Keep the virtual disk.");
                case "mobilesync":
                case "backup":
                    return T("请通过 Apple 设备应用管理手机备份。", "Manage backups in the Apple Devices app.");
                case "lark":
                case "feishu":
                    return T("在飞书设置中管理本地缓存和下载目录。", "Manage local cache and downloads in Lark settings.");
                case "notion":
                    return T("先确认笔记已同步，再通过应用设置重置本地数据。", "Verify sync before resetting local app data.");
                default:
                    return T("在所属应用内检查存储管理、离线文件和备份。直接删除可能造成数据丢失。", "Review storage, offline data and backups inside the app. Direct removal may cause data loss.");
            }
        }
        internal List<Install> SyntheticApps = null;
        void StoreApplications()
        {
            var packages = At(rules.Local + @"\Packages");
            if (packages == null)
                return;
            using var repo = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (repo == null)
                return;
            var known = new HashSet<string>(Io.CI);
            foreach (string key in repo.GetSubKeyNames())
            {
                var parts = key.Split('_');
                if (parts.Length < 5 || parts[3] != "" || parts[0].StartsWith("Microsoft.Windows.") || parts[0].StartsWith("Microsoft.VCLibs"))
                    continue;
                string family = parts[0] + "_" + parts.Last();
                if (!known.Add(family))
                    continue;
                var folder = packages.Child(family);
                if (folder == null || !folder.IsDir || folder.Denied || folder.Skipped || folder.Size <= 0)
                    continue;
                string label = parts[0];
                try
                {
                    using var sub = repo.OpenSubKey(key);
                    if (sub?.GetValue("DisplayName") is string display && display.Length is > 0 and < 100 && !display.StartsWith("@") && !display.StartsWith("ms-resource:"))
                        label = display;
                }
                catch (UnauthorizedAccessException) { }
                var group = Add("app", label, folder, T("Microsoft Store · 本地应用数据", "Microsoft Store · local app data"));
                Guide(group, T("在 Windows 设置的应用列表中修复、重置或卸载。系统管理的安装目录未计入。", "Repair, reset or remove in Windows Settings. The system-managed installation is excluded."));
                if (folder.Size >= 1000000000L)
                {
                    var dataGroup = Add("appData", label, folder, "Microsoft Store");
                    Guide(dataGroup, DataAdvice(label));
                }
            }
        }
        void Applications()
        {
            var installed = SyntheticApps ?? Install.All();
            if (SyntheticApps == null)
                try
                {
                    StoreApplications();
                }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
            var baseDirs = new[] { rules.Local, rules.Roaming, rules.Home + @"\AppData\LocalLow" }.Select(At).Where(n => n != null).ToArray();
            var data = baseDirs.SelectMany(n => n.Children).Where(n => n.IsDir && !n.Skipped && !n.Denied).ToList();
            var known = new HashSet<string>(installed.Select(i => i.Folder), Io.CI);
            foreach (var dir in new[] { At(rules.Local + @"\Programs"), At(F.Join(tree.Location.Substring(0, 3), "Soft")), At(F.Join(tree.Location.Substring(0, 3), "PortableApps")) })
            {
                if (dir == null)
                    continue;
                foreach (var a in dir.Children.Where(x => x.IsDir && !x.Skipped && !x.Denied).SelectMany(x => new[] { x }.Concat(x.Children.Where(y => y.IsDir))))
                {
                    if (a.Size < 1000000 || known.Any(f => f != "" && F.Inside(a.Path, f)) || a.Name.StartsWith(".") || Ambiguous.Contains(a.Name) || F.Inside(AppDomain.CurrentDomain.BaseDirectory, a.Path))
                        continue;
                    if (!a.Has(a.Name + ".exe") || a.Has(".git", "package.json", "pyproject.toml"))
                        continue;
                    installed.Add(new Install { Title = a.Name, Folder = a.Path, Icon = F.Join(a.Path, a.Name + ".exe"), Uninstall = "", Publisher = "" });
                    known.Add(a.Path);
                }
            }
            var byName = installed.GroupBy(x => Friendly(x.Title), Io.CI).ToDictionary(g => g.Key, g => g.Count(), Io.CI);
            var byDir = installed.Where(x => !string.IsNullOrEmpty(x.Folder)).GroupBy(x => x.Folder, Io.CI).ToDictionary(g => g.Key, g => g.Count(), Io.CI);
            foreach (var install in installed)
            {
                cancel.ThrowIfCancellationRequested();
                string title = Friendly(install.Title);
                var app = At(install.Folder);
                var matches = new List<Node>();
                if (title.Length >= 3 && !Ambiguous.Contains(title) && byName[title] == 1)
                {
                    foreach (var d in data)
                    {
                        if (F.Eq(d.Name, title) && !Ambiguous.Contains(d.Name) && !known.Contains(d.Path) && !d.Has(".git"))
                            matches.Add(d);
                    }
                }
                if (app == null && matches.Count == 0 && !(tree.Location.Length == 3 && F.Eq(tree.Location, Io.Os)))
                    continue;
                if (app != null && byDir[install.Folder] > 1)
                    app = null;
                string key = install.RegistryPath ?? install.Folder;
                string method = install.Method();
                if (app == null && (!string.IsNullOrEmpty(install.Folder) || method != "msi"))
                    method = "settings";
                var g = Add("app", install.Title, app, install.Publisher, key);
                if (!string.IsNullOrEmpty(install.Icon) && File.Exists(install.Icon))
                    g.icon = install.Icon;
                g.path = string.IsNullOrEmpty(install.Folder) ? install.RegistryPath : install.Folder;
                g.bytes = (app != null ? app.Size : string.IsNullOrEmpty(install.Folder) ? install.Estimate : 0) + matches.Sum(n => n.Size);
                g.lastActive = 0;
                g.activitySource = T("无打开记录", "No launch record");
                if (app != null)
                {
                    reserved.Add(app);
                    string exe = install.Icon;
                    try
                    {
                        if (previousApps != null)
                        {
                            if (previousApps.TryGetValue(g.id, out var previous))
                            {
                                g.lastActive = previous.lastActive;
                                g.activitySource = previous.activitySource;
                                g.detail = previous.detail;
                            }
                        }
                        else if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                        {
                            string prefetch = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\Prefetch";
                            if (Directory.Exists(prefetch))
                            {
                                var times = Directory.GetFiles(prefetch, F.Leaf(exe) + "-*.pf").Select(f => Io.Unix(File.GetLastWriteTimeUtc(f).ToFileTimeUtc()));
                                g.lastActive = times.DefaultIfEmpty(0).Max();
                                if (g.lastActive > 0)
                                {
                                    g.activitySource = "Windows Prefetch";
                                    if (Io.Age(g.lastActive) >= 90)
                                        g.detail = Io.Age(g.lastActive) + T(" 天未打开", " days unused");
                                }
                            }
                        }
                    }
                    catch { }
                }
                foreach (var m in matches)
                    m.Category = "app";
                var all = (app == null ? Enumerable.Empty<Node>() : new[] { app }).Concat(matches).ToArray();
                var c = Offer(g, "uninstall", method == "settings" ? T("通过系统管理", "Manage in Windows") : T("卸载 ", "Uninstall ") + install.Title, all, method == "settings" ? "none" : "uninstall",
                    method == "settings" ? T("使用 Windows「已安装的应用」管理该应用。", "Manage with Installed apps in Windows.") :
                    method == "portable" ? T("便携应用和关联数据将移入回收站。", "Move this portable app and associated data to Recycle Bin.") :
                    T("启动 Windows 原生卸载程序。确认已卸载后，将列出的剩余用户数据移至回收站。", "Launch the native uninstaller. After successful removal, recycle the listed user data."),
                    method == "portable" ? T("在回收站还原", "Restore from Recycle Bin") : T("从原发行方重新安装。", "Reinstall from the original publisher."));
                c.action.profile = method;
                c.action.product = key;
                c.action.owner = PathName(install.Icon);
                c.action.target = Io.Key(install.Uninstall ?? "");
                c.bytes = g.bytes;
                if (method != "portable" && method != "settings")
                    c.warnings.Add(T("卸载程序可能要求管理员确认，应用本体不一定可恢复。", "May request UAC. The installed program may not be recoverable."));
                var caches = new List<Node>();
                foreach (var d in matches)
                    foreach (var suffix in TypicalCaches.Concat(new[] { @"User Data\Default\Cache", @"User Data\Default\Code Cache", @"User Data\Default\GPUCache" }))
                    {
                        var f = d.Find(suffix);
                        if (f != null && f.IsDir && f.Size > 0)
                            caches.Add(f);
                    }
                if (caches.Sum(n => n.Size) >= 1000000)
                {
                    var clean = Offer(g, "appcache", T("只清缓存，保留应用", "Keep app, remove caches"), caches, "delete",
                      T("只清理列出的缓存和日志，保留设置。", "Only listed caches and logs. Preferences stay."), T("下次使用时生成", "Recreated by the app"));
                    clean.action.owner = c.action.owner;
                    clean.action.product = key;
                    c.covers.Add(clean.id);
                }
            }
            foreach (var folder in data.Concat(new[] { At(rules.Home + @"\Apple\MobileSync\Backup"), At(rules.Roaming + @"\Apple Computer\MobileSync\Backup"), At(rules.Local + @"\Google\Chrome"), At(rules.Local + @"\Microsoft\Edge") }).Where(x => x != null).Distinct())
            {
                if (folder.Size < 1000000000L || folder.Name == "Packages" || folder.Name == "Programs" || folder.Name == "Microsoft" || folder.Name == "Google" || folder.Name == "Temp" || folder.Category == "devCache")
                    continue;
                var g = Add("appData", Title(folder), folder);
                Guide(g, DataAdvice(folder.Name));
            }
        }
        static string PathName(string icon)
        {
            return string.IsNullOrWhiteSpace(icon) ? "" : System.IO.Path.GetFileNameWithoutExtension(icon);
        }
    }
}
