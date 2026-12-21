using System.Windows.Threading;
using System.IO;

namespace RelayTerm;

public sealed partial class TerminalPane
{
    // All decisions run on the UI thread. The reader accumulates only the
    // bounded reply to a Tab and schedules a check when a list is possible.
    private sealed class Reply(string prefix, bool reverse)
    {
        internal readonly TerminalSearchBuffer Buffer = new();
        internal readonly string Prefix = prefix;
        internal readonly bool Reverse = reverse;
        internal readonly long Started = Environment.TickCount64;
        internal int Size;
        internal bool HasLineBreak;
        internal int Queued;
    }

    private volatile Reply? pending;
    private TabCandidates? choices;
    private long lastSelection;

    internal void CancelCompletion()
    {
        pending = null;
        choices = null;
    }

    private bool CycleCompletion(bool reverse)
    {
        if (choices != null && Environment.TickCount64 - lastSelection < 15000)
            return InsertChoice(reverse);
        CancelCompletion();
        if (TabCandidates.Word(history.CurrentLine()) is { } word)
            pending = new Reply(word, reverse);
        return false; // give the shell its normal Tab first
    }

    private void ObserveCompletion(string text)
    {
        var reply = pending;
        if (reply == null)
        {
            if (text.Contains('\n') || IsFullScreen || wheel.TracksMouse)
                Interlocked.Exchange(ref choices, null);
            return;
        }
        if ((reply.Size += text.Length) > 16384 || Environment.TickCount64 - reply.Started > 2000 ||
            IsFullScreen || wheel.TracksMouse)
        {
            Interlocked.CompareExchange(ref pending, null, reply);
            return;
        }
        // ZLE redraws the command above the matches using cursor-up and a
        // bare CR. Treat both kinds of breaks as boundaries in this reply.
        reply.Buffer.Observe(text.Replace('\r', '\n'));
        reply.HasLineBreak |= text.Contains('\n') || text.Contains('\r');
        if (!reply.HasLineBreak || Interlocked.Exchange(ref reply.Queued, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref reply.Queued, 0);
            if (pending != reply || disposed || !IsVisible || !IsRunning || !InputOptions.CycleTab ||
                IsFullScreen || wheel.TracksMouse || Environment.TickCount64 - reply.Started > 2000) return;
            var list = TabCandidates.Parse(reply.Prefix, reply.Buffer.Snapshot());
            if (list == null || Interlocked.CompareExchange(ref pending, null, reply) != reply) return;
            choices = list;
            InsertChoice(reply.Reverse);
        }, DispatcherPriority.Background);
    }

    private bool InsertChoice(bool reverse)
    {
        var current = Volatile.Read(ref choices);
        if (current == null) return false;
        var suffix = current.Step(reverse);
        lastSelection = Environment.TickCount64;
        try
        {
            if (ssh != null) ssh.Send(suffix);
            else pty.WriteToTerm(suffix);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { CancelCompletion(); }
        return true;
    }
}
