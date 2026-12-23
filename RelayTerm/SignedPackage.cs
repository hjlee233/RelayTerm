using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace RelayTerm;

// A release note carries the detached signature. The digest from GitHub alone
// does not authenticate the publisher. Manual downloads remain independent.
internal sealed record SignedPackage(string Version, long Size, string Hash, string Signature)
{
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAESZdxQgc/bXEennsoTE+9iwGUICKXrYuT+MR+VJO7eDmqiHxjlIq+nruifMiGXmuRtEp1q61X+bgUmoJ0abKNtA==";
    private const string Prefix = "<!-- RelayTerm-Signature-v1: ";
    private static readonly HttpClient Downloads = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static SignedPackage? Read(string version, long size, string? digest, string? body)
    {
        var signature = body?.Split('\n').Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith(Prefix, StringComparison.Ordinal) && line.EndsWith(" -->", StringComparison.Ordinal));
        if (signature?.Length != Prefix.Length + 88 + 4 || digest is not { Length: 71 } ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal)) return null;
        var package = new SignedPackage(version, size, digest[7..].ToUpperInvariant(), signature[Prefix.Length..^4]);
        return package.Authentic() ? package : null;
    }

    internal bool Authentic()
    {
        if (Size is <= 0 or > 256 * 1024 * 1024 || Hash is not { Length: 64 } || !Hash.All(char.IsAsciiHexDigit) ||
            Signature is not { Length: 88 } || string.IsNullOrEmpty(Version) ||
            Version.Any(c => !char.IsAsciiDigit(c) && c != '.')) return false;
        try
        {
            var data = FormattableString.Invariant($"RelayTerm-Portable-{Version}-win-x64.zip\n{Size}\n{Hash}");
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
            return key.VerifyData(Encoding.UTF8.GetBytes(data), Convert.FromBase64String(Signature), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }

    internal async Task DownloadAsync(string url, string file, IProgress<long> progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var uri = new Uri(url);
        for (int hop = 0; hop < 5; hop++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                (uri.Host != "github.com" && !uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("공식 GitHub 다운로드 주소를 확인할 수 없습니다.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("RelayTerm");
            using var response = await Downloads.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                uri = new Uri(uri, location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != Size)
                throw new InvalidDataException("다운로드 크기가 릴리스와 다릅니다.");
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
            await CopyAsync(source, output, progress, timeout.Token);
            return;
        }
        throw new InvalidDataException("GitHub 다운로드 주소가 너무 많이 변경되었습니다.");
    }

    internal async Task CopyAsync(Stream source, Stream output, IProgress<long> progress, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[131072];
        long total = 0;
        while (true)
        {
            int count = await source.ReadAsync(buffer, token);
            if (count == 0) break;
            total += count;
            if (total > Size) throw new InvalidDataException("다운로드 크기를 초과했습니다.");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            progress.Report(total);
        }
        if (total != Size || Convert.ToHexString(hash.GetHashAndReset()) != Hash)
            throw new InvalidDataException("파일이 손상되었거나 SHA-256이 일치하지 않습니다.");
    }
}
