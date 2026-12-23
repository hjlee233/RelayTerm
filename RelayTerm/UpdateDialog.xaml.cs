using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace RelayTerm;

internal partial class UpdateDialog : Window
{
    private readonly Func<string, CancellationToken, Task<ReleaseUpdate>> check;
    private readonly Action<string> openBrowser;
    private readonly CancellationTokenSource lifetime = new();
    private ReleaseUpdate? result;

    internal UpdateDialog(Window owner, Func<string, CancellationToken, Task<ReleaseUpdate>> check,
        Action<string>? openBrowser = null)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        this.check = check;
        this.openBrowser = openBrowser ?? (url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose());
    }

    private async void Check(object sender, RoutedEventArgs e)
    {
        var token = lifetime.Token;
        string current = AboutDialog.AppVersion;
        result = null;
        Status.Text = "GitHub에서 업데이트 확인 중…";
        Versions.Text = $"현재 버전  {current}";
        Retry.Visibility = Download.Visibility = Notes.Visibility = Details.Visibility = Actions.Visibility = Visibility.Collapsed;
        try
        {
            var release = await check(current, token);
            if (token.IsCancellationRequested) return;
            result = release;
            Versions.Text += $"     ·     최신 버전  {release.LatestVersion}";
            Status.Text = release.Comparison switch
            {
                > 0 => "새 버전이 있습니다.",
                < 0 => "현재 버전이 최신 정식 버전보다 높습니다.",
                _ => "최신 버전을 사용 중입니다."
            };
            if (release.DownloadUrl != null && release.Package != null && UpdateWorker.Portable && Owner is MainWindow)
            {
                Actions.Visibility = Visibility.Visible;
                Describe("기존 설정과 사용자 테마를 유지합니다. 다운로드와 검증을 마치면 이 폴더에서 앱을 재시작합니다.");
            }
            else if (release.DownloadUrl != null)
            {
                Download.Visibility = Visibility.Visible;
                Describe(UpdateWorker.Portable
                    ? "자동 업데이트 서명이나 파일 정보를 확인할 수 없습니다. 릴리스 노트를 확인한 뒤 수동으로 업데이트하세요."
                    : "자동 업데이트는 포터블판에서 지원합니다. 포터블 ZIP은 새 폴더에 압축을 풀어 사용하세요.");
            }
            else if (release.Comparison > 0)
            {
                Describe("포터블 ZIP을 찾지 못했습니다. 릴리스 노트에서 배포 파일을 확인하세요.");
                Retry.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex) when (ReleaseUpdate.IsCheckFailure(ex))
        {
            if (token.IsCancellationRequested) return;
            Status.Text = "업데이트를 확인하지 못했습니다.";
            Describe(ex switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests }
                    => "GitHub에서 요청을 제한했습니다. 잠시 후 다시 확인하세요.",
                HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "공개된 정식 릴리스를 찾지 못했습니다.",
                OperationCanceledException => "GitHub 응답 시간이 초과됐습니다. 잠시 후 다시 확인하세요.",
                InvalidDataException or JsonException => "릴리스 정보를 읽지 못했습니다. GitHub에서 릴리스 노트를 확인하세요.",
                _ => "GitHub에 연결하지 못했습니다. 네트워크 연결을 확인하고 다시 시도하세요."
            });
            Retry.Visibility = Visibility.Visible;
        }
        Notes.Visibility = Visibility.Visible;
    }

    private async void InstallClick(object sender, RoutedEventArgs e)
    {
        if (Owner is not MainWindow owner || !UpdateWorker.Portable ||
            result is not { DownloadUrl: { } url, Package: { } package } || !Install.IsEnabled) return;
        var token = lifetime.Token;
        Install.IsEnabled = false;
        Actions.Visibility = Notes.Visibility = Visibility.Collapsed;
        DismissButton.Content = "취소";
        ProgressBar.Value = 0;
        ProgressBar.Visibility = Visibility.Visible;
        Status.Text = "업데이트 준비 중…";
        Describe("저장 공간과 설치 폴더를 확인하고 있습니다.");
        UpdateWorker? worker = null;
        bool downloading = false;
        try
        {
            var update = new PortableUpdate(UpdateWorker.Root, Guid.NewGuid().ToString("N"));
            worker = new UpdateWorker(update);
            await Task.Run(() => update.Prepare(package.Size), token);
            token.ThrowIfCancellationRequested();
            Status.Text = "업데이트 다운로드 중…";
            downloading = true;
            var progress = new Progress<long>(bytes =>
            {
                if (!downloading || token.IsCancellationRequested) return;
                ProgressBar.Value = (double)bytes / package.Size;
                Describe($"{ProgressBar.Value:P0}    {bytes / 1048576d:F1} / {package.Size / 1048576d:F1} MB");
            });
            await Task.Run(() => package.DownloadAsync(url, update.Zip, progress, token), token);
            token.ThrowIfCancellationRequested();
            downloading = false;
            ProgressBar.Value = 1;
            Status.Text = "업데이트 검증 중…";
            Describe("배포자 서명, ZIP 구성과 실행 파일 버전을 확인하고 있습니다.");
            await worker.PrepareAsync(package, token);
            while (owner.UpdateWaitReason() is { } reason)
            {
                if (!worker.Running) throw new IOException("업데이트 프로세스가 종료되었습니다.");
                Status.Text = "재시작 대기 중";
                Describe(reason);
                await Task.Delay(750, token);
            }
            token.ThrowIfCancellationRequested();
            if (!worker.Running) throw new IOException("업데이트 프로세스가 종료되었습니다.");
            if (owner.RestartAfterUpdate(worker)) { worker = null; return; }
            Status.Text = "재시작을 취소했습니다.";
            Describe("기존 버전을 계속 사용합니다.");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Status.Text = "자동 업데이트를 진행하지 못했습니다.";
            Describe(ex switch
            {
                UnauthorizedAccessException => "설치 폴더에 쓰기 권한이 없습니다. ZIP을 새 폴더에 직접 풀어 주세요.",
                HttpRequestException or OperationCanceledException => "다운로드에 실패했습니다. 네트워크 연결을 확인하고 다시 시도하세요.",
                InvalidDataException or IOException => ex.Message,
                _ => "기존 버전을 유지합니다. ZIP 직접 다운로드를 이용하세요."
            });
        }
        finally
        {
            downloading = false;
            worker?.Dispose();
            if (!token.IsCancellationRequested)
            {
                Install.IsEnabled = true;
                ProgressBar.Visibility = Visibility.Collapsed;
                Actions.Visibility = Notes.Visibility = Visibility.Visible;
                DismissButton.Content = "닫기";
            }
        }
    }

    private void Describe(string text)
    {
        Details.Text = text;
        Details.Visibility = Visibility.Visible;
    }

    private void OpenNotes(object sender, RoutedEventArgs e) => Open(result?.ReleaseUrl ?? ReleaseUpdate.LatestUrl);

    private void OpenDownload(object sender, RoutedEventArgs e)
    {
        if (result?.DownloadUrl is { } url) Open(url);
    }

    private void Open(string url)
    {
        try { openBrowser(url); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            Describe("기본 브라우저를 열 수 없습니다. Windows의 기본 앱 설정을 확인하세요.");
        }
    }

    private void StopCheck(object? sender, EventArgs e)
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
