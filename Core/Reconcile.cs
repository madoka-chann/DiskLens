using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace DiskLens;

internal sealed partial class Engine
{
    // A watcher event cannot tell us how far NTFS has advanced beyond the
    // processed batch. Replay from the last proven checkpoint on next launch.
    public Catalog Update(Catalog old, IEnumerable<string> changes, bool checkpoint,
        Executor completed = null)
    {
        var timer = Stopwatch.StartNew();
        var original = old.Tree ?? throw new IndexRequired();
        var tree = original.ForPatch(Token, completed?.Removed);
        var paths = changes.Where(p => F.Inside(p, tree.Location)).ToHashSet(Io.CI);
        if (completed != null)
        {
            paths.UnionWith(completed.Touched);
            // Directory writes change when an entry is removed. Refresh just
            // those parents, never enumerate them or reopen removed subtrees.
            foreach (var n in completed.Removed)
                if (n.Parent != null && n.Parent != original.Root)
                    paths.Add(n.Parent.Path);
            if (completed.ExternalChanges)
                tree.NeedsReview = true;
        }
        tree.Patch(paths, Token);
        var report = Catalog(tree, old);
        report.seconds = timer.Elapsed.TotalSeconds;
        report.createdAt = tree.Stamp;
        report.numbersExpired = completed != null || old.numbersExpired;
        try
        {
            if (checkpoint || completed != null)
                Persist(report, Io.Load<long[]>(tree.IndexFile + ".cursor"));
            else
                Persist(report, null, false);
        }
        catch (Exception ex) when (completed != null && ex is IOException or UnauthorizedAccessException)
        {
            report.needsReview = tree.NeedsReview = true;
            completed.LogWarning = L.T("清单已更新，但保存索引失败。", "Updated the list but could not save the index. ") + ex.Message;
        }
        return report;
    }

    // Only the user-approved items are checked on disk. The executor records
    // successful operations on their original nodes, even if the plan stops.
    public Catalog Clean(Catalog source, IReadOnlyList<Choice> chosen, Executor executor, Live watcher = null)
    {
        if (source.Tree == null || !Io.Identity(source.root, out var current) ||
            !Win.Plain(source.root) || current.Id != source.Tree.Root.Id ||
            current.Created != source.Tree.Root.Created || source.key != Io.VolKey(source.root))
            throw new IOException(L.T("扫描范围已变化，请手动重扫。", "Scope changed. Rescan manually."));
        Token.ThrowIfCancellationRequested();
        var cursor = watcher?.Running == true ? null : Changes.Cursor(source.root);
        Invalidate(source);
        executor.Run(chosen, source);

        // A cancelled operation may already have removed part of an item.
        // Finish bookkeeping independently of the cancelled execution token.
        var writer = new Engine(Rules, CancellationToken.None)
        {
            Activity = Activity, Browsers = Browsers, Apps = Apps, Days = Days
        };
        var paths = new HashSet<string>(Io.CI);
        if (watcher != null)
            paths.UnionWith(watcher.Take(true));
        if (cursor != null && executor.ExternalChanges)
        {
            var extra = Changes.Since(source.Tree, cursor, Changes.Cursor(source.root), CancellationToken.None);
            if (extra != null)
                paths.UnionWith(extra);
        }
        if (executor.Removed.Count != 0)
        {
            var removed = executor.Removed.Select(n => n.Path).ToHashSet(Io.CI);
            paths.RemoveWhere(p =>
            {
                for (var d = p; d.Length > source.root.Length; d = F.Dir(d))
                    if (removed.Contains(d))
                        return true;
                return false;
            });
        }
        return writer.Update(source, paths, true, executor);
    }
}
