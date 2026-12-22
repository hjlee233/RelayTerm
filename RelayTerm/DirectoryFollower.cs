using System.Windows.Threading;

namespace RelayTerm;

// Observe only the displayed browser's PTY. The upload observer has already
// parsed the VT stream into its RemoteDirectory by the time output reaches us.
internal sealed class DirectoryFollower : IDisposable
{
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private volatile Watch? active;
    private UploadLookup? pending;

    private sealed class Watch(Profile profile, RemoteDirectory directory,
        Func<CancellationToken, Task<string?>>? probe, Action<string?> changed)
    {
        // Browser sync and the upload destination preference are independent.
        internal readonly Profile Profile = profile with { Sftp = profile.Sftp with { PreferCurrent = true } };
        internal readonly RemoteDirectory Directory = directory;
        internal readonly Func<CancellationToken, Task<string?>>? Probe = probe;
        internal readonly Action<string?> Changed = changed;
        internal int Scheduled;
        internal long LastOutput;
        internal long NextProbe;
        internal bool Force = true;
        internal string? Previous;
        internal int LastCommand;
        internal bool HasPath;
        internal string? LastReport;
    }

    public DirectoryFollower()
    {
        timer.Interval = TimeSpan.FromMilliseconds(100);
        timer.Tick += Tick;
    }

    internal void Start(Profile profile, RemoteDirectory directory,
        Func<CancellationToken, Task<string?>>? probe, Action<string?> changed)
    {
        Stop();
        active = new Watch(profile, directory, probe, changed);
        timer.Start();
    }

    internal void Stop()
    {
        active = null;
        timer.Stop();
        pending?.Dispose();
        pending = null;
    }

    public void Dispose() => Stop();

    internal void Refresh()
    {
        if (active is not { } watch) return;
        watch.Force = true;
        pending?.Dispose();
        pending = null;
        timer.Start();
    }

    // Runs on the terminal reader. Coalesce large output bursts into one UI
    // notification. Never queue the terminal data itself on the dispatcher.
    internal void ObserveOutput(string output)
    {
        if (active is not { } watch || output.Length == 0) return;
        Interlocked.Exchange(ref watch.LastOutput, Environment.TickCount64);
        // Once the browser has a path, echoes from ordinary typing do not
        // warrant new exec channels. Enter invalidates even an absent OSC.
        if (Volatile.Read(ref watch.HasPath) &&
            watch.Directory.CommandRevision == Volatile.Read(ref watch.LastCommand) &&
            watch.Directory.CurrentFor(watch.Profile.Host) == Volatile.Read(ref watch.LastReport) &&
            !output.Contains('\n')) return;
        if (Interlocked.Exchange(ref watch.Scheduled, 1) == 0)
            ui.InvokeAsync(() => { if (watch == active) timer.Start(); }, DispatcherPriority.Background);
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (active is not { } watch || pending != null) return;
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref watch.LastOutput);
        if (!watch.Force && now - last < 200) return;
        int revision = watch.Directory.CommandRevision;
        string? reported = watch.Directory.CurrentFor(watch.Profile.Host);
        if (!watch.Force && reported == null && watch.Probe != null && now < watch.NextProbe) return;

        timer.Stop();
        Interlocked.Exchange(ref watch.Scheduled, 0);
        if (reported == null) watch.NextProbe = now + 1000;
        var lookup = pending = new UploadLookup(watch.Profile, reported, watch.Probe);
        var result = await lookup.Result;
        if (watch != active || lookup != pending) return;
        pending = null;
        lookup.Dispose();

        // A new command or shell report may have arrived during the probe.
        // Let the next quiet interval resolve the latest path instead.
        if (watch.Directory.CommandRevision != revision || watch.Directory.CurrentFor(watch.Profile.Host) != reported)
        {
            timer.Start();
            return;
        }
        var path = result.Confirm ? null : result.Path;
        Volatile.Write(ref watch.LastCommand, revision);
        Volatile.Write(ref watch.LastReport, reported);
        Volatile.Write(ref watch.HasPath, path != null);
        if (!watch.Force && path == watch.Previous) return;
        watch.Force = false;
        watch.Previous = path;
        watch.Changed(path);
    }
}
