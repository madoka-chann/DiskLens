using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;
using System.Drawing;
namespace DiskLens
{
    internal sealed partial class Recognizer
    {
        static readonly Regex Frame = new Regex(@"^(.+?|\b)([0-9]{3,})(\.[a-zA-Z0-9]+)$", RegexOptions.Compiled);
        static readonly HashSet<string> Pictures = new HashSet<string>(".png .jpg .jpeg .webp .bmp .exr .dpx .tga .tif .tiff".Split());
        static readonly HashSet<string> Movies = new HashSet<string>(".mp4 .m4v .mov .mkv .webm .avi".Split());
        sealed class Sequence
        {
            public Node Folder; public int Frames, Width, Height; public long Newest; public bool Mixed;
        }
        sealed class Movie
        {
            public double Count; public int Width, Height;
        }
        readonly Dictionary<Node, Movie> movieStats = new Dictionary<Node, Movie>();
        Movie Probe(Node video, bool image = false)
        {
            Movie m = null;
            if (movieStats.TryGetValue(video, out m))
                return m;
            try
            {
                int rc;
                string data = Runner.Run(Runner.Find("ffprobe"), new[] { "-v", "error", "-protocol_whitelist", "file", "-select_streams", "v:0", "-show_entries", "stream=width,height,nb_frames,duration,avg_frame_rate:format=duration", "-of", "default=noprint_wrappers=1", video.Path }, null, 7000, cancel, out rc);
                if (rc != 0 || data.Length == 0)
                {
                    movieStats[video] = null;
                    return null;
                }
                var fields = data.Split('\n').Where(s => s.Contains("=")).Select(s => s.Trim().Split('=')).GroupBy(x => x[0]).ToDictionary(g => g.Key, g => g.Last()[1]);
                m = new Movie { Width = int.Parse(fields["width"]), Height = int.Parse(fields["height"]) };
                if (!image)
                {
                    double count;
                    if (!fields.ContainsKey("nb_frames") || !double.TryParse(fields["nb_frames"], NumberStyles.Float, CultureInfo.InvariantCulture, out count) || count <= 0)
                    {
                        var fps = fields["avg_frame_rate"].Split('/');
                        count = double.Parse(fields["duration"], CultureInfo.InvariantCulture) * double.Parse(fps[0], CultureInfo.InvariantCulture) / double.Parse(fps[1], CultureInfo.InvariantCulture);
                    }
                    if (double.IsInfinity(count) || double.IsNaN(count) || count <= 0)
                        m = null;
                    else
                        m.Count = count;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { m = null; }
            movieStats[video] = m;
            return m;
        }
        bool Sample(Node n, out int w, out int h)
        {
            w = h = 0;
            try
            {
                using (var stream = new FileStream(n.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    using var image = Image.FromStream(stream, false, false);
                    w = image.Width;
                    h = image.Height;
                    if (image.PropertyIdList.Any(id => id == 0x010F || id == 0x0110 || id == 0x9003 || id == 0x9004))
                        return false;
                }
            }
            catch
            {
                if (new[] { ".jpg", ".jpeg", ".tif", ".tiff" }.Contains(n.Ext))
                    return false;
                var m = Probe(n, true);
                if (m == null)
                    return false;
                w = m.Width;
                h = m.Height;
            }
            return w > 0 && h > 0;
        }
        Sequence Inspect(Node dir)
        {
            var images = dir.Kids.Where(n => !n.IsDir && !n.Skipped && Pictures.Contains(n.Ext)).ToArray();
            if (images.Length < 300 || images.Sum(n => n.Logical) < 50000000)
                return null;
            var bucket = images.Select(n => new { n, m = Frame.Match(n.Name) }).Where(v => v.m.Success)
                .GroupBy(v => new { prefix = v.m.Groups[1].Value, digits = v.m.Groups[2].Length, ext = v.n.Ext }).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (bucket == null || bucket.Count() < 300 || bucket.Count() < images.Length * .9)
                return null;
            var seq = bucket.OrderBy(v => v.n.Name, StringComparer.Ordinal).ToList();
            long lo, hi;
            if (!long.TryParse(seq[0].m.Groups[2].Value, out lo) || !long.TryParse(seq.Last().m.Groups[2].Value, out hi) || hi - lo + 1.0 > seq.Count * 1.05)
                return null;
            var s = new Sequence { Folder = dir, Frames = seq.Count, Newest = seq.Max(v => v.n.Write), Mixed = seq.Count != dir.Kids.Count };
            foreach (int i in new[] { 0, seq.Count / 2, seq.Count - 1 })
            {
                int w, h;
                if (!Sample(seq[i].n, out w, out h) || s.Width > 0 && (w != s.Width || h != s.Height))
                    return null;
                s.Width = w;
                s.Height = h;
            }
            return s;
        }
        Node Owner(Node d)
        {
            for (Node p = d; p != null; p = p.Parent)
                if (projects.ContainsKey(p) || IsProject(p))
                    return p;
            return null;
        }
        void Frames()
        {
            var list = new List<Sequence>();
            foreach (var dir in dirs)
            {
                if (dir.Kids == null || dir.Kids.Count < 300 || dir.Logical < 50000000 || Excluded(dir))
                    continue;
                cancel.ThrowIfCancellationRequested();
                var s = Inspect(dir);
                if (s != null)
                    list.Add(s);
            }
            var holders = new HashSet<Node>(list.Select(s => s.Folder.Parent));
            var groups = new Dictionary<Node, Group>();
            foreach (var s in list)
            {
                var dir = s.Folder;
                if (dir.Parent == null)
                    continue;
                var owner = Owner(dir);
                if (owner == dir)
                    continue;
                var top = owner ?? dir.Parent.Parent ?? dir.Parent;
                if (top.Path.Length <= 3)
                    top = dir.Parent;
                Node match = null;
                for (Node p = dir.Parent; p != null && match == null; p = p.Parent)
                {
                    cancel.ThrowIfCancellationRequested();
                    var todo = new Queue<Node>();
                    todo.Enqueue(p);
                    double best = double.MaxValue;
                    while (todo.Count > 0)
                    {
                        var current = todo.Dequeue();
                        foreach (var v in current.Children)
                        {
                            if (v.IsDir)
                            {
                                if (!F.Eq(current.Path, tree.Location.Substring(0, 3)) && v != dir && !v.Skipped && !v.Denied && !reserved.Contains(v) && !holders.Contains(v) && !IsProject(v) && v != dir.Parent)
                                    todo.Enqueue(v);
                                continue;
                            }
                            if (v.Skipped || v.Write < s.Newest - 3000000000L || !Movies.Contains(v.Ext))
                                continue;
                            var m = Probe(v);
                            if (m == null)
                                continue;
                            double err = Math.Abs(m.Count - s.Frames);
                            if (err > Math.Max(3, .005 * m.Count) || err > best || err == best && match != null && match.Write >= v.Write)
                                continue;
                            if (Math.Abs(m.Width / (double)m.Height - s.Width / (double)s.Height) > .03)
                                continue;
                            best = err;
                            match = v;
                        }
                    }
                    if (p == top || p == tree.Root || p.Path.Length <= 3)
                        break;
                }
                Node groupRoot = owner ?? dir.Parent;
                Group g;
                if (!groups.TryGetValue(groupRoot, out g))
                {
                    g = Add("media", Title(groupRoot), null, null, groupRoot.Path);
                    g.path = groupRoot.Path;
                    groups[groupRoot] = g;
                }
                g.bytes += dir.Size;
                g.lastActive = Math.Max(g.lastActive, dir.Modified);
                g.activitySource = T("渲染", "Render");
                bool safe = match != null && !s.Mixed;
                string summary = string.Format("{0:N0} × {1}×{2}", s.Frames, s.Width, s.Height);
                string msg = match == null ? T("未找到帧数相符的成片。", "No matching final video.") : T("帧数与画幅匹配，成片位于 ", "Matching frame count and aspect ratio. ") + match.Path;
                var item = Offer(g, "frames", Title(dir) + "  ·  " + summary, new[] { dir }, safe ? "delete" : "trash", msg,
                    safe ? T("从原工程重新渲染。成片不能还原无损原始帧。", "Render again from the original project.") : T("从回收站还原", "Restore from Recycle Bin"), safe);
                if (s.Mixed)
                {
                    item.warnings.Add(T("还有其他文件，先检查完整目录。", "Additional files present. Review the entire folder."));
                    item.preselected = false;
                }
                if (match != null)
                {
                    item.action.target = match.Path;
                    item.action.stamps.Add(match.Mark());
                }
                if (!Runner.GitSafe(dir.Path, false))
                {
                    item.tier = 3;
                    item.action.op = "none";
                    item.preselected = false;
                    item.warnings.Add("Git");
                }
                reserved.Add(dir);
            }
        }
    }
}
