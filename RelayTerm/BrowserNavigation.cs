using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace RelayTerm;

internal partial class SftpBrowserPane
{
    internal Action<SftpSettings>? SaveNavigation { get; set; }
    internal Action? ManageBookmarks { get; set; }
    internal Func<bool>? CurrentTab { get; set; }
    private bool FollowsShell => Profile.Sftp.PathSync is PathSyncMode.SshToSftp or PathSyncMode.Both;
    private bool SendsToShell => Profile.Sftp.PathSync is PathSyncMode.SftpToSsh or PathSyncMode.Both;
    private static readonly (PathSyncMode Mode, string Label, string Hint)[] Modes =
    [
        (PathSyncMode.Both, "양방향 동기화", "SSH와 SFTP에서 이동한 폴더를 서로 따라갑니다."),
        (PathSyncMode.SshToSftp, "SSH → SFTP", "터미널에서 이동한 폴더를 SFTP가 따라갑니다."),
        (PathSyncMode.SftpToSsh, "SFTP → SSH", "SFTP에서 직접 이동하면 이 탭의 셸도 이동합니다."),
        (PathSyncMode.Off, "동기화 안 함", "SSH와 SFTP에서 각각 독립적으로 이동합니다.")
    ];

    internal void ApplyNavigation(Profile updated)
    {
        bool previous = FollowsShell;
        Profile = updated;
        UpdateNavigation();
        if (!shown || previous == FollowsShell) return;
        lastShell = null;
        if (FollowsShell) Track();
        else { follower.Stop(); followOnce = false; }
    }

    private void UpdateNavigation()
    {
        var mode = Modes.Single(item => item.Mode == Profile.Sftp.PathSync);
        Follow.Content = mode.Label + " ▾";
        Follow.ToolTip = mode.Hint;
        string user = listedUser.Length == 0 ? Profile.User : listedUser;
        BookmarkButton.ToolTip = $"{tabLabel}  ·  {user}@{Profile.Host}:{Profile.Port}";
        UpdateStar();
    }

    private void UpdateStar()
    {
        Star.IsEnabled = CanSelect && directory == PathBox.Text && RemoteDirectory.SafePath(PathBox.Text);
        var mark = Profile.Sftp.Bookmarks.FirstOrDefault(item => item.Path == PathBox.Text);
        Star.Content = mark == null ? "☆" : "★";
        Star.SetResourceReference(Control.ForegroundProperty, mark == null ? "BookmarkEmpty" : "BookmarkFilled");
        Star.ToolTip = mark == null ? "현재 폴더를 북마크에 추가" : $"북마크 삭제 · {mark.Name}";
    }

    private void SavePreferences(SftpSettings settings)
    {
        if (!shown || disposed || operation != null || CurrentTab?.Invoke() == false) return;
        try
        {
            settings.Validate();
            if (SaveNavigation != null) SaveNavigation(settings);
            else ApplyNavigation(Profile with { Sftp = settings });
        }
        catch (Exception ex) when (MainWindow.IsSettingsError(ex)) { Message(ex.Message, true); }
    }

    private static MenuItem Choice(object label, string hint, Action action)
    {
        var item = new MenuItem { Header = label, ToolTip = hint };
        item.Click += (_, _) => action();
        return item;
    }

    private static void ShowMenu(Button owner, ContextMenu menu)
    {
        menu.PlacementTarget = owner;
        menu.Placement = PlacementMode.Bottom;
        menu.MaxHeight = Math.Min(490, SystemParameters.WorkArea.Height * .8);
        owner.ContextMenu = menu;
        menu.Closed += (_, _) => { if (owner.ContextMenu == menu) owner.ContextMenu = null; };
        menu.IsOpen = true;
    }

    private void FollowClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var (mode, label, hint) in Modes)
        {
            var item = Choice(label, hint, () => SavePreferences(Profile.Sftp with { PathSync = mode }));
            item.IsChecked = mode == Profile.Sftp.PathSync;
            menu.Items.Add(item);
        }
        ShowMenu(Follow, menu);
    }

    private void SyncClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Choice("터미널 경로로 SFTP 이동", "현재 SSH 탭의 경로를 다시 확인합니다.", () =>
        {
            if (!shown || disposed || operation != null) return;
            lastShell = null;
            Track(!FollowsShell);
        }));
        var send = Choice("SFTP 경로로 터미널 이동", "현재 폴더로 이동하는 cd 명령을 이 탭에만 보냅니다.", SendOnce);
        send.IsEnabled = directory != null;
        menu.Items.Add(send);
        ShowMenu(SyncNow, menu);
    }

    // A modal dialog pumps the dispatcher. Defer a shell-driven listing until
    // the edit is saved so a background refresh cannot discard the user's draft.
    private bool ShowBookmarkDialog(Window dialog)
    {
        choosingTarget = true;
        try { return dialog.ShowDialog() == true; }
        finally
        {
            choosingTarget = false;
            if (pending != null) _ = Dispatcher.InvokeAsync(RunNext);
        }
    }

    private void EditBookmark(object sender, RoutedEventArgs e)
    {
        if (!Star.IsEnabled || directory == null) return;
        var marks = Profile.Sftp.Bookmarks.ToList();
        int index = marks.FindIndex(m => m.Path == directory);
        if (index >= 0) marks.RemoveAt(index);
        else
        {
            var dialog = new BookmarkDialog(DialogOwner, marks, index, directory);
            if (!ShowBookmarkDialog(dialog) || dialog.Result == null) return;
            marks.Add(dialog.Result);
        }
        SavePreferences(Profile.Sftp with { Bookmarks = [.. marks] });
    }

    private void OpenBookmarks(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Template = (ControlTemplate)FindResource("BookmarkMenu") };
        foreach (var mark in Profile.Sftp.Bookmarks)
        {
            var header = new StackPanel { MaxWidth = 330 };
            header.Children.Add(new TextBlock { Text = mark.Name, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis });
            header.Children.Add(new TextBlock { Text = mark.Path, FontSize = 12, Opacity = .85,
                TextTrimming = TextTrimming.CharacterEllipsis });
            var item = Choice(header, mark.Path, () => Browse(mark.Path));
            item.IsChecked = mark.Path == directory;
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "☆ 버튼으로 현재 폴더 추가", IsEnabled = false });
        menu.Items.Add(new Separator());
        menu.Items.Add(Choice("북마크 관리…", "이 세션의 북마크 편집 및 순서 변경", () =>
        {
            if (ManageBookmarks != null) ManageBookmarks();
            else EditTemporaryBookmarks();
        }));
        ShowMenu(BookmarkButton, menu);
    }

    private void EditTemporaryBookmarks()
    {
        var editor = new BookmarkEditor();
        editor.LoadItems(Profile.Sftp.Bookmarks);
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = new Window { Owner = DialogOwner, Content = panel, Width = 440, SizeToContent = SizeToContent.Height,
            Title = "북마크 관리 · 이 탭에서만 유지", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Background = Background, Foreground = Foreground };
        panel.Children.Add(editor);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { IsCancel = true, Content = "취소" });
        var ok = new Button { Content = "적용", Style = (Style)FindResource("Accent") };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        if (ShowBookmarkDialog(dialog)) SavePreferences(Profile.Sftp with { Bookmarks = editor.Snapshot() });
    }
}
