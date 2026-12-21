using RelayTerm;
using Renci.SshNet;

internal static partial class Program
{
    private sealed class ProgressLog : IProgress<UploadProgress>
    {
        public List<UploadProgress> Reports { get; } = [];
        public void Report(UploadProgress value) => Reports.Add(value);
    }

    private static UploadProgress Upload(SftpClient client, UploadPlan plan, string destination = "",
        Func<string, OverwriteChoice>? conflict = null, CancellationToken token = default)
    {
        var progress = new ProgressLog();
        UploadTransfer.RunAsync(client, plan, destination, progress,
            conflict ?? (_ => throw new InvalidOperationException("Unexpected conflict.")), token).GetAwaiter().GetResult();
        Check(progress.Reports.Count > 0, "Missing final progress report.");
        return progress.Reports[^1];
    }

    private static void UploadThrows<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void OscDirectory()
    {
        var directory = new RemoteDirectory();
        directory.Observe("user@host:~/fake-path $ pwd\r\n/ignore\r\n");
        Check(directory.Current == null, "Shell text must not set the path.");
        foreach (char c in "noise\x1b]7;file://node/home/%ED%95%9C%EA%B8%80%20name\x1b\\")
            directory.Observe(c.ToString());
        Check(directory.Current == "/home/한글 name", "Split ST-terminated OSC 7 path.");
        directory.Observe("\x1b]7;file:///usr/local\a");
        Check(directory.Current == "/usr/local", "BEL-terminated OSC 7 path.");
        foreach (var invalid in new[] { "node/%2e%2e/private", "user@node/etc", "node/path%0a", "/%E2%80%AE", "node//share" })
        {
            directory.Observe("\x1b]7;file:///valid\a\x1b]7;file://" + invalid + "\a");
            Check(directory.Current == null, "Unsafe OSC 7 suggestion accepted.");
        }
        directory.Observe("\x1b]7;file:///" + new string('a', 5000) + "\a\x1b]7;file:///ok\a");
        Check(directory.Current == "/ok", "Recovery after oversized OSC 7.");
        directory.Observe("\x1b]0;/untrusted-title\a\x1b]1337;RemoteHost=user@other\a");
        Check(directory.Current == "/ok", "Unrelated OSC updated the directory.");
        foreach (char c in "\x1b]1337;CurrentDir=/작업 폴더/📁/100%\x1b\\")
            directory.Observe(c.ToString());
        Check(directory.Current == "/작업 폴더/📁/100%", "Split literal OSC 1337 path.");
        directory.Observe("\x1b]1337;CurrentDir=/unfinished");
        Check(directory.Current == null, "Incomplete path retained a stale destination.");
        directory.Observe("\x1b]7;file:///new\a");
        Check(directory.Current == "/new", "Recovery after missing terminator.");

        var settings = new SftpSettings { PreferCurrent = true, Folder = "~/uploads" };
        Check(RemoteDirectory.Resolve(settings, directory.Current) == "/new" &&
              RemoteDirectory.Resolve(settings, null) == "~/uploads", "Reported path takes precedence.");
        settings = new SftpSettings { PreferCurrent = false, Folder = "default" };
        Check(RemoteDirectory.Resolve(settings, "/new") == "default", "Directory preference ignored.");
        settings = new SftpSettings { PreferCurrent = true, Folder = "" };
        Check(RemoteDirectory.Resolve(settings, null) == "~", "Missing default must resolve to SFTP home.");
        foreach (var invalid in new[] { "relative", "//share", "/foo/../out", "/foo\\bar", "/bad\npath",
                     "/foo\u2028bar", "/bad\u202e", "/%2e%2e/pass", "/foo/ trailing", "/" + new string('x', 5000) })
        {
            directory.Observe("\x1b]7;file:///valid\a\x1b]1337;CurrentDir=" + invalid + "\a");
            Check(directory.Current == null && RemoteDirectory.Resolve(settings, invalid) == "~",
                "Unsafe directory reached automatic upload.");
        }
        foreach (string invalid in new[] { "https://host/dir", "file:///foo%00", "file:///bad%FF",
                     "file:///bad%2", "file:///foo/%252e%252e/out", "file:///path?query", "file:///foo%5cbar",
                     "file:///one%2Ftwo" })
        {
            directory.Observe("\x1b]1337;CurrentDir=/valid\a\x1b]7;" + invalid + "\a");
            Check(directory.Current == null, "Invalid OSC 7 value reused a prior directory.");
        }
        directory.Observe("\x1b]1337;CurrentDir=/D:/작업\a");
        Check(directory.Current == "/D:/작업", "Windows OpenSSH absolute path rejected.");
    }

    private static void UploadTree()
    {
        using var files = new Fixture();
        string root = Directory.CreateDirectory(Path.Combine(files.Root, "문서 모음")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(root, "하위")).FullName;
        Directory.CreateDirectory(Path.Combine(nested, "빈 폴더"));
        byte[] binary = new byte[150_005];
        new Random(7).NextBytes(binary);
        File.WriteAllBytes(Path.Combine(nested, "data.bin"), binary);
        File.WriteAllBytes(Path.Combine(root, "zero.txt"), []);
        string other = Path.Combine(files.Root, "별도.txt");
        File.WriteAllBytes(other, [4, 5, 6]);
        var before = files.Snapshot();
        var plan = UploadPlan.Create([root + Path.DirectorySeparatorChar, other], default);
        Check(plan.FileCount == 3 && plan.FolderCount == 3 && plan.TotalBytes == binary.Length + 3,
            "Incorrect recursive totals.");
        var client = new SftpClient();
        var result = Upload(client, plan, "~/업로드/./");
        const string dest = "/home/test/업로드/";
        Check(client.Folders.Contains(dest + "문서 모음/하위/빈 폴더"), "Empty directory was lost.");
        Check(client.Files.Count == 3 && client.Files[dest + "문서 모음/하위/data.bin"].SequenceEqual(binary)
            && client.Files[dest + "문서 모음/zero.txt"].Length == 0 && client.Files[dest + "별도.txt"].Length == 3,
            "Missing file, incorrect path or corrupt binary data.");
        Check(client.Renamed.Count == 3 && client.Renamed.All(r => !r.Posix &&
              r.From[..r.From.LastIndexOf('/')] == r.To[..r.To.LastIndexOf('/')]), "Unsafe new-file rename.");
        Check(result.Completed == 3 && result.Skipped == 0 && result.Bytes == plan.TotalBytes, "Bad final totals.");
        Check(before.SequenceEqual(files.Snapshot()), "An upload mutated its source.");
    }

    private static void UploadInvalidSelection()
    {
        using var files = new Fixture();
        files.Add(@"A\Demo", "first");
        files.Add(@"B\demo", "second");
        string first = Path.Combine(files.Root, @"Sessions\A\Demo.ini");
        string second = Path.Combine(files.Root, @"Sessions\B\demo.ini");
        UploadThrows<IOException>(() => UploadPlan.Create([first, second], default));
        UploadThrows<IOException>(() => UploadPlan.Create([first + ".missing"], default));
        Reject(() => UploadPlan.Create([], default), "Empty selection accepted.");
        Reject(() => UploadPlan.Create([Path.GetPathRoot(first)!], default), "Volume root accepted.");
        Reject(() => UploadPlan.Create([first + ":metadata"], default), "Alternate stream accepted.");
        var cancelled = new CancellationToken(true);
        UploadThrows<OperationCanceledException>(() => UploadPlan.Create([first], cancelled));
        var plan = UploadPlan.Create([first], default);
        var client = new SftpClient();
        UploadThrows<OperationCanceledException>(() => Upload(client, plan, token: cancelled));
        File.AppendAllText(first, "changed");
        UploadThrows<IOException>(() => Upload(client, plan));
        Check(client.Files.Count == 0, "Changed or cancelled source was transferred.");
    }

    private static void UploadDestinations()
    {
        using var files = new Fixture();
        string empty = Directory.CreateDirectory(Path.Combine(files.Root, "empty")).FullName;
        var plan = UploadPlan.Create([empty], default);
        Check(plan.FileCount == 0 && plan.FolderCount == 1 && plan.TotalBytes == 0, "Lost empty root.");
        foreach (var (target, expected) in new[]
        {
            ("/", "/empty"), ("/srv//files/", "/srv/files/empty"),
            ("~", "/home/test/empty"), ("relative", "/home/test/relative/empty")
        })
        {
            var client = new SftpClient();
            var result = Upload(client, plan, target);
            Check(client.Folders.Contains(expected) && client.Files.Count == 0 && result.Completed == 0,
                "Incorrect directory-only upload.");
        }
        var invalid = new SftpClient();
        foreach (string target in new[] { "../other", "/a/../b", "a\\b", "x\0y", "a\nb" })
            Reject(() => Upload(invalid, plan, target), "Unsafe destination accepted.");
        invalid.Links.Add("/link");
        UploadThrows<IOException>(() => Upload(invalid, plan, "/link/nested"));
        Check(invalid.Folders.Count == 3, "Invalid path created a directory.");
    }

    private static void UploadConflicts()
    {
        using var files = new Fixture();
        string local = Path.Combine(files.Root, "demo");
        File.WriteAllBytes(local, [42, 43]);
        var plan = UploadPlan.Create([local], default);
        const string target = "/home/test/demo";
        var client = new SftpClient();
        client.Files[target] = [7];
        var skipped = Upload(client, plan, conflict: path =>
        {
            Check(path == target, "Conflict prompt omitted the full target.");
            return OverwriteChoice.Skip;
        });
        Check(skipped is { Skipped: 1, Completed: 0, Bytes: 0 }, "Skipped file counted as sent.");
        UploadThrows<OperationCanceledException>(() => Upload(client, plan, conflict: _ => OverwriteChoice.Cancel));
        Check(client.Files[target][0] == 7 && client.Renamed.Count == 0, "Skip or cancel replaced a file.");
        var sent = Upload(client, plan, conflict: _ => OverwriteChoice.Replace);
        Check(sent is { Skipped: 0, Completed: 1, Bytes: 2 } && client.Files[target][0] == 42
              && client.Renamed.Single().Posix && client.Deleted.Count == 0, "Replacement was not atomic.");
    }

    private static void UploadRollback()
    {
        using var files = new Fixture();
        string local = Path.Combine(files.Root, "demo");
        File.WriteAllBytes(local, new byte[200_000]);
        var plan = UploadPlan.Create([local], default);
        const string target = "/home/test/demo";
        void CheckOriginal(SftpClient client)
        {
            Check(client.Files.Count == 1 && client.Files[target][0] == 77 && client.Renamed.Count == 0,
                "Failed upload damaged the destination or left a temporary file.");
            Check(client.Deleted.Count == 1 && client.Deleted[0] != target, "Deleted the wrong file.");
        }
        var unsupported = new SftpClient { SupportPosix = false };
        unsupported.Files[target] = [77];
        UploadThrows<NotSupportedException>(() => Upload(unsupported, plan, conflict: _ => OverwriteChoice.Replace));
        CheckOriginal(unsupported);

        using var stop = new CancellationTokenSource();
        var cancelled = new SftpClient { AfterWrite = stop.Cancel };
        cancelled.Files[target] = [77];
        UploadThrows<OperationCanceledException>(() => Upload(cancelled, plan, conflict: _ => OverwriteChoice.Replace,
            token: stop.Token));
        CheckOriginal(cancelled);

        var collision = new SftpClient { SimulateCollision = true };
        UploadThrows<IOException>(() => Upload(collision, plan));
        Check(collision.Deleted.Count == 0 && collision.Files.Single().Value[0] == 99,
            "Removed another client's temporary file after exclusive creation failed.");
    }
}
