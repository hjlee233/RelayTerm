using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RelayTerm;

internal partial class UploadDialog : Window
{
    private readonly Profile target;
    private readonly UploadLocation initialLocation;
    private readonly Func<CancellationToken, Task<bool>> verifyPath;
    private readonly Func<string, string, bool> verify;
    private readonly Action<SftpSettings> remember;
    private readonly SftpSession session;
    private readonly string[] paths;
    private bool background, started;
    internal event Action<string,double?>? ProgressChanged;
    internal event Action? FinishedStep;
    internal event Action<string>? Uploaded;
    private readonly Stopwatch timer = new();
    private CancellationTokenSource? pending;
    private UploadPlan? plan;
    private SftpClient? connection;
    private bool closing, completed;
    public bool Busy => pending != null;

    public UploadDialog(Profile profile, string[] files, UploadLocation location, SftpSession session,
        Func<string, string, bool> verify, Action<SftpSettings> remember, bool savedSession,
        Func<CancellationToken, Task<bool>> verifyPath)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height * 0.93;
        target = profile;
        initialLocation = location;
        this.verifyPath = verifyPath;
        this.verify = verify;
        this.remember = remember;
        this.session = session;
        paths = files;
        session.Bind(profile);
        Heading.Text = profile.Name;
        string host = profile.Host.Contains(':') ? $"[{profile.Host}]" : profile.Host;
        Address.Text = $"SFTP   {host}:{profile.Port}";
        var settings = profile.Sftp;
        bool custom = !settings.UseSshAuth && settings.User.Length > 0;
        User.Text = custom ? settings.User : profile.User.Length > 0 ? profile.User : Environment.UserName;
        User.IsReadOnly = settings.UseSshAuth && profile.User.Length > 0;
        bool saved = settings.UseSshAuth && profile.Auth == AuthMode.Password && PasswordVault.Exists(profile);
        Stored.Visibility = ShowIf(saved);
        KeyPath.Text = (settings.UseSshAuth ? profile.Identity : null) ?? "사용할 개인 키를 선택하세요.";
        Method.SelectionChanged += (_, _) =>
        {
            Secret.Clear();
            bool key = Method.SelectedItem == KeyFile;
            KeyRow.Visibility = ShowIf(key);
            SecretRow.Visibility = ShowIf(Method.SelectedItem != Stored);
            SecretLabel.Text = key ? "키 암호 (선택)" : "비밀번호";
        };
        Method.SelectedItem = saved ? Stored : settings.UseSshAuth && profile.Identity != null && profile.Auth is AuthMode.PublicKey or AuthMode.IntegratedKey or AuthMode.Auto ? KeyFile : Manual;
        ShowLogin();
        bool current = location.Source is PathSource.Shell or PathSource.Linux;
        Destination.Text = location.Path;
        DefaultFolder.Text = settings.Folder;
        HideNext.IsChecked = settings.HideDialog;
        string conflict = settings.Conflict switch { SftpConflict.Skip => "건너뜁니다.", SftpConflict.Replace => "자동으로 덮어씁니다.", _ => "교체 전에 확인합니다." };
        Policy.Text = (location.Confirm ? "현재 경로를 확인할 수 없어 기본 폴더를 표시합니다. 전송 전에 경로를 확인하세요. " : "") +
            "같은 이름의 파일은 " + conflict + "\n성공 후 설정을 " + (savedSession ? "세션에" : "이 탭에만") + " 적용합니다.";
        SourceLabel.Text = location.Label;
        if (location.Confirm) SourceLabel.SetResourceReference(ForegroundProperty, "Danger");
        Destination.CaretIndex = Destination.Text.Length;
        Destination.TextChanged += (_, _) =>
        {
            SourceLabel.Text = "";
            Directories.Visibility = Visibility.Collapsed;
        };
        string priorDefault = DefaultFolder.Text;
        DefaultFolder.TextChanged += (_, _) =>
        {
            if (!current && Destination.Text == priorDefault) Destination.Text = DefaultFolder.Text;
            priorDefault = DefaultFolder.Text;
        };
        Closing += (_, e) =>
        {
            closing = true;
            if (Busy) { e.Cancel = true; Cancel(); }
        };
        Closed += (_, _) =>
        {
            Secret.Clear();
            if (!target.Sftp.KeepAlive) session.Reset();
            connection = null;
        };
    }

    public async void Start(bool automatic)
    {
        if (started) return;
        started = true;
        background = automatic && (session.Cached || Method.SelectedItem != Manual);
        if (!background) Show();
        await Prepare(paths);
        if (background && !closing && plan != null) await Execute(false);
    }

    private void UseDestination(object sender, RoutedEventArgs e) => DefaultFolder.Text = Destination.Text;
    private void ShowLogin()
    {
        bool reused = session.Cached;
        Reuse.Visibility = ShowIf(reused);
        Credentials.Visibility = ShowIf(!reused);
        if (reused)
        {
            User.Text = session.Login!;
            ReuseLabel.Text = $"{session.Login}   ·   이 탭의 SFTP 인증 사용";
        }
    }

    private void ResetLogin(object sender, RoutedEventArgs e)
    {
        session.Reset();
        session.Bind(target);
        connection = null;
        Credentials.IsEnabled = true;
        ShowLogin();
        Secret.Focus();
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
        ProgressChanged?.Invoke(label, null);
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
        FinishedStep?.Invoke();
        if (closing) Close();
        else if (completed)
        {
            Form.Visibility = AutoClose.Visibility = Send.Visibility = Visibility.Collapsed;
            if (background)
            {
                background = false;
                Show();
            }
            Stop.Focus();
        }
    }

    internal void Cancel()
    {
        if (background) closing = true;
        Stop.IsEnabled = false;
        Feedback.Text = "취소 중…";
        pending?.Cancel();
    }

    public void EndSession()
    {
        if (closing) return;
        if (Busy) { closing = true; Cancel(); }
        else Close();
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
            ProgressChanged?.Invoke(Feedback.Text, null);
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
            var settings = target.Sftp with { Folder = DefaultFolder.Text.Trim(), HideDialog = HideNext.IsChecked == true };
            if (!settings.UseSshAuth && (settings.User.Length != 0 || User.Text.Trim() != (target.User.Length == 0 ? Environment.UserName : target.User)))
                settings = settings with { User = User.Text.Trim() };
            settings.Validate();
            var profile = target with { User = User.Text.Trim() };
            profile.Validate();
            if (profile.User.Length == 0) throw new ArgumentException("SFTP 사용자 이름을 입력하세요.");
            bool saved = Method.SelectedItem == Stored;
            string? key = Method.SelectedItem == KeyFile ? KeyPath.Text : null;
            byte[] secret = SessionDialog.ReadPassword(Secret);
            Secret.Clear();
            try { connection = await session.AcquireAsync(profile, saved, key, secret, verify, token); }
            finally { CryptographicOperations.ZeroMemory(secret); }
            ShowLogin();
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
                ProgressChanged?.Invoke(Feedback.Text, null);
                return;
            }
            if (background && !await verifyPath(token))
            {
                token.ThrowIfCancellationRequested();
                throw new IOException("작업 폴더가 바뀌었거나 다시 확인할 수 없습니다. 전송 경로를 확인하세요.");
            }
            token.ThrowIfCancellationRequested();
            Feedback.Text = "업로드 준비 중…";
            timer.Restart();
            var progress = new Progress<UploadProgress>(p =>
            {
                if (pending?.Token != token || token.IsCancellationRequested) return;
                Bar.IsIndeterminate = false;
                Bar.Value = plan.TotalBytes == 0 ? 0 : Math.Min(1, (double)p.Bytes / plan.TotalBytes);
                Detail.Text = p.Name;
                ProgressChanged?.Invoke($"{p.Name}   ·   {Bar.Value:P0}   ·   {Size((long)(p.Bytes / Math.Max(.1, timer.Elapsed.TotalSeconds)))}/s", Bar.Value);
                Feedback.Text = $"{p.Completed:N0}개 전송   ·   {p.Skipped:N0}개 건너뜀   ·   {Size(p.Bytes)}   ·   {Size((long)(p.Bytes / Math.Max(.1, timer.Elapsed.TotalSeconds)))}/s";
            });
            int skipped = 0;
            var skippedPaths = new List<string>();
            OverwriteChoice Skip(string path)
            {
                skipped++;
                if (skippedPaths.Count < 100) skippedPaths.Add(path);
                return OverwriteChoice.Skip;
            }
            OverwriteChoice Conflict(string path) => Dispatcher.Invoke(() =>
            {
                if (closing || token.IsCancellationRequested) return OverwriteChoice.Cancel;
                if (settings.Conflict == SftpConflict.Replace) return OverwriteChoice.Replace;
                if (settings.Conflict == SftpConflict.Skip) return Skip(path);
                var answer = MessageBox.Show(background ? Owner : this, $"{Address.Text}\n{path}\n\n기존 파일을 교체할까요?\n아니요를 누르면 이 파일을 건너뜁니다.",
                    "덮어쓰기 확인", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No);
                return answer switch { MessageBoxResult.Yes => OverwriteChoice.Replace,
                    MessageBoxResult.No => Skip(path), _ => OverwriteChoice.Cancel };
            });
            bool detected = initialLocation.Source is PathSource.Shell or PathSource.Linux &&
                destination == initialLocation.Path;
            var resolved = UploadTransfer.Destination(client.WorkingDirectory, destination);
            await Task.Run(() => UploadTransfer.RunAsync(client, plan, destination, progress, Conflict, token,
                requireExistingRoot: detected));
            CompleteUpload(settings, resolved, skipped, skippedPaths);
        }
        catch (Exception ex)
        {
            if (!completed)
            {
                if (ex is SshAuthenticationException or SshPassPhraseNullOrEmptyException or CryptographicException ||
                    !session.Connected && !token.IsCancellationRequested)
                    ResetLogin(this, new RoutedEventArgs());
                else if (!target.Sftp.KeepAlive) session.Reset();
                connection = null;
            }
            Failure(ex);
        }
        finally { End(); }
    }

    private void CompleteUpload(SftpSettings settings, string destination, int skipped, IReadOnlyList<string> skippedPaths)
    {
        // The transfer cannot be retried, even if saving the next-drop preference fails.
        completed = true;
        Bar.Value = 1;
        Feedback.Text = $"완료   ·   파일 {plan!.FileCount - skipped:N0}개 전송   ·   {skipped:N0}개 건너뜀";
        Detail.Text = destination;
        if (skipped > 0)
        {
            Summary.Text = $"같은 이름이 있어 건너뛴 파일 {skipped:N0}개";
            Files.Text = string.Join("\n", skippedPaths) + (skipped > skippedPaths.Count
                ? $"\n외 {skipped - skippedPaths.Count:N0}개" : "");
        }
        ProgressChanged?.Invoke($"{Feedback.Text}   ·   {destination}", 1);
        Uploaded?.Invoke(destination);
        connection = null;
        if (!settings.KeepAlive) session.Reset();
        if (!closing && settings != target.Sftp)
        {
            remember(settings);
            session.Applied(settings);
        }
        // HideDialog is exclusively for future drops. A skip always needs a visible result.
        if (skipped == 0 && (background || AutoClose.IsChecked == true)) closing = true;
    }

    private void Failure(Exception ex)
    {
        if (!completed) Detail.Text = "";
        Feedback.SetResourceReference(ForegroundProperty, "Danger");
        Feedback.Text = pending?.IsCancellationRequested == true ? "취소했습니다. 이미 전송한 항목은 유지됩니다." : ex switch
        {
            OperationCanceledException => "취소했습니다. 이미 전송한 항목은 유지됩니다.",
            SshAuthenticationException => "SFTP 인증에 실패했습니다. 사용자 이름과 인증 방식을 확인하세요.",
            SshPassPhraseNullOrEmptyException => "개인 키 암호를 입력하세요.",
            NotSupportedException => "서버가 이 작업을 지원하지 않습니다. 파일 교체에는 POSIX rename이 필요합니다.",
            _ => (completed ? "업로드 완료 · 설정 저장 실패 · " : "처리 실패 · ") + ex.Message
        };
        bool cancelled = pending?.IsCancellationRequested == true || ex is OperationCanceledException;
        ProgressChanged?.Invoke(Feedback.Text, 1);
        if (background && cancelled) closing = true;
        if (background && !closing)
        {
            background = false;
            Show();
        }
    }
}
