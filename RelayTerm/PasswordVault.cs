using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RelayTerm;

internal static class PasswordVault
{
    private const int MaxFileSize = 1024 * 1024;

    // A display name or folder change keeps the link. A change of destination never does.
    private static string? Locate(Profile profile, string? root, out byte[] entropy)
    {
        entropy = [];
        if (profile.Kind != ShellKind.Ssh || profile.IsQuick ||
            profile.CredentialId is not Guid id || id == Guid.Empty) return null;

        if (root == null)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
                throw new InvalidOperationException("Windows 로컬 앱 데이터 폴더를 찾을 수 없습니다.");
            root = Path.Combine(local, "RelayTerm", "Credentials");
        }
        profile.Validate();
        // The validated host and username cannot contain a NUL separator.
        entropy = Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"RelayTerm/v1\0{id:N}\0{profile.Host.ToLowerInvariant()}\0{profile.User}\0{profile.Port}"));
        return Path.Combine(root, Convert.ToHexString(SHA256.HashData(entropy)) + ".dpapi");
    }

    public static bool Exists(Profile profile, string? root = null)
    {
        var path = Locate(profile, root, out var entropy);
        CryptographicOperations.ZeroMemory(entropy);
        return File.Exists(path);
    }

    // The caller clears the returned plaintext after use.
    public static byte[]? Read(Profile profile, string? root = null)
    {
        var path = Locate(profile, root, out var entropy);
        if (path == null) return null;
        byte[] encrypted = [];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > MaxFileSize)
                throw new InvalidOperationException("저장된 비밀번호 파일이 손상되었습니다. 비밀번호를 다시 저장하세요.");
            encrypted = new byte[stream.Length];
            stream.ReadExactly(encrypted);
            return ProtectedData.Unprotect(encrypted, entropy, DataProtectionScope.CurrentUser);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new InvalidOperationException("저장된 비밀번호를 읽을 수 없습니다. 현재 Windows 계정에서 비밀번호를 다시 저장하세요.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
            CryptographicOperations.ZeroMemory(entropy);
        }
    }

    // The caller retains ownership of the password buffer and must clear it.
    public static void Store(Profile profile, byte[] password, string? root = null)
    {
        if (password.Length == 0) throw new ArgumentException("저장할 비밀번호를 입력하세요.");
        var path = Locate(profile, root, out var entropy)
            ?? throw new ArgumentException("비밀번호 식별자가 있는 저장된 SSH 세션만 지원합니다.");
        byte[] encrypted = [];
        string? temporary = null;
        try
        {
            encrypted = ProtectedData.Protect(password, entropy, DataProtectionScope.CurrentUser);
            if (encrypted.Length > MaxFileSize)
                throw new ArgumentException("저장할 비밀번호가 너무 깁니다.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var candidate = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = candidate;
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            temporary = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new InvalidOperationException("비밀번호를 저장할 수 없습니다. Windows 계정과 저장 폴더 권한을 확인하세요.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
            CryptographicOperations.ZeroMemory(entropy);
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static void Delete(Profile profile, string? root = null)
    {
        var path = Locate(profile, root, out var entropy);
        CryptographicOperations.ZeroMemory(entropy);
        if (path == null) return;
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("저장된 비밀번호를 삭제할 수 없습니다. 저장 폴더 권한을 확인하세요.", ex);
        }
    }
}
