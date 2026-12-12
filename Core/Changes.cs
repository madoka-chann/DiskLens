using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiskLens;

// Point reads only. A missing parent, a dropped event or a journal gap must
// never turn an incremental update into a recursive directory walk.
internal sealed partial class DiskTree
{
    internal static unsafe Node Metadata(string path, out bool absent)
    {
        absent = false;
        using var handle = Win.CreateFileW(@"\\?\" + path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            absent = Marshal.GetLastWin32Error() is 2 or 3;
            return null;
        }
        if (!Win.GetFileInformationByHandle(handle, out var info))
            return null;
        var n = new Node
        {
            Name = F.Leaf(path), Id = info.Id, Created = info.Created, Write = info.Write,
            Flags = info.Attr, Skipped = (info.Attr & Win.Bypass) != 0
        };
        if (n.IsDir || n.Skipped)
            return n;
        byte* standard = stackalloc byte[24];
        if (!Win.GetFileInformationByHandleEx(handle, 1, standard, 24))
            return null;
        n.Allocated = *(long*)standard;
        n.Logical = *(long*)(standard + 8);
        return n.Allocated < 0 || n.Logical < 0 ? null : n;
    }

    public void Patch(IEnumerable<string> paths, CancellationToken token)
    {
        var pending = new Dictionary<string, Node>(Io.CI);
        var detached = new Dictionary<(long, long), Node>();
        var requested = paths.ToHashSet(Io.CI);
        foreach (string path in requested)
        {
            token.ThrowIfCancellationRequested();
            if (!F.Inside(path, Location))
                continue;
            if (F.Eq(path, Location))
            {
                NeedsReview = true;
                continue;
            }
            if (path.Length > 32000 || !F.Eq(path, Io.Full(path)) || path.EndsWith('.') || path.EndsWith(' '))
            {
                NeedsReview = true;
                continue;
            }
            if (Block(path) || F.Inside(path, Io.Base))
                continue;
            string parent = F.Dir(path);
            if (!Win.Plain(parent))
            {
                // The corresponding parent deletion may also be in this batch.
                if (Find(path) != null && !requested.Contains(parent))
                    NeedsReview = true;
                continue;
            }
            var current = Metadata(path, out bool absent);
            if (current == null && !absent)
            {
                NeedsReview = true;
                continue;
            }
            var old = Find(parent)?.Child(F.Leaf(path));
            if (old != null && (absent || old.Id != current.Id || old.Created != current.Created ||
                old.IsDir != current.IsDir || old.Skipped != current.Skipped))
            {
                old.Parent.Kids.Remove(old);
                if (old.IsDir && !old.Skipped && old.Id != 0)
                    detached[(old.Id, old.Created)] = old;
            }
            if (!absent)
                pending[path] = current;
        }

        // Preserve a renamed directory's indexed children when the ID matches.
        foreach (var (path, current) in pending.OrderBy(pair => pair.Key.Length))
        {
            token.ThrowIfCancellationRequested();
            var parent = EnsureParent(F.Dir(path), 0);
            if (parent == null || !parent.IsDir || parent.Denied || parent.Skipped)
            {
                NeedsReview = true;
                continue;
            }
            parent.Kids ??= new List<Node>();
            var old = parent.Child(current.Name);
            if (current.IsDir && !current.Skipped)
            {
                var original = old;
                if (original == null)
                    detached.Remove((current.Id, current.Created), out original);
                if (original != null && original.Id == current.Id && original.Created == current.Created && !parent.Inside(original))
                {
                    original.Parent = parent;
                    original.Name = current.Name;
                    original.Write = current.Write;
                    original.Flags = current.Flags;
                    if (old == null)
                        parent.Kids.Add(original);
                    continue;
                }
                // A directory can have moved in from outside the monitored scope.
                // Keep known children only and prohibit recursive cleanup of this node.
                current.Partial = NeedsReview = true;
            }
            current.Parent = parent;
            if (old == null)
                parent.Kids.Add(current);
            else
                parent.Kids[parent.Kids.IndexOf(old)] = current;
        }
        Recount(token);
    }

    Node EnsureParent(string path, int depth)
    {
        if (!F.Inside(path, Location) || depth >= 240)
            return null;
        var known = Find(path);
        if (known != null)
            return known;
        if (path.Length <= Location.Length || Block(path))
            return null;
        var parent = EnsureParent(F.Dir(path), depth + 1);
        if (parent == null || parent.Skipped || parent.Denied || !parent.IsDir || parent.Child(F.Leaf(path)) != null)
            return null;
        var n = Metadata(path, out _);
        if (n == null || n.Skipped || !n.IsDir)
            return null;
        n.Parent = parent;
        n.Partial = NeedsReview = true;
        (parent.Kids ??= new List<Node>()).Add(n);
        return n;
    }
}
