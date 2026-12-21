using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace RelayTerm;

internal partial class BatchAuthDialog : Window
{
    private readonly SessionStore store;
    private readonly Profile[] targets;
    private readonly string? scope;
    private BatchAuth? reviewed;
    private int previousMode;

    internal static bool Edit(Window owner, SessionStore store, IReadOnlyList<Profile> targets, string? scope)
    {
        if (targets.Count == 0) return false;
        var dialog = new BatchAuthDialog(owner, store, targets, scope);
        try { return dialog.ShowDialog() == true; }
        finally { dialog.Secret.Clear(); }
    }

    private BatchAuthDialog(Window owner, SessionStore store, IReadOnlyList<Profile> targets, string? scope)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        this.store = store;
        this.scope = scope;
        this.targets = targets.ToArray();
        var first = this.targets[0].Sftp;
        bool shared = this.targets.All(p => p.Sftp == first);
        Sftp.LoadSettings(shared ? first : new SftpSettings());
        SftpHint.Text = shared
            ? "선택하면 아래의 모든 SFTP 설정을 적용합니다. SSH 인증은 SSH 설정 탭에서 따로 변경할 수 있습니다."
            : "세션별 SFTP 설정이 다릅니다. 선택하면 각 세션의 SFTP 설정 전체가 아래 값으로 바뀝니다.";
        ApplySftp.Checked += (_, _) => UpdateFields();
        ApplySftp.Unchecked += (_, _) => UpdateFields();
        PasswordChoice.SelectionChanged += (_, _) =>
        {
            bool set = PasswordChoice.SelectedIndex == 1;
            if (set) previousMode = AuthChoice.SelectedIndex;
            else if (!AuthChoice.IsEnabled)
            {
                Secret.Clear();
                AuthChoice.SelectedIndex = previousMode;
            }
            AuthChoice.IsEnabled = !set;
            if (set) AuthChoice.SelectedIndex = 2;
            UpdateFields();
        };
        foreach (var box in new[] { AuthChoice, UserChoice, KeyChoice })
            box.SelectionChanged += (_, _) => UpdateFields();
        UpdateFields();
        ShowStep(this.targets);
    }

    private void UpdateFields()
    {
        Error.Visibility = Visibility.Collapsed;
        UserField.Visibility = VisibleIf(UserChoice.SelectedIndex == 1);
        SecretField.Visibility = VisibleIf(PasswordChoice.SelectedIndex == 1);
        KeyField.Visibility = VisibleIf(KeyChoice.SelectedIndex == 1);
        Review.IsEnabled = AuthChoice.SelectedIndex > 0 || UserChoice.SelectedIndex > 0 ||
            PasswordChoice.SelectedIndex > 0 || KeyChoice.SelectedIndex > 0 || ApplySftp.IsChecked == true;
        Hint.Text = PasswordChoice.SelectedIndex == 1
            ? "모든 대상에 같은 비밀번호를 저장하고 비밀번호 인증으로 전환합니다. 각 세션에 사용자 이름이 필요합니다."
            : KeyChoice.SelectedIndex == 1
                ? "PEM 파일 지정은 인증 방식을 바꾸지 않습니다. 이 키로 바로 접속하려면 인증 방식에서 공개 키를 선택하세요."
                : "인증 방식이나 사용자 이름을 바꾸면 저장된 비밀번호가 삭제될 수 있습니다. PEM 경로는 따로 변경할 때만 바뀝니다.";
    }

    private static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static string ModeName(AuthMode mode) => mode switch
    {
        AuthMode.Password => "비밀번호",
        AuthMode.PublicKey => "공개 키",
        AuthMode.IntegratedKey => "PEM 키 (내장 SSH)",
        AuthMode.Interactive => "키보드 대화형",
        AuthMode.Ask => "연결할 때 선택",
        _ => "자동"
    };

    private void ShowStep(Profile[] profiles)
    {
        bool confirm = reviewed != null;
        Step.Text = confirm ? "2 / 2" : "1 / 2";
        Heading.Text = confirm ? "변경 내용 확인" : Title;
        Description.Text = scope ?? (confirm ? "저장할 세션과 변경 후 설정을 확인하세요." : "선택한 세션에 공통으로 적용할 항목을 지정하세요.");
        CountLabel.Text = $"{(confirm ? "변경 후" : "적용 대상")}  ·  세션 {targets.Length}개";
        TargetList.ItemsSource = profiles.Select(p => new
        {
            Name = Path.Combine(p.Folder, p.Name),
            Address = (p.User.Length > 0 ? p.User + "@" : "") +
                (p.Host.Contains(':') ? $"[{p.Host}]" : p.Host) + $":{p.Port}" +
                (reviewed?.Sftp != null ? $"  ·  SFTP {p.Sftp.Folder}" : ""),
            Mode = ModeName(p.Auth)
        }).ToArray();
        TargetList.ScrollIntoView(TargetList.Items[0]);
        SettingsTabs.Visibility = Review.Visibility = VisibleIf(!confirm);
        Confirmation.Visibility = Back.Visibility = Save.Visibility = VisibleIf(confirm);
        if (!confirm) WarningPanel.Visibility = Visibility.Collapsed;
        Error.Visibility = Visibility.Collapsed;
        Scroll.ScrollToTop();
    }

    private void GoBack(object sender, RoutedEventArgs e)
    {
        reviewed = null;
        ShowStep(targets);
        if (SettingsTabs.SelectedContent is UIElement page)
            page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "SSH 개인 키 선택", Filter = "PEM 개인 키 (*.pem)|*.pem|모든 파일 (*.*)|*.*",
            CheckFileExists = true, AddToRecent = false
        };
        string keys = Path.Combine(AppContext.BaseDirectory, "Keys");
        if (Directory.Exists(keys)) picker.InitialDirectory = keys;
        if (picker.ShowDialog(this) == true)
        {
            Identity.Text = picker.FileName;
            Identity.CaretIndex = Identity.Text.Length;
            Identity.ScrollToEnd();
        }
    }

    private void Reject(Control control, string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
        SettingsNavigation.FocusField(SettingsTabs, control);
    }

    private void ReviewChanges(object sender, RoutedEventArgs e)
    {
        AuthMode? auth = AuthChoice.SelectedIndex switch
        {
            1 => AuthMode.Auto, 2 => AuthMode.Password, 3 => AuthMode.PublicKey,
            4 => AuthMode.Interactive, 5 => AuthMode.Ask, 6 => AuthMode.IntegratedKey, _ => null
        };
        string? user = UserChoice.SelectedIndex switch { 1 => User.Text.Trim(), 2 => "", _ => null };
        if (UserChoice.SelectedIndex == 1 && user == "")
        {
            Reject(User, "새 사용자 이름을 입력하세요.");
            return;
        }
        var password = (BatchAction)PasswordChoice.SelectedIndex;
        if (password == BatchAction.Set)
        {
            auth = AuthMode.Password;
            using var value = Secret.SecurePassword;
            if (value.Length == 0)
            {
                Reject(Secret, "저장할 비밀번호를 입력하세요.");
                return;
            }
        }
        var key = (BatchAction)KeyChoice.SelectedIndex;
        string? path = key == BatchAction.Set ? Identity.Text.Trim() : null;
        if (path != null && !Profile.LocalKeyExists(path))
        {
            Reject(Identity, "로컬 드라이브에 있는 개인 키 파일의 전체 경로를 지정하세요.");
            return;
        }
        SftpSettings? transfer = null;
        if (ApplySftp.IsChecked == true)
        {
            try { transfer = Sftp.ReadSettings(); }
            catch (ArgumentException ex)
            {
                Reject(Sftp.InvalidField(ex), ex.Message);
                return;
            }
        }
        var changes = new BatchAuth(auth, user, password, key, path) { Sftp = transfer };
        var preview = targets.Select(changes.Preview).ToArray();
        if ((auth == AuthMode.IntegratedKey || key == BatchAction.Clear) &&
            preview.Any(p => p.Auth == AuthMode.IntegratedKey && p.Identity == null))
        {
            Reject(KeyChoice, "내장 SSH 공개 키 인증을 사용할 세션마다 PEM 키가 필요합니다.");
            return;
        }
        int missing = preview.Count(p => p.Auth == AuthMode.Password && string.IsNullOrWhiteSpace(p.User));
        if (missing != 0)
        {
            Reject(UserChoice, $"비밀번호 인증에 필요한 사용자 이름이 없는 세션이 {missing}개입니다. 사용자 이름을 지정하세요.");
            return;
        }
        try { foreach (var profile in preview) profile.Validate(); }
        catch (ArgumentException ex)
        {
            Reject(UserChoice.SelectedIndex == 1 ? User : UserChoice, ex.Message);
            return;
        }
        int changed = targets.Zip(preview).Count(pair => pair.First != pair.Second || password == BatchAction.Set);
        if (changed == 0)
        {
            Reject(transfer != null ? ApplySftp : AuthChoice.IsEnabled ? AuthChoice : PasswordChoice,
                "기존 설정과 동일합니다. 변경할 항목을 확인하세요.");
            return;
        }
        int removed = targets.Zip(preview).Count(pair => pair.First.CredentialId != null && pair.Second.CredentialId == null);
        var summary = new List<string> { $"전체 {targets.Length}개 중 {changed}개 세션의 설정이 바뀝니다." };
        if (auth.HasValue) summary.Add($"인증 방식  ·  {ModeName(auth.Value)}");
        if (user != null) summary.Add($"사용자 이름  ·  {(user == "" ? "비우기" : user)}");
        if (password == BatchAction.Set) summary.Add("비밀번호  ·  같은 비밀번호를 현재 Windows 계정에 저장");
        if (password == BatchAction.Clear) summary.Add("비밀번호  ·  저장된 비밀번호 삭제");
        if (key == BatchAction.Set)
        {
            summary.Add($"PEM 경로  ·  {path}");
            int inactive = preview.Count(p => p.Auth is AuthMode.Password or AuthMode.Interactive or AuthMode.Ask);
            if (inactive != 0) summary.Add($"{inactive}개 세션은 현재 인증 방식에서 지정한 키를 자동으로 사용하지 않습니다.");
        }
        if (key == BatchAction.Clear) summary.Add("PEM 연결 해제  ·  키 파일은 그대로 유지");
        if (transfer != null)
        {
            string account = transfer.UseSshAuth ? "SSH 인증 정보 사용"
                : "별도 인증 / " + (transfer.User.Length == 0 ? "SSH 사용자 이름 사용" : transfer.User);
            summary.Add($"SFTP 인증  ·  {account}");
            summary.Add($"기본 서버 폴더  ·  {transfer.Folder}" +
                (transfer.PreferCurrent ? " (터미널 현재 경로 우선)" : " (기본 폴더 우선)"));
            summary.Add($"같은 이름의 파일  ·  {SftpEditor.ConflictName(transfer.Conflict)}");
            summary.Add("업로드 후 SFTP 연결  ·  " + (transfer.KeepAlive ? "유지" : "종료"));
            int hidden = preview.Count(p => p.Sftp.HideDialog);
            summary.Add("파일을 끌어 놓을 때 업로드 창  ·  " +
                (hidden == 0 ? "표시" : hidden == preview.Length ? "숨기기" : $"{hidden}개 숨기기, 나머지 표시"));
        }
        int reset = targets.Zip(preview).Count(pair => (transfer ?? pair.First.Sftp).HideDialog && !pair.Second.Sftp.HideDialog);
        if (reset != 0)
            summary.Add($"SSH 사용자가 바뀌는 세션 {reset}개는 업로드 창을 다시 표시합니다.");
        Summary.Text = string.Join(Environment.NewLine, summary);
        Warning.Text = $"세션 {removed}개의 기존 저장 비밀번호가 삭제됩니다. 삭제한 비밀번호는 복구할 수 없습니다.";
        WarningPanel.Visibility = VisibleIf(removed > 0);
        reviewed = changes;
        ShowStep(preview);
        Back.Focus();
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (reviewed == null) return;
        byte[]? password = null;
        try
        {
            if (reviewed.PasswordAction == BatchAction.Set) password = SessionDialog.ReadPassword(Secret);
            store.ApplyBatch(targets, reviewed, password);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or CryptographicException)
        {
            Reject(Back, ex.Message);
            return;
        }
        finally
        {
            if (password != null) CryptographicOperations.ZeroMemory(password);
        }
        DialogResult = true;
    }
}
