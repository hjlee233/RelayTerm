using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelayTerm;

internal sealed record ReleaseUpdate(string LatestVersion, int Comparison, string ReleaseUrl, string? DownloadUrl)
{
    private const string Repository = "hjlee233/RelayTerm";
    private const string Releases = $"https://github.com/{Repository}/releases";
    internal const string LatestUrl = Releases + "/latest";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 1024 * 1024
    };

    internal SignedPackage? Package { get; init; }

    private sealed record Release(
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("draft")] bool? Draft,
        [property: JsonPropertyName("prerelease")] bool? Prerelease,
        [property: JsonPropertyName("assets")] Asset?[]? Assets);

    private sealed record Asset(
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("digest")] string? Digest,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("state")] string? State,
        [property: JsonPropertyName("browser_download_url")] string? Url);

    internal static bool IsCheckFailure(Exception error) =>
        error is HttpRequestException or OperationCanceledException or IOException or JsonException
            or InvalidDataException or InvalidOperationException;

    internal static async Task<ReleaseUpdate> CheckAsync(string current, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("RelayTerm");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        return Parse(current, json);
    }

    internal static ReleaseUpdate Parse(string current, string json)
    {
        var release = JsonSerializer.Deserialize<Release>(json);
        if (release is not { Draft: false, Prerelease: false, Tag: { Length: > 0 } tag })
            throw new InvalidDataException("정식 릴리스 정보를 확인할 수 없습니다.");

        var latest = NumericVersion(tag);
        int comparison = latest.CompareTo(NumericVersion(current));
        // Only open the exact portable ZIP in this repository, never an arbitrary API-provided URL.
        string number = tag.TrimStart('v', 'V');
        string file = $"RelayTerm-Portable-{number}-win-x64.zip";
        string url = $"{Releases}/download/{tag}/{file}";
        var asset = comparison > 0 ? release.Assets?.FirstOrDefault(a =>
            a is { State: "uploaded" } && a.Name == file && a.Url == url) : null;
        return new ReleaseUpdate(number, comparison, $"{Releases}/tag/{tag}", asset != null ? url : null)
        {
            Package = asset == null ? null : SignedPackage.Read(number, asset.Size, asset.Digest, release.Body)
        };
    }

    internal static Version NumericVersion(string value)
    {
        // ReleaseLayout.ps1 shortens 1.0.0 to 1 and 0.7.0 to 0.7.
        if (value.StartsWith('v') || value.StartsWith('V')) value = value[1..];
        var parts = value.Split('.');
        if (parts.Length > 4 || parts.Any(p => p.Length is 0 or > 10 || !p.All(char.IsAsciiDigit)) ||
            !Version.TryParse(value + string.Concat(Enumerable.Repeat(".0", 4 - parts.Length)), out var version))
            throw new InvalidDataException("버전 형식을 확인할 수 없습니다.");
        return version;
    }
}
