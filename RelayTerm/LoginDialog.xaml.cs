using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace RelayTerm;

internal partial class LoginDialog : Window
{
    private readonly Profile original;
    private string? key;
    private Profile? selection;
    private AuthMode Mode => Choice.SelectedItem == IntegratedKey ? AuthMode.IntegratedKey : (AuthMode)Choice.SelectedIndex;
    private LoginDialog(Window owner, Profile profile, bool savedSession, string? warning)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        MaxHeight = SystemParameters.WorkArea.Height;
        original = profile;
        key = profile.Identity;
        TitleText.Text = profile.Name;
        Address.Text = $"{profile.Host}  ·  포트 {profile.Port}";
        User.Text = profile.User;
        Remember.Visibility = SavePassword.Visibility = savedSession ? Visibility.Visible : Visibility.Collapsed;
        if (profile.Auth == AuthMode.IntegratedKey) Choice.SelectedItem = IntegratedKey;
        else Choice.SelectedIndex = profile.Auth == AuthMode.Ask ? (int)(key == null ? AuthMode.Password : AuthMode.PublicKey) : (int)profile.Auth;
        Choice.SelectionChanged += (_, _) => { Secret.Clear(); UpdateFields(); };
        bool rememberBeforeSave = false;
        SavePassword.Checked += (_, _) =>
        {
            rememberBeforeSave = Remember.IsChecked == true;
            Remember.IsChecked = true;
            Remember.IsEnabled = false;
        };
        SavePassword.Unchecked += (_, _) =>
        {
            Remember.IsEnabled = true;
            Remember.IsChecked = rememberBeforeSave;
        };
        if (warning != null) ShowWarning(warning);
        UpdateFields();
        Loaded += (_, _) =>
        {
            if (User.Text.Length == 0) User.Focus();
            else if (Mode is AuthMode.Password or AuthMode.IntegratedKey) Secret.Focus();
            else Choice.Focus();
        };
    }

    internal static (Profile Profile, byte[]? Password, bool Remember, bool Save)? Prompt(
        Window owner, Profile p, bool canSave, string? warning, string? progress, Action? skipRemaining)
    {
        var dialog = new LoginDialog(owner, p, canSave, warning);
        if (skipRemaining != null)
        {
            dialog.Title = $"SSH 인증  ·  일괄 연결  {progress}";
            dialog.CancelLogin.Content = "이 세션 건너뛰기";
            dialog.SkipRest.Visibility = Visibility.Visible;
            dialog.SkipRest.Click += (_, _) =>
            {
                skipRemaining();
                dialog.DialogResult = false;
            };
        }
        try
        {
            if (dialog.ShowDialog() != true || dialog.selection == null) return null;
            return (dialog.selection, dialog.Mode is AuthMode.Password or AuthMode.IntegratedKey ? SessionDialog.ReadPassword(dialog.Secret) : null,
                canSave && dialog.Remember.IsChecked == true, canSave && dialog.Mode == AuthMode.Password && dialog.SavePassword.IsChecked == true);
        }
        finally { dialog.Secret.Clear(); }
    }

    private void UpdateFields()
    {
        SecretLabel.Text = Mode == AuthMode.IntegratedKey ? "키 암호 (선택)" : "비밀번호";
        System.Windows.Automation.AutomationProperties.SetName(Secret, SecretLabel.Text);
        SavePassword.Visibility = Remember.Visibility == Visibility.Visible && Mode == AuthMode.Password
            ? Visibility.Visible : Visibility.Collapsed;
        PasswordFields.Visibility = Mode is AuthMode.Password or AuthMode.IntegratedKey ? Visibility.Visible : Visibility.Collapsed;
        KeyFields.Visibility = Mode is AuthMode.Auto or AuthMode.PublicKey or AuthMode.IntegratedKey ? Visibility.Visible : Visibility.Collapsed;
        KeyName.Text = key != null ? Path.GetFileName(key) : Mode == AuthMode.IntegratedKey ? "PEM 파일을 선택하세요" : "기본 키 또는 SSH 에이전트";
        KeyName.ToolTip = key;
        if (Mode != AuthMode.Password) SavePassword.IsChecked = false;
        Hint.Text = Mode switch
        {
            AuthMode.Password when original.IsQuick => "빠른 연결은 비밀번호를 저장하지 않습니다. 저장하려면 새 세션을 만드세요.",
            AuthMode.Password => "SSH 서버에 직접 연결합니다. 저장을 선택하면 인증 성공 후 현재 Windows 계정에 암호화해 보관합니다.",
            AuthMode.IntegratedKey => "지정한 키로 직접 연결해 Linux 탭별 경로를 조회합니다. 키 암호는 저장하지 않습니다.",
            AuthMode.PublicKey => "공개 키만 사용합니다. 키 암호는 터미널에서 입력하세요.",
            AuthMode.Interactive => "터미널에서 서버가 요청하는 비밀번호 또는 일회용 코드를 입력하세요.",
            _ => "OpenSSH가 인증 방식을 결정합니다. 비밀번호 저장은 ‘비밀번호’ 방식에서 지원합니다."
        };
    }

    private void SelectKey(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "SSH 개인 키 선택", AddToRecent = false,
            Filter = "PEM 개인 키 (*.pem)|*.pem|모든 파일 (*.*)|*.*" };
        var keys = Path.Combine(AppContext.BaseDirectory, "Keys");
        if (Directory.Exists(keys)) picker.InitialDirectory = keys;
        if (picker.ShowDialog(this) != true) return;
        Secret.Clear();
        key = picker.FileName;
        UpdateFields();
    }

    private void ShowWarning(string text)
    {
        Warning.Text = text;
        Warning.Visibility = Visibility.Visible;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        var p = original with { Auth = Mode, User = User.Text.Trim(), Identity = key, CredentialId = null };
        try { p.Validate(); }
        catch (ArgumentException ex) { ShowWarning(ex.Message); return; }
        if (Mode == AuthMode.Password)
        {
            if (p.User == "") { ShowWarning("사용자 이름을 입력하세요."); User.Focus(); return; }
            using var secret = Secret.SecurePassword;
            if (secret.Length == 0) { ShowWarning("비밀번호를 입력하세요."); Secret.Focus(); return; }
        }
        else if (Mode == AuthMode.IntegratedKey && key == null)
        {
            ShowWarning("내장 SSH에 사용할 PEM 키를 선택하세요.");
            return;
        }
        else if (Mode != AuthMode.Interactive && key != null && !Profile.LocalKeyExists(key))
        {
            ShowWarning("지정된 키 파일을 찾을 수 없습니다. 키를 다시 선택하세요.");
            return;
        }
        selection = p;
        DialogResult = true;
    }
}
