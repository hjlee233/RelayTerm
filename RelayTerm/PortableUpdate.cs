using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace RelayTerm;

// All paths used for installation and rollback are derived from this fixed list.
// In particular neither a downloaded archive nor a journal can choose a destination.
internal sealed class PortableUpdate
{
    internal const string Exe = "RelayTerm.exe";
    internal static readonly string[] Files =
    [
        "LICENSE", "README.md", "THIRD-PARTY-NOTICES.txt", "DOTNET-LICENSE.txt", "DOTNET-THIRD-PARTY-NOTICES.txt",
        "docs/Cyberpunk.png", "docs/DesignGuide.md", "docs/Jarvis-preview.png", "docs/Vanguard-preview.png", "docs/Vanguard.json",
        "OpenSSH/ssh.exe", "OpenSSH/libcrypto.dll", "OpenSSH/LICENSE.txt", "OpenSSH/NOTICE.txt",
        "Themes/Enterprise.json", "Themes/Cyberpunk.json", "Themes/Matrix.json", "Themes/Jarvis.json", "Themes/Jarvis.png",
        Exe // replace the executable last, after the recovery record is durable
    ];

    internal string Root { get; }
    internal string Id { get; }
    internal string Work { get; }
    internal string Zip => Path.Combine(Work, "package.zip");
    internal string Helper => Path.Combine(Work, Exe);
    internal string Pending => Path.Combine(Root, ".update", "pending.json");
    internal string Flag => Path.Combine(Root, "portable.flag");
    internal string Program => Path.Combine(Root, Exe);
    private string Staged(string file) => Path.Combine(Work, "new", file);
    private string Saved(string file) => Path.Combine(Work, "backup", file);
    private sealed record Change(string Name, string? Original, string Next);
    private sealed record Journal(string Id, Change[] Changes);
    private readonly Dictionary<string, string> stagedHashes = new();

    internal PortableUpdate(string root, string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("업데이트 작업 번호 오류");
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Id = id;
        Work = Path.Combine(Root, ".update", Id);
        CheckPath(Work);
    }

    internal static PortableUpdate? PendingUpdate(string root)
    {
        var file = Path.Combine(root, ".update", "pending.json");
        if (!File.Exists(file)) return null;
        return new PortableUpdate(root, ReadJournal(file).Id);
    }

    private static Journal ReadJournal(string file)
    {
        if (new FileInfo(file).Length < 65536 &&
            JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(file)) is { Id: not null, Changes: { Length: > 0 } } journal &&
            journal.Changes.All(c => c != null && Files.Contains(c.Name)) &&
            journal.Changes.Select(c => c.Name).Distinct().Count() == journal.Changes.Length)
            return journal;
        throw new InvalidDataException("복구 기록을 읽지 못했습니다.");
    }

    private void CheckPath(string path)
    {
        if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("잘못된 업데이트 경로입니다.");
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("링크가 있는 폴더에서는 자동 업데이트를 사용할 수 없습니다.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (p == Root) break;
        }
    }

    internal void Prepare(long size)
    {
        CheckPath(Flag);
        CheckPath(Program);
        if (!File.Exists(Flag) || !File.Exists(Program) || File.Exists(Pending) || Directory.Exists(Work))
            throw new InvalidDataException("포터블 폴더 상태를 확인하세요.");
        var drive = new DriveInfo(Path.GetPathRoot(Root)!);
        long required = size + 512L * 1024 * 1024 + new FileInfo(Program).Length;
        foreach (string name in Files)
        {
            string path = Path.Combine(Root, name);
            CheckPath(path);
            if (File.Exists(path)) required += new FileInfo(path).Length;
        }
        if (drive.AvailableFreeSpace < required)
            throw new IOException($"업데이트 공간이 부족합니다. 약 {required / 1048576 + 1} MB가 필요합니다.");
        Directory.CreateDirectory(Work);
        File.Copy(Program, Helper);
    }

    internal static string Digest(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    internal void VerifyAndExtract(SignedPackage package, string current)
    {
        if (!package.Authentic() || ReleaseUpdate.NumericVersion(package.Version) <= ReleaseUpdate.NumericVersion(current))
            throw new InvalidDataException("배포자 서명 또는 버전 오류");
        CheckPath(Zip);
        using var stream = File.OpenRead(Zip);
        if (stream.Length != package.Size || Convert.ToHexString(SHA256.HashData(stream)) != package.Hash)
            throw new InvalidDataException("다운로드한 ZIP의 SHA-256이 일치하지 않습니다.");
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Extract(zip, package.Version);
        var version = FileVersionInfo.GetVersionInfo(Staged(Exe)).FileVersion;
        if (version == null || ReleaseUpdate.NumericVersion(version) != ReleaseUpdate.NumericVersion(package.Version))
            throw new InvalidDataException("실행 파일의 버전이 다릅니다.");
    }

    internal void Extract(ZipArchive zip, string version)
    {
        const long limit = 512L * 1024 * 1024;
        string prefix = $"RelayTerm-Portable-{version}/";
        var expected = new HashSet<string>(Files, StringComparer.Ordinal) { "Config/", "Keys/", "portable.flag" };
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) ||
                !expected.Remove(entry.FullName[prefix.Length..]) || entry.Length > limit - total ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                (entry.Name.Length == 0) != (entry.Length == 0))
                throw new InvalidDataException("포터블 ZIP에 허용되지 않은 파일이 있습니다.");
            total += entry.Length;
        }
        if (expected.Count != 0) throw new InvalidDataException("포터블 ZIP에 필수 파일이 빠져 있습니다.");
        foreach (string file in Files)
        {
            string path = Staged(file);
            CheckPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var entry = zip.GetEntry(prefix + file)!;
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072];
            int read;
            while ((read = input.Read(buffer)) != 0)
            {
                if (output.Position + read > entry.Length) throw new InvalidDataException("압축 크기 오류");
                output.Write(buffer, 0, read);
                hash.AppendData(buffer, 0, read);
            }
            if (output.Position != entry.Length) throw new InvalidDataException("파일 크기 오류");
            output.Flush(true);
            stagedHashes.Add(file, Convert.ToHexString(hash.GetHashAndReset()));
        }
    }

    private static bool CustomizedTheme(string name, string? hash)
    {
        if (hash == null || !name.StartsWith("Themes/", StringComparison.Ordinal)) return false;
        using var original = typeof(PortableUpdate).Assembly.GetManifestResourceStream("RelayTerm." + name.Replace('/', '.'));
        return original == null || Convert.ToHexString(SHA256.HashData(original)) != hash;
    }

    private static void DurableCopy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        using var source = File.OpenRead(from);
        using var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
        source.CopyTo(target);
        target.Flush(true);
    }

    internal void Install()
    {
        var changes = new List<Change>();
        foreach (string name in Files)
        {
            string path = Path.Combine(Root, name);
            CheckPath(path);
            CheckPath(Saved(name));
            CheckPath(Staged(name));
            string? old = File.Exists(path) ? Digest(path) : null;
            string next = stagedHashes[name];
            if (old == next || CustomizedTheme(name, old)) continue;
            if (old != null)
            {
                DurableCopy(path, Saved(name));
                if (Digest(Saved(name)) != old) throw new IOException("기존 파일이 변경되었습니다.");
            }
            changes.Add(new(name, old, next));
        }
        if (!changes.Any(c => c.Name == Exe && c.Original != null)) throw new InvalidDataException("실행 파일 교체 불가");
        string record = Path.Combine(Work, "journal.tmp");
        using (var fs = new FileStream(record, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(fs, new Journal(Id, changes.ToArray()));
            fs.Flush(true);
        }
        File.Move(record, Pending);
        foreach (var c in changes)
        {
            string path = Path.Combine(Root, c.Name);
            CheckPath(path);
            CheckPath(Staged(c.Name));
            if ((File.Exists(path) ? Digest(path) : null) != c.Original || Digest(Staged(c.Name)) != c.Next)
                throw new IOException("설치 중 파일이 변경되었습니다.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(Staged(c.Name), path, c.Original != null);
        }
    }

    // Keep the journal and the original backups until the whole restore succeeds.
    // Repeating a restore after another interruption is safe.
    internal void Restore()
    {
        CheckPath(Pending);
        var journal = ReadJournal(Pending);
        if (journal.Id != Id) throw new InvalidDataException("복구 작업 번호 오류");
        foreach (var c in journal.Changes.Reverse())
        {
            string path = Path.Combine(Root, c.Name);
            CheckPath(path);
            string? present = File.Exists(path) ? Digest(path) : null;
            if (present == c.Original) continue;
            if (present != null && present != c.Next) throw new IOException("복구 대상이 변경되었습니다. 백업을 보존합니다.");
            if (c.Original == null) File.Delete(path);
            else
            {
                string backup = Saved(c.Name);
                CheckPath(backup);
                if (Digest(backup) != c.Original) throw new IOException("복구 파일이 손상되었습니다.");
                string temp = Staged(c.Name);
                CheckPath(temp);
                File.Delete(temp);
                DurableCopy(backup, temp);
                File.Move(temp, path, true);
            }
        }
        Commit();
    }

    internal void Commit()
    {
        if (ReadJournal(Pending).Id != Id) throw new InvalidDataException("업데이트 작업 번호 오류");
        File.Move(Pending, Path.Combine(Work, "complete.json"));
    }

    // Never recursively delete a directory supplied by the user.
    internal void Clean()
    {
        try
        {
            if (File.Exists(Pending) || !Directory.Exists(Work)) return;
            foreach (string sub in new[] { "new", "backup" })
            {
                foreach (string name in Files)
                {
                    string path = Path.Combine(Work, sub, name);
                    CheckPath(path);
                    if (File.Exists(path)) File.Delete(path);
                }
                foreach (string folder in new[] { "Themes", "docs", "OpenSSH", "" })
                {
                    string path = Path.Combine(Work, sub, folder);
                    if (Directory.Exists(path)) Directory.Delete(path);
                }
            }
            foreach (string name in new[] { "package.zip", "journal.tmp", "complete.json", Exe })
            {
                string path = Path.Combine(Work, name);
                CheckPath(path);
                if (File.Exists(path)) File.Delete(path);
            }
            Directory.Delete(Work);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }
}
