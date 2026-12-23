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
    private AppearanceBook? appearance;

    private void EditAppearance(object sender, RoutedEventArgs e)
    {
        var dialog = new AppearanceDialog(this, appearance ?? store.Appearance, targets.Select(SessionStore.TreeKeyOf).ToArray(),
            targets[0].Folder, $"세션 {targets.Length}개", null);
        if (dialog.ShowDialog() != true) return;
        var result = dialog.Result;
        var before = store.Appearance;
        var fields = new HashSet<string>();
        foreach (var target in targets)
        {
            var key = SessionStore.TreeKeyOf(target);
            var old = before.Get(key);
            var next = result.Get(key);
            if (old.Font != next.Font) fields.Add("글꼴");
            if (old.Size != next.Size) fields.Add("기본 크기");
            if (old.Cursor != next.Cursor) fields.Add("커서 모양");
            if (old.Blink != next.Blink) fields.Add("커서 깜빡임");
            if (old.Accent != next.Accent) fields.Add("강조색");
            if (old.Scheme != next.Scheme || old.Custom != next.Custom) fields.Add("색상표");
        }
        if (before.Presets.Count != result.Presets.Count ||
            result.Presets.Any(p => before.Presets.GetValueOrDefault(p.Key) != p.Value))
            fields.Add("사용자 색상표 목록");
        appearance = fields.Count == 0 ? null : result;
        AppearanceSummary.Text = appearance == null ? "변경 안 함" : $"터미널 꾸미기  ·  {string.Join(", ", fields)}";
        UpdateFields();
    }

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
        if (targets.All(p => p.Sftp.Folder == first.Folder)) SftpFolder.Text = first.Folder;
        if (targets.All(p => p.Sftp.User == first.User)) SftpUser.Text = first.User;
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
        foreach (var box in new[] { AuthChoice, UserChoice, KeyChoice }.Concat(SftpChoices))
            box.SelectionChanged += (_, _) => UpdateFields();
        UpdateFields();
        ShowStep(this.targets);
    }

    private ComboBox[] SftpChoices => [FolderChoice, PathChoice, DialogChoice, ConflictChoice,
        ConnectionChoice, SftpAuthChoice, SftpUserChoice];

    private ComboBox? FirstSftpChange => SftpChoices.FirstOrDefault(c => c.IsEnabled && c.SelectedIndex > 0);

    private void UpdateFields()
    {
        Error.Visibility = Visibility.Collapsed;
        UserField.Visibility = VisibleIf(UserChoice.SelectedIndex == 1);
        SecretField.Visibility = VisibleIf(PasswordChoice.SelectedIndex == 1);
        KeyField.Visibility = VisibleIf(KeyChoice.SelectedIndex == 1);
        FolderField.Visibility = VisibleIf(FolderChoice.SelectedIndex == 1);
        int separate = SftpAuthChoice.SelectedIndex switch
        {
            1 => 0, 2 => targets.Length, _ => targets.Count(p => !p.Sftp.UseSshAuth)
        };
        SftpUserChoice.IsEnabled = separate > 0;
        if (separate == 0) SftpUserChoice.SelectedIndex = 0;
        SftpUserField.Visibility = VisibleIf(SftpUserChoice.SelectedIndex == 1);
        AccountHint.Text = separate == 0
            ? "별도 사용자 이름을 지정하려면 SFTP 인증에서 ‘별도 인증’을 선택하세요."
            : $"별도 인증을 사용하는 {separate}개 세션에만 사용자 이름 변경을 적용합니다.";
        Review.IsEnabled = AuthChoice.SelectedIndex > 0 || UserChoice.SelectedIndex > 0 ||
            PasswordChoice.SelectedIndex > 0 || KeyChoice.SelectedIndex > 0 || FirstSftpChange != null || appearance != null;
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
                (reviewed?.Sftp != null ? $"  ·  SFTP {p.Sftp.Folder}  ·  " +
                    (p.Sftp.UseSshAuth ? "SSH 인증" : p.Sftp.User == "" ? "별도 인증 (SSH 이름)" : p.Sftp.User) : ""),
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
        BatchSftp? transfer = null;
        if (FirstSftpChange != null)
        {
            if (SftpUserChoice.SelectedIndex == 1 && string.IsNullOrWhiteSpace(SftpUser.Text))
            {
                Reject(SftpUser, "별도 SFTP 사용자 이름을 입력하거나 ‘SSH 이름 사용’을 선택하세요.");
                return;
            }
            static bool? Switch(ComboBox box) => box.SelectedIndex switch { 1 => true, 2 => false, _ => null };
            transfer = new BatchSftp(
                Folder: FolderChoice.SelectedIndex switch { 1 => SftpFolder.Text, 2 => "~", _ => null },
                PreferCurrent: Switch(PathChoice),
                HideDialog: !Switch(DialogChoice),
                KeepAlive: Switch(ConnectionChoice),
                UseSshAuth: Switch(SftpAuthChoice),
                Conflict: ConflictChoice.SelectedIndex > 0 ? (SftpConflict)(ConflictChoice.SelectedIndex - 1) : null,
                User: SftpUserChoice.SelectedIndex switch { 1 => SftpUser.Text.Trim(), 2 => "", _ => null });
            try { Profile.ValidateUser(transfer.User ?? ""); }
            catch (ArgumentException ex)
            {
                Reject(SftpUser, ex.Message);
                return;
            }
            try { foreach (var target in targets) transfer.Apply(target.Sftp).Validate(); }
            catch (ArgumentException ex)
            {
                Reject(SftpFolder, ex.Message);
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
        int changed = targets.Zip(preview).Count(pair => pair.First != pair.Second || password == BatchAction.Set ||
            appearance != null && appearance.Get(SessionStore.TreeKeyOf(pair.First)) != store.Appearance.Get(SessionStore.TreeKeyOf(pair.First)));
        if (changed == 0 && appearance == null)
        {
            Reject(FirstSftpChange ?? (AuthChoice.IsEnabled ? AuthChoice : PasswordChoice),
                "기존 설정과 동일합니다. 변경할 항목을 확인하세요.");
            return;
        }
        int removed = targets.Zip(preview).Count(pair => pair.First.CredentialId != null && pair.Second.CredentialId == null);
        var summary = new List<string> { $"전체 {targets.Length}개 중 {changed}개 세션의 설정이 바뀝니다." };
        if (appearance != null) summary.Add(AppearanceSummary.Text);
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
            if (transfer.Folder != null) summary.Add($"기본 서버 폴더  ·  {transfer.Folder}");
            if (transfer.PreferCurrent is bool prefer)
                summary.Add("업로드 경로  ·  " + (prefer ? "터미널 현재 경로 우선" : "항상 기본 서버 폴더 사용"));
            if (transfer.HideDialog != null)
            {
                int hidden = preview.Count(p => p.Sftp.HideDialog);
                summary.Add("파일을 끌어 놓을 때 업로드 창  ·  " +
                    (hidden == 0 ? "표시" : hidden == preview.Length ? "숨기기" : $"{hidden}개 숨기기, 나머지 표시"));
            }
            if (transfer.Conflict is SftpConflict conflict)
                summary.Add($"같은 이름의 파일  ·  {SftpEditor.ConflictName(conflict)}");
            if (transfer.KeepAlive is bool keep) summary.Add("업로드 후 또는 탐색기를 떠날 때  ·  " + (keep ? "SFTP 연결 유지" : "SFTP 연결 종료"));
            if (transfer.UseSshAuth is bool reuse) summary.Add("SFTP 인증  ·  " + (reuse ? "SSH 인증 정보 사용" : "별도 인증"));
            if (transfer.User != null)
                summary.Add($"별도 사용자 이름 ({preview.Count(p => !p.Sftp.UseSshAuth)}개)  ·  " +
                    (transfer.User == "" ? "SSH 이름 사용" : transfer.User));
        }
        int reset = targets.Zip(preview).Count(pair => (transfer?.HideDialog ?? pair.First.Sftp.HideDialog) && !pair.Second.Sftp.HideDialog);
        if (reset != 0)
            summary.Add($"SSH 사용자가 바뀌는 세션 {reset}개는 업로드 창을 다시 표시합니다.");
        Summary.Text = string.Join(Environment.NewLine, summary);
        var warnings = new List<string>();
        if (removed > 0) warnings.Add($"세션 {removed}개의 기존 저장 비밀번호가 삭제됩니다. 삭제한 비밀번호는 복구할 수 없습니다.");
        int overwrite = targets.Zip(preview).Count(pair => pair.First.Sftp != pair.Second.Sftp &&
            pair.Second.Sftp.Conflict == SftpConflict.Replace);
        if (overwrite > 0) warnings.Add($"SFTP 설정이 바뀌는 세션 중 {overwrite}개는 같은 이름의 파일을 확인 없이 덮어씁니다.");
        Warning.Text = string.Join(Environment.NewLine, warnings);
        WarningPanel.Visibility = VisibleIf(warnings.Count > 0);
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
            store.ApplyBatch(targets, reviewed, password, appearance);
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
