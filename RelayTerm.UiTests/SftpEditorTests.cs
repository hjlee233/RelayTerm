using System.Windows;
using System.Windows.Controls;
using RelayTerm;

internal static partial class TabTests
{
    private static void CheckSftpEditors(object store)
    {
        var sample = new Profile("sample", "Lab", ShellKind.Ssh, "demo.invalid", 22, "tester")
        {
            Sftp = new SftpSettings("~/incoming", true, true, true, false, SftpConflict.Skip, "transfer")
        };
        static Window Create(string name, params object[] args) =>
            (Window)typeof(MainWindow).Assembly.GetType("RelayTerm." + name, true)
                .GetConstructors(Flags).Single().Invoke(args);
        var single = Create("SessionDialog", window, new[] { "Lab" }, "Lab", sample, false, null);
        var other = sample with { Name = "second", Sftp = new SftpSettings() };
        var batch = Create("BatchAuthDialog", window, store, new[] { sample, other }, "Lab");
        try
        {
            foreach (var dialog in new[] { single, batch })
            {
                bool multiple = dialog == batch;
                var content = (FrameworkElement)dialog.Content;
                content.Measure(new Size(660, 660));
                content.Arrange(new Rect(0, 0, 660, 660));
                var tabs = (TabControl)dialog.FindName("SettingsTabs");
                var ssh = (TabItem)dialog.FindName("SshTab");
                var choice = (TabItem)dialog.FindName("SftpTab");
                Check(tabs.Items.Count == (multiple ? 3 : 4) && tabs.Items[^1] == dialog.FindName("AppearanceTab") && tabs.Items[0] == ssh && tabs.Items[1] == choice &&
                    ssh.IsSelected && tabs.SelectedItem == ssh, dialog.Title + " starts on the SSH settings tab");
                choice.IsSelected = true;
                if (multiple)
                {
                    CheckBatchSftp(batch, choice, ssh, sample, other);
                    continue;
                }
                var editor = (UserControl)dialog.FindName("Sftp");
                T Control<T>(string name) => (T)editor.FindName(name);
                var folder = Control<TextBox>("Folder");
                Check(choice.IsSelected && tabs.SelectedItem == choice && folder.Text == "~/incoming" &&
                    Control<CheckBox>("HideDialog").IsChecked == true && Control<CheckBox>("KeepAlive").IsChecked == true &&
                    Control<TextBox>("User").Text == "transfer" && Control<ComboBox>("Conflict").SelectedIndex == 1,
                    dialog.Title + " loads saved SFTP settings");
                folder.Text = "../invalid";
                ssh.IsSelected = true;
                var action = (Button)dialog.FindName("Save");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(((TextBlock)dialog.FindName("Error")).Visibility == Visibility.Visible && choice.IsSelected,
                    dialog.Title + " returns to SFTP tab for an unsafe path");
                folder.Text = "/test/한글 폴더";
                Control<ComboBox>("Conflict").SelectedIndex = 2;
                Control<CheckBox>("UseSshAuth").IsChecked = true;
                Check(Control<TextBlock>("OverwriteHint").Visibility == Visibility.Visible &&
                    Control<StackPanel>("SeparateAccount").Visibility == Visibility.Collapsed,
                    dialog.Title + " warns on overwrite and switches authentication");
                var session = (SessionDialog)dialog;
                Control<ComboBox>("SyncMode").SelectedIndex = 2;
                Check(session.Sftp.ReadSettings().PathSync == PathSyncMode.Both, "SFTP editor reads both directions");
                session.BookmarkTab.IsSelected = true;
                var marks = session.Bookmarks;
                marks.LoadItems([new("첫 번째", "/one"), new("두 번째", "/two")]);
                marks.Down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(marks.Snapshot().Select(b => b.Path).SequenceEqual(new[] { "/two", "/one" }) &&
                    marks.Up.IsEnabled && !marks.Down.IsEnabled, "Bookmark editor reorders and keeps selection");
                marks.Remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(marks.Snapshot().Single().Path == "/two" && sample.Sftp.Bookmarks.Length == 0,
                    "Bookmark editor deletes from draft only");
            }
        }
        finally { single.Close(); batch.Close(); }
    }

    private static void CheckBatchSftp(Window dialog, TabItem sftp, TabItem ssh, Profile sample, Profile other)
    {
        T Get<T>(string name) => (T)dialog.FindName(name);
        void Click(string name) => Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var review = Get<Button>("Review");
        var folder = Get<TextBox>("SftpFolder");
        Check(!review.IsEnabled && sftp.IsSelected &&
            new[] { "FolderChoice", "PathChoice", "DialogChoice", "ConflictChoice", "ConnectionChoice",
                "SftpAuthChoice", "SftpUserChoice" }.All(n => Get<ComboBox>(n).SelectedIndex == 0),
            "all SFTP batch fields preserve mixed session values by default");
        Get<ComboBox>("DialogChoice").SelectedIndex = 2;
        CaptureSettings((FrameworkElement)dialog.Content, "BatchSftp");
        Check(review.IsEnabled, "one SFTP choice enables review");
        Click("Review");
        var changes = Field(dialog, "reviewed");
        Profile Preview(Profile profile) => (Profile)changes.GetType().GetMethod("Preview", Flags).Invoke(changes, [profile]);
        Check(Preview(sample) == sample && Preview(other) == (other with { Sftp = other.Sftp with { HideDialog = true } }) &&
            !Get<TextBlock>("Summary").Text.Contains("기본 서버 폴더"), "visibility-only review preserves paths and users");
        Click("Back");
        Get<ComboBox>("DialogChoice").SelectedIndex = 0;
        Check(!review.IsEnabled, "reverting the last SFTP change disables review");
        Get<ComboBox>("FolderChoice").SelectedIndex = 1;
        folder.Text = "../invalid";
        ssh.IsSelected = true;
        Click("Review");
        Check(Get<TextBlock>("Error").Visibility == Visibility.Visible && sftp.IsSelected,
            "invalid batch folder returns to SFTP tab");
        folder.Text = "/test/한글 폴더";
        Get<ComboBox>("SftpUserChoice").SelectedIndex = 1;
        Get<TextBox>("SftpUser").Text = "-invalid";
        Click("Review");
        Check(Get<TextBlock>("Error").Visibility == Visibility.Visible, "invalid SFTP batch user blocked");
        Get<ComboBox>("SftpAuthChoice").SelectedIndex = 1;
        Check(!Get<ComboBox>("SftpUserChoice").IsEnabled && Get<ComboBox>("SftpUserChoice").SelectedIndex == 0,
            "SSH reuse clears pending separate SFTP user edits");
        Get<ComboBox>("ConflictChoice").SelectedIndex = 3;
        Click("Review");
        string summary = Get<TextBlock>("Summary").Text;
        Check(summary.Contains("/test/한글 폴더") && summary.Contains("덮어쓰기") &&
            Get<Border>("WarningPanel").Visibility == Visibility.Visible &&
            Get<Button>("Save").Visibility == Visibility.Visible, "SFTP-only batch review warns before overwrite");
    }
}
