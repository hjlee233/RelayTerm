using System.IO;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RelayTerm;

// Each tab has independent transports for uploads and the file browser.
// No SFTP credentials are written to the session document or shared across tabs.
internal sealed class SftpSession : IDisposable
{
    public SftpSession() { }
    private SftpClient? client;
    private Profile? bound;
    private byte[]? protectedSecret;
    private string? keyPath;
    private bool vault;
    public string? Login { get; private set; }
    public bool Cached => Login != null;
    public bool Connected => client?.IsConnected == true;

    internal bool RequiresLogin { get; set; }

    // Called once for a new browser in the same tab. Only the protected
    // login may be reused, never a client that might be uploading a file.
    internal void CopyLoginTo(SftpSession browser)
    {
        if (!Cached || bound == null || !bound.Sftp.KeepAlive || browser.bound != null) return;
        browser.bound = bound;
        browser.protectedSecret = protectedSecret?.ToArray();
        browser.keyPath = keyPath;
        browser.vault = vault;
        browser.Login = Login;
    }

    public void Bind(Profile target, bool browsing = false)
    {
        if (bound != null && (!target.SameTarget(bound) || (!browsing && !target.Sftp.KeepAlive) ||
            bound.Sftp.KeepAlive != target.Sftp.KeepAlive ||
            bound.Sftp.UseSshAuth != target.Sftp.UseSshAuth || bound.Sftp.User != target.Sftp.User ||
            bound.CredentialId != target.CredentialId || bound.Identity != target.Identity || bound.Auth != target.Auth))
            Reset();
        bound = target;
    }

    // SSH.NET supplies this buffer only after a successful login. Protect
    // it before the SSH worker clears it. A failed cache just means asking again.
    public void RememberLogin(Profile profile, byte[] password)
    {
        if (!profile.Sftp.UseSshAuth || !profile.Sftp.KeepAlive || profile.CredentialId != null) return;
        Bind(profile);
        try
        {
            if (password.Length > 0)
                protectedSecret = ProtectedData.Protect(password, null, DataProtectionScope.CurrentUser);
            if (profile.Auth == AuthMode.IntegratedKey) keyPath = profile.Identity;
            Login = profile.User.Length == 0 ? Environment.UserName : profile.User;
        }
        catch (CryptographicException) { Reset(); }
    }

    internal async Task<SftpClient?> ReuseAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (client != null)
        {
            // A stale connection can still report IsConnected. Probe before writing
            // anything. Never replay a transfer after a partial write.
            var previous = client;
            bool alive = await Task.Run(() => Alive(previous, token));
            token.ThrowIfCancellationRequested();
            if (previous != client) throw new OperationCanceledException();
            if (alive) return previous;
            Disconnect();
        }
        return null;
    }

    public async Task<SftpClient> AcquireAsync(Profile profile, bool saved, string? key, byte[] entered,
        Func<string, string, bool> verify, CancellationToken token)
    {
        if (await ReuseAsync(token) is { } existing) return existing;
        if (Cached)
        {
            if (Login != profile.User) throw new InvalidOperationException("SFTP 사용자가 변경되었습니다. 다시 인증하세요.");
            saved = vault;
            key = keyPath;
        }
        if (saved && (!profile.Sftp.UseSshAuth || bound?.User != profile.User))
            throw new InvalidOperationException("SSH 세션의 사용자 이름을 확인하세요.");
        byte[] secret = saved ? PasswordVault.Read(profile) ?? throw new InvalidOperationException("저장된 비밀번호를 찾지 못했습니다.")
            : protectedSecret != null ? ProtectedData.Unprotect(protectedSecret, null, DataProtectionScope.CurrentUser) : entered;
        try
        {
            if (key == null && secret.Length == 0) throw new ArgumentException("비밀번호를 입력하세요.");
            var connected = await Task.Run(() => Connect(profile, key, secret, verify, token));
            if (token.IsCancellationRequested)
            {
                _ = Task.Run(connected.Dispose);
                throw new OperationCanceledException(token);
            }
            client = connected;
            if (!Cached && profile.Sftp.KeepAlive)
            {
                if (!saved && secret.Length > 0)
                    protectedSecret = ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser);
                vault = saved;
                keyPath = key;
                Login = profile.User;
            }
            return client;
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    private static async Task<bool> Alive(SftpClient previous, CancellationToken token)
    {
        try
        {
            if (!previous.IsConnected) return false;
            await previous.GetAsync(previous.WorkingDirectory, token);
            return true;
        }
        catch (SftpPermissionDeniedException) { return true; }
        catch (Exception ex) when (ex is IOException or SshException or InvalidOperationException
            or TimeoutException or System.Net.Sockets.SocketException) { return false; }
    }

    private static async Task<SftpClient> Connect(Profile profile, string? key, byte[] secret,
        Func<string, string, bool> verify, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (key != null && !Profile.LocalKeyExists(key)) throw new ArgumentException("로컬 개인 키 파일을 선택하세요.");
        using var file = key == null ? null : new PrivateKeyFile(key, secret.Length == 0 ? null : Encoding.UTF8.GetString(secret));
        using AuthenticationMethod auth = file == null ? new PasswordAuthenticationMethod(profile.User, secret)
            : new PrivateKeyAuthenticationMethod(profile.User, file);
        var info = new ConnectionInfo(profile.Host, profile.Port, profile.User, auth) { Timeout = TimeSpan.FromSeconds(25) };
        var client = new SftpClient(info) { OperationTimeout = TimeSpan.FromSeconds(30) };
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            e.CanTrust = !token.IsCancellationRequested && verify(e.HostKeyName, "SHA256:" + e.FingerPrintSHA256)
                && !token.IsCancellationRequested;
        };
        try
        {
            await client.ConnectAsync(token);
            if (profile.Sftp.KeepAlive) client.KeepAliveInterval = TimeSpan.FromSeconds(30);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    public void Applied(SftpSettings settings)
    {
        // Keep the connection that just authenticated an explicitly chosen SFTP account.
        if (bound != null && !settings.UseSshAuth && settings.User == Login)
            bound = bound with { Sftp = settings };
    }

    private void Disconnect()
    {
        if (client is not { } previous) return;
        client = null;
        _ = Task.Run(previous.Dispose);
    }

    public void Reset()
    {
        Disconnect();
        if (protectedSecret != null) CryptographicOperations.ZeroMemory(protectedSecret);
        protectedSecret = null;
        Login = keyPath = null;
        vault = false;
        RequiresLogin = false;
        bound = null;
    }

    public void Dispose() => Reset();
}
