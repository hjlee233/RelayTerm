using System.Windows;
using System.Windows.Controls;

namespace RelayTerm;

internal partial class SftpEditor : UserControl
{
    private string originalUser = "";
    private SftpBookmark[] bookmarks = [];

    public SftpEditor()
    {
        InitializeComponent();
        UseSshAuth.Checked += (_, _) => SeparateAccount.Visibility = Visibility.Collapsed;
        UseSshAuth.Unchecked += (_, _) => SeparateAccount.Visibility = Visibility.Visible;
        Conflict.SelectionChanged += (_, _) => OverwriteHint.Visibility =
            Conflict.SelectedIndex == (int)SftpConflict.Replace ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void LoadSettings(SftpSettings settings)
    {
        Folder.Text = settings.Folder;
        SyncMode.SelectedIndex = (int)settings.PathSync;
        bookmarks = settings.Bookmarks;
        PreferCurrent.IsChecked = settings.PreferCurrent;
        HideDialog.IsChecked = settings.HideDialog;
        KeepAlive.IsChecked = settings.KeepAlive;
        UseSshAuth.IsChecked = settings.UseSshAuth;
        SeparateAccount.Visibility = settings.UseSshAuth ? Visibility.Collapsed : Visibility.Visible;
        Conflict.SelectedIndex = (int)settings.Conflict;
        User.Text = originalUser = settings.User;
    }

    internal SftpSettings ReadSettings()
    {
        bool useSsh = UseSshAuth.IsChecked == true;
        var settings = new SftpSettings(Folder.Text, PreferCurrent.IsChecked == true,
            HideDialog.Visibility == Visibility.Visible && HideDialog.IsChecked == true, KeepAlive.IsChecked == true, useSsh,
            (SftpConflict)Conflict.SelectedIndex, useSsh ? originalUser : User.Text.Trim())
            { PathSync = (PathSyncMode)SyncMode.SelectedIndex, Bookmarks = bookmarks };
        settings.Validate();
        return settings;
    }

    internal Control InvalidField(ArgumentException ex)
    {
        if (Conflict.SelectedIndex == -1) return Conflict;
        return UseSshAuth.IsChecked != true && (ex.ParamName == nameof(SftpSettings.User) || ex.Message.Contains("사용자"))
            ? User : Folder;
    }

    internal static string ConflictName(SftpConflict conflict) => conflict switch
    {
        SftpConflict.Skip => "건너뛰기",
        SftpConflict.Replace => "확인 없이 덮어쓰기",
        _ => "매번 확인"
    };
}
