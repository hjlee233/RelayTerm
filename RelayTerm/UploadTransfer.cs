using System.Diagnostics;
using System.IO;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace RelayTerm;

internal readonly record struct UploadProgress(string Name, int Completed, long Bytes, int Skipped);
internal enum OverwriteChoice { Replace, Skip, Cancel }

internal sealed record UploadPlan
{
    internal sealed record Item(string LocalPath, string RelativePath, bool Directory, long Length, DateTime Modified);

    internal IReadOnlyList<Item> Items { get; }
    public int FileCount { get; }
    public int FolderCount => Items.Count - FileCount;
    public long TotalBytes { get; }

    private UploadPlan(List<Item> items)
    {
        Items = items.AsReadOnly();
        FileCount = items.Count(item => !item.Directory);
        TotalBytes = items.Sum(item => item.Length);
    }

    public static UploadPlan Create(string[] paths, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (paths.Length == 0) throw new ArgumentException("전송할 파일 또는 폴더를 선택하세요.");
        var items = new List<Item>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<(string Local, string Relative)>();
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            string local = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (local.Length <= 3 || !char.IsAsciiLetter(local[0]) || local[1] != ':' ||
                local[2] != '\\' || local.AsSpan(3).Contains(':'))
                throw new ArgumentException("드라이브 전체나 네트워크 경로 대신 로컬 파일 또는 폴더를 선택하세요.");
            if (new DriveInfo(local[..3]).DriveType == DriveType.Network)
                throw new ArgumentException("네트워크 드라이브의 파일은 업로드할 수 없습니다.");
            pending.Enqueue((local, Path.GetFileName(local)));
        }

        // Enumerate one level at a time so a link is rejected before following its children.
        while (pending.TryDequeue(out var entry))
        {
            token.ThrowIfCancellationRequested();
            var (local, relative) = entry;
            string name = Path.GetFileName(local);
            if (string.IsNullOrWhiteSpace(name) || name.EndsWith('.') || name.EndsWith(' ') ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                throw new IOException("전송할 수 없는 파일 또는 폴더 이름입니다.");
            if (!names.Add(relative))
                throw new IOException($"전송 대상 이름이 중복됩니다. 다른 이름으로 구분하세요.\n{relative}");
            if (CheckLocal(local).HasFlag(FileAttributes.Directory))
            {
                items.Add(new Item(local, relative, true, 0, default));
                foreach (string child in Directory.EnumerateFileSystemEntries(local))
                {
                    token.ThrowIfCancellationRequested();
                    pending.Enqueue((child, relative + "/" + Path.GetFileName(child)));
                }
            }
            else
            {
                var file = new FileInfo(local);
                items.Add(new Item(local, relative, false, file.Length, file.LastWriteTimeUtc));
            }
        }
        token.ThrowIfCancellationRequested();
        return new UploadPlan(items);
    }

    internal static FileAttributes CheckLocal(string path)
    {
        // Check ancestors first, including links above a directly selected file.
        var parts = new Stack<string>();
        for (string? p = path; p != null; p = Path.GetDirectoryName(p)) parts.Push(p);
        FileAttributes attributes = default;
        foreach (string part in parts)
        {
            attributes = File.GetAttributes(part);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException($"링크나 재분석 지점은 전송할 수 없습니다.\n{part}");
        }
        return attributes;
    }
}

internal static class UploadTransfer
{
    public static async Task RunAsync(SftpClient client, UploadPlan plan, string destination,
        IProgress<UploadProgress> progress, Func<string, OverwriteChoice> conflict, CancellationToken token,
        bool requireExistingRoot = false)
    {
        token.ThrowIfCancellationRequested();
        string root = Destination(client.WorkingDirectory, destination);
        var timer = Stopwatch.StartNew();
        var buffer = new byte[64 * 1024];
        int completed = 0, skipped = 0;
        long bytes = 0;
        string current = "";
        void Report(bool finished = false)
        {
            if (!finished && timer.ElapsedMilliseconds < 100) return;
            timer.Restart();
            progress.Report(new UploadProgress(current, completed, bytes, skipped));
        }

        try
        {
            string ancestor = "";
            foreach (string part in root.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                ancestor += "/" + part;
                await EnsureDirectoryAsync(client, ancestor, token, requireExistingRoot);
            }

            foreach (var item in plan.Items)
            {
                token.ThrowIfCancellationRequested();
                current = item.RelativePath;
                string remote = root.TrimEnd('/') + "/" + current;
                Report();
                if (UploadPlan.CheckLocal(item.LocalPath).HasFlag(FileAttributes.Directory) != item.Directory)
                    throw new IOException($"선택 후 파일 형식이 변경되었습니다.\n{current}");
                if (item.Directory)
                {
                    await EnsureDirectoryAsync(client, remote, token);
                    continue;
                }

                var previous = await InspectAsync(client, remote, token);
                if (previous != null)
                {
                    if (!previous.IsRegularFile) throw new IOException($"대상 경로에 일반 파일이 아닌 항목이 있습니다.\n{remote}");
                    token.ThrowIfCancellationRequested();
                    switch (conflict(remote))
                    {
                        case OverwriteChoice.Skip: skipped++; continue;
                        case OverwriteChoice.Replace: break;
                        default: throw new OperationCanceledException(token);
                    }
                }

                token.ThrowIfCancellationRequested();
                await CopyAsync(client, item, remote, previous, buffer, count =>
                {
                    bytes += count;
                    Report();
                }, token);
                completed++;
            }
            Report(finished: true);
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is not OperationCanceledException)
        {
            throw new OperationCanceledException("파일 전송을 취소했습니다.", ex, token);
        }
    }

    internal static string Destination(string home, string destination)
    {
        if (destination is "~" or "") destination = home;
        else if (destination.StartsWith("~/", StringComparison.Ordinal)) destination = home + destination[1..];
        else if (!destination.StartsWith('/')) destination = home + "/" + destination;
        if (!destination.StartsWith('/') || destination.Contains('\\') || destination.Any(c => char.IsControl(c)
            || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new ArgumentException("올바른 SFTP 대상 경로를 입력하세요.");
        var parts = destination.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part == ".." || string.IsNullOrWhiteSpace(part)))
            throw new ArgumentException("상위 폴더 이동 기호나 빈 이름은 대상 경로에 사용할 수 없습니다.");
        return "/" + string.Join("/", parts.Where(part => part != "."));
    }

    private static async Task<ISftpFile?> InspectAsync(SftpClient client, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var entry = await client.GetAsync(path, token);
            // Windows OpenSSH returns /C:/ for the /C: drive root.
            if (entry.IsSymbolicLink || entry.FullName != path && !(entry.IsDirectory && entry.FullName == path + "/"))
                throw new IOException($"링크 또는 다른 경로로 연결된 대상은 사용할 수 없습니다.\n{path}");
            return entry;
        }
        catch (SftpPathNotFoundException) { return null; }
    }

    private static async Task EnsureDirectoryAsync(SftpClient client, string path, CancellationToken token,
        bool requireExisting = false)
    {
        var entry = await InspectAsync(client, path, token);
        if (entry == null && requireExisting)
            throw new IOException($"터미널의 작업 폴더를 SFTP에서 찾을 수 없습니다. 전송 경로를 확인하세요.\n{path}");
        if (entry == null) await client.CreateDirectoryAsync(path, token);
        else if (!entry.IsDirectory) throw new IOException($"대상에 같은 이름의 파일이 있습니다.\n{path}");
    }

    private static async Task CopyAsync(SftpClient client, UploadPlan.Item item, string remote, ISftpFile? previous,
        byte[] buffer, Action<int> report, CancellationToken token)
    {
        UploadPlan.CheckLocal(item.LocalPath);
        using var input = new FileStream(item.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != item.Length || File.GetLastWriteTimeUtc(input.SafeFileHandle) != item.Modified)
            throw new IOException($"선택한 파일이 변경되었습니다. 다시 선택하세요.\n{item.RelativePath}");
        string temporary = remote[..(remote.LastIndexOf('/') + 1)] + $".relayterm-{Guid.NewGuid():N}.part";
        bool ownsTemporary = false;
        try
        {
            token.ThrowIfCancellationRequested();
            // Do not abandon the exclusive-create reply: it establishes cleanup ownership.
            await using (var output = await client.OpenAsync(temporary, FileMode.CreateNew, FileAccess.Write, CancellationToken.None))
            {
                ownsTemporary = true;
                long remaining = input.Length;
                while (remaining > 0)
                {
                    int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token);
                    if (count == 0) throw new EndOfStreamException("전송 중 원본 파일의 크기가 변경되었습니다.");
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    remaining -= count;
                    report(count);
                }
                await output.FlushAsync(token);
            }

            var staged = await InspectAsync(client, temporary, token);
            if (staged is not { IsRegularFile: true } || staged.Length != item.Length)
                throw new IOException("서버에 기록된 임시 파일의 크기를 확인하지 못했습니다.");
            var latest = await InspectAsync(client, remote, token);
            if ((previous == null) != (latest == null) || (previous != null && latest != null &&
                (!latest.IsRegularFile || previous.Length != latest.Length || previous.LastWriteTimeUtc != latest.LastWriteTimeUtc)))
                throw new IOException($"업로드 중 대상 파일이 변경되었습니다. 다시 확인하세요.\n{remote}");

            // Commit once. Never delete the original if the server lacks posix-rename.
            token.ThrowIfCancellationRequested();
            client.RenameFile(temporary, remote, isPosix: previous != null);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try
                {
                    if (client.IsConnected && await InspectAsync(client, temporary, CancellationToken.None) is { IsRegularFile: true })
                        await client.DeleteFileAsync(temporary, CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or SshException or InvalidOperationException or TimeoutException)
                {
                    // Preserve the transfer error; a disconnected server may retain this unique .part file.
                }
            }
        }
    }
}
