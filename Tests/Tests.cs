using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using DiskLens;
class Tests
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string x, string y, IntPtr r);
    static void Check(bool ok, string label)
    {
        if (!ok)
            throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
    static string root;
    static string FileAt(string path, int n = 8192, bool old = true)
    {
        path = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, Enumerable.Repeat((byte)37, n).ToArray());
        if (old)
        {
            File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-9));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-9));
        }
        return path;
    }
    public static void Main()
    {
        root = Path.Combine(Environment.GetEnvironmentVariable("DISKLENS_TEST_DIR") ?? Path.GetTempPath(), "isolated-" + Guid.NewGuid().ToString("N"));
        var rules = new Rules(root, root, root);
        var vault = new Vault(rules);
        string good = FileAt(@"Temp\old.tmp"), changed = FileAt(@"Temp\changed.tmp"), locked = FileAt(@"Temp\locked.tmp"), dupe = FileAt(@"Temp\hard.tmp");
        string recent = FileAt(@"Temp\recent.tmp", 8192, false), doc = FileAt(@"Temp\study.docx"), sub = FileAt(@"Temp\sub\old.tmp");
        FileAt(@"project\.git\ignore.tmp");
        FileAt(@"OneDrive - School\cloud.bin");
        FileAt(@"project\node_modules\dep\main.js");
        FileAt(@"demo\.venv\test.txt");
        FileAt(@"weights\test.safetensors");
        FileAt(@"GameD\Demo\test.pak");
        FileAt(@"photos.mp4", 1100000);
        for (int i = 0; i < 31; i++)
            FileAt("photos\\" + i.ToString("D5") + ".png");
        Check(CreateHardLinkW(Path.Combine(root, @"Temp\zz.tmp"), dupe, IntPtr.Zero), "create hard link");
        var r = new Scan(rules, CancellationToken.None).Run(root);
        Check(r.Items.Sum(x => x.Bytes) == r.Bytes && r.Bytes == r.Children.Sum(i => i.Bytes), "disjoint totals");
        Check(r.Protected >= 2 && r.Linked == 1 && r.Items.Count(x => x.Kind == Kind.Media) == 2 && r.Items.Any(i => i.Note.Contains("同名视频")), "frames, matching video, protected directories, hardlink");
        Check(r.Items.Count(x => x.Kind == Kind.Dev) == 2 && r.Items.Any(x => x.Kind == Kind.Model) && r.Items.Any(x => x.Kind == Kind.Game), "classification");
        var candidates = r.Items.Where(x => x.CanPick).SelectMany(x => x.Entries).ToList();
        Check(candidates.Count == 4 && File.Exists(recent) && File.Exists(doc) && File.Exists(sub), "strict cache inclusion");
        Check(!Directory.Exists(vault.Root) && r.Items.All(x => !x.Selected), "scan is read only and unselected");
        File.AppendAllText(changed, "test");
        using (var h = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var m = vault.Apply(candidates, Operation.Stage, null);
            Console.WriteLine(m.Summary + string.Join("\n", m.Messages));
            Check(m.Done == 1 && m.Miss == 3 && File.Exists(changed) && File.Exists(locked) && File.Exists(dupe) && !File.Exists(good), "skip shared, changed and locked");
        }
        var staged = new Vault(rules).Read();
        Check(staged.Count == 1 && staged[0].Count == 1, "restart vault recovery");
        FileAt(@"Temp\old.tmp", 12345, false);
        Check(vault.Apply(staged[0].Entries, Operation.Restore, null).Miss == 1 && new FileInfo(good).Length == 12345, "restore never overwrites");
        File.Move(good, good + ".collision");
        Check(vault.Apply(staged[0].Entries, Operation.Restore, null).Done == 1 && new FileInfo(good).Length == 8192 && vault.Read().Count == 0, "restore original");
        var chosen = candidates.Where(x => x.Path == good).ToArray();
        Check(vault.Apply(chosen, Operation.Stage, null).Done == 1, "restage");
        Check(vault.Apply(vault.Read()[0].Entries, Operation.Erase, null).Done == 1 && vault.Read().Count == 0 && File.Exists(dupe), "erase only test vault");
        Check(Report.Cell("=SUM(1)").StartsWith("\"'"), "CSV escaping");
        bool cancelled = false;
        try
        {
            new Scan(rules, new CancellationToken(true)).Run(root);
        }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "cancellation");
        Console.WriteLine(root);
    }
}
