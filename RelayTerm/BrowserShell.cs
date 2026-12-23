using System.Windows;

namespace RelayTerm;

internal interface IBrowserTerminal
{
    bool IsRunning { get; }
    bool IsSsh { get; }
    bool LoginUnverified { get; }
    bool IsFullScreen { get; }
    RemoteDirectory Directory { get; }
    Func<CancellationToken, Task<string?>>? DirectoryProbe { get; }
    Func<CancellationToken, Task<string?>>? ShellProbe { get; }
    event Action<string>? OutputObserved;
    void Send(string input);
}

public sealed partial class TerminalPane : IBrowserTerminal
{
    bool IBrowserTerminal.IsSsh => IsSsh;
    bool IBrowserTerminal.LoginUnverified => LoginUnverified;
    bool IBrowserTerminal.IsFullScreen => IsFullScreen;
    RemoteDirectory IBrowserTerminal.Directory => Directory;
    Func<CancellationToken, Task<string?>>? IBrowserTerminal.DirectoryProbe => DirectoryProbe;
    Func<CancellationToken, Task<string?>>? IBrowserTerminal.ShellProbe =>
        ssh == null ? null : ssh.ProbeShellAsync;
    event Action<string>? IBrowserTerminal.OutputObserved
    {
        add => OutputObserved += value;
        remove => OutputObserved -= value;
    }
}

internal partial class SftpBrowserPane
{
    internal Func<Window, string, bool> ConfirmOpenSshLogin { get; set; } = static (owner, message) =>
        MessageBox.Show(owner, message, "OpenSSH 로그인 확인", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void SendOnce()
    {
        if (!shown || disposed || !CanSelect || directory == null) return;
        using var stop = operation = new CancellationTokenSource();
        UpdateActions();
        try { await SendDirectoryAsync(directory, terminal.Directory.ShellState.Revision, true, stop.Token); }
        finally { FinishOperation(); }
    }

    // A listing, a refresh, terminal output or an import must never itself initiate a PTY write.
    // Only Browse (a user gesture) and the one-shot action call this method.
    private async Task SendDirectoryAsync(string path, int revision, bool once, CancellationToken token)
    {
        bool sent = false;
        bool Current() => !token.IsCancellationRequested && shown && !disposed && directory == path &&
            pending == null && (once || SendsToShell) && CurrentTab?.Invoke() == true &&
            terminal.IsSsh && terminal.IsRunning;
        bool CanSend()
        {
            if (!Current()) return false;
            var state = terminal.Directory.ShellState;
            if (state.Revision != revision || state.Draft || state.Executing || terminal.IsFullScreen)
            {
                Message("터미널이 입력 또는 실행 중입니다. 셸로 돌아와 현재 경로에서 다시 시도하세요.", true);
                return false;
            }
            string user = Profile.User.Length > 0 ? Profile.User : Environment.UserName;
            if (listedUser != user)
            {
                Message("SSH와 SFTP 계정이 달라 터미널 이동을 생략했습니다.", true);
                return false;
            }
            return true;
        }

        try
        {
            if (!CanSend()) return;
            var command = RemoteDirectory.CdCommand(path);
            var probe = terminal.ShellProbe;
            // External OpenSSH owns its login prompts. Only an explicit one-shot
            // request may be sent there, never a mode-driven folder change.
            if (terminal.LoginUnverified || probe == null)
            {
                if (terminal.Directory.CurrentFor(Profile.Host) == path)
                {
                    Message("SSH와 SFTP가 같은 폴더에 있습니다.");
                    return;
                }
                if (!once)
                {
                    Message("OpenSSH 로그인 미확인 · 로그인 후 현재 경로에서 터미널 이동을 선택하세요.", true);
                    return;
                }
                if (!ConfirmOpenSshLogin(DialogOwner,
                    $"{tabLabel}  ·  {listedUser}@{Profile.Host}:{Profile.Port}\n\n{command.TrimEnd('\r')}\n\n" +
                    "외부 OpenSSH의 로그인 상태를 확인할 수 없습니다. 로그인 후 빈 셸 프롬프트가 맞을 때만 전송하세요."))
                {
                    if (Current()) Message("SSH 경로 이동을 취소했습니다.");
                    return;
                }
            }
            else
            {
                // The selected mode authorizes the gesture. Verify the foreground
                // shell on the same authenticated transport, even without OSC 133.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromSeconds(3));
                string? before = null;
                foreach (int delay in new[] { 0, 150, 350, 650, 900 })
                {
                    if (delay != 0)
                    {
                        Message("SSH 셸이 준비될 때까지 기다리는 중…");
                        await Task.Delay(delay, wait.Token);
                    }
                    if (!CanSend()) return;
                    if (terminal.Directory.ShellState.PromptPending) continue;
                    try { before = await probe(wait.Token).WaitAsync(wait.Token); }
                    catch (TimeoutException) { before = null; }
                    if (!CanSend()) return;
                    if (before != null && !terminal.Directory.ShellState.PromptPending) break;
                    before = null;
                }
                wait.Token.ThrowIfCancellationRequested();
                if (before == null)
                {
                    Message("SSH 셸을 확인할 수 없어 이동하지 않았습니다. 현재 경로에서 다시 시도하세요.", true);
                    return;
                }
                if (before == path)
                {
                    Message("SSH와 SFTP가 같은 폴더에 있습니다.");
                    return;
                }
            }
            if (!CanSend() || terminal.Directory.ShellState.PromptPending) return;
            terminal.Send(command);
            sent = true;
            int sentRevision = terminal.Directory.ShellState.Revision;
            Message("SSH 이동 요청 중…");
            // Never echo a shell notification back as another cd. Do not claim success on write alone.
            using var verify = CancellationTokenSource.CreateLinkedTokenSource(token);
            verify.CancelAfter(TimeSpan.FromSeconds(3));
            for (int attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(150 + 200 * attempt, verify.Token);
                if (!Current() || terminal.Directory.ShellState.Revision != sentRevision) return;
                string? actual = terminal.Directory.CurrentFor(Profile.Host);
                if (actual == null && probe != null) actual = await probe(verify.Token).WaitAsync(verify.Token);
                if (!Current() || terminal.Directory.ShellState.Revision != sentRevision) return;
                if (actual == path)
                {
                    Message("SSH와 SFTP 경로가 일치합니다.");
                    return;
                }
            }
            Message("SSH 이동 결과 미확인 · 터미널 경로를 확인하세요.", true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            // SSH verification may fail independently of a successful SFTP listing.
            if (Current()) Message(sent ? "SSH 이동 결과 미확인 · 터미널 경로를 확인하세요."
                : "SSH 이동을 보류했습니다. 셸 상태를 확인한 뒤 현재 경로에서 다시 시도하세요.", true);
        }
    }
}
