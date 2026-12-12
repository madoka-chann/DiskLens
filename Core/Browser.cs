using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace DiskLens
{
    // Only fixed aggregates are read. The maintenance operations never select individual browser records.
    internal sealed class BrowserStore : IDisposable
    {
        const string Lib = "winsqlite3.dll";
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] p, out IntPtr h, int flags, IntPtr vfs);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr user, IntPtr msg);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr s, IntPtr tail);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr s);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr s, int col);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr s);
        IntPtr db;
        static byte[] Z(string s)
        {
            return Io.Utf.GetBytes(s + "\0");
        }
        public BrowserStore(string path, bool write = false, bool createFixture = false)
        {
            int flags = write ? 2 : 1;
            if (createFixture)
                flags = 2 | 4;
            if (!write && !createFixture)
            {
                path = new Uri(path).AbsoluteUri + "?immutable=1";
                flags |= 64;
            }
            if (sqlite3_open_v2(Z(path), out db, flags, IntPtr.Zero) != 0)
            {
                Dispose();
                throw new IOException(L.T("数据库不可用", "Database unavailable"));
            }
            try
            {
                Exec("PRAGMA trusted_schema=OFF; PRAGMA busy_timeout=0;");
            }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            if (db != IntPtr.Zero)
            {
                sqlite3_close_v2(db);
                db = IntPtr.Zero;
            }
        }
        internal void Exec(string sql)
        {
            if (sqlite3_exec(db, Z(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new IOException(L.T("数据库被占用或结构不兼容。", "Database busy or incompatible schema."));
        }
        internal long Scalar(string query)
        {
            IntPtr statement;
            if (sqlite3_prepare_v2(db, Z(query), -1, out statement, IntPtr.Zero) != 0)
                return -1;
            try
            {
                return sqlite3_step(statement) == 100 ? sqlite3_column_int64(statement, 0) : -1;
            }
            finally { sqlite3_finalize(statement); }
        }
        static readonly Dictionary<string, string[]> Tables = new Dictionary<string, string[]>{
        {"history",new[]{"visits","visit_source","urls","keyword_search_terms","segments","segment_usage","content_annotations","context_annotations","clusters","clusters_and_visits","clusters_and_visits_clustered","cluster_keywords","cluster_visit_duplicates","visited_links","history_sync_metadata","downloads_reroute_history"}},
        {"sites",new[]{"top_sites","thumbnails","shortcuts","network_action_predictor","resource_prefetch_predictor_host","embeddings","passages","visit_passages","urls","url_annotations"}},
        {"downloads",new[]{"downloads_slices","downloads_url_chains","downloads_reroute_info","downloads"}},
        {"cookie",new[]{"cookies"}},{"form",new[]{"autocomplete","autofill"}},
        {"geckoHistory",new[]{"moz_historyvisits","moz_historyvisits_extra","moz_inputhistory","moz_places_metadata","moz_places_metadata_search_queries"}},
        {"geckoCookies",new[]{"moz_cookies"}},{"geckoForm",new[]{"moz_formhistory"}}
    };
        internal static long Count(string path, string type)
        {
            try
            {
                using (var db = new BrowserStore(path))
                {
                    string primary = type == "history" ? "urls" : type == "downloads" ? "downloads" : type == "geckoHistory" ? "moz_places" : Tables[type][0];
                    if (type == "form" || type == "sites")
                        return Tables[type].Sum(tab => Math.Max(0, db.Scalar("SELECT COUNT(*) FROM " + tab)));
                    return db.Scalar("SELECT COUNT(*) FROM " + primary + (type == "geckoHistory" ? " WHERE visit_count>0" : ""));
                }
            }
            catch { return -1; }
        }
        internal static void Clear(string path, string type)
        {
            if (!Tables.ContainsKey(type))
                throw new InvalidDataException();
            using (var check = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }
            using (var db = new BrowserStore(path, true))
            {
                db.Exec("PRAGMA secure_delete=ON; PRAGMA locking_mode=EXCLUSIVE; BEGIN EXCLUSIVE;");
                try
                {
                    int changes = 0;
                    foreach (string tab in Tables[type])
                    {
                        if (db.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='" + tab + "'") != 1)
                            continue;
                        if (db.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND tbl_name='" + tab + "'") != 0)
                            throw new InvalidDataException("trigger");
                        db.Exec("DELETE FROM " + tab);
                        changes++;
                    }
                    if (type == "geckoHistory")
                    {
                        if (db.Scalar("SELECT COUNT(*) FROM moz_bookmarks") < 0)
                            throw new InvalidDataException("moz_bookmarks");
                        db.Exec("DELETE FROM moz_places WHERE foreign_count=0 AND id NOT IN (SELECT fk FROM moz_bookmarks WHERE fk IS NOT NULL); UPDATE moz_places SET visit_count=0,last_visit_date=NULL;");
                    }
                    if (changes == 0)
                        throw new InvalidDataException();
                    db.Exec("COMMIT;");
                }
                catch { try { db.Exec("ROLLBACK;"); } catch { } throw; }
                try
                {
                    db.Exec("VACUUM;");
                }
                catch { throw new IOException(L.T("记录已清除，数据库压缩失败。", "Records erased. Database compaction failed.")); }
            }
        }
    }
    internal sealed partial class Recognizer
    {
        static readonly string[] Chromium = new[]{
        @"Chrome|chrome|Google\Chrome\User Data",@"Chrome Beta|chrome|Google\Chrome Beta\User Data",@"Chrome Canary|chrome|Google\Chrome SxS\User Data",
        @"Chromium|chrome|Chromium\User Data",@"Edge|msedge|Microsoft\Edge\User Data",@"Edge Beta|msedge|Microsoft\Edge Beta\User Data",
        @"Brave|brave|BraveSoftware\Brave-Browser\User Data",@"Vivaldi|vivaldi|Vivaldi\User Data",@"Arc|arc|Arc\User Data",
        @"Comet|comet|Perplexity\Comet\User Data",@"Yandex|browser|Yandex\YandexBrowser\User Data",@"Dia|dia|Dia\User Data",
        @"Opera|opera|Opera Software\Opera Stable",@"Opera GX|opera|Opera Software\Opera GX Stable"};
        void Browsers()
        {
            foreach (var spec in Chromium)
            {
                var bits = spec.Split('|');
                var baseDir = At(F.Join(bits[0].StartsWith("Opera") ? rules.Roaming : rules.Local, bits[2]));
                if (baseDir == null)
                    continue;
                foreach (var profile in baseDir.Children.Where(n => n.IsDir && !n.Skipped && !n.Denied).Concat(new[] { baseDir }))
                    if (profile.Has("History", "Cookies", "Web Data") || profile.Find(@"Network\Cookies") != null)
                        Browser(bits[0], bits[1], profile, false, null);
            }
            var packages = At(rules.Local + @"\Packages");
            if (packages != null)
                foreach (var app in packages.Children.Where(d => d.Name.StartsWith("TheBrowserCompany.Arc_", StringComparison.OrdinalIgnoreCase)))
                {
                    var root = app.Find(@"LocalCache\Local\Arc\User Data");
                    if (root == null)
                        continue;
                    foreach (var p in root.Children.Where(n => n.IsDir && n.Has("History", "Cookies", "Web Data")))
                        Browser("Arc", "Arc", p, false, null);
                }
            foreach (var spec in new[] { @"Firefox|firefox|Mozilla\Firefox", @"Zen|zen|zen", @"LibreWolf|librewolf|librewolf", @"Waterfox|waterfox|Waterfox", @"Floorp|floorp|Floorp" })
            {
                var b = spec.Split('|');
                var baseDir = At(F.Join(rules.Roaming, b[2]));
                if (baseDir == null)
                    continue;
                var root = baseDir.Child("Profiles") ?? baseDir;
                foreach (var profile in root.Children.Where(x => x.IsDir && !x.Skipped && x.Has("places.sqlite", "cookies.sqlite", "formhistory.sqlite")))
                {
                    var local = At(rules.Local + profile.Path.Substring(rules.Roaming.Length));
                    Browser(b[0], b[1], profile, true, local);
                }
            }
        }
        void Browser(string title, string process, Node p, bool gecko, Node local)
        {
            if (reserved.Contains(p))
                return;
            var g = Add("browser", title + "  ·  " + p.Name, p, T("只处理该用户资料的已选项目，操作前请完全退出浏览器。", "Only selected data for this profile. Quit the browser first."));
            var owner = report.things.FirstOrDefault(x => x.kind == "app" &&
                (x.title.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0 || x.icon != null && F.Eq(PathName(x.icon), process)));
            if (owner != null)
                g.icon = owner.icon;
            else if (SyntheticApps == null && F.Eq(tree.Location, Io.Os))
                g.detail = T("未检测到应用注册信息。", "No app registration found. ") + g.detail;
            reserved.Add(p);
            Action<string, string, string, string> database = (name, key, label, why) =>
            {
                var n = p.Find(name);
                if (n == null || n.IsDir || n.Incomplete)
                    return;
                long count = BrowserStore.Count(n.Path, key);
                if (count <= 0)
                    return;
                var list = new List<Node> { n };
                if (key == "history")
                    foreach (var side in new[] { "Top Sites", "Shortcuts", "Network Action Predictor", "HistoryEmbeddings" })
                    {
                        var sideDb = p.Find(side);
                        if (sideDb != null && BrowserStore.Count(sideDb.Path, "sites") > 0)
                            list.Add(sideDb);
                    }
                var c = Offer(g, key, label, list, "erase", why, null);
                c.records = count;
                c.bytes = 0;
                c.action.profile = key;
                c.warnings.Add(T("永久清除本机记录，无法撤销。同步账户中的记录可能仍然存在。", "Permanent local removal. Synced account data may remain."));
            };
            if (gecko)
                database("places.sqlite", "geckoHistory", T("浏览和下载记录", "Browsing and download history"), T("保留书签与下载文件。", "Bookmarks and downloaded files stay."));
            else
            {
                database("History", "history", T("浏览记录", "Browsing history"), T("清除访问记录和网址建议，保留下载列表。", "Clear visits and suggestions, keeping the download list."));
                database("History", "downloads", T("下载记录", "Download history"), T("仅清除下载列表，保留下载文件。", "Clear the list, keeping downloaded files."));
            }
            database(gecko ? "cookies.sqlite" : p.Find(@"Network\Cookies") != null ? @"Network\Cookies" : "Cookies", gecko ? "geckoCookies" : "cookie", "Cookie", T("网站会退出登录。", "Signs you out of websites."));
            database(gecko ? "formhistory.sqlite" : "Web Data", gecko ? "geckoForm" : "form", T("表单自动填充记录", "Form history"), T("保留密码、地址和支付信息。", "Passwords, addresses and payment details stay."));
            var tabs = (gecko ? new[] { "sessionstore.jsonlz4", "sessionstore-backups" } : new[] { "Sessions", "Sessions_Encrypted", "Current Session", "Current Tabs", "Last Session", "Last Tabs" }).Select(p.Find).Where(n => n != null).ToList();
            if (tabs.Count > 0)
            {
                var c = Offer(g, "tabs", T("上次打开的标签页", "Previous tabs"), tabs, "erase", T("将无法恢复这些窗口与标签页。", "Last session windows and tabs cannot be restored."), null);
                c.action.profile = "tabs";
            }
            var cache = (gecko ? new[] { "cache2", "startupCache" } : new[] { "Cache", "Code Cache", "GPUCache", "GrShaderCache", @"Service Worker\CacheStorage" }).Select((local ?? p).Find).Where(n => n != null && n.Size > 0).ToArray();
            if (cache.Length > 0)
            {
                var c = Offer(g, "cache", T("网页缓存", "Web cache"), cache, "delete", T("缓存的图片、脚本及离线网页。", "Cached images, scripts and offline pages."), T("再次访问时下载", "Downloaded when browsing"));
                if (local != null)
                    g.bytes += c.bytes;
            }
            foreach (var c in g.items)
            {
                c.action.owner = process;
                c.preselected = false;
            }
        }
    }
}
