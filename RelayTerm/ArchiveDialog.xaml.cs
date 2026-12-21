using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;

namespace RelayTerm;

internal partial class ArchiveDialog : Window
{
    internal const string Filter = "RelayTerm 세션 파일 (*.relayterm)|*.relayterm";
    private readonly SessionStore store;
    private readonly IReadOnlyList<Profile> profiles;
    private readonly IReadOnlyList<string> folders;
    private readonly string? source;
    private bool busy;
    internal SessionArchive? LoadedArchive { get; private set; }
    internal string? SavedPath { get; private set; }

    internal ArchiveDialog(SessionStore store, IReadOnlyList<Profile> profiles, IReadOnlyList<string> folders,
        string heading, string? source)
    {
        InitializeComponent();
        this.store = store;
        this.profiles = profiles;
        this.folders = folders;
        this.source = source;
        MaxHeight = SystemParameters.WorkArea.Height * .92;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Heading.Text = heading;
        Closing += (_, e) => e.Cancel = busy;
        Closed += (_, _) => { Secret.Clear(); Again.Clear(); };

        if (source != null)
        {
            Title = "세션 파일 가져오기";
            Summary.Text = Path.GetFileName(source);
            Summary.ToolTip = source;
            Apply.Content = "열기";
            Options.Visibility = Repeat.Visibility = Visibility.Collapsed;
            PasswordFields.Visibility = Visibility.Visible;
            Hint.Text = "내보낼 때 지정한 파일 암호를 입력하세요. 다음 단계에서 가져올 항목을 확인할 수 있습니다.";
            Loaded += (_, _) => Secret.Focus();
            return;
        }

        var scope = store.ArchiveScope(profiles, folders);
        Summary.Text = $"세션 {scope.Profiles.Count:N0}개   ·   폴더 {scope.Folders.Count:N0}개";
        var preview = scope.Profiles.Select(p => Path.Combine(p.Folder, p.Name))
            .Concat(scope.Folders.Select(f => f + "\\")).Take(80);
        int more = scope.Profiles.Count + scope.Folders.Count - 80;
        Preview.Text = string.Join("\n", preview) + (more > 0 ? $"\n외 {more:N0}개" : "");
        int passwords = scope.Profiles.Count(p => p.CredentialId != null);
        var paths = scope.Profiles.Select(p => p.Identity).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Passwords.Content = $"저장된 비밀번호 포함  ({passwords:N0}개)";
        Passwords.IsEnabled = passwords > 0;
        Keys.Content = $"PEM 개인 키 파일 포함  ({paths.Length:N0}개)";
        Keys.IsEnabled = paths.Length > 0;
        Paths.Text = string.Join("\n", paths);
        foreach (var option in new[] { Keys, Passwords, Encrypt })
        {
            option.Checked += OptionsChanged;
            option.Unchecked += OptionsChanged;
        }
        RefreshOptions();
    }

    internal static SessionArchive? Open(Window owner, SessionStore store, string path)
    {
        if (!SessionArchive.IsEncrypted(path)) return SessionArchive.Load(path, null);
        var dialog = new ArchiveDialog(store, [], [], "암호화된 세션 파일 열기", path) { Owner = owner, Icon = owner.Icon };
        return dialog.ShowDialog() == true ? dialog.LoadedArchive : null;
    }

    private void OptionsChanged(object sender, RoutedEventArgs e) => RefreshOptions();

    private void RefreshOptions()
    {
        bool required = Passwords.IsChecked == true || Keys.IsChecked == true;
        KeyList.Visibility = Keys.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (required) Encrypt.IsChecked = true;
        Encrypt.IsEnabled = !required;
        bool protect = Encrypt.IsChecked == true;
        PasswordFields.Visibility = protect ? Visibility.Visible : Visibility.Collapsed;
        if (!protect) { Secret.Clear(); Again.Clear(); }
        Hint.Text = protect
            ? (required ? "인증 정보가 포함되므로 암호화가 필요합니다. " : "") +
              "10자 이상의 파일 암호를 지정하세요. 잊어버린 암호는 복구할 수 없습니다."
            : "암호화하지 않으면 파일을 가진 사람이 서버 주소와 사용자 이름을 볼 수 있습니다.";
    }

    private async void Accept(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        byte[]? passphrase = null;
        Error.Visibility = Visibility.Collapsed;
        try
        {
            if (source != null || Encrypt.IsChecked == true)
            {
                using var secure = Secret.SecurePassword;
                if (secure.Length == 0) throw new ArgumentException("파일 암호를 입력하세요.");
                passphrase = SessionDialog.ReadPassword(Secret);
                if (source == null)
                {
                    if (secure.Length < 10) throw new ArgumentException("파일 암호는 10자 이상으로 지정하세요.");
                    var second = SessionDialog.ReadPassword(Again);
                    try
                    {
                        if (!CryptographicOperations.FixedTimeEquals(passphrase, second))
                            throw new ArgumentException("입력한 두 암호가 일치하지 않습니다.");
                    }
                    finally { CryptographicOperations.ZeroMemory(second); }
                }
            }

            var destination = "";
            if (source == null)
            {
                var save = new SaveFileDialog
                {
                    Title = "세션 내보내기", Filter = Filter, DefaultExt = ".relayterm", AddExtension = true,
                    OverwritePrompt = true, AddToRecent = false, FileName = $"RelayTerm-{DateTime.Now:yyyyMMdd}.relayterm"
                };
                if (save.ShowDialog(this) != true) return;
                destination = save.FileName;
                if (store.Profiles.Any(p => string.Equals(p.Identity, destination, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("기존 개인 키와 다른 파일을 지정하세요.");
            }

            busy = true;
            Apply.IsEnabled = Cancel.IsEnabled = Form.IsEnabled = false;
            State.Text = source == null ? "내보내는 중…" : "파일 확인 중…";
            if (source == null)
            {
                bool passwords = Passwords.IsChecked == true, keys = Keys.IsChecked == true;
                using var archive = store.CreateArchive(profiles, folders, passwords, keys);
                await Task.Run(() => archive.Save(destination, passphrase));
                SavedPath = destination;
            }
            else LoadedArchive = await Task.Run(() => SessionArchive.Load(source, passphrase));
            busy = false;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException or CryptographicException)
        {
            Error.Text = ex.Message;
            Error.Visibility = Visibility.Visible;
            if (source != null) Secret.Clear();
        }
        finally
        {
            if (passphrase != null) CryptographicOperations.ZeroMemory(passphrase);
            busy = false;
            Apply.IsEnabled = Cancel.IsEnabled = Form.IsEnabled = true;
            State.Text = "RelayTerm  ·  .relayterm";
        }
    }
}

public partial class MainWindow
{
    private void ExportAll(object sender, RoutedEventArgs e) =>
        ExportScope(store.Profiles, store.Folders, "전체 세션 내보내기");

    private void ExportSelection(object sender, RoutedEventArgs e)
    {
        if (Selected is string folder) ExportScope([], [folder], $"{folder}  ·  하위 폴더 전체 내보내기");
        else ExportScope(SelectedProfiles(), [], "선택한 세션 내보내기");
    }

    private void ExportScope(IReadOnlyList<Profile> profiles, IReadOnlyList<string> folders, string heading)
    {
        RunChange(() =>
        {
            var dialog = new ArchiveDialog(store, profiles, folders, heading, null) { Owner = this, Icon = Icon };
            if (dialog.ShowDialog() == true) Status.Text = $"세션 내보내기 완료  ·  {dialog.SavedPath}";
        });
    }

    private void ImportArchive(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog { Title = "세션 파일 가져오기", Filter = ArchiveDialog.Filter,
            AddToRecent = false, CheckFileExists = true };
        if (open.ShowDialog(this) != true) return;
        RunChange(() =>
        {
            using var archive = ArchiveDialog.Open(this, store, open.FileName);
            if (archive == null) return;
            var incoming = SessionStore.PreviewArchive(archive);
            if (ImportDialog.Choose(this, open.FileName, store.Profiles, incoming, archive) is not { } mode) return;
            store.RestoreArchive(archive, mode);
            RefreshAfterChange($"세션 파일 가져오기 완료  ·  세션 {store.Profiles.Count:N0}개  ·  백업 위치  {store.LastBackup}");
        });
    }
}
