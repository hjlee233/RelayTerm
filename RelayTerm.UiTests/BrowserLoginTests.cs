using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckBrowserLogin()
    {
        var app = typeof(MainWindow).Assembly;
        var type = app.GetType("RelayTerm.SftpSession", true);
        var connect = app.GetType("RelayTerm.BrowserLogin", true).GetMethod("ConnectAsync");
        using var transfer = (IDisposable)Activator.CreateInstance(type);
        using var browser = (IDisposable)Activator.CreateInstance(type);
        var ssh = new Profile("Lab", "", ShellKind.Ssh, "demo.invalid", 22, "shell");
        var separate = ssh with { Sftp = new SftpSettings(UseSshAuth: false, User: "files") };
        type.GetMethod("RememberLogin").Invoke(transfer, new object[] { ssh, new byte[] { 1, 2, 3 } });
        type.GetMethod("CopyLoginTo", Flags).Invoke(transfer, new object[] { browser });
        var copy = (byte[])Field(browser, "protectedSecret");
        Check(copy is { Length: > 3 } && !ReferenceEquals(copy, Field(transfer, "protectedSecret")),
            "SFTP browser copies only protected login data from its tab");
        Func<string, string, bool> verify = (_, _) => throw new Exception("Unexpected network connection");
        using var stop = new CancellationTokenSource();
        Task Login(bool prompt) => (Task)connect.Invoke(null, new object[] { window, browser, separate, verify, prompt, stop.Token });
        var automatic = Login(false);
        await automatic;
        Check(automatic.GetType().GetProperty("Result").GetValue(automatic) == null &&
            copy.All(b => b == 0) && ((byte[])Field(transfer, "protectedSecret")).Any(b => b != 0),
            "SFTP separate account rejects inherited login without a prompt or modifying the upload cache");
        var respond = window.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                var dialog = window.OwnedWindows.OfType<Window>().Single(w => w.IsVisible && w.Title == "SFTP 탐색기 연결");
                CaptureSettings((FrameworkElement)dialog.Content, "BrowserLogin");
                Check(((TextBox)dialog.FindName("User")) is { Text: "files", IsReadOnly: false },
                    "SFTP browser prompts with the separate account");
                var secret = (PasswordBox)dialog.FindName("Secret");
                secret.Password = "test";
                ((ComboBox)dialog.FindName("Method")).SelectedIndex = 1;
                using var value = secret.SecurePassword;
                Check(value.Length == 0 && ((DockPanel)dialog.FindName("KeyRow")).IsVisible,
                    "SFTP browser clears password before switching to a private key");
            }
            finally { stop.Cancel(); }
        }, DispatcherPriority.Background);
        try
        {
            await Login(true);
            throw new Exception("Expected SFTP browser login cancellation");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await respond.Task;
        Check(!window.OwnedWindows.OfType<Window>().Any(w => w.IsVisible && w.Title == "SFTP 탐색기 연결"),
            "SFTP browser cancellation dismisses the login dialog");
    }
}
