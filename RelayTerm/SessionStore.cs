using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelayTerm;

internal enum ImportMode { Add, Update, Replace }

// External INI files do not carry saved passwords or RelayTerm SFTP settings.
internal sealed record ExternalImportImpact(int ChangedTargets, int Passwords, int KeyLinks, int SftpSettings)
{
    public static ExternalImportImpact Compare(IReadOnlyList<Profile> current, Catalog incoming, ImportMode mode)
    {
        if (mode == ImportMode.Add) return new(0, 0, 0, 0);
        var next = new Dictionary<string, Profile>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in incoming.Profiles)
        {
            string path = Path.Combine(profile.Folder, profile.Name);
            if (!next.TryAdd(path, profile))
                throw new InvalidDataException($"같은 경로의 세션이 두 개 이상 있습니다. 세션 이름을 확인하세요.\n{path}");
        }
        int changed = 0, passwords = 0, keys = 0, sftp = 0;
        foreach (var old in current)
        {
            next.TryGetValue(Path.Combine(old.Folder, old.Name), out var replacement);
            bool same = replacement != null && old.SameTarget(replacement);
            if (mode == ImportMode.Update && (replacement == null || same)) continue;
            if (replacement != null && !same) changed++;
            if (old.CredentialId != null) passwords++;
            if (!same && old.Identity != null &&
                !string.Equals(old.Identity, replacement?.Identity, StringComparison.OrdinalIgnoreCase)) keys++;
            if (old.Sftp != new SftpSettings() && old.Sftp != replacement?.Sftp) sftp++;
        }
        return new(changed, passwords, keys, sftp);
    }

    public string Summary => $"접속 대상 변경 {ChangedTargets}개  ·  비밀번호 연결 삭제 {Passwords}개  ·  " +
        $"기존 PEM 연결 해제 {KeyLinks}개  ·  SFTP 설정 초기화 {SftpSettings}개";
}

internal sealed partial class SessionStore(string configRoot, bool portable, string? credentialRoot = null)
{
    private sealed record Entry(string Name, string Folder, string Host, int Port, string User, string? Key,
        AuthMode? Auth = null, Guid? CredentialId = null, SftpSettings? Sftp = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CredentialOwner = null);
    private sealed record Document(int Version, string[] Folders, Entry[] Sessions,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? TreeOrder = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TreeSorting? Sorting = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Appearance = null);
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly string root = Path.GetFullPath(configRoot);
    // A location hint, never an authorization check. The vault remains bound to
    // Windows user, credential ID and SSH endpoint. No local paths in Config.
    private readonly string? credentialOwner = portable ? Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(configRoot)).ToUpperInvariant()))) : null;
    private readonly HashSet<Guid> foreignCredentials = [];
    private string AppRoot => Path.GetDirectoryName(root)!;
    private string? originalText;
    private bool ready;

    public static SessionStore Default()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "Config");
        bool isPortable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")) ||
            File.Exists(Path.Combine(local, "RelayTerm.json"));
        return new SessionStore(isPortable ? local :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RelayTerm", "Config"), isPortable);
    }

    public bool Portable => portable;
    internal AppearanceBook Appearance { get; private set; } = new();
    internal void SaveAppearance(AppearanceBook book, bool batch = false) =>
        Commit(Folders, Profiles, backup: batch ? "batch" : null, appearance: book);
    public string FilePath => Path.Combine(root, "RelayTerm.json");
    public IReadOnlyList<string> Folders { get; private set; } = [];
    public IReadOnlyList<Profile> Profiles { get; private set; } = [];
    public IReadOnlyList<string> Warnings { get; private set; } = [];
    public string? LastBackup { get; private set; }

    public void Load(string? sourceRoot = null)
    {
        ready = false;
        Directory.CreateDirectory(root);
        string? contents;
        try { contents = File.ReadAllText(FilePath); }
        catch (FileNotFoundException) { contents = null; }
        if (contents != null)
        {
            var doc = JsonSerializer.Deserialize<Document>(contents);
            if (doc is not { Version: 1, Sessions: not null, Folders: not null } ||
                doc.Sessions.Any(e => e is null || e.Name == null || e.Folder == null || e.Host == null || e.User == null))
                throw new InvalidDataException("RelayTerm 설정 형식을 확인하세요. 기존 파일은 변경되지 않았습니다.");
            var profiles = doc.Sessions.Select(e => new Profile(e.Name, e.Folder, ShellKind.Ssh, e.Host,
                e.Port, e.User, ResolveKey(e.Key)) { Auth = e.Auth ?? (e.Key == null ? AuthMode.Ask : AuthMode.Auto),
                    CredentialId = e.CredentialId, Sftp = e.Sftp ?? new() }).ToArray();
            Validate(doc.Folders, profiles);
            Folders = doc.Folders;
            Profiles = profiles;
            var validKeys = Folders.Cast<object>().Concat(Profiles).Select(TreeKeyOf).ToHashSet(Names);
            SetTreeOrder(doc with { Sorting = doc.Sorting?.Normalize(Folders, validKeys) });
            Warnings = [];
            try { Appearance = doc.Appearance?.Deserialize<AppearanceBook>()?.Copy(keys: validKeys) ?? new(); }
            catch (Exception ex) when (ex is ArgumentException or JsonException)
            {
                Appearance = new();
                Warnings = ["터미널 꾸미기 설정이 잘못되어 기본값을 사용합니다."];
            }
            originalText = contents;
            ready = true;
            if (portable) SeparatePortableCredentials(doc);
            return;
        }

        // A missing document, not an empty session list, marks the first launch.
        if (originalText != null)
            throw new InvalidOperationException("설정 파일이 이동되었거나 삭제됐습니다. 백업을 복원한 뒤 다시 시도하세요.");
        // Ordinary startup creates an empty store. Only an explicit source can seed it.
        var seed = sourceRoot == null ? new Catalog([], []) : ReadImport(sourceRoot);
        originalText = null;
        Commit(seed.Folders, seed.Profiles, initial: true, sort: TreeSorting.Empty.WithSource(seed));
        Warnings = seed.Warnings;
    }

    // Config can be copied to another installation. Give that copy independent
    // IDs before any edit can retire the original vault entries. Legacy files
    // have no owner, so treat them as copies too. Never change the source.
    private void SeparatePortableCredentials(Document doc)
    {
        foreignCredentials.Clear();
        var next = Profiles.ToArray();
        var staged = new List<Profile>();
        try
        {
            for (int i = 0; i < next.Length; i++)
            {
                var old = next[i];
                if (old.CredentialId is not Guid id || doc.Sessions[i].CredentialOwner == credentialOwner) continue;
                foreignCredentials.Add(id);
                byte[]? secret;
                try { secret = PasswordVault.Read(old, credentialRoot); }
                catch (InvalidOperationException) { secret = null; }
                if (secret == null)
                {
                    // Another PC, a missing password or an unreadable vault.
                    // Preserve the reference without claiming or retiring it.
                    Warnings = [.. Warnings, $"{old.Name}의 저장된 비밀번호를 이 PC에서 사용할 수 없습니다. 다시 입력하세요."];
                    continue;
                }
                try
                {
                    var copy = old with { CredentialId = Guid.NewGuid() };
                    PasswordVault.Store(copy, secret, credentialRoot);
                    staged.Add(copy);
                    next[i] = copy;
                }
                finally { CryptographicOperations.ZeroMemory(secret); }
            }
            if (staged.Count > 0) Commit(Folders, next);
        }
        catch
        {
            ready = false;
            foreach (var copy in staged)
                try { PasswordVault.Delete(copy, credentialRoot); }
                catch (InvalidOperationException) { Warnings = [.. Warnings, "분리 중 생성한 비밀번호 파일을 정리하지 못했습니다."]; }
            throw;
        }
    }

    internal Catalog ReadImport(string source)
    {
        var incoming = Catalog.Load(source);
        // Legacy key links apply only when the user selects this installation's own Config.
        if (!portable || !Names.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)),
                Path.TrimEndingDirectorySeparator(root)) || !File.Exists(Path.Combine(root, "KeyLinks.json")))
            return incoming;
        var links = new PortableKeys(AppRoot);
        if (links.Reload() is { } error) throw new InvalidDataException(error);
        return incoming with { Profiles = incoming.Profiles.Select(p => links.SavedPath(p) is { } key
            ? p with { Identity = ResolveKey(key), Auth = AuthMode.Auto } : p).ToArray() };
    }

    private string? ResolveKey(string? key)
    {
        if (key == null) return null;
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException("PEM 경로가 비어 있습니다.");
        if (Path.IsPathFullyQualified(key))
        {
            if (key.Length < 3 || !char.IsAsciiLetter(key[0]) || key[1] != ':' || key[2] != '\\' ||
                key.IndexOf('\0') >= 0) throw new InvalidDataException("개인 키의 로컬 경로를 확인하세요.");
            return Path.GetFullPath(key);
        }
        if (!portable || Path.IsPathRooted(key) || key.Split('\\', '/').Contains(".."))
            throw new InvalidDataException("PEM 키의 상대 경로를 확인하세요.");
        return Path.GetFullPath(key, AppRoot);
    }

    private string? StoredKey(string? key)
    {
        if (!portable || key == null) return key;
        string relative = Path.GetRelativePath(AppRoot, key);
        return relative.StartsWith(@"..\", StringComparison.Ordinal) ? key : relative;
    }

    private static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim() != name || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("이름에 빈칸만 사용하거나 경로 구분자, 끝의 마침표를 넣을 수 없습니다.");
    }

    private static void Validate(IReadOnlyList<string> folders, IReadOnlyList<Profile> sessions)
    {
        var known = new HashSet<string>(Names) { "" };
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("폴더 이름이 비어 있습니다.");
            foreach (string part in folder.Split('\\')) CheckName(part);
            if (!known.Add(folder)) throw new ArgumentException("같은 위치에 동일한 이름의 폴더가 있습니다.");
        }
        foreach (var folder in folders)
            if (!known.Contains(Path.GetDirectoryName(folder) ?? "")) throw new ArgumentException("상위 폴더가 없습니다.");
        var ids = new HashSet<string>(Names);
        foreach (var p in sessions)
        {
            CheckName(p.Name);
            if (!known.Contains(p.Folder)) throw new ArgumentException("선택한 폴더가 없습니다.");
            if (p.Kind != ShellKind.Ssh || p.IsQuick) throw new ArgumentException("SSH2 세션만 저장할 수 있습니다.");
            p.Validate();
            ArgumentNullException.ThrowIfNull(p.Sftp);
            p.Sftp.Validate();
            if (!Enum.IsDefined(p.Auth) || (p.Auth == AuthMode.Password && string.IsNullOrWhiteSpace(p.User))
                || (p.CredentialId != null && (p.Auth != AuthMode.Password || p.CredentialId == Guid.Empty)))
                throw new ArgumentException("세션 인증 방식과 사용자 이름을 확인하세요.");
            if (p.Identity != null && !Path.IsPathFullyQualified(p.Identity))
                throw new ArgumentException("개인 키의 전체 경로를 지정하세요.");
            if (!ids.Add(Path.Combine(p.Folder, p.Name))) throw new ArgumentException("이 폴더에 같은 이름의 세션이 있습니다.");
        }
    }

    private void Commit(IReadOnlyList<string> folders, IReadOnlyList<Profile> profiles, bool initial = false,
        string? backup = null, IEnumerable<string>? order = null, TreeSorting? sort = null,
        AppearanceBook? appearance = null, Func<string,string>? rename = null, bool replaceTree = false)
    {
        if (!initial && !ready) throw new InvalidOperationException("설정을 새로 고친 후 다시 시도하세요.");
        Validate(folders, profiles);
        var validKeys = folders.Cast<object>().Concat(profiles).Select(TreeKeyOf).ToHashSet(Names);
        var keys = (order ?? treeOrder.Keys).Intersect(validKeys, Names).ToArray();
        var book = (appearance ?? Appearance).Copy(rename, replaceTree ? new HashSet<string>() : validKeys);
        var doc = new Document(1, folders.ToArray(), profiles.Select(p =>
            new Entry(p.Name, p.Folder, p.Host, p.Port, p.User, StoredKey(p.Identity), p.Auth, p.CredentialId, p.Sftp,
                p.CredentialId is Guid id && !foreignCredentials.Contains(id) ? credentialOwner : null)).ToArray(),
            keys.Length == 0 ? null : keys, (sort ?? sorting).Normalize(folders, validKeys),
            book.Styles.Count + book.Presets.Count == 0 ? null : JsonSerializer.SerializeToElement(book,
                new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
        string text = JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });
        // Serialize writers across app instances, then reject any stale in-memory view.
        using var guard = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        if (originalText == null ? File.Exists(FilePath) : !File.Exists(FilePath) || File.ReadAllText(FilePath) != originalText)
            throw new InvalidOperationException("다른 창에서 설정을 변경했습니다. 목록을 새로 고친 뒤 다시 시도하세요.");
        string tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, text);
            if (backup != null && originalText != null)
            {
                string dir = Directory.CreateDirectory(Path.Combine(root, "Backups")).FullName;
                var copy = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss-fffffff}-{backup}.json");
                File.Copy(FilePath, copy);
                LastBackup = copy;
            }
            File.Move(tmp, FilePath, overwrite: !initial);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        var previous = Profiles;
        Profiles = profiles.ToArray();
        Appearance = book;
        Folders = doc.Folders;
        SetTreeOrder(doc);
        originalText = text;
        ready = true;
        foreach (var old in previous.Where(p => p.CredentialId != null))
        {
            if (foreignCredentials.Contains(old.CredentialId!.Value)) continue;
            if (profiles.Any(p => p.CredentialId == old.CredentialId && p.SameTarget(old))) continue;
            try { PasswordVault.Delete(old, credentialRoot); }
            catch (InvalidOperationException) { Warnings = [.. Warnings, "이전 암호화 비밀번호 파일을 정리하지 못했습니다."]; }
        }
    }

    public Profile SaveSftp(Profile original, SftpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var updated = original with { Sftp = settings };
        SaveSession(original, updated);
        return updated;
    }

    public Profile SaveWithPassword(Profile? original, Profile updated, byte[] password, AppearanceBook? appearance = null)
    {
        var saved = updated with { Auth = AuthMode.Password, CredentialId = Guid.NewGuid() };
        if (original != null) saved = saved with { Sftp = saved.Sftp.ForEdit(original, saved) };
        PasswordVault.Store(saved, password, credentialRoot);
        try { SaveSession(original, saved, appearance); }
        catch { PasswordVault.Delete(saved, credentialRoot); throw; }
        return saved;
    }

    public void ApplyBatch(IReadOnlyList<Profile> targets, BatchAuth changes, byte[]? password, AppearanceBook? appearance = null)
    {
        if (!ready) throw new InvalidOperationException("설정을 새로 고친 후 다시 시도하세요.");
        if (targets.Count == 0) throw new ArgumentException("변경할 세션을 선택하세요.");
        if (!Enum.IsDefined(changes.PasswordAction) || !Enum.IsDefined(changes.KeyAction))
            throw new ArgumentException("비밀번호와 개인 키의 변경 방식을 확인하세요.");
        bool setPassword = changes.PasswordAction == BatchAction.Set;
        if (setPassword && (changes.Auth != AuthMode.Password || password is not { Length: > 0 }))
            throw new ArgumentException("비밀번호 인증을 선택하고 저장할 비밀번호를 입력하세요.");
        if (changes.KeyAction == BatchAction.Set &&
            (changes.KeyPath == null || !Profile.LocalKeyExists(changes.KeyPath)))
            throw new ArgumentException("로컬 드라이브에 있는 개인 키 파일을 선택하세요.");

        // Match the entire saved record, including its credential ID, before staging any changes.
        var selected = targets.ToHashSet();
        if (selected.Count != targets.Count) throw new ArgumentException("같은 세션이 두 번 선택되었습니다.");
        var next = Profiles.ToArray();
        var pending = new List<Profile>();
        for (int i = 0; i < next.Length; i++)
        {
            if (!selected.Remove(next[i])) continue;
            var updated = changes.Preview(next[i]);
            if (setPassword)
            {
                updated = updated with { CredentialId = Guid.NewGuid() };
                pending.Add(updated);
            }
            next[i] = updated;
        }
        if (selected.Count != 0)
            throw new InvalidOperationException("대상 세션이 삭제되었거나 변경되었습니다. 목록을 새로 고치세요.");
        Validate(Folders, next);

        // Commit retires old credentials only after the entire document has been replaced.
        int staged = 0;
        try
        {
            foreach (var profile in pending)
            {
                PasswordVault.Store(profile, password!, credentialRoot);
                staged++;
            }
            Commit(Folders, next, backup: "batch", appearance: appearance);
        }
        catch
        {
            bool cleanupFailed = false;
            for (int i = 0; i < staged; i++)
            {
                try { PasswordVault.Delete(pending[i], credentialRoot); }
                catch (InvalidOperationException) { cleanupFailed = true; }
            }
            if (cleanupFailed) Warnings = [.. Warnings, "변경 중 생성한 암호화 비밀번호 파일을 모두 정리하지 못했습니다."];
            throw;
        }
    }

    public void SaveSession(Profile? original, Profile updated, AppearanceBook? appearance = null)
    {
        if (original?.CredentialId is Guid id && updated.CredentialId == id &&
            (!original.SameTarget(updated) || updated.Auth != AuthMode.Password))
            updated = updated with { CredentialId = null };
        var next = Profiles.ToList();
        if (updated.Identity != null && original?.Identity != updated.Identity && !Profile.LocalKeyExists(updated.Identity))
            throw new ArgumentException("선택한 개인 키 경로를 확인하세요.");
        if (original == null) next.Add(updated);
        else
        {
            int index = next.IndexOf(original);
            if (index < 0) throw new InvalidOperationException("대상 세션이 없습니다.");
            next[index] = updated with { Sftp = updated.Sftp.ForEdit(original, updated) };
        }
        if (original == null || TreeKeyOf(original) == TreeKeyOf(updated))
            Commit(Folders, next, appearance: appearance, rename: k => k == AppearanceBook.Draft ? TreeKeyOf(updated) : k);
        else
        {
            string from = TreeKeyOf(original), to = TreeKeyOf(updated);
            string Rename(string key) => Names.Equals(key, from) ? to : key;
            Commit(Folders, next, order: treeOrder.Keys.Select(Rename), appearance: appearance, rename: Rename,
                sort: sorting with { External = sorting.External.Select(Rename).ToArray() });
        }
    }

    public void DeleteSession(Profile profile)
    {
        var next = Profiles.ToList();
        if (!next.Remove(profile)) throw new InvalidOperationException("대상 세션이 없습니다.");
        Commit(Folders, next, backup: "delete");
    }

    internal static bool Under(string path, string parent) =>
        Names.Equals(path, parent) || path.StartsWith(parent + @"\", StringComparison.OrdinalIgnoreCase);

    private string Canonical(string path) => path == "" ? "" : Folders.FirstOrDefault(x => Names.Equals(x, path))
        ?? throw new ArgumentException("폴더를 찾을 수 없습니다.");

    public string SaveFolder(string? originalPath, string parentPath, string name)
    {
        CheckName(name);
        var path = Path.Combine(Canonical(parentPath), name);
        if (originalPath == null) Commit([.. Folders, path], Profiles);
        else
        {
            var from = Canonical(originalPath);
            if (from == "" || Under(parentPath, from)) throw new ArgumentException("폴더를 자기 자신이나 하위 폴더로 이동할 수 없습니다.");
            string Move(string value) => Under(value, from) ? path + value[from.Length..] : value;
            Commit(Folders.Select(Move).ToArray(), Profiles.Select(p => p with { Folder = Move(p.Folder) }).ToArray(),
                rename: k => k.StartsWith(from + @"\", StringComparison.OrdinalIgnoreCase) ? path + k[from.Length..] : k,
                order: treeOrder.Keys.Select(k => k.StartsWith(from + @"\", StringComparison.OrdinalIgnoreCase)
                    ? path + k[from.Length..] : k), sort: sorting.RenameFolder(from, path));
        }
        return path;
    }

    public void DeleteFolder(string path)
    {
        if (Canonical(path) == "") throw new ArgumentException("최상위 위치는 삭제할 수 없습니다.");
        Commit(Folders.Where(f => !Under(f, path)).ToArray(),
            Profiles.Where(p => !Under(p.Folder, path)).ToArray(), backup: "delete");
    }

    public void Import(Catalog incoming, ImportMode mode)
    {
        if (mode == ImportMode.Replace && (incoming.Warnings.Count > 0 ||
            (incoming.Profiles.Count == 0 && incoming.Folders.Count == 0)))
            throw new InvalidOperationException("비어 있거나 읽기 경고가 있는 설정은 전체 교체에 사용할 수 없습니다.");
        var folders = mode == ImportMode.Replace ? new List<string>() : Folders.ToList();
        var profiles = mode == ImportMode.Replace ? new List<Profile>() : Profiles.ToList();
        string IncludeFolder(string path)
        {
            string parent = "";
            if (path == "") return parent;
            foreach (var part in path.Split('\\'))
            {
                CheckName(part);
                var folder = Path.Combine(parent, part);
                var found = folders.Find(f => Names.Equals(f, folder));
                if (found == null) folders.Add(folder);
                parent = found ?? folder;
            }
            return parent;
        }
        foreach (var folder in incoming.Folders) IncludeFolder(folder);
        foreach (var source in incoming.Profiles)
        {
            var p = source with { Folder = IncludeFolder(source.Folder) };
            int index = profiles.FindIndex(x => Names.Equals(x.Folder, p.Folder) && Names.Equals(x.Name, p.Name));
            if (index < 0)
            {
                var original = mode == ImportMode.Replace ? Profiles.FirstOrDefault(x =>
                    Names.Equals(x.Folder, p.Folder) && Names.Equals(x.Name, p.Name) && x.SameTarget(p)) : null;
                profiles.Add(original?.Identity != null ? p with { Identity = original.Identity,
                    Auth = original.Auth is AuthMode.PublicKey or AuthMode.IntegratedKey ? original.Auth : AuthMode.Auto } : p);
            }
            else if (mode == ImportMode.Update)
            {
                var old = profiles[index];
                profiles[index] = old.SameTarget(p)
                    ? p with { Identity = old.Identity ?? p.Identity, Auth = old.Auth, CredentialId = old.CredentialId, Sftp = old.Sftp }
                    : p;
            }
        }
        Commit(folders, profiles, backup: "import", order: mode == ImportMode.Replace ? [] : null, replaceTree: mode == ImportMode.Replace,
            sort: (mode == ImportMode.Replace ? TreeSorting.Empty : sorting).WithSource(incoming));
        Warnings = incoming.Warnings;
    }
}
