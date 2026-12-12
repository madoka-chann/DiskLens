using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Diagnostics;
namespace DiskLens
{
    internal class Suite
    {
        static string root, home; static Rules rules;
        static CancellationToken token = CancellationToken.None;
        static int count;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string file, string other, IntPtr unused);
        static void Check(bool ok, string text)
        {
            if (!ok)
                throw new Exception(text);
            Console.WriteLine("PASS " + (++count) + " " + text);
        }
        static string Put(string rel, int size = 1024, string text = null)
        {
            string p = F.Join(home, rel);
            Directory.CreateDirectory(F.Dir(p));
            if (text != null)
                File.WriteAllText(p, text, Io.Utf);
            else
            {
                var b = new byte[size];
                b[size - 1] = 1;
                File.WriteAllBytes(p, b);
            }
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-55));
            return p;
        }
        static Catalog Inspect()
        {
            var t = new DiskTree(rules).Scan(home, 4, token);
            var rec = new Recognizer(t, 30, token);
            rec.SyntheticApps = new List<Install>();
            return rec.Run();
        }
        static LogEntry Run(Choice x, bool done = true)
        {
            var ex = new Executor(rules, home, token);
            ex.Run(new[] { x }, Inspect());
            var e = ex.Log.First();
            Console.WriteLine(x.label + " " + e.result + " " + e.message);
            if (done)
                Check(e.result == "done", x.action.op + " successful");
            return e;
        }
        static void Fixture()
        {
            var app = Put(@"code\sleeping\package.json", 1, "{}");
            Put(@"code\sleeping\package-lock.json", 1, "{}");
            Put(@"code\sleeping\node_modules\dep\test.bin", 21000000);
            Put(@"code\other\pyproject.toml");
            Put(@"code\other\.venv\pyvenv.cfg");
            Put(@"code\other\.venv\Lib\site-packages\Demo-2.dist-info\METADATA", 1, "Name: Demo\nVersion: 2\n");
            Put(@"code\other\.venv\Lib\test.bin", 1500000);
            Put(@"code\busy\package.json");
            Put(@"code\busy\yarn.lock");
            Put(@"code\busy\node_modules\a.bin", 1300000);
            var activity = Put(@".codex\sessions\2026\01\01\signal.jsonl", 1, Io.Json(new
            {
                payload = new
                {
                    cwd = F.Join(home, @"code\busy")
                }
            }));
            File.SetLastWriteTimeUtc(activity, DateTime.UtcNow);
            Put(@"OneDrive - Tests\cloud.mp4", 7000);
            Put(@"code\hidden\.git\secret", 5000);
            var abc = Put(@"shared\a.dat", 50000);
            Check(CreateHardLinkW(F.Join(home, @"shared\b.dat"), abc, IntPtr.Zero), "hardlink fixture");
            Put(@".cache\huggingface\hub\models--team--weights\blobs\weights.bin", 14000);
            Put(@".lmstudio\models\person\project\weight.gguf", 20000);
            Put(@".cache\modelscope\hub\person\repo\weights.pt", 12000);
            Put(@"local\Programs\Pocket\Pocket.exe", 1300000);
            Put(@"local\Pocket\Cache\image.tmp", 1400000);
            Put(@"roaming\Pocket\settings.json", 1, "{}");
            var p = F.Join(home, @"local\Google\Chrome\User Data\Default");
            Directory.CreateDirectory(p);
            using (var db = new BrowserStore(F.Join(p, "History"), true, true))
                db.Exec("CREATE TABLE urls(id INTEGER);CREATE TABLE visits(id INTEGER);CREATE TABLE downloads(id INTEGER); INSERT INTO downloads VALUES(1); INSERT INTO visits VALUES (1);INSERT INTO urls VALUES (1),(2);");
            using (var db = new BrowserStore(F.Join(p, "Web Data"), true, true))
                db.Exec("CREATE TABLE autofill(id INTEGER);CREATE TABLE credit_cards(id INTEGER);INSERT INTO autofill VALUES(1);INSERT INTO credit_cards VALUES(1);");
            p = F.Join(home, @"roaming\Mozilla\Firefox\Profiles\alpha");
            Directory.CreateDirectory(p);
            using (var db = new BrowserStore(F.Join(p, "places.sqlite"), true, true))
                db.Exec("CREATE TABLE moz_places(id INTEGER,foreign_count INTEGER,visit_count INTEGER,last_visit_date INTEGER);CREATE TABLE moz_bookmarks(fk INTEGER);CREATE TABLE moz_historyvisits(id INTEGER);INSERT INTO moz_places VALUES(1,0,1,0),(2,1,5,0);INSERT INTO moz_bookmarks VALUES(2);INSERT INTO moz_historyvisits VALUES(1)");
            foreach (var d in Directory.GetDirectories(home, "*", SearchOption.AllDirectories))
                Directory.SetLastWriteTimeUtc(d, DateTime.UtcNow.AddDays(-50));
        }
        static void BrowserTests()
        {
            var r = Inspect();
            var chrome = r.things.First(g => g.kind == "browser" && g.title.StartsWith("Chrome"));
            var ff = r.things.First(g => g.kind == "browser" && g.title.StartsWith("Firefox"));
            Check(chrome.items.Count == 3 && chrome.items.All(i => !i.preselected), "separate history, download and form items, nothing selected");
            var h = chrome.items.First(i => i.action.profile == "history");
            Check(h.records == 2, "count only");
            using (var file = File.Open(h.path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool aborted = false;
                try
                {
                    BrowserStore.Clear(h.path, "history");
                }
                catch (IOException) { aborted = true; }
                Check(aborted, "busy database refused");
            }
            BrowserStore.Clear(h.path, "history");
            Check(BrowserStore.Count(h.path, "history") == 0 && BrowserStore.Count(h.path, "downloads") == 1, "downloads survive history removal");
            var f = chrome.items.First(i => i.action.profile == "form");
            BrowserStore.Clear(f.path, "form");
            using (var db = new BrowserStore(f.path))
                Check(db.Scalar("SELECT COUNT(*) FROM credit_cards") == 1 && db.Scalar("SELECT COUNT(*) FROM autofill") == 0, "payment data left intact");
            var places = ff.items.First().path;
            BrowserStore.Clear(places, "geckoHistory");
            using (var db = new BrowserStore(places))
                Check(db.Scalar("SELECT COUNT(*) FROM moz_bookmarks") == 1 && db.Scalar("SELECT COUNT(*) FROM moz_places WHERE id=2 AND visit_count=0") == 1, "Firefox bookmark preserved");
            string rollback = F.Join(root, "rollback.db");
            using (var db = new BrowserStore(rollback, true, true))
                db.Exec("CREATE TABLE visits(n INTEGER); INSERT INTO visits VALUES(1);CREATE TABLE urls(n INTEGER);CREATE TRIGGER x BEFORE DELETE ON urls BEGIN SELECT RAISE(ABORT,'stop'); END;");
            try
            {
                BrowserStore.Clear(rollback, "history");
            }
            catch { }
            using (var db = new BrowserStore(rollback))
                Check(db.Scalar("SELECT COUNT(*) FROM visits") == 1, "transaction rollback");
        }
        static void LiveTests()
        {
            string state = F.Join(root, "state");
            Io.Base = state;
            var e = new Engine(rules, token) { Apps = false };
            var cat = e.Build(home, true, true);
            var x = e.Last(home);
            Check(x != null && x.Items.Count() == cat.Items.Count(), "saved report and stable numbering");
            Check(cat.categories.Values.Sum() == cat.scanned && cat.duplicates == 1, "allocation dedup and category totals");
            var file = F.Join(home, @"shared\a.dat");
            var n = cat.Tree.Find(file);
            Check(n.Shared && Recognizer.Independent(n) == 0, "shared data not counted as single-file release");
            using (var live = new Live(cat.Tree))
            {
                Put(@"new\added.txt", 77777);
                Thread.Sleep(480);
                var changed = live.Take(true);
                Check(changed.Length != 0, "live watcher");
                var cursor = Changes.Cursor(home);
                var copy = cat.Tree.ForPatch(token);
                copy.Patch(changed, token);
                var target = F.Join(home, @"new\added.txt");
                Check(cat.Tree.Find(target) == null && copy.Find(target) != null, "incremental patch keeps the displayed tree isolated");
                var baseline = File.ReadAllBytes(copy.IndexFile);
                var cursorBefore = File.ReadAllBytes(copy.IndexFile + ".cursor");
                e.Persist(e.Catalog(copy), cursor, false);
                Check(baseline.SequenceEqual(File.ReadAllBytes(copy.IndexFile)) &&
                    cursorBefore.SequenceEqual(File.ReadAllBytes(copy.IndexFile + ".cursor")), "report-only refresh preserves the offline checkpoint");
                var disk = new DiskTree(rules);
                var loaded = disk.Load(home, token);
                var old = Io.Load<long[]>(disk.IndexFile + ".cursor");
                var delta = loaded ? Changes.Since(disk, old, cursor, token) : null;
                Console.WriteLine("Loaded " + loaded + " read cursor " + (old != null) + " changes " + (delta == null ? -1 : delta.Count));
                var now = e.Build(home, false, true);
                Console.WriteLine("NTFS journal cursor " + (cursor != null) + " recovered " + e.Recovered);
                Check(e.Recovered && (delta != null
                    ? now.Tree.Find(target) != null && now.scanned > cat.scanned
                    : now.needsReview && now.scanned == cat.scanned), "offline catch-up or an explicit stale index, never a fallback scan");
                var tmp = new DiskTree(rules);
                Check(tmp.Load(home, token) && tmp.Bytes == now.scanned, "binary index round trip");
                var previous = History.Read(now.key).Last();
                History.Snap(cat, "2001-01-01");
                History.Snap(now, "2001-01-01");
                Check(History.Read(now.key).Count == 2 && History.Changes(previous, null).Count > 0, "daily snapshot replacement");
            }
        }
        static void DeltaTests()
        {
            string scope = F.Join(home, "events");
            foreach (string name in new[] { "one", "two", "three" })
            {
                Put(@"events\" + name + @"\package.json", 1, "{}");
                Put(@"events\" + name + @"\package-lock.json", 1, "{}");
                Put(@"events\" + name + @"\node_modules\dep\old.bin", 2100000);
            }
            var e = new Engine(rules, token) { Activity = false, Apps = false, Browsers = false };
            bool requiresScan = false;
            try { e.Build(scope, false, true); }
            catch (IndexRequired) { requiresScan = true; }
            Check(requiresScan, "missing index waits for manual scan");
            var original = e.Build(scope, true, true);
            var sentinel = Put(@"events\unreported.txt", 2345);
            var nested = Put(@"events\one\not-reported.txt", 1234);
            var announced = Put(@"events\one\reported.txt", 20480);
            var delta = e.Update(original, [scope, F.Dir(announced), announced], true);
            Check(delta.needsReview && delta.Tree.Find(announced)?.Logical == 20480 &&
                delta.Tree.Find(sentinel) == null && delta.Tree.Find(nested) == null, "root overflow and folder event never enumerate unrelated files");
            Check(original.Tree.Find(announced) == null && delta.files == original.files + 1, "point update leaves original view intact");
            Io.Save(delta.Tree.IndexFile + ".cursor", Array.Empty<long>());
            var cached = e.Build(scope, false, true);
            Check(cached.needsReview && cached.Tree.Find(sentinel) == null && cached.Tree.Find(announced) != null,
                "journal gap retains index and marks it incomplete");
            var moved = F.Join(scope, "renamed.txt");
            File.Move(announced, moved);
            var renamed = e.Update(cached, [announced, moved], true);
            Check(renamed.Tree.Find(announced) == null && renamed.Tree.Find(moved)?.Logical == 20480, "rename updates both ends");
            var target = renamed.things.Single(g => g.title == "one").items.Single();
            var stale = renamed.things.Single(g => g.title == "two").items.Single();
            var untouched = renamed.things.Single(g => g.title == "three").items.Single();
            var added = Put(@"events\two\node_modules\dep\fresh.bin", 6789);
            var run = new Executor(rules, scope, token);
            var after = e.Clean(renamed, [target, stale], run);
            Check(run.Log.Count == 2 && run.Log[0].result == "done" && run.Log[1].result == "skipped" && File.Exists(added),
                "changed nested directory prevents deletion without global preflight scan");
            Check(after.Tree.Find(target.path) == null && after.Tree.Find(stale.path) != null &&
                after.Items.Any(i => i.id == untouched.id) && !after.Items.Any(i => i.id == target.id),
                "cleanup removes only successes and preserves untouched and skipped choices");
            Check(after.scanned == renamed.scanned - target.bytes && after.categories.Values.Sum() == after.scanned &&
                after.Tree.Find(sentinel) == null && renamed.Tree.Find(target.path) != null, "remaining allocation derived from executed items only");
            var saved = new DiskTree(rules);
            Check(saved.Load(scope, token) && saved.Find(target.path) == null && saved.Find(sentinel) == null &&
                e.Last(scope, false).numbersExpired, "post-cleanup checkpoint and obsolete CLI numbers");
            using var cancel = new CancellationTokenSource();
            var interrupted = new Executor(rules, scope, cancel.Token) { Signal = (_, entry) => { if (entry != null) cancel.Cancel(); } };
            var last = after.Items.Single(i => i.id == untouched.id);
            var stopped = e.Clean(after, [last, after.Items.Single(i => i.id == stale.id)], interrupted);
            Check(interrupted.Log.Count == 1 && stopped.Tree.Find(last.path) == null && stopped.Tree.Find(stale.path) != null,
                "cancellation keeps finished changes and untouched items");
            var rescanned = e.Build(scope, true, true);
            Check(rescanned.Tree.Find(sentinel) != null && rescanned.Tree.Find(nested) != null && !rescanned.needsReview,
                "only an explicit scan discovers unreported files");
        }
        static void Workflow(bool recycle)
        {
            var r = Inspect();
            var old = r.things.Single(g => g.kind == "project" && g.title == "sleeping");
            Check(old.items.Single().preselected && old.items[0].restore == "npm ci", "sleep gate + lockfile");
            var py = r.things.Single(g => g.kind == "project" && g.title == "other");
            Check(!py.items.First().preselected && py.items.First().warnings.Count > 0, "unlocked venv not preselected");
            Check(r.things.Any(g => g.title == "busy" && g.activitySource == "Codex" && g.items.All(c => !c.preselected)), "session working directory activity");
            Check(r.things.Count(g => g.kind == "model") == 3 && r.things.Where(g => g.kind == "model").All(g => g.items.All(x => !x.preselected)), "three model stores, opt-in only");
            var app = r.things.Single(g => g.kind == "app" && g.title == "Pocket");
            Check(app.items.Count == 2 && Plan.Distinct(app.items).Count == 1, "uninstall includes caches");
            Run(app.items.Single(i => i.tier == 1));
            Check(File.Exists(F.Join(home, @"local\Programs\Pocket\Pocket.exe")) && File.Exists(F.Join(home, @"roaming\Pocket\settings.json")), "keep app and settings");
            var first = old.items[0];
            string locked = F.Join(home, @"code\sleeping\node_modules\dep\test.bin");
            using (var file = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(Run(first, false).result != "done", "in-use file blocked");
            Put(@"code\sleeping\node_modules\changed.dat", 8192);
            Check(Run(first, false).result == "skipped" && File.Exists(locked), "stale plan rejected");
            var item = Inspect().things.Single(g => g.title == "sleeping").items.First();
            Run(item);
            Check(!Directory.Exists(item.path) && File.Exists(F.Join(home, @"code\sleeping\package.json")), "only approved artifacts removed");
            Run(py.items.First());
            Check(LogEntry.Recent().Any(e => e.result == "done" && e.restore != null && e.restore.Contains(".txt")), "environment manifest and journal");
            var guard = new RecycleGuard();
            Check(guard.PreDeleteItem(0, IntPtr.Zero) != 0 && guard.PreDeleteItem(128, IntPtr.Zero) == 0, "reject permanent fallback");
            if (recycle)
            {
                string file = Put("single-recycle-test-" + Guid.NewGuid().ToString("N") + ".txt", 72);
                Recycle.Move(file, token);
                Check(!File.Exists(file), "Windows Recycle Bin on synthetic file");
            }
        }
        static void GitTests()
        {
            var git = Runner.Find("git");
            if (git == null)
            {
                Console.WriteLine("SKIP git");
                return;
            }
            Put(@"code\safe\.gitignore", 0, "dist/\nbuild/\nout/\nobj/\n");
            Put(@"code\safe\Example.csproj");
            Put(@"code\safe\package.json");
            Put(@"code\safe\dist\file.bin", 1100000);
            Put(@"code\safe\build\tracked.txt", 1100000);
            Put(@"code\safe\out\render.mp4", 1100000);
            Put(@"code\safe\obj\project.assets.json", 1100000);
            string repo = F.Join(home, @"code\safe");
            int rc;
            Runner.Run(git, new[] { "-c", "core.hooksPath=NUL", "init", "-q" }, repo, 5000, token, out rc);
            Check(rc == 0 && Runner.GitSafe(F.Join(repo, "dist"), true), "gitignore confirmed by Git");
            Runner.Run(git, new[] { "-c", "core.hooksPath=NUL", "add", "-f", "--", "build/tracked.txt" }, repo, 5000, token, out rc);
            Check(rc == 0 && !Runner.GitSafe(F.Join(repo, "build"), false), "tracked file vetoes ignored build directory");
            var p = Inspect().things.Single(g => F.Eq(g.path, repo) && g.kind == "project");
            Check(p.items.Count == 2 && p.items.Any(x => x.label == "dist") && p.items.Any(x => x.restore == "dotnet build"), "tracked files and media retained, .NET obj recognized");
        }
        static void ModelTests()
        {
            string digest = new string('a', 64);
            string json = "{\"layers\":[{\"digest\":\"sha256:" + digest + "\"}]}";
            Put(@".ollama\models\blobs\sha256-" + digest, 123456);
            foreach (string who in new[] { "one", "two" })
                Put(@".ollama\models\manifests\registry.ollama.ai\library\" + who + @"\latest", 1, json);
            Put(@"local\npm-cache\_npx\hash\package.json", 1, "{\"dependencies\":{\"test-pkg\":\"1\"}}");
            Put(@"local\npm-cache\_npx\hash\package\bin.exe", 1050000);
            var r = Inspect();
            var g = r.things.First(t => t.title == "Ollama");
            Check(g.items.Count == 2 && g.items.All(i => i.estimate == 0 && i.action.sharedLayers.Count == 1), "Ollama shared layer parsing");
            foreach (var i in g.items)
            {
                i.tier = 1;
                i.action.op = "tool";
            }
            Check(new Plan(g.items, r.Tree).Estimate == g.items[0].bytes && new Plan(g.items.Take(1), r.Tree).Estimate == 0, "shared layer requires every owner");
            Check(r.things.Single(t => t.title == "npx").items.First().label == "test-pkg", "npx package identity");
            string p = F.Join(home, @"code\fake\.venv");
            Put(@"code\fake\pyproject.toml");
            Put(@"code\fake\.venv\important", 2000000);
            Check(!Inspect().Items.Any(i => i.path == p), "unverified venv is not a deletion candidate");
        }
        static void MediaTests()
        {
            string folder = F.Join(home, @"films\scene\frames");
            Directory.CreateDirectory(folder);
            string first = F.Join(folder, "img0001.bmp");
            using (var bmp = new System.Drawing.Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                bmp.Save(first, System.Drawing.Imaging.ImageFormat.Bmp);
            File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddDays(-50));
            for (int i = 2; i <= 300; i++)
                File.Copy(first, F.Join(folder, "img" + i.ToString("D4") + ".bmp"));
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddDays(-49));
            var item = Inspect().Items.Single(i => i.Group.kind == "media");
            Check(item.action.op == "trash" && !item.preselected, "300-frame sequence without a matching export");
            string video = F.Join(home, @"films\scene\export.mp4");
            if (Runner.Find("ffmpeg") != null && Runner.Find("ffprobe") != null)
            {
                int rc;
                Runner.Run(Runner.Find("ffmpeg"), new[] { "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:size=256x256:rate=30", "-frames:v", "300", "-c:v", "mpeg4", video }, null, 15000, token, out rc);
                var match = Inspect().Items.Single(i => i.Group.kind == "media");
                Check(rc == 0 && match.action.target == video && match.action.op == "delete" && match.preselected, "matched export by size, time and frame count");
                var export = new Choice { id = "export", Group = new Group { kind = "largeFile" }, tier = 2, action = new Step { op = "trash", paths = new() { video } } };
                Check(Plan.Distinct(new[] { match, export }).Single() == match, "never select both the export and the matched render");
                File.SetLastWriteTimeUtc(video, DateTime.UtcNow.AddDays(-100));
                Check(Run(match, false).result == "skipped" && File.Exists(first), "stale video cannot justify deletion");
            }
            Put(@"films\scene\frames\notes.txt");
            Check(!Inspect().Items.Any(i => i.Group.kind == "media" && i.preselected), "mixed source folder requires review");
        }
        static string Cli(params string[] args)
        {
            int status;
            string message = Runner.Run(F.Join(AppDomain.CurrentDomain.BaseDirectory, "smd.exe"),
                args.Concat(new[] { "--no-activity", "--no-browsers", "--json" }), null, 30000, token, out status);
            if (status != 0)
                throw new Exception("smd " + args.First() + " " + message);
            return message.TrimStart('\uFEFF');
        }
        static void CliTests()
        {
            string project = F.Join(home, @"cli\示例 project");
            var dep = Put(@"cli\示例 project\node_modules\dep.bin", 2200000);
            var src = Put(@"cli\示例 project\package.json", 1, "{}");
            Put(@"cli\示例 project\package-lock.json", 1, "{}");
            Environment.SetEnvironmentVariable("SMD_HOME", F.Join(root, "cli-state"));
            Environment.SetEnvironmentVariable("SMD_LANG", "en");
            var report = Io.Parse<Catalog>(Cli("things", project, "--rescan"));
            Check(report.Items.Single().number == 1, "CLI item ids and Unicode path");
            Check(Cli("top", project, "--root", project, "-n", "1").Contains("node_modules"), "CLI index top");
            Check(Cli("reclaim", project, "--select", "1").Contains("\"dryRun\":true") && File.Exists(dep), "CLI dry run");
            Check(Cli("reclaim", project, "--add", "1", "--remove", "1").Contains("\"items\":[]"), "CLI selection arithmetic");
            Check(Cli("hibernate", project, "--yes").Contains("\"result\":\"done\"") && !File.Exists(dep) && File.Exists(src), "hibernate synthetic project only");
            var command = Io.Parse<string[]>(Cli("wake", project));
            Check(command.Length == 1 && command[0] == "cd /d \"" + project + "\" && npm ci" && !File.Exists(dep), "wake prints commands without executing");
            Check(Cli("journal").Contains("npm ci"), "CLI journal");
            Check(Io.Parse<object[]>(Cli("bench", project)).Length == 4, "benchmark thread counts");
            Check(Io.Parse<object[]>(Cli("scan", project, F.Dir(project), "--threads", "2")).Length == 2, "CLI multiple roots");
            Put(@"cli\示例 project\node_modules\dep.bin", 2200000);
            Cli("things", project, "--rescan");
            Check(Cli("reclaim", project, "--select", "1", "--yes").Contains("\"result\":\"done\"") && !File.Exists(dep) && File.Exists(src), "reclaim only the verified number");
            Check(!Directory.Exists(F.Join(project, "node_modules")), "source is still accessible after reclaim");
        }
        static void MoreBrowserTests()
        {
            string p = F.Join(root, "cookies.sqlite");
            using (var db = new BrowserStore(p, true, true))
                db.Exec("CREATE TABLE cookies(v INT); INSERT INTO cookies VALUES(1),(2); CREATE TABLE tokens(v INT); INSERT INTO tokens VALUES(3);");
            BrowserStore.Clear(p, "cookie");
            using (var db = new BrowserStore(p))
                Check(db.Scalar("SELECT COUNT(*) FROM cookies") == 0 && db.Scalar("SELECT COUNT(*) FROM tokens") == 1, "only designated browser tables change");
            string h = F.Join(root, "downloads.sqlite");
            using (var db = new BrowserStore(h, true, true))
                db.Exec("CREATE TABLE urls(id INT);INSERT INTO urls VALUES(1);CREATE TABLE downloads(id INT); INSERT INTO downloads VALUES(1);");
            BrowserStore.Clear(h, "downloads");
            Check(BrowserStore.Count(h, "downloads") == 0 && BrowserStore.Count(h, "history") == 1, "download erasure preserves history");
        }
        static void LongPathTest()
        {
            string path = F.Join(root, new string('a', 110) + "\\" + new string('b', 110) + "\\" + new string('c', 55) + @"\snapshot.json");
            Io.Save(path, new[] { "first" });
            Io.Save(path, new[] { "second" });
            Check(Io.Load<string[]>(path)?.Single() == "second", "atomic snapshot replacement beyond MAX_PATH");
        }
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                root = Path.Combine(Environment.GetEnvironmentVariable("DISKLENS_TEST_DIR") ?? Path.GetTempPath(), "DiskLens-tests-" + Guid.NewGuid().ToString("N"));
                home = F.Join(root, "profile");
                Io.Base = F.Join(root, "state");
                rules = new Rules(F.Join(home, "local"), home, F.Join(home, "roaming"));
                Console.WriteLine("Scratch " + root);
                foreach (string key in new[] { "HF_HOME", "HF_HUB_CACHE", "OLLAMA_MODELS", "MODELSCOPE_CACHE", "npm_config_cache", "UV_CACHE_DIR" })
                    Environment.SetEnvironmentVariable(key, null);
                global::Tests.Main();
                Fixture();
                BrowserTests();
                LiveTests();
                DeltaTests();
                Workflow(args.Contains("--recycle"));
                GitTests();
                ModelTests();
                MediaTests();
                CliTests();
                MoreBrowserTests();
                LongPathTest();
                Console.WriteLine("ALL PASS");
                return 0;
            }
            catch (Exception e) { Console.WriteLine(e); return 1; }
        }
    }
}
