using System.Windows;

namespace RelayTerm;

public partial class MainWindow
{
    internal Func<string, CancellationToken, Task<ReleaseUpdate>> FetchRelease { get; set; } = ReleaseUpdate.CheckAsync;
    private Task<ReleaseUpdate>? startupCheck;
    private ReleaseUpdate? availableUpdate;
    private UpdateWorker? pendingRestart;

    internal string? UpdateWaitReason()
    {
        if (!SettingsLoaded) return "세션 설정을 정상적으로 불러온 후 다시 시도하세요.";
        if (uploads.Count > 0 || browserTransfers.Count > 0)
            return "SFTP 작업이 끝나면 계속합니다. 열려 있는 업로드 창을 닫아 주세요.";
        if (!IsEnabled || closingTabs || waitingForTransfers)
            return "열려 있는 대화창이나 작업이 끝나면 계속합니다.";
        if (UpdateWorker.OtherInstance()) return "같은 폴더에서 실행 중인 다른 RelayTerm 창을 닫으면 계속합니다.";
        return null;
    }

    internal bool RestartAfterUpdate(UpdateWorker worker)
    {
        if (UpdateWaitReason() != null) return false;
        pendingRestart = worker;
        Closed += Finish;
        Close();
        Closed -= Finish;
        bool handedOff = pendingRestart == null;
        pendingRestart = null;
        return handedOff;

        void Finish(object? sender, EventArgs args)
        {
            pendingRestart = null;
            worker.HandOff();
        }
    }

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
