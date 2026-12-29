using System.IO;
using System.Windows;

namespace RelayTerm;

public partial class App : Application
{
    private FileStream? installation;
    internal static bool Trial { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (StartupUri != null) return; // UI test host supplies its own startup window.
        string[] args = e.Args;
        string? mode = args.FirstOrDefault();
        try
        {
            if (mode is "--relayterm-update" or "--relayterm-recover")
            {
                Shutdown(UpdateWorker.Run(args));
                return;
            }
            if (UpdateWorker.Portable)
            {
                var root = UpdateWorker.Root;
                installation = File.Open(Path.Combine(root, "portable.flag"), FileMode.Open, FileAccess.Read, FileShare.Read);
                var pending = PortableUpdate.PendingUpdate(root);
                Trial = mode == "--relayterm-updated" && args.Length == 3 && pending != null &&
                    pending.Id == args[1] && UpdateWorker.Active(pending.Id);
                if (pending != null && !Trial)
                {
                    if (!UpdateWorker.Active(pending.Id)) UpdateWorker.Recover(pending);
                    Shutdown();
                    return;
                }
            }
            ViewCopies.Current.Sweep();
            var window = new MainWindow();
            if (UpdateWorker.Portable && args.Length == 3 && (Trial || mode == "--relayterm-restored") &&
                int.TryParse(args[2], out int pid) && Guid.TryParseExact(args[1], "N", out _))
            {
                var update = new PortableUpdate(UpdateWorker.Root, args[1]);
                window.IsEnabled = false;
                window.ContentRendered += Ready;
                void Ready(object? sender, EventArgs eventArgs)
                {
                    window.ContentRendered -= Ready;
                    try
                    {
                        if (Trial)
                        {
                            if (!window.SettingsLoaded) { Shutdown(1); return; }
                            update.Commit();
                            Trial = false;
                            window.Status.Text = $"RelayTerm {AboutDialog.AppVersion} 업데이트 완료";
                        }
                        else window.Status.Text = "업데이트를 완료하지 못해 기존 버전으로 돌아왔습니다.";
                        window.IsEnabled = true;
                        _ = UpdateWorker.CleanupAsync(update, pid);
                    }
                    catch (Exception) { Shutdown(1); }
                }
            }
            window.Show();
        }
        catch (Exception ex)
        {
            if (!Trial && mode != "--relayterm-update")
                MessageBox.Show(ex.Message, "RelayTerm", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ViewCopies.Current.Dispose();
        installation?.Dispose();
        base.OnExit(e);
    }
}
