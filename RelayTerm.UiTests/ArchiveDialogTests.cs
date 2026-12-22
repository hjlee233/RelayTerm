using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using RelayTerm;

internal static partial class TabTests
{
    // Cancel only import pickers owned by this test window. Never choose a real user file.
    private static string ImportPickerTitle(Control control, RoutedEvent click)
    {
        var owner = new WindowInteropHelper(window).Handle;
        uint thread = GetWindowThreadProcessId(owner, out uint process);
        if (process != Environment.ProcessId) throw new InvalidOperationException("Invalid test window");
        using var stop = new CancellationTokenSource();
        string title = "";
        var responder = Task.Run(() =>
        {
            var text = new StringBuilder(128);
            while (!stop.Token.WaitHandle.WaitOne(50))
                EnumThreadWindows(thread, (dialog, _) =>
                {
                    if (GetWindow(dialog, 4) != owner) return true;
                    GetWindowText(dialog, text, text.Capacity);
                    if (!text.ToString().Contains("가져오기")) return true;
                    title = text.ToString();
                    PostMessageW(dialog, 0x0010, 0, 0); // WM_CLOSE
                    return false;
                }, 0);
        });
        try { control.RaiseEvent(new RoutedEventArgs(click)); }
        finally { stop.Cancel(); responder.Wait(); }
        return title;
    }

    private static void CheckArchiveControls()
    {
        var menu = (MenuItem)Find<MenuItem>("ExportPicked").Parent;
        MenuItem Item(string header) => menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, header));
        var button = Find<Button>("ImportItem");
        Check(button.ToolTip.ToString().Contains(".relayterm") &&
              ImportPickerTitle(button, Button.ClickEvent) == "세션 파일 가져오기",
              "session toolbar opens RelayTerm archive picker");
        Check(ImportPickerTitle(Item("세션 파일 가져오기…"), MenuItem.ClickEvent) == "세션 파일 가져오기",
              "session file menu opens the same archive picker");
        Check(ImportPickerTitle(Item("외부 설정 가져오기…"), MenuItem.ClickEvent).StartsWith("외부 설정 가져오기"),
              "external settings menu keeps INI folder picker");

        var app = typeof(MainWindow).Assembly;
        var storeType = app.GetType("RelayTerm.SessionStore", true);
        var dialogType = app.GetType("RelayTerm.ArchiveDialog", true);
        string root = Directory.CreateTempSubdirectory("RelayTerm-ArchiveUI-").FullName;
        var store = storeType.GetConstructors(Flags).Single().Invoke([root, true, root]);
        storeType.GetMethod("Load", Flags).Invoke(store, [null]);
        var sample = new Profile("demo", "Lab", ShellKind.Ssh, "demo.invalid", 22, "test",
            Path.Combine(root, "fixture.pem")) { Auth = AuthMode.Password, CredentialId = Guid.NewGuid() };
        var incoming = new Catalog([new Profile("demo", "Lab", ShellKind.Ssh, "other.invalid", 2222, "test")], []);
        var preview = (Window)app.GetType("RelayTerm.ImportDialog", true).GetConstructors(Flags).Single().Invoke(
            [root, new[] { sample with { Sftp = new SftpSettings("~/demo") } }, incoming]);
        try
        {
            var add = (RadioButton)preview.FindName("Add");
            var apply = (Button)preview.FindName("Apply");
            Check(add.IsChecked == true && Equals(apply.Content, "가져오기"), "external import keeps add-only default");
            ((RadioButton)preview.FindName("Update")).IsChecked = true;
            var surface = (FrameworkElement)preview.Content;
            surface.Measure(new Size(636, 584));
            surface.Arrange(new Rect(0, 0, 636, 584));
            CaptureSettings(surface, "ExternalImport");
            string text = ((TextBlock)preview.FindName("Description")).Text;
            string conflict = (string)((ListBox)preview.FindName("ConflictItems")).Items[0];
            Check(conflict.Contains("test@demo.invalid:22") && conflict.Contains("test@other.invalid:2222") &&
                  text.Contains("비밀번호 연결 삭제 1개") && text.Contains("PEM 연결 해제 1개") &&
                  text.Contains("SFTP 설정 초기화 1개") && Equals(apply.Content, "업데이트 확인…"),
                  "external update preview compares targets and warns of credentials and SFTP reset");
        }
        finally { preview.Close(); }
        storeType.GetProperty("Profiles").SetValue(store, new[] { sample });
        storeType.GetProperty("Folders").SetValue(store, new[] { "Lab", @"Lab\Empty" });
        var dialog = (Window)dialogType.GetConstructors(Flags).Single().Invoke(
            [store, Array.Empty<Profile>(), new[] { "Lab" }, "Export", null]);
        T Control<T>(string name) => (T)dialog.FindName(name);
        try
        {
            var passwords = Control<CheckBox>("Passwords");
            var keys = Control<CheckBox>("Keys");
            var encrypt = Control<CheckBox>("Encrypt");
            Check(passwords.IsChecked == false && keys.IsChecked == false && encrypt.IsEnabled &&
                  Control<TextBlock>("Preview").Text.Contains(@"Lab\Empty") &&
                  Control<StackPanel>("PasswordFields").Visibility == Visibility.Collapsed,
                  "archive defaults omit credentials and show empty subfolders");
            passwords.IsChecked = true;
            Check(encrypt.IsChecked == true && !encrypt.IsEnabled &&
                  Control<StackPanel>("PasswordFields").Visibility == Visibility.Visible,
                  "saved passwords force archive encryption");
            keys.IsChecked = true;
            passwords.IsChecked = false;
            Check(encrypt.IsChecked == true && !encrypt.IsEnabled &&
                  Control<ScrollViewer>("KeyList").Visibility == Visibility.Visible &&
                  Control<TextBlock>("Paths").Text == sample.Identity, "PEM inclusion requires encryption and shows source paths");
            var secret = Control<PasswordBox>("Secret");
            secret.Password = "test-only-phrase";
            Control<PasswordBox>("Again").Password = "not-the-same";
            Control<Button>("Apply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Control<TextBlock>("Error").Text.Contains("일치하지"), "mismatched passphrase blocked before saving");
            keys.IsChecked = false;
            encrypt.IsChecked = false;
            using var cleared = secret.SecurePassword;
            Check(cleared.Length == 0 && encrypt.IsEnabled, "turning off encryption clears the passphrase");
        }
        finally
        {
            dialog.Close();
            File.Delete(Path.Combine(root, "RelayTerm.json"));
            Directory.Delete(root);
        }
    }
}
