using System.Security.Cryptography;
using System.Windows;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RelayTerm;

internal static class BrowserLogin
{
    public static async Task<SftpClient?> ConnectAsync(Window owner, SftpSession session, Profile profile,
        Func<string, string, bool> verify, bool prompt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (profile.Kind != ShellKind.Ssh) throw new ArgumentException("SSH 탭에서 SFTP를 사용할 수 있습니다.");
        profile.Validate();
        session.Bind(profile, browsing: true);
        // A single visit to the browser can involve several listings and downloads,
        // even when credentials must not be retained after leaving the panel.
        if (await session.ReuseAsync(token) is { } connected) return connected;

        bool useSsh = profile.Sftp.UseSshAuth;
        string user = session.Login ?? (!useSsh && profile.Sftp.User.Length != 0
            ? profile.Sftp.User : profile.User.Length != 0 ? profile.User : Environment.UserName);
        string? key = useSsh && profile.Auth is AuthMode.PublicKey or AuthMode.IntegratedKey or AuthMode.Auto
            ? profile.Identity : null;
        bool saved = useSsh && profile.Auth == AuthMode.Password && PasswordVault.Exists(profile);
        bool manual = session.RequiresLogin || (!session.Cached && !saved && key == null);
        string? warning = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            byte[] secret = [];
            if (manual)
            {
                if (!prompt) return null;
                var dialog = new BrowserLoginDialog(owner, profile, user, key, warning);
                using var cancel = token.Register(() => owner.Dispatcher.InvokeAsync(() =>
                {
                    if (dialog.IsVisible) dialog.Close();
                }));
                try
                {
                    bool accepted = dialog.ShowDialog() == true;
                    token.ThrowIfCancellationRequested();
                    if (!accepted) return null;
                    user = dialog.User.Text.Trim();
                    key = dialog.SelectedKey;
                    saved = false;
                    secret = SessionDialog.ReadPassword(dialog.Secret);
                }
                finally { dialog.Secret.Clear(); }
            }

            try
            {
                token.ThrowIfCancellationRequested();
                var login = profile with { User = user };
                login.Validate();
                var client = await session.AcquireAsync(login, saved, key, secret, verify, token);
                session.RequiresLogin = manual && !profile.Sftp.KeepAlive;
                return client;
            }
            catch (Exception ex) when (ex is SshAuthenticationException or SshPassPhraseNullOrEmptyException
                or CryptographicException or ArgumentException or InvalidOperationException)
            {
                // A rejected saved credential must never be retried by directory sync.
                token.ThrowIfCancellationRequested();
                session.Reset();
                session.Bind(profile, browsing: true);
                session.RequiresLogin = manual = true;
                warning = ex switch
                {
                    SshPassPhraseNullOrEmptyException => "개인 키 암호를 입력하세요.",
                    SshAuthenticationException => "인증에 실패했습니다. 사용자 이름과 인증 방식을 확인하세요.",
                    CryptographicException => "인증 정보를 읽지 못했습니다. 다시 입력하세요.",
                    _ => ex.Message
                };
            }
            finally { CryptographicOperations.ZeroMemory(secret); }
        }
    }
}
