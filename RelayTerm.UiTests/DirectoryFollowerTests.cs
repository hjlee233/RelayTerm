using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckDirectoryFollower()
    {
        var assembly = typeof(MainWindow).Assembly;
        var type = assembly.GetType("RelayTerm.DirectoryFollower", true);
        var remote = assembly.GetType("RelayTerm.RemoteDirectory", true);
        using var follower = (IDisposable)Activator.CreateInstance(type);
        var first = Activator.CreateInstance(remote);
        var second = Activator.CreateInstance(remote);
        var profile = new Profile("browser", "", ShellKind.Ssh, "demo.invalid")
            { Sftp = new SftpSettings("~/uploads", PreferCurrent: false) };
        var received = new List<string>();
        int ui = Environment.CurrentManagedThreadId;
        bool onUi = true;
        void Changed(string path)
        {
            onUi &= Environment.CurrentManagedThreadId == ui;
            received.Add(path);
        }
        void Start(object directory, Func<CancellationToken, Task<string>> probe = null) =>
            type.GetMethod("Start", Flags).Invoke(follower, [profile, directory, probe, (Action<string>)Changed]);
        void Output(object directory, string text)
        {
            remote.GetMethod("Observe", Flags).Invoke(directory, [text]);
            type.GetMethod("ObserveOutput", Flags).Invoke(follower, [text]);
        }
        void Enter(object directory) => remote.GetMethod("ObserveInput", Flags).Invoke(directory, ["\r"]);
        async Task Expect(Func<bool> ready, string message)
        {
            for (int i = 0; i < 130 && !ready(); i++) await Task.Delay(25);
            Check(ready() && onUi, message);
        }

        int probes = 0;
        var late = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken old = default;
        Start(first, token => { probes++; old = token; return late.Task; });
        await Expect(() => probes == 1, "SFTP browser queries its own tab independently of upload preference");
        Start(second);
        late.SetResult("/first");
        await Expect(() => received.Count == 1, "SFTP browser reports unknown initial directory without OSC or probe");
        Check(old.IsCancellationRequested && received[0] == null, "switching same-server tabs discards the old probe");

        await Task.Run(() =>
        {
            Output(second, "\x1b]7;file://demo.invalid/home/");
            Output(second, "My%20Files\a");
        });
        await Expect(() => received.Last() == "/home/My Files", "browser follows split OSC 7 from terminal reader on UI");
        Output(second, "\x1b]7;file://other.invalid/hidden\a");
        await Expect(() => received.Count == 3 && received.Last() == null, "nested host OSC never navigates the outer browser");
        Output(second, "\x1b]1337;CurrentDir=/srv/한글\x1b\\");
        await Expect(() => received.Last() == "/srv/한글", "browser follows OSC 1337 directory changes");
        type.GetMethod("Refresh", Flags).Invoke(follower, null);
        await Expect(() => received.Count == 5 && received.Last() == "/srv/한글", "explicit directory refresh repeats unchanged path");

        string path = "/first";
        Start(first, _ => { probes++; return Task.FromResult(path); });
        await Expect(() => received.Last() == path, "returning to tab resumes its own Linux probe");
        Enter(first);
        path = "/first/downloads";
        for (int i = 0; i < 250; i++) Output(first, "output\r\n");
        await Expect(() => received.Last() == path && probes == 3, "browser coalesces shell output into a single new Linux lookup");
        Output(first, "x");
        await Task.Delay(1100);
        Check(probes == 3, "no idle or typing-only directory polling");
        Output(first, "\x1b]7;file://demo.invalid/stopped\a");
        type.GetMethod("Stop", Flags).Invoke(follower, null);
        await Task.Delay(350);
        Check(received.Count == 7 && received.Last() == path, "hidden browser drops queued directory callbacks");
    }
}
