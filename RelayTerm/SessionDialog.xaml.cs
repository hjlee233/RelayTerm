using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RelayTerm;

internal partial class SessionDialog : Window
{
    private sealed record FolderChoice(string Path)
    {
        public string Label => Path.Length == 0 ? "세션 (최상위)" : Path;
    }

    private readonly IReadOnlyList<string> folders;
    private readonly string? originalPath;
    private readonly string? originalKey;
    private readonly Profile? original;
    private readonly bool savedPassword;
    private SessionStore? editStore;
    private AppearanceBook? appearance;
    private string AppearanceKey => original == null ? AppearanceBook.Draft : SessionStore.TreeKeyOf(original);

    private void EditAppearance(object sender, RoutedEventArgs e)
    {
        if (editStore == null) return;
        var dialog = new AppearanceDialog(this, appearance ?? editStore.Appearance, [AppearanceKey],
            (ParentFolder.SelectedItem as FolderChoice)?.Path ?? "", $"세션  ·  {ItemName.Text.Trim()}", null);
        if (dialog.ShowDialog() != true) return;
        appearance = dialog.Result;
        AppearanceSummary.Text = AppearanceDialog.Describe(appearance.Get(AppearanceKey));
    }
    private bool forgetRequested;
    private bool connectAfterSave;
    private Profile? result;
    private (string Name, string Parent)? folderResult;

    public static Profile? EditSession(Window owner, SessionStore store,
        string parent, Profile? original, out bool connect, bool showBookmarks = false)
    {
        var dialog = new SessionDialog(owner, store.Folders, parent, original, false, null) { editStore = store };
        dialog.AppearanceSummary.Text = AppearanceDialog.Describe(store.Appearance.Get(dialog.AppearanceKey));
        if (showBookmarks) dialog.BookmarkTab.IsSelected = true;
        connect = false;
        try
        {
            if (dialog.ShowDialog() != true) return null;
            connect = dialog.connectAfterSave;
            return dialog.result;
        }
        finally { dialog.Secret.Clear(); }
    }

    public static (string Name, string Parent)? EditFolder(Window owner, IReadOnlyList<string> folders,
        string parent, string? originalPath)
    {
        var dialog = new SessionDialog(owner, folders, parent, null, true, originalPath);
        return dialog.ShowDialog() == true ? dialog.folderResult : null;
    }

    private SessionDialog(Window owner, IReadOnlyList<string> folders, string parent,
        Profile? original, bool isFolder, string? originalPath)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        MaxHeight = SystemParameters.WorkArea.Height;
        this.folders = folders;
        this.originalPath = originalPath;
        this.original = original;
        var choices = folders.Where(f => !Inside(f, originalPath))
            .Prepend("").Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(f => new FolderChoice(f)).ToArray();
        ParentFolder.ItemsSource = choices;
        ParentFolder.SelectedItem = choices.FirstOrDefault(f => Same(f.Path, parent));

        if (isFolder)
        {
            Title = originalPath == null ? "새 폴더" : "폴더 편집";
            NameLabel.Text = "폴더 이름";
            ItemName.Text = Path.GetFileName(originalPath) ?? "";
            SettingsTabs.Visibility = SaveAndConnect.Visibility = Visibility.Collapsed;
        }
        else
        {
            Title = original == null ? "새 세션" : "세션 설정";
            SizeToContent = SizeToContent.Manual;
            ResizeMode = ResizeMode.CanResize;
            MinWidth = 460;
            MinHeight = 380;
            Width = Math.Min(584, SystemParameters.WorkArea.Width);
            Height = Math.Min(580, MaxHeight);
            Sftp.LoadSettings(original?.Sftp ?? new SftpSettings());
            Bookmarks.LoadItems(original?.Sftp.Bookmarks ?? []);
            ItemName.Text = original?.Name ?? "";
            Host.Text = original?.Host ?? "";
            Port.Text = (original?.Port ?? 22).ToString(CultureInfo.InvariantCulture);
            User.Text = original?.User ?? "";
            if (!string.IsNullOrWhiteSpace(original?.Identity))
                originalKey = Path.GetFullPath(original.Identity, AppContext.BaseDirectory);
            Identity.Text = originalKey ?? "";
            savedPassword = original?.CredentialId != null && PasswordVault.Exists(original);
            ForgetPassword.Visibility = original?.CredentialId != null ? Visibility.Visible : Visibility.Collapsed;
            SavePassword.IsChecked = savedPassword && original?.Auth == AuthMode.Password;
            AuthChoice.SelectedItem = original?.Auth switch
            {
                null or AuthMode.Ask => AskOnConnect,
                AuthMode.Password => ByPassword,
                AuthMode.PublicKey => ByKey,
                AuthMode.IntegratedKey => ByIntegratedKey,
                AuthMode.Interactive => ByPrompt,
                _ => Automatic
            };
            AuthChoice.SelectionChanged += (_, _) => UpdateAuth();
            SavePassword.Checked += (_, _) => { forgetRequested = false; UpdateAuth(); Secret.Focus(); };
            SavePassword.Unchecked += (_, _) => UpdateAuth();
            Secret.PasswordChanged += (_, _) =>
            {
                using var value = Secret.SecurePassword;
                PasswordPlaceholder.Visibility = value.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            foreach (var box in new[] { Host, Port, User, Identity })
                box.TextChanged += (_, _) => UpdateHint();
            UpdateAuth();
        }
        Loaded += (_, _) =>
        {
            if (BookmarkTab.IsSelected) Bookmarks.FocusList();
            else { ItemName.Focus(); ItemName.SelectAll(); }
        };
    }

    private AuthMode Authentication => AuthChoice.SelectedItem == ByPassword ? AuthMode.Password
        : AuthChoice.SelectedItem == ByIntegratedKey ? AuthMode.IntegratedKey
        : AuthChoice.SelectedItem == ByKey ? AuthMode.PublicKey
        : AuthChoice.SelectedItem == ByPrompt ? AuthMode.Interactive
        : AuthChoice.SelectedItem == AskOnConnect ? AuthMode.Ask : AuthMode.Auto;

    private bool SameEndpoint => original != null && Same(original.Host, Host.Text.Trim())
        && original.User == User.Text.Trim()
        && int.TryParse(Port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
        && original.Port == port;

    private bool CanKeepPassword => savedPassword && SameEndpoint;

    private void UpdateAuth()
    {
        bool password = Authentication == AuthMode.Password;
        PasswordFields.Visibility = password ? Visibility.Visible : Visibility.Collapsed;
        bool usesKey = Authentication is AuthMode.Auto or AuthMode.PublicKey or AuthMode.IntegratedKey or AuthMode.Ask;
        KeyFields.Visibility = usesKey || originalKey != null || !string.IsNullOrWhiteSpace(Identity.Text)
            ? Visibility.Visible : Visibility.Collapsed;
        KeyLabel.Text = Authentication == AuthMode.IntegratedKey ? "PEM 개인 키 (필수)" : usesKey ? "PEM 개인 키 (선택)" : "PEM 개인 키 (현재 인증 방식에서는 사용 안 함)";
        ForgetPassword.IsEnabled = SavePassword.IsChecked == true || (original?.CredentialId != null && !savedPassword && !forgetRequested);
        UserLabel.Text = password ? "사용자 이름 (필수)" : "사용자 이름 (선택)";
        if (!password || SavePassword.IsChecked != true) Secret.Clear();
        Error.Visibility = Visibility.Collapsed;
        UpdateHint();
    }

    private void UpdateHint()
    {
        bool changed = original != null && !SameEndpoint;
        Sftp.HideDialog.Visibility = changed ? Visibility.Collapsed : Visibility.Visible;
        Sftp.TargetHint.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        PasswordPlaceholder.Text = CanKeepPassword ? "비워 두면 저장된 비밀번호 유지" : "저장할 비밀번호 입력";
        AuthHint.Text = Authentication switch
        {
            AuthMode.Password when SavePassword.IsChecked != true =>
                "비밀번호를 저장하지 않고 접속할 때마다 입력합니다.",
            AuthMode.Password when savedPassword && !CanKeepPassword =>
                "접속 대상이 변경되었습니다. 이 계정에 사용할 비밀번호를 새로 입력하세요.",
            AuthMode.Password => "이 PC의 현재 Windows 계정에서만 저장한 비밀번호를 사용합니다.",
            AuthMode.Interactive => "접속한 서버의 요청에 따라 터미널에서 비밀번호나 인증 코드를 입력합니다.",
            _ when originalKey != null && Identity.Text == originalKey && !Profile.LocalKeyExists(originalKey) =>
                "기존 키를 찾을 수 없습니다. 경로를 유지하거나 다른 파일을 선택하세요.",
            AuthMode.IntegratedKey => "지정한 키로 직접 연결합니다. Linux 탭별 경로 조회를 지원하며 OpenSSH 설정과 에이전트는 사용하지 않습니다.",
            AuthMode.PublicKey => "공개 키로만 인증합니다. 파일을 지정하지 않으면 OpenSSH 기본 키와 SSH 에이전트를 사용합니다.",
            AuthMode.Ask => "연결할 때마다 인증 방식을 선택합니다. 개인 키를 지정해 두면 키 인증에 사용할 수 있습니다.",
            _ => "개인 키 파일의 경로만 저장합니다. 비워 두면 OpenSSH 기본 인증을 사용합니다."
        };
        if (original?.CredentialId != null && (Authentication != AuthMode.Password || forgetRequested ||
            (savedPassword && SavePassword.IsChecked != true)))
            AuthHint.Text += " 저장하면 기존 비밀번호가 삭제됩니다.";
        if (changed && original!.Sftp.HideDialog)
            AuthHint.Text += " 접속 대상이 바뀌므로 SFTP 업로드 창을 다시 표시합니다.";
    }

    // Caller owns the returned bytes and must zero them after use.
    internal static byte[] ReadPassword(PasswordBox box)
    {
        using var secure = box.SecurePassword;
        if (secure.Length == 0) return [];
        var chars = new char[secure.Length];
        IntPtr buffer = Marshal.SecureStringToGlobalAllocUnicode(secure);
        try
        {
            Marshal.Copy(buffer, chars, 0, chars.Length);
            return Encoding.UTF8.GetBytes(chars);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan()));
            Marshal.ZeroFreeGlobalAllocUnicode(buffer);
        }
    }

    private static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool Inside(string path, string? ancestor) => ancestor != null &&
        (Same(path, ancestor) || path.StartsWith(ancestor + "\\", StringComparison.OrdinalIgnoreCase));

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

    private void ClearKey(object sender, RoutedEventArgs e) => Identity.Clear();

    private void Forget(object sender, RoutedEventArgs e)
    {
        forgetRequested = true;
        SavePassword.IsChecked = false;
        UpdateAuth();
    }

    private void Reject(Control control, string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
        SettingsNavigation.FocusField(SettingsTabs, control);
        if (control is TextBox input) input.SelectAll();
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        string name = ItemName.Text.Trim();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase))
        {
            Reject(ItemName, "이름을 확인하세요. 예약된 이름, 경로 문자, 끝에 오는 마침표는 사용할 수 없습니다.");
            return;
        }
        if (ParentFolder.SelectedValue is not string parent || Inside(parent, originalPath))
        {
            Reject(ParentFolder, "이동할 수 있는 상위 폴더를 선택하세요.");
            return;
        }
        if (SettingsTabs.Visibility == Visibility.Collapsed)
        {
            string path = Path.Combine(parent, name);
            if (!Same(path, originalPath) && folders.Any(f => Same(f, path)))
            {
                Reject(ItemName, "이 위치에 같은 이름의 폴더가 있습니다.");
                return;
            }
            folderResult = (name, parent);
        }
        else
        {
            if (editStore != null && editStore.Profiles.Any(p => p != original &&
                Same(p.Folder, parent) && Same(p.Name, name)))
            {
                Reject(ItemName, "이 폴더에 같은 이름의 세션이 있습니다. 이름이나 상위 폴더를 변경하세요.");
                return;
            }
            if (!int.TryParse(Port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture,
                out int port) || port is < 1 or > 65535)
            {
                Reject(Port, "포트는 1~65535 사이의 숫자로 입력하세요.");
                return;
            }
            if (Authentication == AuthMode.Password && string.IsNullOrWhiteSpace(User.Text))
            {
                Reject(User, "비밀번호 인증에 사용할 사용자 이름을 입력하세요.");
                return;
            }
            string? key = string.IsNullOrWhiteSpace(Identity.Text) ? null : Identity.Text.Trim();
            if (Authentication == AuthMode.IntegratedKey && key == null)
            {
                Reject(Identity, "내장 SSH에 사용할 PEM 개인 키를 선택하세요.");
                return;
            }
            if (key != null && key != originalKey && !Profile.LocalKeyExists(key))
            {
                Reject(Identity, "로컬 드라이브에 있는 개인 키 파일의 전체 경로를 입력하거나 선택하세요.");
                return;
            }
            SftpSettings transfer;
            try { transfer = Sftp.ReadSettings() with { Bookmarks = Bookmarks.Snapshot() }; }
            catch (ArgumentException ex)
            {
                Reject(Sftp.InvalidField(ex), ex.Message);
                return;
            }
            var profile = new Profile(name, parent, ShellKind.Ssh, Host.Text.Trim(), port, User.Text.Trim(), key)
                { Auth = Authentication, Sftp = transfer };
            try { profile.Validate(); }
            catch (ArgumentException ex)
            {
                Reject(ex.Message.StartsWith("사용자", StringComparison.Ordinal) ? User : Host, ex.Message);
                return;
            }
            bool replacePassword = false;
            if (Authentication == AuthMode.Password && SavePassword.IsChecked == true)
            {
                using var value = Secret.SecurePassword;
                if (value.Length != 0)
                    replacePassword = true;
                else if (CanKeepPassword && PasswordVault.Exists(original!))
                    profile = profile with { CredentialId = original!.CredentialId };
                else
                {
                    Reject(Secret, "저장할 비밀번호를 입력하거나 저장 선택을 해제하세요.");
                    return;
                }
            }
            // A portable copy may have a credential reference unavailable on this PC.
            if (original?.CredentialId != null && profile.CredentialId == null && !replacePassword)
            {
                if (!savedPassword && !forgetRequested && Authentication == AuthMode.Password && profile.SameTarget(original))
                    profile = profile with { CredentialId = original.CredentialId };
                else if (MessageBox.Show(this, "이 설정을 저장하면 기존 비밀번호가 삭제됩니다. 계속하시겠습니까?",
                    "저장된 비밀번호 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                    != MessageBoxResult.Yes) return;
            }
            if (original != null) profile = profile with { Sftp = transfer.ForEdit(original, profile) };
            // Commit before closing. An unsuccessful write must leave the draft
            // available for correction, including values in the other tab.
            if (editStore != null)
            {
                byte[]? replacement = null;
                try
                {
                    if (replacePassword)
                    {
                        replacement = ReadPassword(Secret);
                        profile = editStore.SaveWithPassword(original, profile, replacement, appearance);
                    }
                    else editStore.SaveSession(original, profile, appearance);
                }
                catch (Exception ex) when (MainWindow.IsSettingsError(ex))
                {
                    Error.Text = $"세션을 저장하지 못했습니다. {ex.Message}";
                    Error.Visibility = Visibility.Visible;
                    return;
                }
                finally { if (replacement != null) CryptographicOperations.ZeroMemory(replacement); }
            }
            result = profile;
            connectAfterSave = sender == SaveAndConnect;
        }
        DialogResult = true;
    }
}
