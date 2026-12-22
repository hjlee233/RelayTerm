using System.IO;
using System.Text;
using Renci.SshNet;

namespace RelayTerm;

internal static class RemoteEdits
{
    // A replacement character may have come from an undecodable server filename.
    private static bool Editable(string name) => RemoteFiles.SafeSegment(name) && !name.Contains(':') &&
        !name.EnumerateRunes().Any(r => r == Rune.ReplacementChar);

    internal static string? NameError(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "이름을 입력하세요.";
        if (!Editable(name)) return "경로 기호(/, \\, :), 제어 문자, . 또는 ..은 사용할 수 없습니다.";
        if (name != name.Trim()) return "이름 앞뒤에 공백을 사용할 수 없습니다.";
        if (Encoding.UTF8.GetByteCount(name) > 255) return "이름은 UTF-8 기준 255바이트까지 입력하세요.";
        return null;
    }

    private static string Child(string directory, string name) => directory.TrimEnd('/') + "/" + name;

    private static async Task CheckDirectory(SftpClient client, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (directory != UploadTransfer.Destination(client.WorkingDirectory, directory))
            throw new ArgumentException("현재 서버 폴더를 다시 확인하세요.");

        string path = "";
        foreach (string part in directory.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            bool drive = path == "" && part.Length == 2 && char.IsAsciiLetter(part[0]) && part[1] == ':';
            if (!drive && !Editable(part)) throw new ArgumentException("서버 폴더 경로가 올바르지 않습니다.");
            path += "/" + part;
            var folder = await client.GetAsync(path, token);
            if (!folder.IsDirectory || !RemoteFiles.Direct(folder, path))
                throw new IOException($"변경되었거나 링크로 연결된 폴더입니다.\n{path}");
        }
    }

    private static async Task<string> Destination(SftpClient client, string directory, string name, CancellationToken token)
    {
        if (NameError(name) is { } issue) throw new ArgumentException(issue);
        await CheckDirectory(client, directory, token);
        // Inspect directory entries directly so even a dangling symlink counts as occupied.
        await foreach (var entry in client.ListDirectoryAsync(directory, token))
            if (entry.Name == name) throw new IOException($"같은 이름의 항목이 이미 있습니다.\n{name}");
        token.ThrowIfCancellationRequested();
        return Child(directory, name);
    }

    private static async Task CheckEntry(SftpClient client, string directory, RemoteEntry item, CancellationToken token,
        bool removingParent = false)
    {
        token.ThrowIfCancellationRequested();
        if (item.IsLink || !Editable(item.Name) || item.Path != Child(directory, item.Name))
            throw new IOException($"링크, 특수 파일 또는 안전하게 식별할 수 없는 항목입니다.\n{item.Path}");

        var current = await client.GetAsync(item.Path, token);
        // Removing a folder's children will change its mtime.
        if (!RemoteFiles.Direct(current, item.Path) || current.IsDirectory != item.IsDirectory ||
            !item.IsDirectory && (!current.IsRegularFile || current.Length != item.Size) ||
            !removingParent && current.LastWriteTimeUtc != item.ModifiedUtc)
            throw new IOException($"항목이 변경되었습니다. 목록을 새로 고치세요.\n{item.Path}");
    }

    internal static async Task CreateAsync(SftpClient client, string directory, string name, CancellationToken token)
    {
        var target = await Destination(client, directory, name, token);
        await client.CreateDirectoryAsync(target, token);
    }

    internal static async Task RenameAsync(SftpClient client, string directory, RemoteEntry item, string name,
        CancellationToken token)
    {
        var target = await Destination(client, directory, name, token);
        await CheckEntry(client, directory, item, token);
        token.ThrowIfCancellationRequested();
        // Standard SFTP rename fails on collision; POSIX rename would replace the destination.
        client.RenameFile(item.Path, target, isPosix: false);
    }

    internal static async Task<(int Moved, int Skipped)> MoveAsync(SftpClient client, string directory,
        IReadOnlyList<RemoteEntry> selection, string destination, Func<string, OverwriteChoice> conflict,
        IProgress<int> progress, CancellationToken token)
    {
        if (selection.Count is 0 or > RemoteFiles.MaxEntries) throw new ArgumentException("이동할 항목을 확인하세요.");
        await CheckDirectory(client, directory, token);
        bool parent = directory != "/" && destination == directory[..Math.Max(1, directory.LastIndexOf('/'))];
        string leaf = destination[(destination.LastIndexOf('/') + 1)..];
        if (!parent && (!Editable(leaf) || destination != Child(directory, leaf)))
            throw new ArgumentException("현재 목록의 하위 폴더 또는 상위 폴더로 이동하세요.");
        await CheckDirectory(client, destination, token);

        // Listing the destination also detects dangling links. Resolve all conflicts
        // before the first rename so cancelling a prompt leaves the selection intact.
        var existing = (await RemoteFiles.ListAsync(client, destination, token)).ToDictionary(e => e.Name, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var plan = new List<(RemoteEntry Source, RemoteEntry? Replace)>();
        foreach (var item in selection)
        {
            if (item.Path == destination || !seen.Add(item.Path))
                throw new IOException("이동 대상이 중복되거나 선택 항목에 대상 폴더가 포함되어 있습니다.");
            await CheckEntry(client, directory, item, token);
            if (existing.TryGetValue(item.Name, out var target))
            {
                if (target.IsLink) throw new IOException($"대상에 같은 이름의 링크 또는 특수 파일이 있습니다.\n{target.Path}");
                if (target.IsDirectory || item.IsDirectory) continue;
                token.ThrowIfCancellationRequested();
                switch (conflict(target.Path))
                {
                    case OverwriteChoice.Skip: continue;
                    case OverwriteChoice.Replace: break;
                    default: throw new OperationCanceledException(token);
                }
            }
            plan.Add((item, target));
        }

        token.ThrowIfCancellationRequested();
        int moved = 0;
        foreach (var (source, replace) in plan)
        {
            await CheckEntry(client, directory, source, token);
            var folder = await client.GetAsync(destination, token);
            if (!folder.IsDirectory || !RemoteFiles.Direct(folder, destination))
                throw new IOException($"이동할 폴더가 변경되었습니다.\n{destination}");
            if (replace != null) await CheckEntry(client, destination, replace, token);
            token.ThrowIfCancellationRequested();
            // Standard rename refuses late collisions. Never emulate POSIX replace
            // or a cross-filesystem move by deleting either original.
            client.RenameFile(source.Path, Child(destination, source.Name), isPosix: replace != null);
            progress.Report(++moved);
        }
        return (moved, selection.Count - moved);
    }

    internal static async Task DeleteAsync(SftpClient client, string directory, IReadOnlyList<RemoteEntry> selection,
        IProgress<int> progress, CancellationToken token)
    {
        if (selection.Count == 0) throw new ArgumentException("삭제할 항목을 선택하세요.");
        await CheckDirectory(client, directory, token);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var plan = new List<(string Parent, RemoteEntry Item)>();

        // Validate all selected trees before sending the first removal. Never discover
        // and delete new children on retry: a non-empty directory must fail closed.
        async Task Inspect(string parent, IReadOnlyList<RemoteEntry> entries, int depth)
        {
            if (depth > RemoteFiles.MaxDepth) throw new IOException("삭제할 폴더 깊이가 64단계를 초과합니다.");
            foreach (var item in entries)
            {
                if (!seen.Add(item.Path)) throw new IOException("중복된 삭제 대상이 있습니다.");
                if (seen.Count > RemoteFiles.MaxEntries) throw new IOException("삭제할 항목이 10만 개를 초과합니다.");
                await CheckEntry(client, parent, item, token);
                if (item.IsDirectory)
                {
                    var children = await RemoteFiles.ListAsync(client, item.Path, token, forDeletion: true);
                    await Inspect(item.Path, children, depth + 1);
                }
                plan.Add((parent, item));
            }
        }

        await Inspect(directory, selection, 0);
        int removed = 0;
        foreach (var (parent, item) in plan)
        {
            await CheckEntry(client, parent, item, token, removingParent: item.IsDirectory);
            token.ThrowIfCancellationRequested();
            if (item.IsDirectory) await client.DeleteDirectoryAsync(item.Path, token);
            else await client.DeleteFileAsync(item.Path, token);
            progress.Report(++removed);
        }
    }
}
