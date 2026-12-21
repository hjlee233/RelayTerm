using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace RelayTerm;

internal partial class LoginDialog : Window
{
    private readonly Profile original;
    private string? key;
    private Profile? selection;
    private AuthMode Mode => (AuthMode)Choice.SelectedIndex;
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
        Choice.SelectedIndex = profile.Auth == AuthMode.Ask ? (int)(key == null ? AuthMode.Password : AuthMode.PublicKey) : (int)profile.Auth;
        Choice.SelectionChanged += (_, _) => UpdateFields();
        SavePassword.Checked += (_, _) => { Remember.IsChecked = true; Remember.IsEnabled = false; };
        SavePassword.Unchecked += (_, _) => Remember.IsEnabled = true;
        if (warning != null) ShowWarning(warning);
        UpdateFields();
        Loaded += (_, _) =>
        {
            if (User.Text.Length == 0) User.Focus();
            else if (Mode == AuthMode.Password) Secret.Focus();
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
            return (dialog.selection, dialog.Mode == AuthMode.Password ? SessionDialog.ReadPassword(dialog.Secret) : null,
                canSave && dialog.Remember.IsChecked == true, canSave && dialog.SavePassword.IsChecked == true);
        }
        finally { dialog.Secret.Clear(); }
    }

    private void UpdateFields()
    {
        PasswordFields.Visibility = Mode == AuthMode.Password ? Visibility.Visible : Visibility.Collapsed;
        KeyFields.Visibility = Mode is AuthMode.Auto or AuthMode.PublicKey ? Visibility.Visible : Visibility.Collapsed;
        KeyName.Text = key == null ? "기본 키 또는 SSH 에이전트" : Path.GetFileName(key);
        KeyName.ToolTip = key;
        if (Mode != AuthMode.Password) { SavePassword.IsChecked = false; Secret.Clear(); }
        Hint.Text = Mode switch
        {
            AuthMode.Password when original.IsQuick => "빠른 연결은 비밀번호를 저장하지 않습니다. 저장하려면 새 세션을 만드세요.",
            AuthMode.Password => "SSH 서버에 직접 연결합니다. 저장을 선택하면 인증 성공 후 현재 Windows 계정에 암호화해 보관합니다.",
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
        else if (Mode != AuthMode.Interactive && key != null && !Profile.LocalKeyExists(key))
        {
            ShowWarning("지정된 키 파일을 찾을 수 없습니다. 키를 다시 선택하세요.");
            return;
        }
        selection = p;
        DialogResult = true;
    }
}
