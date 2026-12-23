using System.Text.Json;
using RelayTerm;

internal static partial class Program
{
    private static string ReleaseJson(string tag, string? file = null, string? url = null,
        string state = "uploaded", bool draft = false, bool prerelease = false) =>
        JsonSerializer.Serialize(new
        {
            tag_name = tag, draft, prerelease,
            assets = new[] { new { name = file, state, browser_download_url = url } }
        });

    private static void ReleaseVersions()
    {
        foreach (var (current, tag, sign) in new[]
        {
            ("0.7.3", "0.7.10", 1), ("0.10.0", "0.9.9", -1), ("0.7.3", "v0.7.3", 0),
            ("0.7.0", "0.7", 0), ("1.0.0", "1", 0), ("1.0.0", "1.0.0.1", 1)
        })
        {
            var release = ReleaseUpdate.Parse(current, ReleaseJson(tag));
            Check(Math.Sign(release.Comparison) == sign, $"compare {tag} with {current}");
        }

        foreach (var json in new[] { "{}", "null", ReleaseJson("0.9", draft: true), ReleaseJson("0.9", prerelease: true),
                     ReleaseJson("0.9-beta"), ReleaseJson("../2.0"), ReleaseJson("1..0"), ReleaseJson("1.2.3.4.5") })
        {
            try { ReleaseUpdate.Parse("0.7.3", json); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("Unexpected release accepted");
        }
    }

    private static void ReleaseAssets()
    {
        const string file = "RelayTerm-Portable-0.7.10-win-x64.zip";
        const string url = "https://github.com/hjlee233/RelayTerm/releases/download/0.7.10/" + file;
        string valid = ReleaseJson("0.7.10", file, url);
        Check(ReleaseUpdate.Parse("0.7.9", valid).DownloadUrl == url, "official Windows portable update");
        Check(ReleaseUpdate.Parse("0.7.10", valid).DownloadUrl == null, "no same-version download");
        Check(ReleaseUpdate.Parse("0.8.0", valid).DownloadUrl == null, "no downgrade");
        foreach (string json in new[]
        {
            ReleaseJson("0.7.10", file, url, state: "starter"),
            ReleaseJson("0.7.10", file, url.Replace("github.com", "example.invalid")),
            ReleaseJson("0.7.10", file, url.Replace("https:", "http:")),
            ReleaseJson("0.7.10", file, url.Replace("download/0.7.10", "download/0.7.9")),
            ReleaseJson("0.7.10", "RelayTerm-0.7.10-win-x64.zip", url),
            ReleaseJson("0.7.10")
        })
        {
            var update = ReleaseUpdate.Parse("0.7.9", json);
            Check(update.Comparison > 0 && update.DownloadUrl == null &&
                update.ReleaseUrl == "https://github.com/hjlee233/RelayTerm/releases/tag/0.7.10",
                "missing or mismatched ZIP allows release notes only");
        }
    }
}
