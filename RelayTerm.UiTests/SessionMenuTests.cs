using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RelayTerm;

internal static partial class TabTests
{
    private static void CaptureSettings(FrameworkElement content, string name)
    {
        var directory = Environment.GetEnvironmentVariable("RELAYTERM_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        content.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),
            (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(content);
        SavePng(image, Path.Combine(directory, name + ".png"));
    }

    private static MenuItem[] SessionActions(ContextMenu menu, string scenario, bool multiple = false)
    {
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        var visible = menu.Items.Cast<Control>().Where(i => i.Visibility == Visibility.Visible).ToArray();
        string[] labels = multiple
            ? ["각각 새 탭에서 연결", "일괄 설정…", "터미널 일괄 꾸미기…", "선택 항목 내보내기…"]
            : ["새 탭에서 연결", "세션 설정…", "터미널 꾸미기…", null, "호스트 복사", "세션 내보내기…", null, "삭제…"];
        Check(visible.Length == labels.Length && visible.Zip(labels).All(pair => pair.Second == null
            ? pair.First is Separator
            : pair.First is MenuItem { IsEnabled: true, Header: string label } &&
              (multiple ? label.Contains(pair.Second) : label == pair.Second)), scenario + " menu order and separators");
        var actions = visible.OfType<MenuItem>().ToArray();
        Check(actions[0].InputGestureText == "Enter" && actions[1].InputGestureText == "F2" &&
              (multiple || actions[^1].InputGestureText == "Delete"), scenario + " menu shortcuts");
        return actions;
    }

    private static void CheckSessionMenus(object store, string file)
    {
        var plain = new Profile("plain", "Lab", ShellKind.Ssh, "plain.invalid", 2222, "tester")
            { Sftp = new SftpSettings("~/original") };
        var key = plain with { Name = "key", Host = "key.invalid", Auth = AuthMode.PublicKey,
            Identity = Path.Combine(AppContext.BaseDirectory, "fixture.pem") };
        var profiles = store.GetType().GetProperty("Profiles");
        var folders = store.GetType().GetProperty("Folders");
        profiles.SetValue(store, Array.Empty<Profile>());
        folders.SetValue(store, Array.Empty<string>());
        Call("FillTree", new object[] { null });
        Check(Find<TextBlock>("EmptyList").IsVisible && Find<TextBlock>("EmptyList").Text.Contains(".relayterm"),
            "empty list explains how to import a RelayTerm file");
        profiles.SetValue(store, new[] { plain, key });
        folders.SetValue(store, new[] { "Lab" });
        Call("FillTree", plain);
        var tree = Find<TreeView>("Sessions");
        var lab = (TreeViewItem)tree.Items[0];
        var first = (TreeViewItem)lab.Items[0];
        var second = (TreeViewItem)lab.Items[1];
        SessionActions(first.ContextMenu, "plain session");
        Check(Find<MenuItem>("ChooseAuthMenu").IsEnabled && Find<MenuItem>("EditSelectionMenu").IsEnabled,
            "single selection supports a one-time authentication choice and session settings");
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RELAYTERM_CAPTURE_DIR")))
        {
            window.UpdateLayout();
            first.ContextMenu.PlacementTarget = first;
            first.ContextMenu.IsOpen = true;
            try
            {
                window.Dispatcher.Invoke(() => CaptureSettings(first.ContextMenu, "SessionMenu"),
                    DispatcherPriority.ContextIdle);
            }
            finally { first.ContextMenu.IsOpen = false; }
        }
        second.IsSelected = true;
        SessionActions(second.ContextMenu, "key session");
        // Build menus directly so no credential is ever looked up in the user's vault.
        foreach (var sample in new[] { plain, key })
        {
            var password = sample with { Auth = AuthMode.Password, CredentialId = Guid.NewGuid() };
            SessionActions((ContextMenu)Call("SessionMenu", new TreeViewItem { Tag = password }), sample.Name + " with saved password");
        }

        first.IsSelected = true;
        Call("PickSession", second, ModifierKeys.Control);
        SessionActions(first.ContextMenu, "multiple sessions", multiple: true);
        Check(!Find<MenuItem>("ChooseAuthMenu").IsEnabled && !Find<MenuItem>("EditSelectionMenu").IsEnabled,
            "multiple selection disables single-target actions");
        Call("PickSession", second, ModifierKeys.Control);
        var edit = SessionActions(first.ContextMenu, "back to single session")[1];
        // Simulate the store changing under an already-created tree and context menu.
        var original = plain;
        plain = plain with { Sftp = new SftpSettings("~/after-upload", HideDialog: true) };
        profiles.SetValue(store, new[] { plain, key });
        Call("SyncSessionRow", original, plain);
        Check(Equals(first.Tag, plain) && ((List<Profile>)Field(window, "matches"))[0] == plain &&
            ((List<Profile>)Call("SelectedProfiles")).SequenceEqual(new[] { plain }),
            "saved upload preferences refresh the selected row and search result in place");
        store.GetType().GetMethod("ArchiveScope", Flags).Invoke(store, [new[] { (Profile)first.Tag }, Array.Empty<string>()]);
        lab.IsSelected = true;
        Check(((List<Profile>)Call("SelectedProfiles")).SequenceEqual(new[] { plain, key }),
            "folder selection uses the updated profile exactly once after upload");
        first.IsSelected = true;
        var before = File.ReadAllBytes(file);
        var inspect = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
            try
            {
                var host = (TextBox)dialog.FindName("Host");
                var tabs = (TabControl)dialog.FindName("SettingsTabs");
                Check(dialog.Title == "세션 설정" && tabs.SelectedItem == dialog.FindName("SshTab") &&
                      host.IsVisible && host.Text == plain.Host, "settings menu opens the selected SSH profile");
                CaptureSettings((FrameworkElement)dialog.Content, "SshSettings");
                host.Text = "changed.invalid";
                tabs.SelectedItem = dialog.FindName("SftpTab");
                dialog.UpdateLayout();
                var editor = (UserControl)dialog.FindName("Sftp");
                var folder = (TextBox)editor.FindName("Folder");
                Check(folder.IsVisible && folder.Text == plain.Sftp.Folder && !host.IsVisible,
                    "SFTP tab displays the same profile's upload settings");
                var hide = (CheckBox)editor.FindName("HideDialog");
                Check(!hide.IsVisible && ((TextBlock)editor.FindName("TargetHint")).IsVisible,
                    "changing SSH host replaces automatic mode with a notice");
                host.Text = plain.Host;
                Check(hide.Visibility == Visibility.Visible && hide.IsChecked == true,
                    "undoing the host change restores the original upload preference");
                host.Text = "changed.invalid";
                CaptureSettings((FrameworkElement)dialog.Content, "SftpSettings");
                folder.Text = "~/changed";
                var name = (TextBox)dialog.FindName("ItemName");
                var save = (Button)dialog.FindName("Save");
                var error = (TextBlock)dialog.FindName("Error");
                name.Text = key.Name.ToUpperInvariant();
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.IsVisible && error.Text.Contains("같은 이름") && host.Text == "changed.invalid" &&
                    folder.Text == "~/changed", "duplicate name leaves SSH and SFTP edits available");
                name.Text = "unique";
                using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.IsVisible && error.Text.Contains("저장하지 못했습니다") && name.Text == "unique" &&
                    folder.Text == "~/changed", "write failure keeps settings open for retry");
            }
            finally { if (dialog.IsVisible) dialog.DialogResult = false; }
        }, DispatcherPriority.Background);
        edit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(inspect.Task.IsCompleted, "session settings opened modally");
        inspect.Task.GetAwaiter().GetResult();
        Check(((IEnumerable<Profile>)profiles.GetValue(store)).SequenceEqual(new[] { plain, key }) &&
              ((IEnumerable<string>)folders.GetValue(store)).SequenceEqual(new[] { "Lab" }) &&
              before.SequenceEqual(File.ReadAllBytes(file)) && tree.SelectedItem == first && Headers.Length == 0,
              "cancel preserves both profiles, folders, saved data, selection and tabs");

        var search = Find<TextBox>("Search");
        Call("PickSession", second, ModifierKeys.Control);
        search.Text = "plain.invalid";
        search.Text = "not-found";
        search.Clear();
        Check(((List<Profile>)Call("SelectedProfiles")).SequenceEqual(new[] { plain, key }),
            "clearing search restores the original multi-selection");
        lab = (TreeViewItem)tree.Items[0];
        lab.IsSelected = true;
        lab.IsExpanded = false;
        search.Text = "plain";
        Check(((TreeViewItem)tree.Items[0]).IsExpanded, "filter expands a collapsed matching folder");
        search.Clear();
        lab = (TreeViewItem)tree.Items[0];
        Check(!lab.IsExpanded && lab.IsSelected, "clearing search restores collapsed and selected folder");
        lab.IsExpanded = true;

        var login = (Window)typeof(MainWindow).Assembly.GetType("RelayTerm.LoginDialog", true)
            .GetConstructors(Flags).Single().Invoke(new object[] { window, key with { Auth = AuthMode.IntegratedKey }, true, null });
        try
        {
            var choice = (ComboBox)login.FindName("Choice");
            var secret = (PasswordBox)login.FindName("Secret");
            var rememberSecret = (CheckBox)login.FindName("SavePassword");
            Check(choice.SelectedItem == login.FindName("IntegratedKey") &&
                rememberSecret.Visibility == Visibility.Collapsed &&
                ((StackPanel)login.FindName("PasswordFields")).Visibility == Visibility.Visible,
                "PEM passphrase is prompted without a password storage checkbox");
            secret.Password = "test-only";
            choice.SelectedIndex = (int)AuthMode.Password;
            using var cleared = secret.SecurePassword;
            Check(cleared.Length == 0 && rememberSecret.Visibility == Visibility.Visible,
                "switching authentication never passes the key passphrase to password login");
            var remember = (CheckBox)login.FindName("Remember");
            rememberSecret.IsChecked = true;
            Check(remember.IsChecked == true && !remember.IsEnabled, "saving a password also retains the account");
            rememberSecret.IsChecked = false;
            Check(remember.IsEnabled && remember.IsChecked == false, "undo password save restores one-time login");
            remember.IsChecked = true;
            rememberSecret.IsChecked = true;
            choice.SelectedItem = login.FindName("IntegratedKey");
            Check(rememberSecret.IsChecked == false && remember.IsEnabled && remember.IsChecked == true,
                "changing authentication preserves an explicit choice to remember the account");
        }
        finally { login.Close(); }

        // Exercise the dialog result in isolation so SaveAndConnect never initiates a connection.
        var type = typeof(MainWindow).Assembly.GetType("RelayTerm.SessionDialog", true);
        foreach (var action in new[] { "Save", "SaveAndConnect" })
        {
            var dialog = (Window)type.GetConstructors(Flags).Single().Invoke(
                new object[] { window, new[] { "Lab" }, "Lab", key, false, null });
            var save = window.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    if (action == "SaveAndConnect")
                    {
                        ((ComboBox)dialog.FindName("AuthChoice")).SelectedItem = dialog.FindName("ByIntegratedKey");
                        Check(((StackPanel)dialog.FindName("KeyFields")).IsVisible &&
                            !((StackPanel)dialog.FindName("PasswordFields")).IsVisible,
                            "built-in key mode retains PEM controls and hides password storage");
                    }
                    ((TextBox)dialog.FindName("Port")).Text = "invalid";
                    var sftp = (TabItem)dialog.FindName("SftpTab");
                    sftp.IsSelected = true;
                    var editor = (UserControl)dialog.FindName("Sftp");
                    ((TextBox)editor.FindName("Folder")).Text = "~/upload";
                    var button = (Button)dialog.FindName(action);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(((TabItem)dialog.FindName("SshTab")).IsSelected, "invalid port selects SSH settings");
                    ((TextBox)dialog.FindName("Port")).Text = "2233";
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.DialogResult = false; }
            }, DispatcherPriority.Background);
            var accepted = dialog.ShowDialog();
            save.Task.GetAwaiter().GetResult();
            Check(accepted == true && Field(dialog, "result") is Profile saved && saved.Port == 2233 &&
                saved.Sftp.Folder == "~/upload" && saved.Identity == key.Identity &&
                saved.Auth == (action == "Save" ? AuthMode.PublicKey : AuthMode.IntegratedKey) &&
                (bool)Field(dialog, "connectAfterSave") == (action == "SaveAndConnect"),
                action + " applies SSH and SFTP together and preserves the existing key");
        }
    }
}
