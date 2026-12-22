using RelayTerm;
using Renci.SshNet;

internal static partial class Program
{
    private sealed class DeleteLog(Action<int>? callback = null) : IProgress<int>
    {
        public int Completed;
        public void Report(int value) { Completed = value; callback?.Invoke(value); }
    }

    private static void CreateRemote(SftpClient client, string name, string directory = "/home/test") =>
        RemoteEdits.CreateAsync(client, directory, name, default).GetAwaiter().GetResult();
    private static void RenameRemote(SftpClient client, RemoteEntry item, string name) =>
        RemoteEdits.RenameAsync(client, client.WorkingDirectory, item, name, default).GetAwaiter().GetResult();
    private static void RemoveRemote(SftpClient client, IReadOnlyList<RemoteEntry> items,
        DeleteLog? progress = null, CancellationToken token = default) =>
        RemoteEdits.DeleteAsync(client, client.WorkingDirectory, items, progress ?? new(), token).GetAwaiter().GetResult();

    private static void RemoteCreateRename()
    {
        var client = new SftpClient();
        CreateRemote(client, "새 폴더");
        CreateRemote(client, "빈 폴더", "/home/test/새 폴더");
        client.Files["/home/test/새 폴더/파일"] = [1];
        RenameRemote(client, Browse(client).Single(), "문서");
        client.Files["/home/test/.hidden"] = [2];
        RenameRemote(client, Browse(client).Single(x => !x.IsDirectory), "한글.txt");
        Check(client.Folders.Contains("/home/test/문서/빈 폴더") && client.Files["/home/test/문서/파일"][0] == 1 &&
            client.Files["/home/test/한글.txt"][0] == 2 && client.Renamed.Count == 2 &&
            client.Renamed.All(op => !op.Posix), "Expected standard rename preserving children.");
        CreateRemote(client, "top", "/");
        Check(client.Folders.Contains("/top"), "Malformed root destination.");
    }

    private static void RemoteEditSafety()
    {
        var client = new SftpClient();
        client.Files["/home/test/data"] = [1];
        var item = Browse(client).Single();
        foreach (var name in new[] { ".", "..", "", "  ", " a", "a ", "/escape", "../escape", @"..\bad",
                     "a:b", "a\u202eb", "new\nline", "bad\uFFFD", "bad\ud800", new string('가', 86) })
        {
            Reject(() => CreateRemote(client, name), "Unsafe folder name.");
            Reject(() => RenameRemote(client, item, name), "Unsafe rename.");
        }
        Reject(() => CreateRemote(client, "dir", "relative"), "Accepted relative parent.");
        client.Folders.Add("/home/test/existing");
        client.Links.Add("/home/test/link");
        client.Files["/home/test/other"] = [2];
        foreach (var entry in Browse(client))
        {
            UploadThrows<IOException>(() => RenameRemote(client, item, entry.Name));
            UploadThrows<IOException>(() => CreateRemote(client, entry.Name));
        }
        UploadThrows<IOException>(() => RenameRemote(client, item with { Path = "/home/data" }, "move"));
        UploadThrows<IOException>(() => RenameRemote(client, item with { ModifiedUtc = DateTime.UnixEpoch.AddSeconds(1) }, "old"));
        client.Links.Add("/home");
        UploadThrows<IOException>(() => CreateRemote(client, "escape"));
        Check(client.Renamed.Count == 0 && client.Files.Count == 2 && client.Folders.Count == 4, "Unsafe edit accepted.");
    }

    private static void RemoteDeleteTree()
    {
        var client = new SftpClient();
        client.Folders.Add("/home/test/폴더");
        client.Folders.Add("/home/test/폴더/sub");
        client.Files["/home/test/폴더/sub/.hidden"] = [1];
        client.Files["/home/test/file"] = [2];
        client.Files["/home/test/keep"] = [3];
        var log = new DeleteLog();
        RemoveRemote(client, Browse(client).Where(x => x.Name != "keep").ToArray(), log);
        Check(log.Completed == 4 && client.Files.Single().Value[0] == 3 && client.Folders.Count == 3 &&
              client.Deleted.SequenceEqual(["/home/test/폴더/sub/.hidden", "/home/test/폴더/sub",
                  "/home/test/폴더", "/home/test/file"]), "Wrong deletion order or scope.");
    }

    private static void RemoteDeletePreflight()
    {
        var client = new SftpClient();
        client.Files["/home/test/a"] = [1];
        var first = Browse(client).Single();
        client.Folders.Add("/home/test/sub");
        var sub = Browse(client).Single(x => x.IsDirectory);
        client.Links.Add("/home/test/sub/link");
        UploadThrows<IOException>(() => RemoveRemote(client, [first, sub]));
        client.Links.Clear();
        client.Files["/home/test/sub/unsafe\nname"] = [1];
        UploadThrows<IOException>(() => RemoveRemote(client, [first, sub]));
        UploadThrows<IOException>(() => RemoveRemote(client, [first, first]));
        UploadThrows<IOException>(() => RemoveRemote(client, [first with { Name = "..", Path = "/home/test/.." }]));
        UploadThrows<IOException>(() => RemoveRemote(client, [first with { Path = "/home/a" }]));
        client.Files[first.Path] = [1, 2];
        UploadThrows<IOException>(() => RemoveRemote(client, [first]));
        client.Files.Remove(first.Path);
        client.Links.Add(first.Path);
        UploadThrows<IOException>(() => RemoveRemote(client, [first]));
        Check(client.Deleted.Count == 0, "A failed preflight sent deletion requests.");
    }

    private static void RemoteDeleteInterrupted()
    {
        using var stop = new CancellationTokenSource();
        var client = new SftpClient();
        client.Files["/home/test/a"] = [1];
        client.Files["/home/test/b"] = [2];
        UploadThrows<OperationCanceledException>(() =>
            RemoveRemote(client, Browse(client), new DeleteLog(_ => stop.Cancel()), stop.Token));
        Check(client.Deleted.Count == 1 && client.Files.Count == 1, "Cancellation ignored.");
        client.Files["/home/test/c"] = [3];
        UploadThrows<IOException>(() => RemoveRemote(client, Browse(client),
            new DeleteLog(_ => client.Files["/home/test/c"] = [4, 5])));
        Check(client.Files.Single().Value.Length == 2, "A changed file was deleted after preflight.");
    }
}
