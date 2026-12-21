using System.IO;
using System.Windows;
using System.Windows.Controls;
using RelayTerm;

internal static partial class TabTests
{
    private static void CheckArchiveControls()
    {
        var app = typeof(MainWindow).Assembly;
        var storeType = app.GetType("RelayTerm.SessionStore", true);
        var dialogType = app.GetType("RelayTerm.ArchiveDialog", true);
        string root = Directory.CreateTempSubdirectory("RelayTerm-ArchiveUI-").FullName;
        var store = storeType.GetConstructors(Flags).Single().Invoke([root, true, root]);
        storeType.GetMethod("Load", Flags).Invoke(store, [null]);
        var sample = new Profile("demo", "Lab", ShellKind.Ssh, "demo.invalid", 22, "test",
            Path.Combine(root, "fixture.pem")) { Auth = AuthMode.Password, CredentialId = Guid.NewGuid() };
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
