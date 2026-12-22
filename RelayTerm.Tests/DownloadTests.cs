using RelayTerm;
using Renci.SshNet;

internal static partial class Program
{
    private sealed class DownloadLog : IProgress<DownloadProgress>
    {
        public DownloadProgress? Last { get; private set; }
        public void Report(DownloadProgress update) => Last = update;
    }

    private static IReadOnlyList<RemoteEntry> Browse(SftpClient client, string path = "~") =>
        RemoteFiles.ListAsync(client, path, default).GetAwaiter().GetResult();

    private static DownloadResult Download(SftpClient client, string folder, IReadOnlyList<RemoteEntry> items,
        CancellationToken token = default)
    {
        var log = new DownloadLog();
        var result = RemoteFiles.DownloadAsync(client, items, folder, log, token).GetAwaiter().GetResult();
        Check(log.Last?.Files == result.Files && log.Last.Bytes == result.Bytes, "Missing download totals.");
        return result;
    }

    private static void DownloadTree()
    {
        using var folder = new Fixture();
        var client = new SftpClient();
        var data = new byte[170_003];
        new Random(5).NextBytes(data);
        client.Folders.Add("/home/test/한글 자료");
        client.Folders.Add("/home/test/한글 자료/빈 폴더");
        client.Files["/home/test/한글 자료/test.bin"] = data;
        client.Files["/home/test/.gitignore"] = [];
        client.Files["/home/test/표.txt"] = [1];
        var entries = Browse(client);
        Check(entries.Count == 3 && entries[0].IsDirectory && entries[0].Name == "한글 자료" &&
            entries.All(x => x.Path == "/home/test/" + x.Name), "List should include hidden files and sort folders first.");
        Check(Browse(client, "/").Single().Path == "/home", "Invalid root path.");
        var result = Download(client, folder.Root, entries);
        Check(result == new DownloadResult(3, 0, data.Length + 1) &&
            File.ReadAllBytes(Path.Combine(folder.Root, "한글 자료/test.bin")).SequenceEqual(data) &&
            Directory.Exists(Path.Combine(folder.Root, "한글 자료/빈 폴더")) &&
            File.ReadAllBytes(Path.Combine(folder.Root, ".gitignore")).Length == 0, "Incomplete recursive transfer.");
        Check(client.Files.Count == 3 && client.Folders.Count == 5 && client.Deleted.Count == 0 && client.Renamed.Count == 0,
            "Download modified remote state.");
    }

    private static void DownloadCollisions()
    {
        using var folder = new Fixture();
        var client = new SftpClient();
        Directory.CreateDirectory(Path.Combine(folder.Root, "old"));
        File.WriteAllText(Path.Combine(folder.Root, "X.txt"), "original");
        client.Folders.Add("/home/test/Old");
        client.Files["/home/test/Old/new.txt"] = [1];
        client.Files["/home/test/x.txt"] = [2];
        client.Files["/home/test/X.txt"] = [3];
        var result = Download(client, folder.Root, Browse(client));
        Check(result.Files == 3 && File.ReadAllText(Path.Combine(folder.Root, "X.txt")) == "original" &&
            File.Exists(Path.Combine(folder.Root, "x (2).txt")) && File.Exists(Path.Combine(folder.Root, "x (3).txt")) &&
            Directory.GetFileSystemEntries(Path.Combine(folder.Root, "old")).Length == 0 &&
            File.Exists(Path.Combine(folder.Root, "Old (2)/new.txt")), "Collision replaced an existing file or merged a folder.");
    }

    private static void DownloadNamesAndLinks()
    {
        using var folder = new Fixture();
        var client = new SftpClient();
        client.Links.Add("/home/test/link");
        client.Files["/home/test/."] = [];
        client.Files["/home/test/.."] = [];
        client.Files["/home/test/mislead\u202Eexe"] = [];
        foreach (string name in new[] { "CON", "com1.log", "lpt².pdf", "dot.", "space ", "a:b", "x?", "new.txt" })
            client.Files["/home/test/" + name] = [];
        var entries = Browse(client);
        Check(entries.Count == 9 && entries.Single(x => x.Name == "link").IsLink, "Unsafe or missing listing entries.");
        client.Files.Remove("/home/test/new.txt");
        client.Links.Add("/home/test/new.txt");
        var items = entries.Append(new RemoteEntry(@"..\escape", "/home/test/bad", false, 0, default)).ToArray();
        Check(Download(client, folder.Root, items) == new DownloadResult(0, items.Length, 0)
            && !Directory.EnumerateFileSystemEntries(folder.Root).Any(), "Unsupported paths were written to disk.");
        Reject(() => Download(client, @"\\example.invalid\share", entries), "Network destination accepted.");
        Reject(() => Browse(client, "../other"), "Relative traversal accepted.");
        UploadThrows<IOException>(() => Browse(client, "/home/test/link"));
    }

    private static void DownloadInterrupted()
    {
        using var folder = new Fixture();
        using var stop = new CancellationTokenSource();
        const string remote = "/home/test/data";
        var client = new SftpClient { ReadStream = _ => new MemoryStream([1]) };
        client.Files[remote] = [1, 2];
        var entries = Browse(client);
        UploadThrows<EndOfStreamException>(() => Download(client, folder.Root, entries));
        var changed = new SftpClient { ReadStream = _ => new MemoryStream([1, 2, 3]) };
        changed.Files[remote] = [1, 2];
        UploadThrows<IOException>(() => Download(changed, folder.Root, entries));
        var cancelled = new SftpClient { ReadStream = _ =>
        {
            stop.Cancel();
            return new MemoryStream([1, 2]);
        } };
        cancelled.Files[remote] = [1, 2];
        UploadThrows<OperationCanceledException>(() => Download(cancelled, folder.Root, entries, stop.Token));
        Check(!Directory.EnumerateFileSystemEntries(folder.Root).Any(), "Incomplete or temporary download remained.");
    }
}
