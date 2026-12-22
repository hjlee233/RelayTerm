using System.Diagnostics;
using System.Globalization;
using System.IO;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace RelayTerm;

internal sealed record RemoteEntry(string Name, string Path, bool IsDirectory, long Size, DateTime ModifiedUtc, bool IsLink = false);
internal sealed record DownloadResult(int Files, int Skipped, long Bytes);
internal sealed record DownloadProgress(string Name, int Files, long Bytes);

internal static class RemoteFiles
{
    internal const int MaxEntries = 100_000;
    internal const int MaxDepth = 64;
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    public static async Task<IReadOnlyList<RemoteEntry>> ListAsync(SftpClient client, string directory, CancellationToken token,
        bool forDeletion = false)
    {
        token.ThrowIfCancellationRequested();
        string root = UploadTransfer.Destination(client.WorkingDirectory, directory);
        var info = await client.GetAsync(root, token);
        if (!info.IsDirectory || !Direct(info, root))
            throw new IOException("일반 서버 폴더만 열 수 있습니다. 링크나 변경된 경로인지 확인하세요.");
        var items = new List<RemoteEntry>();
        string prefix = root.TrimEnd('/') + "/";
        await foreach (var item in client.ListDirectoryAsync(root, token))
        {
            token.ThrowIfCancellationRequested();
            string name = item.Name;
            if (name is "." or "..") continue;
            if (!SafeSegment(name))
            {
                if (forDeletion) throw new IOException($"안전하게 식별할 수 없는 하위 항목이 있습니다.\n{root}");
                continue;
            }
            if (items.Count >= MaxEntries) throw new IOException("한 폴더에 항목이 10만 개를 초과합니다.");
            // Use only the child name, never a path returned by a directory listing.
            bool blocked = item.IsSymbolicLink || !(item.IsDirectory || item.IsRegularFile);
            items.Add(new(name, prefix + name, item.IsDirectory && !blocked,
                item.IsRegularFile ? item.Length : 0, item.LastWriteTimeUtc, blocked));
        }
        return items.OrderByDescending(i => i.IsDirectory).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    // SSH.NET can return the resolved target of a link. Windows OpenSSH may append a slash to a drive root.
    internal static bool Direct(ISftpFile info, string path) =>
        !info.IsSymbolicLink && (info.FullName == path || info.IsDirectory && info.FullName == path + "/");

    internal static bool SafeSegment(string name) =>
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && !name.Contains('/') && !name.Contains('\\')
        && !name.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' || char.GetUnicodeCategory(c) == UnicodeCategory.Format);

    internal static bool LocalName(string name)
    {
        if (!SafeSegment(name) || name.Length > 255 || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(InvalidChars) >= 0) return false;
        var stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "AUX" or "CON" or "PRN" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(stem[3]));
    }

    public static async Task<DownloadResult> DownloadAsync(SftpClient client, IReadOnlyList<RemoteEntry> selection,
        string destination, IProgress<DownloadProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (selection.Count == 0) throw new ArgumentException("다운로드할 파일이나 폴더를 선택하세요.");
        if (!Path.IsPathFullyQualified(destination) || !char.IsAsciiLetter(destination[0]) ||
            destination[1] != ':' || destination.AsSpan(2).Contains(':') ||
            new DriveInfo(destination[..3]).DriveType == DriveType.Network)
            throw new ArgumentException("다운로드할 로컬 폴더를 선택하세요.");
        string root = Path.GetFullPath(destination);
        if (!UploadPlan.CheckLocal(root).HasFlag(FileAttributes.Directory))
            throw new IOException("다운로드할 폴더를 찾을 수 없습니다.");

        var buffer = new byte[64 * 1024];
        var timer = Stopwatch.StartNew();
        int files = 0, skipped = 0, visited = 0;
        string current = "";
        long bytes = 0;
        void Report(bool force = false)
        {
            if (!force && timer.ElapsedMilliseconds < 100) return;
            timer.Restart();
            progress.Report(new(current, files, bytes));
        }

        async Task DownloadLevel(IReadOnlyList<RemoteEntry> entries, string parent, int depth)
        {
            if (depth > MaxDepth) throw new IOException("다운로드할 폴더 깊이가 64단계를 초과합니다.");
            UploadPlan.CheckLocal(parent);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string existing in Directory.EnumerateFileSystemEntries(parent))
            {
                token.ThrowIfCancellationRequested();
                names.Add(Path.GetFileName(existing));
            }

            foreach (var item in entries)
            {
                token.ThrowIfCancellationRequested();
                if (++visited > MaxEntries) throw new IOException("다운로드 항목이 10만 개를 초과합니다.");
                if (item.IsLink || !LocalName(item.Name) || !item.Path.EndsWith("/" + item.Name, StringComparison.Ordinal) ||
                    item.Path != UploadTransfer.Destination(client.WorkingDirectory, item.Path))
                {
                    skipped++;
                    continue;
                }
                current = item.Name;
                Report(visited == 1);
                var fresh = await client.GetAsync(item.Path, token);
                if (!Direct(fresh, item.Path) || fresh.IsDirectory != item.IsDirectory ||
                    !item.IsDirectory && !fresh.IsRegularFile)
                {
                    skipped++;
                    continue;
                }
                UploadPlan.CheckLocal(parent);
                if (item.IsDirectory)
                {
                    var children = await ListAsync(client, item.Path, token);
                    token.ThrowIfCancellationRequested();
                    string folder = CommitFolder(parent, item.Name, names);
                    await DownloadLevel(children, folder, depth + 1);
                    continue;
                }
                if (fresh.Length != item.Size || fresh.LastWriteTimeUtc != item.ModifiedUtc || item.Size < 0)
                    throw new IOException($"파일이 변경되었습니다. 목록을 새로 고치세요.\n{item.Path}");
                await CopyFile(client, item, fresh, parent, names, buffer, n => { bytes += n; Report(); }, token);
                files++;
            }
        }

        await DownloadLevel(selection, root, 0);
        Report(true);
        return new(files, skipped, bytes);
    }

    // Never merge a selected folder into a pre-existing directory, even if it was
    // created after enumeration. Both Directory.Move and File.Move fail on collision.
    private static string CommitFolder(string parent, string name, HashSet<string> names)
    {
        UploadPlan.CheckLocal(parent);
        string temp = Directory.CreateDirectory(Path.Combine(parent, $".relayterm-{Guid.NewGuid():N}.part")).FullName;
        try { return Commit(temp, parent, name, names, true); }
        catch
        {
            try { Directory.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static string Commit(string temporary, string parent, string name, HashSet<string> names, bool folder)
    {
        UploadPlan.CheckLocal(temporary);
        string extension = folder ? "" : Path.GetExtension(name);
        if (extension == name || extension.Length > 240) extension = "";
        string stem = name[..^extension.Length];
        for (int i = 1; i <= MaxEntries; i++)
        {
            string suffix = i == 1 ? "" : $" ({i})";
            int length = Math.Min(255 - suffix.Length - extension.Length, stem.Length);
            if (char.IsHighSurrogate(stem[length - 1])) length--;
            string candidate = stem[..length] + suffix + extension;
            if (!names.Add(candidate)) continue;
            string path = Path.Combine(parent, candidate);
            try
            {
                if (folder) Directory.Move(temporary, path);
                else File.Move(temporary, path);
                return path;
            }
            catch (IOException) when (Path.Exists(path)) { }
        }
        throw new IOException($"저장할 수 있는 새 이름을 찾지 못했습니다.\n{name}");
    }

    private static async Task CopyFile(SftpClient client, RemoteEntry item, ISftpFile fresh, string parent, HashSet<string> names,
        byte[] buffer, Action<int> report, CancellationToken token)
    {
        string temp = Path.Combine(parent, $".relayterm-{Guid.NewGuid():N}.part");
        bool ownsTemp = false;
        try
        {
            UploadPlan.CheckLocal(parent);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                ownsTemp = true;
                await WriteContentAsync(client, item, output, buffer, report, token, fresh);
            }
            Commit(temp, parent, item.Name, names, false);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
            {
                try { UploadPlan.CheckLocal(temp); File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal static async Task WriteContentAsync(SftpClient client, RemoteEntry item, Stream output,
        byte[] buffer, Action<int> report, CancellationToken token, ISftpFile? current = null)
    {
        current ??= await client.GetAsync(item.Path, token);
        if (item.IsLink || item.IsDirectory || !Direct(current, item.Path) || !current.IsRegularFile ||
            current.Length != item.Size || current.LastWriteTimeUtc != item.ModifiedUtc || item.Size < 0)
            throw new IOException($"파일이 변경되었습니다. 목록을 새로 고치세요.\n{item.Path}");
        await using (var input = await client.OpenAsync(item.Path, FileMode.Open, FileAccess.Read, token))
        {
            long remaining = item.Size;
            while (remaining > 0)
            {
                int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token);
                if (count == 0) throw new EndOfStreamException($"다운로드 중 파일이 짧아졌습니다.\n{item.Path}");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                remaining -= count;
                report(count);
            }
            if (await input.ReadAsync(buffer.AsMemory(0, 1), token) != 0)
                throw new IOException($"다운로드 중 파일 크기가 변경되었습니다.\n{item.Path}");
            await output.FlushAsync(token);
        }
        var after = await client.GetAsync(item.Path, token);
        if (!Direct(after, item.Path) || !after.IsRegularFile || after.Length != item.Size ||
            after.LastWriteTimeUtc != item.ModifiedUtc)
            throw new IOException($"다운로드 중 파일이 변경되었습니다.\n{item.Path}");
        token.ThrowIfCancellationRequested();
    }
}
