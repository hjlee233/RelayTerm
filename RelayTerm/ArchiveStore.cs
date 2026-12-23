using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace RelayTerm;

internal sealed partial class SessionStore
{
    // Select from the loaded store only. Never read a key or credential referenced
    // by an arbitrary caller-supplied profile.
    internal Catalog ArchiveScope(IReadOnlyList<Profile> sessions, IReadOnlyList<string> folders)
    {
        if (!ready) throw new InvalidOperationException("설정을 새로 고친 후 다시 시도하세요.");
        var selected = sessions.ToHashSet();
        var roots = folders.ToHashSet(Names);
        if (!selected.IsSubsetOf(Profiles) || !roots.IsSubsetOf(Folders))
            throw new InvalidOperationException("선택한 항목이 변경되었습니다. 목록을 새로 고치세요.");
        var included = new HashSet<string>(Names);
        foreach (var path in Folders.OrderBy(f => f.Length))
            if (roots.Contains(path) || included.Contains(Path.GetDirectoryName(path) ?? "")) included.Add(path);
        var profiles = Profiles.Where(p => selected.Contains(p) || included.Contains(p.Folder)).ToArray();
        foreach (var folder in profiles.Select(p => p.Folder).Concat(included.ToArray()))
            for (string? path = folder; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
                included.Add(path);
        if (included.Any(f => f.Count(c => c == '\\') >= 128))
            throw new InvalidDataException("128단계를 초과하는 폴더는 내보낼 수 없습니다.");
        if (included.Count == 0 && profiles.Length == 0) throw new ArgumentException("내보낼 세션이나 폴더가 없습니다.");
        return new Catalog(profiles, []) { Folders = Folders.Where(included.Contains).ToArray() };
    }

    public SessionArchive CreateArchive(IReadOnlyList<Profile> sessions, IReadOnlyList<string> folders,
        bool includePasswords, bool includeKeys)
    {
        var scope = ArchiveScope(sessions, folders);
        var entries = new List<ArchiveSession>();
        var indices = new Dictionary<string, int>(Names);
        var keys = new List<byte[]>();
        long bytes = 0;
        try
        {
            foreach (var p in scope.Profiles)
            {
                int? key = null;
                if (includeKeys && p.Identity is { } path)
                {
                    if (!indices.TryGetValue(path, out int index))
                    {
                        if (!Profile.LocalKeyExists(path))
                            throw new InvalidDataException($"개인 키를 찾을 수 없습니다. 경로를 확인하세요.\n{path}");
                        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        if (stream.Length is <= 0 or > 4 * 1024 * 1024 || keys.Count >= 1024 ||
                            (bytes += stream.Length) > 64 * 1024 * 1024)
                            throw new InvalidDataException("개인 키의 개수나 크기가 내보내기 제한을 초과했습니다.");
                        index = keys.Count;
                        indices.Add(path, index);
                        var data = new byte[stream.Length];
                        keys.Add(data);
                        stream.ReadExactly(data);
                    }
                    key = index;
                }
                byte[]? password = includePasswords && p.CredentialId != null
                    ? PasswordVault.Read(p, credentialRoot) ?? throw new InvalidOperationException(
                        $"{p.Name}의 저장된 비밀번호를 찾지 못했습니다. 비밀번호를 다시 저장하거나 제외하세요.")
                    : null;
                entries.Add(new(p.Name, p.Folder, p.Host, p.Port, p.User, p.Auth, password, key, p.Sftp));
                if ((bytes += password?.Length ?? 0) > 64 * 1024 * 1024)
                    throw new InvalidDataException("내보내기 파일의 크기 제한을 초과했습니다.");
            }
            return new SessionArchive(scope.Folders.ToArray(), entries.ToArray(), keys.ToArray());
        }
        catch
        {
            foreach (var key in keys) CryptographicOperations.ZeroMemory(key);
            foreach (var entry in entries)
                if (entry.Password != null) CryptographicOperations.ZeroMemory(entry.Password);
            throw;
        }
    }

    internal static Catalog PreviewArchive(SessionArchive archive)
    {
        if (archive.Sessions.Length + archive.Folders.Length == 0 ||
            archive.Folders.Any(f => f.Count(c => c == '\\') >= 128))
            throw new InvalidDataException("목록이 비어 있거나 폴더 깊이가 128단계를 초과했습니다.");
        var profiles = archive.Sessions.Select(s =>
        {
            if (s.Password != null && (s.Auth != AuthMode.Password || s.Password.Length == 0) ||
                s.KeyIndex is int i && (i < 0 || i >= archive.Keys.Length))
                throw new InvalidDataException("세션의 인증 정보를 확인하세요.");
            return new Profile(s.Name, s.Folder, ShellKind.Ssh, s.Host, s.Port, s.User)
                { Auth = s.Auth, Sftp = s.Sftp ?? new() };
        }).ToArray();
        Validate(archive.Folders, profiles);
        return new Catalog(profiles, []) { Folders = archive.Folders };
    }

    public void RestoreArchive(SessionArchive archive, ImportMode mode)
    {
        if (!ready || !Enum.IsDefined(mode)) throw new InvalidOperationException("가져오기 설정을 확인하세요.");
        var source = PreviewArchive(archive);
        var folders = mode == ImportMode.Replace ? source.Folders : Folders.Union(source.Folders, Names).ToArray();
        var next = mode == ImportMode.Replace ? new List<Profile>() : Profiles.ToList();
        static string Id(Profile p) => Path.Combine(p.Folder, p.Name);
        var existing = Profiles.Select((p, i) => (Profile: p, Index: i)).ToDictionary(e => Id(e.Profile), Names);
        var newPasswords = new List<Profile>();
        var keyPaths = new Dictionary<int, string>();
        try
        {
            for (int i = 0; i < source.Profiles.Count; i++)
            {
                var p = source.Profiles[i];
                bool found = existing.TryGetValue(Id(p), out var prior);
                if (found && mode == ImportMode.Add) continue;
                var previous = found && prior.Profile.SameTarget(p) ? prior.Profile : null;
                var entry = archive.Sessions[i];
                if (entry.Sftp == null && previous != null) p = p with { Sftp = previous.Sftp };
                else if (!archive.HasNavigationFields && previous != null)
                    p = p with { Sftp = p.Sftp.WithNavigation(previous.Sftp) };
                if (found && previous == null) p = p with { Sftp = p.Sftp.ForEdit(prior.Profile, p) };
                if (entry.KeyIndex is int index)
                {
                    if (!keyPaths.TryGetValue(index, out string? path))
                    {
                        path = WriteImportedKey(archive.Keys[index]);
                        keyPaths.Add(index, path);
                    }
                    p = p with { Identity = path };
                }
                else if (previous != null) p = p with { Identity = previous.Identity };
                if (entry.Password != null)
                {
                    p = p with { CredentialId = Guid.NewGuid() };
                    PasswordVault.Store(p, entry.Password, credentialRoot);
                    newPasswords.Add(p);
                }
                else if (previous?.Auth == AuthMode.Password && p.Auth == AuthMode.Password)
                    p = p with { CredentialId = previous.CredentialId };
                if (found && mode == ImportMode.Update) next[prior.Index] = p;
                else next.Add(p);
            }
            Commit(folders, next, backup: "archive", order: mode == ImportMode.Replace ? [] : null, replaceTree: mode == ImportMode.Replace,
                sort: mode == ImportMode.Replace ? TreeSorting.Empty : null);
        }
        catch
        {
            // Only remove new artifacts created by this attempt. Old keys are never overwritten.
            bool failed = false;
            foreach (var p in newPasswords)
                try { PasswordVault.Delete(p, credentialRoot); }
                catch (InvalidOperationException) { failed = true; }
            foreach (string path in keyPaths.Values)
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
            if (failed) Warnings = [.. Warnings, "가져오기 중 새로 만든 인증 파일을 모두 정리하지 못했습니다."];
            throw;
        }
    }

    private string WriteImportedKey(byte[] data)
    {
        if (data.Length is <= 0 or > 4 * 1024 * 1024) throw new InvalidDataException("개인 키 크기를 확인하세요.");
        string dir = Path.Combine(AppRoot, "Keys");
        Directory.CreateDirectory(dir);
        for (var folder = new DirectoryInfo(dir); folder != null; folder = folder.Parent)
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("링크를 거쳐 개인 키를 저장할 수 없습니다.");
        // Never use paths from another machine. Grant access to the importing user at creation.
        string path = Path.Combine(dir, $"relayterm-{Guid.NewGuid():N}.pem");
        using var user = WindowsIdentity.GetCurrent();
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(user.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        var output = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None,
            4096, FileOptions.None, acl);
        try
        {
            using (output) { output.Write(data); output.Flush(true); }
            return path;
        }
        catch { File.Delete(path); throw; }
    }
}
