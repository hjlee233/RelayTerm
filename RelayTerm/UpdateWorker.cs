using System.Diagnostics;
using System.IO;
using System.Windows;

namespace RelayTerm;

// The helper is a private copy of the running single-file app, never a binary
// from the download. No path or arbitrary restart command comes from arguments.
internal sealed class UpdateWorker : IDisposable
{
    private readonly PortableUpdate update;
    private readonly EventWaitHandle ready, proceed, cancel;
    private Process? worker;
    private bool handedOff;

    private static string Signal(string id, string kind) => $@"Local\RelayTerm-{id}-{kind}";
    internal static string Root => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    internal static bool Portable => string.Equals(Environment.ProcessPath, Path.Combine(Root, PortableUpdate.Exe),
        StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(Root, "portable.flag")) &&
        !File.Exists(Path.Combine(Root, "RelayTerm.dll"));

    internal UpdateWorker(PortableUpdate update)
    {
        this.update = update;
        ready = new(false, EventResetMode.ManualReset, Signal(update.Id, "ready"));
        proceed = new(false, EventResetMode.ManualReset, Signal(update.Id, "apply"));
        cancel = new(false, EventResetMode.ManualReset, Signal(update.Id, "cancel"));
    }

    private static Process Start(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { WorkingDirectory = Path.GetDirectoryName(file)!, UseShellExecute = false };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("프로세스를 시작하지 못했습니다.");
    }

    internal async Task PrepareAsync(SignedPackage package, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        worker = Start(update.Helper, "--relayterm-update", Environment.ProcessId.ToString(), package.Version,
            package.Size.ToString(System.Globalization.CultureInfo.InvariantCulture), package.Hash, package.Signature);
        var timer = Stopwatch.StartNew();
        while (!ready.WaitOne(0))
        {
            if (worker.HasExited) throw new InvalidDataException("포터블 파일 검증에 실패했습니다. 수동 다운로드를 이용하세요.");
            if (timer.Elapsed > TimeSpan.FromMinutes(3)) throw new IOException("업데이트 검증 시간이 초과되었습니다.");
            await Task.Delay(150, token);
        }
    }

    internal bool Running => worker is { HasExited: false };

    internal void HandOff()
    {
        handedOff = true;
        proceed.Set();
        Dispose();
    }

    public void Dispose()
    {
        if (!handedOff)
        {
            cancel.Set();
            var child = worker;
            _ = Task.Run(() =>
            {
                using (child)
                {
                    if (child == null || child.WaitForExit(60000)) update.Clean();
                }
            });
        }
        else worker?.Dispose();
        ready.Dispose();
        proceed.Dispose();
        cancel.Dispose();
    }

    internal static bool OtherInstance()
    {
        foreach (var process in Process.GetProcessesByName("RelayTerm"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return false;
    }

    internal static bool Active(string id)
    {
        if (!EventWaitHandle.TryOpenExisting(Signal(id, "active"), out var handle)) return false;
        handle.Dispose();
        return true;
    }

    internal static void Recover(PortableUpdate update)
    {
        if (Active(update.Id) || OtherInstance()) throw new IOException("업데이트 중이거나 다른 창이 열려 있습니다.");
        Directory.CreateDirectory(update.Work);
        File.Delete(update.Helper);
        File.Copy(update.Program, update.Helper);
        Start(update.Helper, "--relayterm-recover", Environment.ProcessId.ToString()).Dispose();
    }

    internal static int Run(string[] args)
    {
        var folder = new DirectoryInfo(Root);
        if (folder.Parent?.Name != ".update" || folder.Parent.Parent == null ||
            args.Length < 2 || !int.TryParse(args[1], out int pid)) return 1;
        var update = new PortableUpdate(folder.Parent.Parent.FullName, folder.Name);
        if (update.Helper != Environment.ProcessPath || !File.Exists(update.Flag)) return 1;
        using var active = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(update.Id, "active"), out bool first);
        if (!first) return 1;
        bool recover = args[0] == "--relayterm-recover";
        using var parent = FindParent(pid, update.Program);
        if (!recover)
        {
            if (parent == null || args.Length != 6 || !long.TryParse(args[3], out long size)) return 1;
            using var ready = EventWaitHandle.OpenExisting(Signal(update.Id, "ready"));
            using var proceed = EventWaitHandle.OpenExisting(Signal(update.Id, "apply"));
            using var cancel = EventWaitHandle.OpenExisting(Signal(update.Id, "cancel"));
            if (PortableUpdate.Digest(update.Helper) != PortableUpdate.Digest(update.Program)) return 1;
            update.VerifyAndExtract(new SignedPackage(args[2], size, args[4], args[5]), AboutDialog.AppVersion);
            ready.Set();
            while (true)
            {
                int action = WaitHandle.WaitAny([cancel, proceed], 500);
                if (action == 1) break;
                if (action == 0 || parent.HasExited) return 1;
            }
        }
        else if (PortableUpdate.PendingUpdate(update.Root)?.Id != update.Id) return 1;
        if (parent != null && !parent.WaitForExit(60000))
        {
            MessageBox.Show("기존 앱이 종료되지 않아 업데이트를 중단했습니다.", "RelayTerm");
            return 1;
        }

        try
        {
            if (!recover)
            {
                // All other portable instances hold this file open for reading.
                using (File.Open(update.Flag, FileMode.Open, FileAccess.Read, FileShare.None))
                    update.Install();
                using var next = Start(update.Program, "--relayterm-updated", update.Id, Environment.ProcessId.ToString());
                var timer = Stopwatch.StartNew();
                while (File.Exists(update.Pending) && timer.Elapsed < TimeSpan.FromSeconds(60) && !next.WaitForExit(150)) { }
                if (!File.Exists(update.Pending)) return 0;
                if (!next.HasExited)
                {
                    // A hung application must not be overwritten or killed.
                    next.CloseMainWindow();
                    if (!next.WaitForExit(5000)) throw new IOException("새 버전의 시작 상태를 확인하지 못했습니다.");
                }
                if (!File.Exists(update.Pending)) return 0;
            }
        }
        catch (Exception ex)
        {
            if (!File.Exists(update.Pending))
            {
                Start(update.Program, "--relayterm-restored", update.Id, Environment.ProcessId.ToString()).Dispose();
                return 1;
            }
            Debug.WriteLine(ex);
        }

        try
        {
            using (File.Open(update.Flag, FileMode.Open, FileAccess.Read, FileShare.None))
                update.Restore();
            Start(update.Program, "--relayterm-restored", update.Id, Environment.ProcessId.ToString()).Dispose();
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"복구를 마치지 못했습니다. 모든 RelayTerm 창을 닫고 다시 실행하세요.\n{ex.Message}\n\n복구 폴더\n{update.Work}",
                "RelayTerm 업데이트", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    private static Process? FindParent(int pid, string path)
    {
        try
        {
            var parent = Process.GetProcessById(pid);
            if (string.Equals(parent.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) return parent;
            parent.Dispose();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    internal static async Task CleanupAsync(PortableUpdate update, int pid)
    {
        await Task.Run(() =>
        {
            using var process = FindParent(pid, update.Helper);
            if (process == null || process.WaitForExit(30000)) update.Clean();
        });
    }
}
