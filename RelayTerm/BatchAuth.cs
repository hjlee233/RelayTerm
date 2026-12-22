namespace RelayTerm;

internal enum BatchAction { Keep, Set, Clear }

// Null keeps the individual session's value. An empty user explicitly inherits
// the SSH username, and is meaningful only for a separate SFTP account.
internal sealed record BatchSftp(string? Folder = null, bool? PreferCurrent = null, bool? HideDialog = null,
    bool? KeepAlive = null, bool? UseSshAuth = null, SftpConflict? Conflict = null, string? User = null)
{
    internal SftpSettings Apply(SftpSettings current)
    {
        bool useSsh = UseSshAuth ?? current.UseSshAuth;
        return current with
        {
            Folder = Folder ?? current.Folder,
            PreferCurrent = PreferCurrent ?? current.PreferCurrent,
            HideDialog = HideDialog ?? current.HideDialog,
            KeepAlive = KeepAlive ?? current.KeepAlive,
            UseSshAuth = useSsh,
            Conflict = Conflict ?? current.Conflict,
            User = useSsh ? current.User : User ?? current.User
        };
    }
}

internal sealed record BatchAuth(AuthMode? Auth = null, string? User = null,
    BatchAction PasswordAction = BatchAction.Keep, BatchAction KeyAction = BatchAction.Keep,
    string? KeyPath = null)
{
    public BatchSftp? Sftp { get; init; }

    internal Profile Preview(Profile original)
    {
        var auth = Auth ?? original.Auth;
        string user = User ?? original.User;
        bool keepPassword = PasswordAction == BatchAction.Keep && auth == AuthMode.Password
            && original.Auth == auth && original.User == user;
        var updated = original with
        {
            Auth = auth,
            User = user,
            CredentialId = keepPassword ? original.CredentialId : null,
            Identity = KeyAction switch
            {
                BatchAction.Set => KeyPath,
                BatchAction.Clear => null,
                _ => original.Identity
            }
        };
        return updated with { Sftp = (Sftp?.Apply(original.Sftp) ?? original.Sftp).ForEdit(original, updated) };
    }
}
