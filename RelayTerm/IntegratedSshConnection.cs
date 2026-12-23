using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.Terminal.Wpf;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RelayTerm;

// One instance owns one authentication attempt and the caller's UTF-8 buffer.
internal sealed class IntegratedSshConnection(Profile profile, byte[] secret, Func<string, string, bool> verify,
    Action<byte[]>? authenticated = null)
    : ITerminalConnection, IDisposable
{
    private readonly record struct Input(string? Text, uint Columns = 0, uint Rows = 0);
    private readonly Channel<Input> inputs = Channel.CreateUnbounded<Input>(new() { SingleReader = true });
    private readonly CancellationTokenSource stop = new();
    private int started;
    private volatile Renci.SshNet.SshClient? transport;
    private readonly SemaphoreSlim probeSlot = new(1, 1);
    private volatile bool connected;
    private volatile bool rejected;

    public bool Running => connected && !stop.IsCancellationRequested;
    internal Action<string>? ObserveInput { get; set; }
    public event EventHandler? Ready;
    public event EventHandler<TerminalOutputEventArgs>? TerminalOutput;

    public Task RunAsync(int columns, int rows)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("종료된 연결은 다시 사용할 수 없습니다.");
        return Task.Run(async () =>
        {
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                profile.Validate();
                string user = profile.User.Length > 0 ? profile.User : Environment.UserName;
                using var key = profile.Auth == AuthMode.IntegratedKey ? LoadKey() : null;
                using AuthenticationMethod auth = key == null ? new PasswordAuthenticationMethod(user, secret)
                    : new PrivateKeyAuthenticationMethod(user, key);
                var info = new ConnectionInfo(profile.Host, profile.Port, user, auth);
                using var client = new Renci.SshNet.SshClient(info);
                client.HostKeyReceived += CheckKey;
                try
                {
                    await client.ConnectAsync(stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    authenticated?.Invoke(secret);
                }
                finally { CryptographicOperations.ZeroMemory(secret); }

                stop.Token.ThrowIfCancellationRequested();
                using var shell = client.CreateShellStream("xterm-256color",
                    (uint)Math.Max(1, columns), (uint)Math.Max(1, rows), 0, 0, 16384);
                stop.Token.ThrowIfCancellationRequested();
                transport = client;
                connected = true;
                Ready?.Invoke(this, EventArgs.Empty);
                await PumpAsync(shell);
            }
            catch (Exception) when (stop.IsCancellationRequested) { }
            catch (Exception) when (rejected)
            {
                throw new InvalidOperationException("호스트 키를 확인할 수 없어 연결을 중단했습니다.");
            }
            catch (SshAuthenticationException)
            {
                throw new SshAuthenticationException(profile.Auth == AuthMode.IntegratedKey
                    ? "PEM 키 인증에 실패했습니다. 사용자 이름, 키 파일과 키 암호를 확인하세요."
                    : "비밀번호 인증에 실패했습니다. 사용자 이름과 비밀번호를 확인하세요.");
            }
            catch (SshOperationTimeoutException)
            {
                throw new TimeoutException("SSH 서버의 응답 시간이 초과되었습니다.");
            }
            catch (SocketException ex)
            {
                throw new IOException($"SSH 서버에 연결하지 못했습니다. ({ex.SocketErrorCode})");
            }
            catch (Exception ex) when (ex is SshException or IOException)
            {
                throw new IOException("SSH 연결이 중단되었습니다. 서버와 접속 설정을 확인하세요.");
            }
            finally
            {
                transport = null;
                connected = false;
                CryptographicOperations.ZeroMemory(secret);
                inputs.Writer.TryComplete();
                while (inputs.Reader.TryRead(out _)) { }
            }
        });
    }

    // Group connection prompts run before the tabs start. Ask for encrypted
    // or missing keys there, so background tabs cannot miss a retry dialog.
    internal static bool NeedsKeyPrompt(Profile profile)
    {
        if (profile.Auth != AuthMode.IntegratedKey) return false;
        if (profile.Identity == null || !Profile.LocalKeyExists(profile.Identity)) return true;
        try
        {
            using var key = new PrivateKeyFile(profile.Identity);
            return false;
        }
        catch (Exception ex) when (ex is SshException or CryptographicException or ArgumentException or
            FormatException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return true;
        }
    }

    private PrivateKeyFile LoadKey()
    {
        if (profile.Identity == null || !Profile.LocalKeyExists(profile.Identity))
            throw new SshAuthenticationException("사용할 수 있는 로컬 PEM 파일이 없습니다.");
        try
        {
            return new PrivateKeyFile(profile.Identity, secret.Length == 0 ? null : Encoding.UTF8.GetString(secret));
        }
        catch (Exception ex) when (ex is SshException or CryptographicException or ArgumentException or FormatException)
        {
            throw new SshAuthenticationException("키 파일을 열 수 없습니다.");
        }
    }

    // Never type into the PTY or open another login. The exec request shares
    // this tab's SSH transport and is independent of the interactive stream.
    internal Task<string?> ProbeDirectoryAsync(CancellationToken token) => ProbeAsync(LinuxDirectoryProbe.Command, token);
    internal Task<string?> ProbeShellAsync(CancellationToken token) => ProbeAsync(LinuxDirectoryProbe.ShellCommand, token);

    private async Task<string?> ProbeAsync(string script, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        var cancel = linked.Token;
        await probeSlot.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // SSH.NET can synchronously wait for a channel during ExecuteAsync.
            return await Task.Run(async () =>
            {
                var client = transport;
                if (client == null || !Running) return null;
                using var command = client.CreateCommand(script.ReplaceLineEndings("\n"));
                command.CommandTimeout = TimeSpan.FromSeconds(3);
                await command.ExecuteAsync(cancel).ConfigureAwait(false);
                if (command.ExitStatus != 0 || !Running || cancel.IsCancellationRequested) return null;
                return LinuxDirectoryProbe.Parse(command.Result);
            }, cancel).ConfigureAwait(false);
        }
        finally { probeSlot.Release(); }
    }

    private void CheckKey(object? sender, HostKeyEventArgs e)
    {
        e.CanTrust = false;
        try
        {
            e.CanTrust = !stop.IsCancellationRequested &&
                         verify(e.HostKeyName, "SHA256:" + e.FingerPrintSHA256) &&
                         !stop.IsCancellationRequested;
        }
        finally { if (!e.CanTrust) rejected = true; }
    }

    private async Task PumpAsync(ShellStream shell)
    {
        // ShellStream.Read blocks. Closing the shell wakes it on cancellation or write failure.
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stop.Token.Register(() => cancelled.TrySetResult());
        var reader = Task.Factory.StartNew(() => ReadOutput(shell), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var writer = WriteInputAsync(shell);
        await Task.WhenAny(reader, writer, cancelled.Task);
        connected = false;
        inputs.Writer.TryComplete();
        shell.Dispose();
        await Task.WhenAll(reader, writer);
    }

    private void ReadOutput(Stream shell)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var buffer = new byte[16384];
        var text = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
        try
        {
            while (Running)
            {
                int count = shell.Read(buffer, 0, buffer.Length);
                int chars = decoder.GetChars(buffer, 0, count, text, 0, flush: count == 0);
                if (Running && chars > 0) Emit(new string(text, 0, chars));
                if (count == 0) return;
            }
        }
        catch (ObjectDisposedException) when (!shell.CanRead) { }
    }

    private async Task WriteInputAsync(ShellStream shell)
    {
        await foreach (var item in inputs.Reader.ReadAllAsync(stop.Token))
        {
            if (!Running) return;
            if (item.Text == null)
                shell.ChangeWindowSize(item.Columns, item.Rows, 0, 0);
            else
            {
                shell.Write(item.Text);
                shell.Flush();
            }
        }
    }

    private void Emit(string text) => TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(text));
    public void ClearScreen() => Emit("\x1b[H\x1b[2J\x1b[3J");
    public void Send(string input)
    {
        ObserveInput?.Invoke(input);
        if (!Running || !inputs.Writer.TryWrite(new Input(input)))
            throw new InvalidOperationException("실행 중인 SSH 세션이 아닙니다.");
    }

    // TerminalControl attaches during Ready. RunAsync owns startup and lifetime.
    void ITerminalConnection.Start() => Emit("\x1b[?9001l");
    void ITerminalConnection.WriteInput(string data)
    {
        ObserveInput?.Invoke(data);
        if (Running) inputs.Writer.TryWrite(new Input(data));
    }

    void ITerminalConnection.Resize(uint rows, uint columns)
    {
        if (Running && rows > 0 && columns > 0) inputs.Writer.TryWrite(new Input(null, columns, rows));
    }

    void ITerminalConnection.Close() => Dispose();
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 1) == 0) CryptographicOperations.ZeroMemory(secret);
        _ = stop.CancelAsync();
        inputs.Writer.TryComplete();
    }
}
