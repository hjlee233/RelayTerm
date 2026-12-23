using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RelayTerm;

internal sealed record ArchiveSession(string Name, string Folder, string Host, int Port, string User,
    AuthMode Auth, byte[]? Password, int? KeyIndex, SftpSettings? Sftp = null);

internal sealed record SessionArchive(string[] Folders, ArchiveSession[] Sessions, byte[][] Keys) : IDisposable
{
    // All versions: magic, mode, payload length (little endian), then either
    // SHA-256 checksum + public payload, or salt + nonce + GCM tag + ciphertext.
    // v2 adds non-secret SFTP settings before each session's password blob.
    // Keep writing v2 for sessions without navigation preferences.
    private static ReadOnlySpan<byte> NavigationMagic => "RLYTERM3"u8;
    private static ReadOnlySpan<byte> Magic => "RLYTERM2"u8;
    private static ReadOnlySpan<byte> LegacyMagic => "RLYTERM1"u8;
    private const int Header = 13, Salt = 16, Nonce = 12, Tag = 16, Checksum = 32;
    private const int Rounds = 600_000;
    private const int MaxFile = 64 * 1024 * 1024;
    private const int MaxItems = 10_000, MaxKeys = 1024;
    private const int MaxText = 64 * 1024, MaxPassword = 64 * 1024, MaxKey = 4 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
    private bool disposed;
    internal bool HasNavigationFields { get; private init; } = true;

    private static int Prefix(bool encrypted) => Header + (encrypted ? Salt + Nonce + Tag : Checksum);

    public void Save(string path, byte[]? passphrase)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string target = Path.GetFullPath(path);
        if (!Path.GetExtension(target).Equals(".relayterm", StringComparison.OrdinalIgnoreCase)
            || target.AsSpan(Path.GetPathRoot(target)!.Length).Contains(':'))
            throw new ArgumentException("파일 확장자는 .relayterm이어야 합니다.", nameof(path));
        bool encrypted = passphrase != null;
        if (passphrase is { Length: 0 } || (!encrypted && (Keys.Length != 0 || Sessions.Any(s => s.Password != null))))
            throw new CryptographicException("비밀번호나 개인 키를 저장하려면 내보내기 암호를 입력하세요.");

        bool navigation = Sessions.Any(s => s.Sftp?.HasNavigation == true);
        int length = Measure(navigation);
        int prefix = Prefix(encrypted);
        if (length > MaxFile - prefix) throw new InvalidDataException("내보내기 파일은 64 MiB를 초과할 수 없습니다.");
        var file = new byte[prefix + length];
        byte[] payload = encrypted ? new byte[length] : file;
        try
        {
            (navigation ? NavigationMagic : Magic).CopyTo(file);
            file[8] = encrypted ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(9), length);
            WritePayload(payload, encrypted ? 0 : prefix, encrypted, navigation);
            if (encrypted)
            {
                RandomNumberGenerator.Fill(file.AsSpan(Header, Salt + Nonce));
                Crypt(file, payload, passphrase!, encrypt: true);
            }
            else
            {
                // Detect accidental corruption of an unencrypted export.
                SHA256.HashData(file.AsSpan(prefix), file.AsSpan(Header, Checksum));
            }
            WriteAtomically(target, file);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
            if (encrypted) CryptographicOperations.ZeroMemory(file);
        }
    }

    public static bool IsEncrypted(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        Span<byte> header = stackalloc byte[Header];
        return ReadHeader(input, header);
    }

    public static SessionArchive Load(string path, byte[]? passphrase)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        Span<byte> header = stackalloc byte[Header];
        bool encrypted = ReadHeader(input, header);
        if (encrypted && passphrase is not { Length: > 0 })
            throw new CryptographicException("암호화된 파일입니다. 내보내기 암호를 입력하세요.");
        if (!encrypted && passphrase != null)
            throw new InvalidDataException("선택한 파일은 암호화된 파일이 아닙니다.");

        int prefix = Prefix(encrypted);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header[9..]);
        var file = new byte[prefix + length];
        byte[] payload = encrypted ? new byte[length] : file;
        try
        {
            header.CopyTo(file);
            input.ReadExactly(file.AsSpan(Header));
            if (encrypted) Crypt(file, payload, passphrase!, encrypt: false);
            else if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file.AsSpan(prefix)),
                         file.AsSpan(Header, Checksum)))
                throw new InvalidDataException("세션 파일이 손상되었습니다.");
            return ReadPayload(payload, encrypted ? 0 : prefix, encrypted, header[7] - '0');
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
            if (encrypted) CryptographicOperations.ZeroMemory(file);
        }
    }

    private static bool ReadHeader(FileStream input, Span<byte> header)
    {
        long size = input.Length;
        if (size is < Header or > MaxFile)
            throw new InvalidDataException("세션 파일의 크기가 잘못되었습니다. 최대 64 MiB까지 지원합니다.");
        input.ReadExactly(header);
        if ((!header[..8].SequenceEqual(Magic) && !header[..8].SequenceEqual(LegacyMagic) &&
            !header[..8].SequenceEqual(NavigationMagic)) || header[8] > 1)
            throw new InvalidDataException("지원하지 않는 RelayTerm 세션 파일입니다.");
        bool encrypted = header[8] == 1;
        int length = BinaryPrimitives.ReadInt32LittleEndian(header[9..]);
        if (length < 12 || length != size - Prefix(encrypted))
            throw new InvalidDataException("세션 파일의 길이가 잘못되었습니다.");
        return encrypted;
    }

    private static void Crypt(byte[] file, byte[] payload, byte[] password, bool encrypt)
    {
        Span<byte> key = stackalloc byte[32];
        try
        {
            var salt = file.AsSpan(Header, Salt);
            var nonce = file.AsSpan(Header + Salt, Nonce);
            var aad = file.AsSpan(0, Header + Salt + Nonce);
            var tag = file.AsSpan(aad.Length, Tag);
            var cipher = file.AsSpan(aad.Length + Tag);
            Rfc2898DeriveBytes.Pbkdf2(password, salt, key, Rounds, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, Tag);
            if (encrypt) aes.Encrypt(nonce, payload, cipher, tag, aad);
            else aes.Decrypt(nonce, cipher, tag, payload, aad);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new CryptographicException("암호가 일치하지 않거나 파일이 손상되었습니다.");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void WriteAtomically(string target, byte[] file)
    {
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".relayterm-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                created = true;
                output.Write(file);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite: true);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }

    private static int Bound(int value, int maximum, int minimum = 0)
    {
        if (value < minimum || value > maximum)
            throw new InvalidDataException("세션 파일의 항목 개수, 크기 또는 참조가 허용 범위를 벗어났습니다.");
        return value;
    }

    private static void CheckPath(string path, bool singleName)
    {
        if (path.Length == 0 || (singleName && path.Contains('\\')))
            throw new InvalidDataException("세션 또는 폴더 이름이 올바르지 않습니다.");
        foreach (string part in path.Split('\\'))
            if (string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(InvalidNameChars) >= 0)
                throw new InvalidDataException("세션 파일에 잘못된 경로가 있습니다.");
    }

    private static void CheckSession(string name, string folder, int port, AuthMode auth, int index, int keys)
    {
        CheckPath(name, singleName: true);
        if (folder.Length != 0) CheckPath(folder, singleName: false);
        Bound(port, 65535, 1);
        if (!Enum.IsDefined(auth)) throw new InvalidDataException("지원하지 않는 인증 방식입니다.");
        Bound(index, keys - 1, -1);
    }

    // Measure before allocating. Fixed-size buffers avoid untracked plaintext copies on growth.
    private int Measure(bool navigation)
    {
        Bound(Folders.Length, MaxItems);
        Bound(Sessions.Length, MaxItems);
        Bound(Keys.Length, MaxKeys);
        long bytes = 12;
        static int TextSize(string value) => 4 + Bound(Utf8.GetByteCount(value), MaxText);
        foreach (string folder in Folders)
        {
            bytes += TextSize(folder);
            CheckPath(folder, singleName: false);
        }
        foreach (var s in Sessions)
        {
            bytes += TextSize(s.Name) + TextSize(s.Folder) + TextSize(s.Host) + TextSize(s.User) + 16;
            var settings = s.Sftp ?? new SftpSettings();
            settings.Validate();
            bytes += TextSize(settings.Folder) + TextSize(settings.User) + 8;
            if (navigation)
            {
                bytes += 8;
                foreach (var mark in settings.Bookmarks) bytes += TextSize(mark.Name) + TextSize(mark.Path);
            }
            CheckSession(s.Name, s.Folder, s.Port, s.Auth, s.KeyIndex ?? -1, Keys.Length);
            if (s.KeyIndex < 0) throw new InvalidDataException("잘못된 개인 키 참조입니다.");
            if (s.Password != null) bytes += Bound(s.Password.Length, MaxPassword, 1);
        }
        foreach (var key in Keys) bytes += 4 + Bound(key.Length, MaxKey, 1);
        return (int)Math.Min(bytes, MaxFile);
    }

    private void WritePayload(byte[] data, int pos, bool encrypted, bool navigation)
    {
        void Number(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(pos), value);
            pos += 4;
        }
        void Text(string text)
        {
            Number(Utf8.GetByteCount(text));
            pos += Utf8.GetBytes(text, data.AsSpan(pos));
        }
        void Blob(byte[]? bytes)
        {
            if (bytes != null && !encrypted)
                throw new CryptographicException("비밀 정보는 암호화된 파일에만 저장할 수 있습니다.");
            Number(bytes?.Length ?? -1);
            if (bytes == null) return;
            bytes.CopyTo(data, pos);
            pos += bytes.Length;
        }
        Number(Folders.Length);
        Number(Sessions.Length);
        Number(Keys.Length);
        foreach (string folder in Folders) Text(folder);
        foreach (var s in Sessions)
        {
            Text(s.Name); Text(s.Folder); Text(s.Host); Text(s.User);
            Number(s.Port); Number((int)s.Auth); Number(s.KeyIndex ?? -1);
            var settings = s.Sftp ?? new SftpSettings();
            Text(settings.Folder);
            Text(settings.User);
            Number((int)settings.Conflict);
            Number((settings.PreferCurrent ? 1 : 0) | (settings.HideDialog ? 2 : 0) |
                (settings.KeepAlive ? 4 : 0) | (settings.UseSshAuth ? 8 : 0));
            if (navigation)
            {
                Number((int)settings.PathSync);
                Number(settings.Bookmarks.Length);
                foreach (var mark in settings.Bookmarks) { Text(mark.Name); Text(mark.Path); }
            }
            Blob(s.Password);
        }
        foreach (var key in Keys) Blob(key);
        if (pos != data.Length) throw new InvalidDataException("내보내기 도중 데이터가 변경되었습니다.");
    }

    private static SessionArchive ReadPayload(byte[] data, int pos, bool encrypted, int version)
    {
        ReadOnlySpan<byte> Take(int count)
        {
            Bound(count, data.Length - pos);
            int start = pos;
            pos += count;
            return data.AsSpan(start, count);
        }
        int Number() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        string Text() => Utf8.GetString(Take(Bound(Number(), MaxText)));
        SftpSettings ReadSettings()
        {
            string folder = Text(), user = Text();
            var conflict = (SftpConflict)Number();
            int flags = Bound(Number(), 15);
            var settings = new SftpSettings(folder, (flags & 1) != 0, (flags & 2) != 0,
                (flags & 4) != 0, (flags & 8) != 0, conflict, user);
            if (version >= 3)
            {
                var mode = (PathSyncMode)Number();
                var marks = new SftpBookmark[Bound(Number(), SftpBookmark.Limit)];
                for (int i = 0; i < marks.Length; i++) marks[i] = new(Text(), Text());
                settings = settings with { PathSync = mode, Bookmarks = marks };
            }
            try { settings.Validate(); }
            catch (ArgumentException ex) { throw new InvalidDataException("잘못된 SFTP 설정입니다.", ex); }
            return settings;
        }
        int folders = Bound(Number(), MaxItems);
        int sessions = Bound(Number(), MaxItems);
        int keys = Bound(Number(), encrypted ? MaxKeys : 0);
        var archive = new SessionArchive(new string[folders], new ArchiveSession[sessions], new byte[keys][])
            { HasNavigationFields = version >= 3 };
        try
        {
            for (int i = 0; i < folders; ++i)
            {
                archive.Folders[i] = Text();
                CheckPath(archive.Folders[i], singleName: false);
            }
            for (int i = 0; i < sessions; ++i)
            {
                string name = Text(), folder = Text(), host = Text(), user = Text();
                int port = Number();
                var auth = (AuthMode)Number();
                int index = Number();
                CheckSession(name, folder, port, auth, index, keys);
                var settings = version >= 2 ? ReadSettings() : null;
                int length = Number();
                byte[]? password = length == -1 ? null : Take(Bound(length, encrypted ? MaxPassword : 0, 1)).ToArray();
                archive.Sessions[i] = new ArchiveSession(name, folder, host, port, user, auth, password,
                    index < 0 ? null : index, settings);
            }
            for (int i = 0; i < keys; ++i)
                archive.Keys[i] = Take(Bound(Number(), MaxKey, 1)).ToArray();
            if (pos != data.Length) throw new InvalidDataException("세션 파일에 불필요한 데이터가 있습니다.");
            return archive;
        }
        catch (DecoderFallbackException)
        {
            archive.Dispose();
            throw new InvalidDataException("세션 파일에 잘못된 UTF-8 문자열이 있습니다.");
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var session in Sessions)
            if (session?.Password is { } password) CryptographicOperations.ZeroMemory(password);
        foreach (var key in Keys)
            if (key != null) CryptographicOperations.ZeroMemory(key);
    }
}
