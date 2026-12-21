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
        var batch = Create("BatchAuthDialog", window, store, new[] { sample, sample with { Name = "second" } }, "Lab");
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
                Check(tabs.Items.Count == 2 && tabs.Items[0] == ssh && tabs.Items[1] == choice &&
                    ssh.IsSelected && tabs.SelectedItem == ssh, dialog.Title + " starts on the SSH settings tab");
                choice.IsSelected = true;
                if (multiple)
                {
                    var enable = (CheckBox)dialog.FindName("ApplySftp");
                    Check(enable.IsChecked != true && !((Button)dialog.FindName("Review")).IsEnabled,
                        "SFTP bulk edit is opt-in");
                    enable.IsChecked = true;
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
                var action = (Button)dialog.FindName(multiple ? "Review" : "Save");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(((TextBlock)dialog.FindName("Error")).Visibility == Visibility.Visible && choice.IsSelected,
                    dialog.Title + " returns to SFTP tab for an unsafe path");
                folder.Text = "/test/한글 폴더";
                Control<ComboBox>("Conflict").SelectedIndex = 2;
                Control<CheckBox>("UseSshAuth").IsChecked = true;
                Check(Control<TextBlock>("OverwriteHint").Visibility == Visibility.Visible &&
                    Control<StackPanel>("SeparateAccount").Visibility == Visibility.Collapsed,
                    dialog.Title + " warns on overwrite and switches authentication");
                if (multiple)
                {
                    action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    string summary = ((TextBlock)dialog.FindName("Summary")).Text;
                    Check(summary.Contains("/test/한글 폴더") && summary.Contains("덮어쓰기") &&
                        ((Button)dialog.FindName("Save")).Visibility == Visibility.Visible, "SFTP-only batch review");
                }
            }
        }
        finally { single.Close(); batch.Close(); }
    }
}
