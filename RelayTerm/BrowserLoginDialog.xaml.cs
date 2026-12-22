using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace RelayTerm;

internal partial class BrowserLoginDialog : Window
{
    private string? key;
    internal string? SelectedKey => Method.SelectedItem == KeyFile ? key : null;

    internal BrowserLoginDialog(Window owner, Profile profile, string user, string? key, string? warning)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        MaxHeight = SystemParameters.WorkArea.Height * 0.94;
        Heading.Text = profile.Name;
        string host = profile.Host.Contains(':') ? $"[{profile.Host}]" : profile.Host;
        Address.Text = $"SFTP   {host}:{profile.Port}";
        User.Text = user;
        User.IsReadOnly = profile.Sftp.UseSshAuth && profile.User.Length > 0;
        Hint.Text = profile.Sftp.KeepAlive
            ? "입력한 인증 정보는 이 탭의 탐색기에서만 재사용합니다. 세션 설정에는 저장하지 않습니다."
            : "입력한 인증 정보는 이번 연결에만 사용합니다.";
        this.key = key;
        Method.SelectionChanged += (_, _) =>
        {
            Secret.Clear();
            KeyRow.Visibility = Method.SelectedItem == KeyFile ? Visibility.Visible : Visibility.Collapsed;
            SecretLabel.Text = Method.SelectedItem == KeyFile ? "키 암호 (선택)" : "비밀번호";
            System.Windows.Automation.AutomationProperties.SetName(Secret, SecretLabel.Text);
        };
        Method.SelectedItem = key == null ? Manual : KeyFile;
        ShowKey();
        if (warning != null) ShowWarning(warning);
        Loaded += (_, _) => Secret.Focus();
    }

    private void ChooseKey(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "SFTP 개인 키 선택", AddToRecent = false,
            Filter = "개인 키|*.pem;*.key;id_*|모든 파일|*.*" };
        if (picker.ShowDialog(this) != true) return;
        key = picker.FileName;
        Secret.Clear();
        ShowKey();
        Secret.Focus();
    }

    private void ShowKey()
    {
        KeyName.Text = key == null ? "개인 키를 선택하세요." : Path.GetFileName(key);
        KeyName.ToolTip = key;
    }

    private void ShowWarning(string message)
    {
        Warning.Text = message;
        Warning.Visibility = Visibility.Visible;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        string user = User.Text.Trim();
        if (user.Length == 0) { ShowWarning("SFTP 사용자 이름을 입력하세요."); User.Focus(); return; }
        try { Profile.ValidateUser(user); }
        catch (ArgumentException ex) { ShowWarning(ex.Message); User.Focus(); return; }
        if (Method.SelectedItem == KeyFile)
        {
            if (key == null || !Profile.LocalKeyExists(key))
            {
                ShowWarning("사용 가능한 로컬 개인 키를 선택하세요.");
                return;
            }
        }
        else
        {
            using var password = Secret.SecurePassword;
            if (password.Length == 0) { ShowWarning("비밀번호를 입력하세요."); Secret.Focus(); return; }
        }
        DialogResult = true;
    }
}
