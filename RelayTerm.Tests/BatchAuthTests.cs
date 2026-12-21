using System.Security.Cryptography;
using RelayTerm;

internal static partial class Program
{
    private static readonly BatchAuth SetPassword = new(AuthMode.Password, PasswordAction: BatchAction.Set);

    private static void BatchPreview()
    {
        var original = Saved with { Auth = AuthMode.Password, Identity = "demo.pem", CredentialId = Guid.NewGuid() };
        Check(new BatchAuth().Preview(original) == original, "Unchanged preview lost authentication data.");
        Check(new BatchAuth(KeyAction: BatchAction.Clear).Preview(original) == (original with { Identity = null }),
            "Clearing a PEM should not remove a password.");
        foreach (var edit in new[] { SetPassword, new BatchAuth(PasswordAction: BatchAction.Clear),
                     new BatchAuth(AuthMode.Interactive), new BatchAuth(User: "changed") })
        {
            var preview = edit.Preview(original);
            Check(preview.CredentialId == null && preview.Identity == original.Identity &&
                  preview.Host == original.Host && preview.Port == original.Port,
                "Preview retained a stale password or changed an unrelated field.");
        }
    }

    private static string BatchVault(Fixture dir) => Path.Combine(dir.Root, "dummy-vault");

    private static SessionStore BatchStore(Fixture dir, bool portable)
    {
        var store = new SessionStore(Path.Combine(dir.Root, "Config"), portable, BatchVault(dir));
        store.Load(dir.Root);
        return store;
    }

    private static void CheckBatchPassword(Fixture dir, Profile profile, ReadOnlySpan<byte> expected)
    {
        var bytes = PasswordVault.Read(profile, BatchVault(dir));
        try { Check(bytes != null && bytes.AsSpan().SequenceEqual(expected), "Wrong session password."); }
        finally { if (bytes != null) CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void BatchLifecycle()
    {
        foreach (var portable in new[] { false, true })
        {
            using var dir = new Fixture();
            var store = BatchStore(dir, portable);
            var pem = Path.Combine(dir.Root, "테스트 key.pem");
            File.WriteAllText(pem, "fixture only");
            store.SaveFolder(null, "", Saved.Folder);
            // Same name and endpoint as one target, in an unselected folder.
            var untouched = store.SaveWithPassword(null, Saved with { Folder = "" }, "outside"u8.ToArray());
            var first = Saved with { Identity = pem, Auth = AuthMode.PublicKey };
            var second = Saved with { Name = "other", Host = "other.invalid", User = "guest" };
            store.SaveSession(null, first);
            store.SaveSession(null, second);
            Profile[] Selected() => store.Profiles.Where(p => p.Folder == Saved.Folder).ToArray();

            var before = File.ReadAllText(store.FilePath);
            store.ApplyBatch([first, second], SetPassword, "synthetic-batch"u8.ToArray());
            Check(store.LastBackup != null && File.ReadAllText(store.LastBackup) == before,
                "Batch backup must contain the original settings.");
            store = BatchStore(dir, portable);
            var initial = Selected();
            Check(initial.Length == 2 && initial.All(p => p.Auth == AuthMode.Password && p.CredentialId != null) &&
                  initial.Select(p => p.CredentialId).Distinct().Count() == 2 && initial.Single(p => p.Name == first.Name).Identity == pem &&
                  initial.Select(p => p.User).ToHashSet().SetEquals([first.User, second.User]),
                "Expected distinct credentials, unchanged usernames and retained PEM.");
            foreach (var profile in initial) CheckBatchPassword(dir, profile, "synthetic-batch"u8);

            store.ApplyBatch(initial, new BatchAuth(KeyAction: BatchAction.Set, KeyPath: pem), null);
            Check(Selected().SequenceEqual(initial.Select(p => p with { Identity = pem })),
                "PEM-only change touched other authentication fields.");
            store.ApplyBatch(Selected(), SetPassword with { User = "shared" }, "new-dummy"u8.ToArray());
            var updated = Selected();
            Check(updated.All(p => p.User == "shared" && p.Identity == pem) &&
                  initial.All(p => !PasswordVault.Exists(p, BatchVault(dir))), "Password replacement left old credentials.");
            foreach (var profile in updated) CheckBatchPassword(dir, profile, "new-dummy"u8);

            store.ApplyBatch([updated[0]], new BatchAuth(User: "someone"), null);
            store.ApplyBatch([updated[1]], new BatchAuth(PasswordAction: BatchAction.Clear, KeyAction: BatchAction.Clear), null);
            store = BatchStore(dir, portable);
            Check(Selected().All(p => p.CredentialId == null) && updated.All(p => !PasswordVault.Exists(p, BatchVault(dir))) &&
                  Selected().Single(p => p.Name == updated[0].Name).Identity == pem &&
                  Selected().Single(p => p.Name == updated[1].Name).Identity == null && File.Exists(pem),
                "Changing user or clearing credentials removed the wrong data.");

            store.ApplyBatch(Selected(), SetPassword, "temporary"u8.ToArray());
            store.ApplyBatch(Selected(), new BatchAuth(AuthMode.PublicKey), null);
            store = BatchStore(dir, portable);
            Check(Selected().All(p => p.Auth == AuthMode.PublicKey && p.CredentialId == null) &&
                  Selected().Count(p => p.Identity == pem) == 1 && store.Profiles.Contains(untouched) &&
                  Directory.GetFiles(BatchVault(dir)).Length == 1, "Mode switch changed PEMs or unrelated sessions.");
            CheckBatchPassword(dir, untouched, "outside"u8);
        }
    }

    private static void BatchInvalidInputs()
    {
        using var dir = new Fixture();
        var store = BatchStore(dir, false);
        var saved = store.SaveWithPassword(null, Saved with { Folder = "" }, "old"u8.ToArray());
        var missing = Saved with { Folder = "", Name = "missing", User = "" };
        store.SaveSession(null, missing);
        var before = dir.Snapshot();
        var input = "dummy"u8.ToArray();
        ExpectStoreError(() => store.ApplyBatch([], SetPassword, input));
        ExpectStoreError(() => store.ApplyBatch([saved, saved], SetPassword, input));
        ExpectStoreError(() => store.ApplyBatch([saved, missing], SetPassword, input));
        ExpectStoreError(() => store.ApplyBatch([saved, missing with { User = "edited" }], SetPassword, input));
        ExpectStoreError(() => store.ApplyBatch([saved], SetPassword, []));
        ExpectStoreError(() => store.ApplyBatch([saved], SetPassword, null));
        ExpectStoreError(() => store.ApplyBatch([saved], SetPassword with { Auth = null }, input));
        ExpectStoreError(() => store.ApplyBatch([saved], SetPassword with { Auth = AuthMode.Auto }, input));
        ExpectStoreError(() => store.ApplyBatch([saved], new BatchAuth(KeyAction: BatchAction.Set,
            KeyPath: Path.Combine(dir.Root, "missing.pem")), null));
        Check(store.Profiles.SequenceEqual([saved, missing]) && before.SequenceEqual(dir.Snapshot()),
            "Invalid batch partially changed the settings, backups or vault.");
        CheckBatchPassword(dir, saved, "old"u8);
    }

    private static void BatchStaleRollback()
    {
        foreach (var portable in new[] { false, true })
        {
            using var dir = new Fixture();
            var store = BatchStore(dir, portable);
            var original = store.SaveWithPassword(null, Saved with { Folder = "" }, "original"u8.ToArray());
            store.SaveSession(null, original with { Name = "other", Auth = AuthMode.Ask, CredentialId = null });
            var stale = BatchStore(dir, portable);
            var targets = stale.Profiles.ToArray();
            store.SaveFolder(null, "", "concurrent edit");
            var before = dir.Snapshot();
            ExpectStoreError(() => stale.ApplyBatch(targets, SetPassword, "rollback"u8.ToArray()));
            Check(stale.Profiles.SequenceEqual(targets) && before.SequenceEqual(dir.Snapshot()),
                "Stale batch overwrote settings, leaked staged passwords or damaged existing credentials.");
            CheckBatchPassword(dir, original, "original"u8);
        }
    }
}
