using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace DiskLens;

internal sealed partial class Desk
{
    // A scan belongs to its location. Navigation only changes which session is painted.
    sealed class DiskSession
    {
        public readonly string Root;
        readonly Win.Info identity;
        public readonly HashSet<string> Selected = new();
        public Catalog Report;
        public Live Watcher;
        public Engine Worker;
        public CancellationTokenSource Cancel = new();
        public long LastCheckpoint, LastRefresh;
        public bool Refreshing, FullScan;
        public string Preview;

        public DiskSession(string root, bool sample = false)
        {
            Root = root;
            if (!sample)
                Io.Identity(root, out identity);
        }

        public bool IsCurrent() =>
            Win.Plain(Root) && Io.Identity(Root, out var now) &&
            now.Serial == identity.Serial && now.Id == identity.Id && now.Created == identity.Created;

        public void Stop()
        {
            Cancel.Cancel();
            Watcher?.Dispose();
            Watcher = null;
            Worker = null;
            Refreshing = false;
            Preview = null;
        }
    }

    readonly List<DiskSession> sessions = new();
    DiskSession active = new("", true);

    void Forget(DiskSession session)
    {
        sessions.Remove(session);
        session.Stop();
    }

    void ForgetOthers()
    {
        foreach (var session in sessions.ToArray())
            if (session != active)
                Forget(session);
        perDrive.Clear();
    }

    void TrimSessions()
    {
        // Bound both live handles and retained directory graphs. Keep the active
        // session first, then the most recently visited locations.
        const long maxInactiveNodes = 2_500_000;
        while (sessions.Count > 3 || sessions.Skip(1).Sum(s =>
            s.Report == null ? 0 : s.Report.files + s.Report.folders) > maxInactiveNodes)
        {
            var old = sessions[^1];
            if (old.Report?.key != null)
                perDrive[old.Report.key] = old.Selected;
            Forget(old);
        }
    }

    void Activate(DiskSession session)
    {
        if (active != session)
        {
            expanded.Clear();
            page = "overview";
            mapPath = query = "";
            showPlan = false;
        }
        active = session;
        sessions.Remove(session);
        sessions.Insert(0, session);
        TrimSessions();
    }

    void Display(bool retain = false)
    {
        if (working)
        {
            ShowProgress();
            return;
        }
        if (data == null)
        {
            ShowNoIndex();
            return;
        }
        long free = demo ? -1 : Io.Free(path);
        if (free >= 0)
            data.volumeFree = free;
        Ready();
        Paint(retain);
    }

    public void Scan(string dest, bool force)
    {
        if (cleaning || closed || showingResult)
            return;
        dest = Io.Full(string.IsNullOrEmpty(dest) ? Io.Os : dest);
        var session = sessions.FirstOrDefault(s => F.Eq(s.Root, dest));
        if (session != null && !demo && !session.IsCurrent())
        {
            Forget(session);
            session = null;
        }
        if (!force && session != null)
        {
            if (session != active)
            {
                Activate(session);
                Display();
            }
            return;
        }
        if (session == null)
            session = new DiskSession(dest, demo);
        else
        {
            session.Stop();
            session.Cancel = new CancellationTokenSource();
        }
        Activate(session);
        if (demo)
            Load(session, Demo.Make(dest));
        else
            Build(session, force);
    }

    void Stop()
    {
        var stopped = active;
        stopped.Stop();
        if (stopped.Report == null || !stopped.IsCurrent())
        {
            stopped.Report = null;
            sessions.Remove(stopped);
            var previous = sessions.FirstOrDefault(s => s.Report != null && s.IsCurrent());
            if (previous != null)
                Activate(previous);
        }
        else
        {
            stopped.Cancel = new CancellationTokenSource();
            if (prefs.Watch && !demo)
                stopped.Watcher = new Live(data.Tree);
        }
        if (data != null)
            Display();
        else
            ShowStopped();
        Status(T("已停止", "Stopped"), true);
    }

    async void Build(DiskSession session, bool force)
    {
        session.FullScan = force;
        var worker = session.Worker = NewEngine(session.Cancel.Token);
        if (session == active)
            ShowProgress();
        try
        {
            var result = await Task.Run(() => worker.Build(session.Root, force, true, old =>
            {
                var message = T("上次扫描 ", "Previous scan ") + Io.Date(old.createdAt) + "  ·  " + F.Size(old.scanned);
                Dispatcher.UIThread.Post(() =>
                {
                    if (worker != session.Worker || closed)
                        return;
                    session.Preview = message;
                    if (session == active)
                        ShowProgress();
                });
            }));
            if (closed || worker != session.Worker)
                return;
            if (!session.IsCurrent())
                throw new IOException(T("卷或根目录已变化，请重新扫描。", "Volume or root changed. Rescan."));
            session.Worker = null;
            session.LastCheckpoint = Io.Now;
            Load(session, result);
        }
        catch (IndexRequired)
        {
            if (closed || worker != session.Worker)
                return;
            session.Worker = null;
            if (session == active)
                ShowNoIndex();
        }
        catch (Exception e)
        {
            if (closed || worker.Token.IsCancellationRequested)
                return;
            if (session != active)
            {
                Forget(session);
                return;
            }
            Stop();
            Error(e);
        }
    }

    void Load(DiskSession session, Catalog report)
    {
        bool first = session.Report == null;
        session.Report = report;
        session.LastRefresh = Io.Now;
        if (first)
        {
            if (report.key != null && perDrive.Remove(report.key, out var ids))
                session.Selected.UnionWith(ids);
            else if (prefs.Preselect)
                session.Selected.UnionWith(report.Items.Where(i => i.preselected).Select(i => i.id));
        }
        session.Selected.IntersectWith(report.Items.Where(i => i.Enabled).Select(i => i.id));
        if (!demo && prefs.Watch && session.Watcher == null)
            session.Watcher = new Live(report.Tree);
        TrimSessions();
        if (session == active)
            Display(!first);
        if (!demo && report.files >= 100000)
            _ = ReleaseOldIndex();
    }
}
