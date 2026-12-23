using System.Windows;

namespace RelayTerm;

public partial class MainWindow
{
    internal Func<string, CancellationToken, Task<ReleaseUpdate>> FetchRelease { get; set; } = ReleaseUpdate.CheckAsync;
    private Task<ReleaseUpdate>? startupCheck;
    private ReleaseUpdate? availableUpdate;

    private async void CheckAtStartup(object? sender, EventArgs e)
    {
        ContentRendered -= CheckAtStartup;
        if (Application.Current.MainWindow == this) await RunStartupCheckAsync();
    }

    private async Task RunStartupCheckAsync()
    {
        using var lifetime = new CancellationTokenSource();
        void Cancel(object? sender, EventArgs e) => lifetime.Cancel();
        Closed += Cancel;
        try
        {
            var fetch = FetchRelease;
            var version = AboutDialog.AppVersion;
            startupCheck = Task.Run(() => fetch(version, lifetime.Token), lifetime.Token);
            var release = await startupCheck;
            if (!lifetime.IsCancellationRequested) ShowUpdateBadge(release);
        }
        catch (Exception ex) when (ReleaseUpdate.IsCheckFailure(ex))
        {
            // Startup is silent. Help offers a fresh check with error details and retry.
        }
        finally
        {
            Closed -= Cancel;
            startupCheck = null;
        }
    }

    private void ShowUpdateBadge(ReleaseUpdate release)
    {
        availableUpdate = release is { Comparison: > 0, DownloadUrl: not null } ? release : null;
        UpdateBadge.ToolTip = availableUpdate == null ? null : $"RelayTerm {release.LatestVersion} · 다운로드 및 릴리스 노트";
        UpdateBadge.Visibility = Shown(availableUpdate != null);
    }

    private async Task<ReleaseUpdate> CheckManually(string version, CancellationToken token)
    {
        // Closing Help must not cancel the main window's in-flight startup check.
        if (startupCheck != null) return await startupCheck.WaitAsync(token);
        var release = await FetchRelease(version, token);
        if (!token.IsCancellationRequested) ShowUpdateBadge(release);
        return release;
    }

    private void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (OwnedWindows.OfType<UpdateDialog>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }
        if (sender == UpdateBadge && availableUpdate is { } cached)
            new UpdateDialog(this, (_, _) => Task.FromResult(cached)).Show();
        else
            new UpdateDialog(this, CheckManually).Show();
    }
}
