namespace RelayTerm;

internal enum PathSource { Default, Shell, Linux, Unconfirmed }

internal readonly record struct UploadLocation(string Path, PathSource Source)
{
    internal bool Confirm => Source == PathSource.Unconfirmed;
    internal string Label => Source switch
    {
        PathSource.Shell => "셸이 알린 경로",
        PathSource.Linux => "이 탭의 Linux 작업 폴더",
        PathSource.Unconfirmed => "현재 경로 미확인 · 기본 폴더",
        _ => Path == "~" ? "SFTP 홈" : "SFTP 기본 폴더"
    };
}

// One lookup per drag, owned by exactly one tab. Never cache a probe result
// on the profile: two tabs on the same endpoint may be in different folders.
internal sealed class UploadLookup : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    internal Profile Profile { get; }
    internal Task<UploadLocation> Result { get; }

    internal UploadLookup(Profile profile, string? reported, Func<CancellationToken, Task<string?>>? probe,
        TimeSpan? timeout = null)
    {
        Profile = profile;
        Result = ResolveAsync(reported, probe, timeout ?? TimeSpan.FromSeconds(3));
    }

    private async Task<UploadLocation> ResolveAsync(string? reported,
        Func<CancellationToken, Task<string?>>? probe, TimeSpan timeout)
    {
        var settings = Profile.Sftp;
        string fallback = RemoteDirectory.Resolve(settings, null);
        if (!settings.PreferCurrent) return new(fallback, PathSource.Default);
        if (reported != null && RemoteDirectory.SafePath(reported)) return new(reported, PathSource.Shell);
        if (probe != null)
        {
            var token = stop.Token;
            stop.CancelAfter(timeout);
            try
            {
                string? path = await probe(token).WaitAsync(token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && path != null && RemoteDirectory.SafePath(path))
                    return new(path, PathSource.Linux);
            }
            catch (Exception)
            {
                // An unsupported or unavailable exec channel must not interrupt
                // the terminal, or authorize a silent upload to the fallback.
            }
        }
        return new(fallback, PathSource.Unconfirmed);
    }

    internal static async Task<bool> VerifyAsync(Profile profile, UploadLocation expected, string? reported,
        Func<CancellationToken, Task<string?>>? probe, CancellationToken token)
    {
        if (expected.Confirm || reported != null && reported != expected.Path) return false;
        if (probe == null) return reported == expected.Path;
        // Compare an OSC report or a delayed preview against a fresh, per-tab
        // Linux result before a transfer that the user will not get to review.
        using var fresh = new UploadLookup(profile, null, probe);
        var actual = await fresh.Result.WaitAsync(token);
        return actual.Source == PathSource.Linux && actual.Path == expected.Path;
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
