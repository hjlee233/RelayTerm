using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RelayTerm;

internal partial class UploadDialog : Window
{
    private readonly Profile target;
    private readonly Func<string, string, bool> verify;
    private readonly Action<string> remember;
    private readonly Stopwatch timer = new();
    private CancellationTokenSource? pending;
    private UploadPlan? plan;
    private SftpClient? connection;
    private bool closing, completed;
    public bool Busy => pending != null;

    public UploadDialog(Profile profile, string[] files, string? reported, string? previous,
        Func<string, string, bool> verify, Action<string> remember)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height * 0.93;
        target = profile;
        this.verify = verify;
        this.remember = remember;
        Heading.Text = profile.Name;
        string host = profile.Host.Contains(':') ? $"[{profile.Host}]" : profile.Host;
        Address.Text = $"SFTP   {host}:{profile.Port}";
        User.Text = profile.User.Length > 0 ? profile.User : Environment.UserName;
        User.IsReadOnly = profile.User.Length > 0;
        bool saved = profile.Auth == AuthMode.Password && PasswordVault.Exists(profile);
        Stored.Visibility = ShowIf(saved);
        KeyPath.Text = profile.Identity ?? "사용할 개인 키를 선택하세요.";
        Method.SelectionChanged += (_, _) =>
        {
            Secret.Clear();
            bool key = Method.SelectedItem == KeyFile;
            KeyRow.Visibility = ShowIf(key);
            SecretRow.Visibility = ShowIf(Method.SelectedItem != Stored);
            SecretLabel.Text = key ? "키 암호 (선택)" : "비밀번호";
        };
        Method.SelectedItem = saved ? Stored : profile.Identity != null && profile.Auth != AuthMode.Password ? KeyFile : Manual;
        Destination.Text = reported ?? previous ?? "~";
        SourceLabel.Text = reported != null ? "셸이 알린 경로 · 확인 필요" : previous != null ? "최근 업로드 경로" : "SFTP 홈";
        Destination.CaretIndex = Destination.Text.Length;
        Destination.TextChanged += (_, _) =>
        {
            SourceLabel.Text = "";
            Directories.Visibility = Visibility.Collapsed;
        };
        Loaded += async (_, _) => await Prepare(files);
        Closing += (_, e) =>
        {
            closing = true;
            if (Busy) { e.Cancel = true; Cancel(); }
        };
        Closed += (_, _) => { Secret.Clear(); Disconnect(); };
    }

    private static Visibility ShowIf(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private static string Size(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N2} GiB",
        >= 1048576 => $"{bytes / 1048576d:N1} MiB",
        >= 1024 => $"{bytes / 1024d:N1} KiB",
        _ => $"{bytes} B"
    };

    private CancellationToken Begin(string label)
    {
        pending = new();
        Form.IsEnabled = Send.IsEnabled = false;
        Stop.Content = "취소";
        Bar.IsIndeterminate = true;
        Bar.Value = 0;
        Detail.Text = "";
        Feedback.SetResourceReference(ForegroundProperty, "Ink");
        Feedback.Text = label;
        return pending.Token;
    }

    private void End()
    {
        pending!.Dispose();
        pending = null;
        Bar.IsIndeterminate = false;
        Stop.Content = "닫기";
        Stop.IsEnabled = true;
        Form.IsEnabled = Send.IsEnabled = !completed && plan != null;
        Credentials.IsEnabled = connection == null;
        if (closing) Close();
    }

    private void Cancel()
    {
        Stop.IsEnabled = false;
        Feedback.Text = "취소 중…";
        pending?.Cancel();
    }

    public void EndSession()
    {
        if (!closing) Close();
    }

    private void StopClick(object sender, RoutedEventArgs e)
    {
        if (Busy) { closing = plan == null; Cancel(); }
        else Close();
    }

    private async Task Prepare(string[] files)
    {
        var token = Begin("파일과 하위 폴더를 확인하고 있습니다.");
        try
        {
            plan = await Task.Run(() => UploadPlan.Create(files, token));
            Summary.Text = $"파일 {plan.FileCount:N0}개    폴더 {plan.FolderCount:N0}개    ·    {Size(plan.TotalBytes)}";
            var roots = plan.Items.Where(i => !i.RelativePath.Contains('/')).Take(100);
            Files.Text = string.Join("\n", roots.Select(i => i.Directory ? i.RelativePath + "/" :
                $"{i.RelativePath}   ·   {Size(i.Length)}")) + (files.Length > 100 ? $"\n외 {files.Length - 100}개" : "");
            Feedback.Text = "대상 서버와 폴더를 확인하세요.";
        }
        catch (Exception ex) { Summary.Text = "항목 확인 실패"; Failure(ex); }
        finally { End(); }
    }

    private void ChooseKey(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFileDialog { AddToRecent = false, Title = "SFTP 개인 키 선택", Filter = "개인 키|*.pem;*.key;id_*|모든 파일|*.*" };
        if (pick.ShowDialog(this) == true) { KeyPath.Text = pick.FileName; Secret.Clear(); }
    }

    private void Home(object sender, RoutedEventArgs e)
    {
        Destination.Text = "~";
        SourceLabel.Text = "SFTP 홈";
    }

    private void ChooseDirectory(object sender, RoutedEventArgs e)
    {
        if (Directories.SelectedItem is string path)
        {
            Destination.Text = path;
            Destination.CaretIndex = path.Length;
            Feedback.Text = "선택한 폴더를 확인하세요. 더 이동하려면 찾기를 누르세요.";
        }
    }

    private async void Browse(object sender, RoutedEventArgs e) => await Execute(true);
    private async void SendClick(object sender, RoutedEventArgs e) => await Execute(false);

    private async Task Execute(bool browse)
    {
        if (Busy || closing || completed || plan == null) return;
        var token = Begin("SFTP 연결 중…");
        try
        {
            Directories.Visibility = Visibility.Collapsed;
            string destination = Destination.Text;
            if (string.IsNullOrWhiteSpace(destination) || destination != destination.Trim())
                throw new ArgumentException("서버 폴더를 입력하고 앞뒤 공백을 확인하세요.");
            var profile = target with { User = User.Text.Trim() };
            profile.Validate();
            if (profile.User.Length == 0) throw new ArgumentException("SFTP 사용자 이름을 입력하세요.");
            if (connection == null)
            {
                bool saved = Method.SelectedItem == Stored;
                string? key = Method.SelectedItem == KeyFile ? KeyPath.Text : null;
                byte[] secret = saved ? PasswordVault.Read(target) ?? throw new InvalidOperationException("저장된 비밀번호를 찾지 못했습니다.")
                    : SessionDialog.ReadPassword(Secret);
                Secret.Clear();
                try
                {
                    if (key == null && secret.Length == 0) throw new ArgumentException("비밀번호를 입력하세요.");
                    connection = await Task.Run(() => Connect(profile, key, secret, token));
                }
                finally { CryptographicOperations.ZeroMemory(secret); }
            }
            token.ThrowIfCancellationRequested();
            var client = connection;
            if (browse)
            {
                Feedback.Text = "서버 폴더 조회 중…";
                string root = UploadTransfer.Destination(client.WorkingDirectory, destination);
                var choices = await Task.Run(async () =>
                {
                    var paths = new List<string>();
                    await foreach (var item in client.ListDirectoryAsync(root, token))
                        if (item.IsDirectory && !item.IsSymbolicLink && item.Name is not ("." or "..")
                            && !item.Name.Any(char.IsControl)) paths.Add(root.TrimEnd('/') + "/" + item.Name);
                    paths.Sort(StringComparer.Ordinal);
                    if (root != "/") paths.Insert(0, root[..Math.Max(1, root.LastIndexOf('/'))]);
                    return paths;
                });
                Destination.Text = root;
                Directories.SelectedIndex = -1;
                Directories.ItemsSource = choices;
                Directories.Visibility = ShowIf(choices.Count > 0);
                token.ThrowIfCancellationRequested();
                if (choices.Count > 0 && !closing)
                    _ = Dispatcher.InvokeAsync(() => { if (!closing && !Busy) Directories.IsDropDownOpen = true; });
                Feedback.Text = choices.Count > 0 ? "이동할 폴더를 선택하거나 현재 경로에 업로드하세요." : "하위 폴더가 없습니다.";
                return;
            }
            Feedback.Text = "업로드 준비 중…";
            timer.Restart();
            var progress = new Progress<UploadProgress>(p =>
            {
                if (pending?.Token != token || token.IsCancellationRequested) return;
                Bar.IsIndeterminate = false;
                Bar.Value = plan.TotalBytes == 0 ? 0 : Math.Min(1, (double)p.Bytes / plan.TotalBytes);
                Detail.Text = p.Name;
                Feedback.Text = $"{p.Completed:N0}개 전송   ·   {p.Skipped:N0}개 건너뜀   ·   {Size(p.Bytes)}   ·   {Size((long)(p.Bytes / Math.Max(.1, timer.Elapsed.TotalSeconds)))}/s";
            });
            int skipped = 0;
            OverwriteChoice Conflict(string path) => Dispatcher.Invoke(() =>
            {
                if (closing || token.IsCancellationRequested) return OverwriteChoice.Cancel;
                var answer = MessageBox.Show(this, $"{Address.Text}\n{path}\n\n기존 파일을 교체할까요?\n아니요를 누르면 이 파일을 건너뜁니다.",
                    "덮어쓰기 확인", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer == MessageBoxResult.No) skipped++;
                return answer switch { MessageBoxResult.Yes => OverwriteChoice.Replace,
                    MessageBoxResult.No => OverwriteChoice.Skip, _ => OverwriteChoice.Cancel };
            });
            await Task.Run(() => UploadTransfer.RunAsync(client, plan, destination, progress, Conflict, token));
            completed = true;
            Bar.Value = 1;
            Feedback.Text = $"완료   ·   파일 {plan.FileCount - skipped:N0}개 전송   ·   {skipped:N0}개 건너뜀";
            Detail.Text = UploadTransfer.Destination(client.WorkingDirectory, destination);
            if (target.User == profile.User || profile.User == Environment.UserName) remember(destination);
            if (AutoClose.IsChecked == true && skipped == 0) closing = true;
            Disconnect();
        }
        catch (Exception ex) { Failure(ex); Disconnect(); }
        finally { End(); }
    }

    private async Task<SftpClient> Connect(Profile profile, string? key, byte[] secret, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (key != null && !Profile.LocalKeyExists(key)) throw new ArgumentException("로컬 개인 키 파일을 선택하세요.");
        using var file = key == null ? null : new PrivateKeyFile(key, secret.Length == 0 ? null : Encoding.UTF8.GetString(secret));
        using AuthenticationMethod auth = file == null ? new PasswordAuthenticationMethod(profile.User, secret)
            : new PrivateKeyAuthenticationMethod(profile.User, file);
        var info = new ConnectionInfo(profile.Host, profile.Port, profile.User, auth) { Timeout = TimeSpan.FromSeconds(25) };
        var client = new SftpClient(info) { OperationTimeout = TimeSpan.FromSeconds(30) };
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            e.CanTrust = !token.IsCancellationRequested && verify(e.HostKeyName, "SHA256:" + e.FingerPrintSHA256)
                && !token.IsCancellationRequested;
        };
        try { await client.ConnectAsync(token); return client; }
        catch { client.Dispose(); throw; }
    }

    private void Disconnect()
    {
        if (connection is not { } client) return;
        connection = null;
        _ = Task.Run(client.Dispose);
    }

    private void Failure(Exception ex)
    {
        Detail.Text = "";
        Feedback.SetResourceReference(ForegroundProperty, "Danger");
        Feedback.Text = pending?.IsCancellationRequested == true ? "취소했습니다. 이미 전송한 항목은 유지됩니다." : ex switch
        {
            OperationCanceledException => "취소했습니다. 이미 전송한 항목은 유지됩니다.",
            SshAuthenticationException => "SFTP 인증에 실패했습니다. 사용자 이름과 인증 방식을 확인하세요.",
            SshPassPhraseNullOrEmptyException => "개인 키 암호를 입력하세요.",
            NotSupportedException => "서버가 이 작업을 지원하지 않습니다. 파일 교체에는 POSIX rename이 필요합니다.",
            _ => "처리 실패 · " + ex.Message
        };
    }
}
