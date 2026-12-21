namespace RelayTerm;

internal enum BatchAction { Keep, Set, Clear }

internal sealed record BatchAuth(AuthMode? Auth = null, string? User = null,
    BatchAction PasswordAction = BatchAction.Keep, BatchAction KeyAction = BatchAction.Keep,
    string? KeyPath = null)
{
    public SftpSettings? Sftp { get; init; }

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
        return updated with { Sftp = (Sftp ?? original.Sftp).ForEdit(original, updated) };
    }
}
