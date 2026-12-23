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
        Retry.Visibility = Download.Visibility = Notes.Visibility = Details.Visibility = Visibility.Collapsed;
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
            if (release.DownloadUrl != null)
            {
                Download.Visibility = Visibility.Visible;
                Describe("기본 브라우저에서 Windows x64 포터블 ZIP을 다운로드합니다. 새 폴더에 압축을 풀어 사용하세요.");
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
