using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RelayTerm;

public enum ShellKind { Ssh, PowerShell, Cmd }
public enum AuthMode { Auto, Password, PublicKey, Interactive, Ask, IntegratedKey }
public enum SftpConflict { Ask, Skip, Replace }
public enum PathSyncMode { SshToSftp, SftpToSsh, Both, Off }

public sealed record SftpBookmark(string Name, string Path)
{
    internal const int Limit = 256;
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || Name != Name.Trim() ||
            Name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            throw new ArgumentException("북마크 이름은 앞뒤 공백 없이 1~100자로 입력하세요.");
        if (string.IsNullOrEmpty(Path) || !RemoteDirectory.SafePath(Path) || (Path.Length > 1 && Path.EndsWith('/')))
            throw new ArgumentException("북마크에는 /로 시작하는 절대 경로를 입력하세요. 상대 경로나 제어 문자는 사용할 수 없습니다.");
    }
}

public sealed record SftpSettings(string Folder = "~", bool PreferCurrent = true, bool HideDialog = false,
    bool KeepAlive = true, bool UseSshAuth = true, SftpConflict Conflict = SftpConflict.Ask, string User = "")
{
    public PathSyncMode PathSync { get; init; } = PathSyncMode.SshToSftp;
    public SftpBookmark[] Bookmarks { get; init; } = [];
    internal bool HasNavigation => PathSync != PathSyncMode.SshToSftp || Bookmarks.Length != 0;
    internal SftpSettings WithNavigation(SftpSettings source) =>
        this with { PathSync = source.PathSync, Bookmarks = source.Bookmarks };

    // Profile equality is used for stale-write checks and live tab binding.
    public bool Equals(SftpSettings? other) => other != null && Folder == other.Folder &&
        PreferCurrent == other.PreferCurrent && HideDialog == other.HideDialog && KeepAlive == other.KeepAlive &&
        UseSshAuth == other.UseSshAuth && Conflict == other.Conflict && User == other.User &&
        PathSync == other.PathSync && Bookmarks.SequenceEqual(other.Bookmarks);

    public override int GetHashCode() => HashCode.Combine(Folder, PreferCurrent, HideDialog, KeepAlive,
        UseSshAuth, Conflict, User, PathSync);

    public void Validate()
    {
        if (!Enum.IsDefined(PathSync) || Bookmarks == null || Bookmarks.Length > SftpBookmark.Limit)
            throw new ArgumentException($"경로 동기화 설정 또는 북마크 개수(최대 {SftpBookmark.Limit}개)를 확인하세요.");
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bookmark in Bookmarks)
        {
            ArgumentNullException.ThrowIfNull(bookmark);
            bookmark.Validate();
            if (!paths.Add(bookmark.Path)) throw new ArgumentException("이미 등록된 북마크 경로입니다.");
        }
        if (string.IsNullOrWhiteSpace(Folder) || Folder.Length > 4096 || Folder.Contains('\\') || Folder.Contains("//") ||
            Folder.EnumerateRunes().Any(r => r == Rune.ReplacementChar || Rune.GetUnicodeCategory(r) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) ||
            Folder.Split('/').Any(part => part == ".." || part != part.Trim()) ||
            (Folder.Length >= 2 && char.IsAsciiLetter(Folder[0]) && Folder[1] == ':'))
            throw new ArgumentException("SFTP 경로를 확인하세요. 홈 폴더는 ~, 하위 폴더 구분은 /를 사용하세요.");
        if (!Enum.IsDefined(Conflict)) throw new ArgumentException("같은 이름의 파일 처리 방식을 선택하세요.");
        Profile.ValidateUser(User);
    }

    // A silent transfer must be confirmed again after an SSH endpoint edit.
    internal SftpSettings ForEdit(Profile original, Profile updated) =>
        !original.SameTarget(updated)
            ? this with { HideDialog = false, PathSync = PathSync is PathSyncMode.Both or PathSyncMode.SftpToSsh
                ? PathSyncMode.SshToSftp : PathSync } : this;
}

public sealed record Profile(string Name, string Folder, ShellKind Kind, string Host = "",
    int Port = 22, string User = "", string? Identity = null)
{
    internal bool IsQuick { get; init; }
    public AuthMode Auth { get; init; } = Kind == ShellKind.Ssh && Identity == null ? AuthMode.Ask : AuthMode.Auto;
    public Guid? CredentialId { get; init; }
    public SftpSettings Sftp { get; init; } = new();

    internal bool SameTarget(Profile other) => string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase)
        && Port == other.Port && User == other.User;

    public static Profile Quick(string input)
    {
        string address = input.Trim();
        int at = address.IndexOf('@');
        if (at == 0) throw new ArgumentException("사용자 이름을 입력하세요.");
        string user = at < 0 ? "" : address[..at];
        string host = address[(at + 1)..];
        int colon = host.IndexOf(':');
        int port = 22;
        if (host.StartsWith('['))
        {
            int close = host.IndexOf(']');
            if (close < 0 || !IsV6(host[1..close]))
                throw new ArgumentException("IPv6 주소를 확인하세요. 예시 [::1]:2222");
            if (close + 1 < host.Length) port = ParseSuffix(host[(close + 1)..]);
            host = host[1..close];
        }
        else if (colon >= 0 && colon == host.LastIndexOf(':'))
        {
            port = ParseSuffix(host[colon..]);
            host = host[..colon];
        }

        var profile = new Profile(address, "", ShellKind.Ssh, host, port, user) { IsQuick = true };
        profile.Validate();
        return profile;

        static int ParseSuffix(string suffix) =>
            suffix.StartsWith(':') && int.TryParse(suffix.AsSpan(1), NumberStyles.None,
                CultureInfo.InvariantCulture, out int value)
            ? value : throw new ArgumentException("포트는 1~65535 사이의 숫자로 입력하세요.");
    }

    private static bool IsV6(string host) =>
        Regex.IsMatch(host, @"\A[0-9a-fA-F:.]+(%[0-9]+)?\z") &&
        IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6;

    internal bool UsesIntegratedSsh => Auth is AuthMode.Password or AuthMode.IntegratedKey;

    internal void Validate()
    {
        if (Port is < 1 or > 65535)
            throw new ArgumentException("포트는 1~65535 범위여야 합니다.");
        if (!IsV6(Host) && (!Regex.IsMatch(Host, @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,252}\z")
                          || Host.Contains("..")))
            throw new ArgumentException("호스트 이름 또는 IP 주소를 확인하세요.");
        ValidateUser(User);
    }

    internal static void ValidateUser(string user)
    {
        if (user == null || (user.Length > 0 &&
            !Regex.IsMatch(user, @"\A[\p{L}\p{Nd}_][\p{L}\p{Nd}_.-]*(\\[\p{L}\p{Nd}_][\p{L}\p{Nd}_.-]*)?\z")))
            throw new ArgumentException("사용자 이름에 지원하지 않는 문자가 있습니다.");
    }

    internal static bool LocalKeyExists(string path)
    {
        // Reject UNC, device paths, environment substitutions, ADS and redirected folders.
        if (!Regex.IsMatch(path, @"\A[A-Za-z]:\\[^/:""<>|%?*\p{Cc}]+\z")) return false;
        try
        {
            if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
            var current = path[..3];
            foreach (var part in path[3..].Split('\\'))
            {
                if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')) return false;
                current = Path.Combine(current, part);
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            return File.Exists(current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public string CommandLine()
    {
        // The terminal calls CreateProcess directly. Never route session data through a shell.
        string system = Environment.SystemDirectory;
        if (Kind == ShellKind.PowerShell)
            return $"\"{system}\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoLogo -NoProfile";
        if (Kind == ShellKind.Cmd) return $"\"{system}\\cmd.exe\" /d";
        if (Kind != ShellKind.Ssh) throw new ArgumentException("지원하지 않는 세션입니다.");
        Validate();
        if (UsesIntegratedSsh) throw new InvalidOperationException("내장 SSH 연결을 사용하세요.");
        string ssh = SshClient.Resolve(AppContext.BaseDirectory);
        string args = $"\"{ssh}\" -p {Port}";
        if (User.Length > 0) args += $" -l {User}";
        if (Auth == AuthMode.PublicKey) args += " -o PreferredAuthentications=publickey";
        if (Auth == AuthMode.Interactive) args += " -o PreferredAuthentications=keyboard-interactive -o KbdInteractiveAuthentication=yes";
        if (Identity != null && Auth != AuthMode.Interactive)
        {
            if (!LocalKeyExists(Identity)) throw new ArgumentException("로컬 개인 키 경로를 확인하세요.");
            args += $" -o IdentitiesOnly=yes -i \"{Identity}\"";
        }
        return $"{args} -- {Host}";
    }
}

internal static class SshClient
{
    // Microsoft Win32-OpenSSH 10.4.0.0p1-Preview, OpenSSH-Win64.zip.
    // Pin both client files so a corrupt portable copy never falls back silently.
    internal static string Resolve(string appDirectory)
    {
        var folder = Path.Combine(appDirectory, "OpenSSH");
        if (!Directory.Exists(folder))
        {
            var installed = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
            if (File.Exists(installed)) return installed;
            throw new InvalidOperationException("OpenSSH가 없습니다. 휴대용 ZIP의 OpenSSH 폴더를 함께 풀어 주세요.");
        }
        string client = Path.Combine(folder, "ssh.exe");
        Verify(client, "EE115A1B833261034DCB2E5B862E6571F6DCEDC084C555EA0DF45AE7FD42C5E0");
        Verify(Path.Combine(folder, "libcrypto.dll"), "B4CBFD202D52EC0F094BFA328414C74B05B51234DF95D2EB42E5FDB47160C9B5");
        return client;
    }

    private static void Verify(string path, string expected)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(stream)) != expected)
                throw new InvalidDataException("파일 해시가 일치하지 않습니다.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new InvalidOperationException($"휴대용 OpenSSH의 {Path.GetFileName(path)} 파일을 확인할 수 없습니다. 원본 ZIP 전체를 새 폴더에 다시 풀어 주세요.", ex);
        }
    }
}

public sealed record Catalog(IReadOnlyList<Profile> Profiles, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<string> Folders { get; init; } = [];
    private const string FolderData = "__FolderData__.ini";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static Catalog Load(string configRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configRoot);
        var profiles = new List<Profile>();
        var directories = new List<string>();
        var warnings = new List<string>();
        Walk(new DirectoryInfo(Path.Combine(configRoot, "Sessions")), "");
        return new Catalog(profiles, warnings) { Folders = directories };

        void Walk(DirectoryInfo directory, string folder)
        {
            if (folder.Length > 0) directories.Add(folder);
            FileSystemInfo[] entries;
            try
            {
                entries = directory.GetFileSystemInfos("*", new EnumerationOptions
                {
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{directory.Name} 폴더를 읽을 수 없습니다.");
                return;
            }

            var data = entries.OfType<FileInfo>().FirstOrDefault(f => Names.Equals(f.Name, FolderData));
            var order = data == null ? null : Read(data);
            var folders = Order(order?.GetValueOrDefault("Folder List"));
            var sessions = Order(order?.GetValueOrDefault("Session List"));
            foreach (var child in entries.OfType<DirectoryInfo>()
                .OrderBy(d => folders.GetValueOrDefault(d.Name, int.MaxValue)).ThenBy(d => d.Name, Names))
                Walk(child, Path.Combine(folder, child.Name));

            foreach (var file in entries.OfType<FileInfo>()
                .Where(f => Names.Equals(f.Extension, ".ini") && f != data &&
                            (folder.Length > 0 || !Names.Equals(f.Name, "Default.ini")))
                .OrderBy(f => sessions.GetValueOrDefault(Path.GetFileNameWithoutExtension(f.Name), int.MaxValue))
                .ThenBy(f => f.Name, Names))
            {
                if (Read(file) is not { } fields) continue;
                string name = Path.GetFileNameWithoutExtension(file.Name);
                try
                {
                    if (!Names.Equals(fields.GetValueOrDefault("Protocol Name"), "SSH2"))
                        throw new ArgumentException("SSH2 이외의 세션은 지원하지 않습니다.");
                    string firewall = fields.GetValueOrDefault("Firewall Name", "");
                    if (firewall.Length > 0 && !Names.Equals(firewall, "None"))
                        throw new ArgumentException("프록시가 지정된 세션은 건너뜁니다.");
                    if (!int.TryParse(fields.GetValueOrDefault("[SSH2] Port", "16"),
                        NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int port))
                        throw new ArgumentException("SSH2 포트를 읽을 수 없습니다.");
                    string key = fields.GetValueOrDefault("Identity Filename V2", "");
                    string? identity = null;
                    if (key.Length > 0 && fields.GetValueOrDefault("Use Global Public Key", "0").Trim('0') == "")
                    {
                        if (Profile.LocalKeyExists(key)) identity = key;
                        else warnings.Add($"{name} — 개인 키를 찾을 수 없습니다. 새로 추가한 세션은 연결할 때 인증 방식을 선택하세요.");
                    }
                    var profile = new Profile(name, folder, ShellKind.Ssh,
                        fields.GetValueOrDefault("Hostname", ""), port, fields.GetValueOrDefault("Username", ""), identity);
                    profile.Validate();
                    profiles.Add(profile);
                }
                catch (ArgumentException ex)
                {
                    warnings.Add($"{name} — {ex.Message}");
                }
            }
        }

        Dictionary<string, string>? Read(FileInfo file)
        {
            try
            {
                try { return ReadFields(file.FullName, new UTF8Encoding(false, true)); }
                catch (DecoderFallbackException)
                {
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    return ReadFields(file.FullName, Encoding.GetEncoding(949));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{file.Name} 파일을 읽을 수 없습니다.");
                return null;
            }
        }
    }

    private static Dictionary<string, int> Order(string? names)
    {
        var order = new Dictionary<string, int>(Names);
        foreach (string name in (names ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
            order.TryAdd(name, order.Count);
        return order;
    }

    private static Dictionary<string, string> ReadFields(string path, Encoding encoding)
    {
        // Keep only connection and display fields. Passwords and startup scripts are never imported.
        var fields = new Dictionary<string, string>(Names);
        foreach (string line in File.ReadLines(path, encoding))
        {
            if (!line.StartsWith("S:\"") && !line.StartsWith("D:\"")) continue;
            int end = line.IndexOf("\"=", 3, StringComparison.Ordinal);
            if (end < 0) continue;
            string key = line[3..end];
            if (key is "Folder List" or "Session List" or "Protocol Name" or "Hostname" or "Username"
                or "Firewall Name" or "[SSH2] Port" or "Identity Filename V2" or "Use Global Public Key")
                fields[key] = line[(end + 2)..].Trim();
        }
        return fields;
    }
}
