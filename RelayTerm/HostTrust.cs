using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RelayTerm;

// Direct password and SFTP connections keep their own host keys, separate from OpenSSH.
internal static class HostTrust
{
    public static bool Verify(Profile p, string algorithm, string fingerprint, Func<string,bool> confirm, string? root = null)
    {
        root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RelayTerm", "HostKeys");
        string address = $"{p.Host.ToLowerInvariant()}:{p.Port}";
        string path = Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address))) + ".txt");
        if (string.IsNullOrWhiteSpace(fingerprint) || !fingerprint.StartsWith("SHA256:") || fingerprint.Length < 40)
            return false;
        Directory.CreateDirectory(root);
        if (!File.Exists(path))
        {
            if (!confirm($"처음 연결하는 SSH 서버입니다.\n\n{address}\n{algorithm}\n{fingerprint}\n\n서버 관리자가 제공한 지문과 일치하는지 확인하세요. 이 호스트 키를 저장하고 연결할까요?")) return false;
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(Encoding.UTF8.GetBytes(fingerprint));
            return true;
        }
        if (File.ReadAllText(path) != fingerprint)
            throw new InvalidOperationException($"서버 호스트 키가 변경되어 인증을 중단했습니다.\n\n{address}\n{fingerprint}\n\n서버 관리자를 통해 변경을 확인하세요.\n저장된 지문 파일\n{path}");
        return true;
    }
}
