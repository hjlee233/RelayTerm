using System.Security.Cryptography;
using System.Text;
using RelayTerm;

internal static partial class Program
{
    private const string DummyPassword = "synthetic-export-비밀번호!";
    private static string ArchiveVault(Fixture dir) => Path.Combine(dir.Root, "test-vault");

    private static SessionStore ArchiveStoreFor(Fixture dir, bool portable = true)
    {
        var store = new SessionStore(Path.Combine(dir.Root, "Config"), portable, ArchiveVault(dir));
        store.Load();
        return store;
    }

    private static string FixturePem(Fixture dir)
    {
        var key = Path.Combine(dir.Root, "private-fixture-only.pem");
        using var rsa = RSA.Create(2048);
        File.WriteAllText(key, rsa.ExportRSAPrivateKeyPem());
        return key;
    }

    private static SessionStore ArchiveSource(Fixture dir)
    {
        var store = ArchiveStoreFor(dir);
        store.SaveFolder(null, "", Saved.Folder);
        store.SaveWithPassword(null, Saved, Encoding.UTF8.GetBytes(DummyPassword));
        store.SaveSession(null, Saved with
        {
            Name = "키 인증", Host = "key.invalid", Auth = AuthMode.PublicKey, Identity = FixturePem(dir)
        });
        return store;
    }

    private static void RejectArchive(Action operation)
    {
        try { operation(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidDataException
            or CryptographicException or System.Text.Json.JsonException) { return; }
        throw new InvalidOperationException("Unexpectedly accepted invalid archive or selection.");
    }

    private static void ArchiveSelection()
    {
        using var dir = new Fixture();
        var store = ArchiveStoreFor(dir);
        var root = store.SaveFolder(null, "", "서버");
        var branch = store.SaveFolder(null, root, "개발");
        var child = store.SaveFolder(null, branch, "내부");
        var empty = store.SaveFolder(null, branch, "비어 있음");
        var peer = store.SaveFolder(null, root, "개발2");
        var leaf = Saved with { Folder = child };
        var selected = Saved with { Folder = peer, Name = "지정" };
        foreach (var item in new[] { leaf, selected, Saved with { Folder = branch },
                     Saved with { Folder = peer }, Saved with { Folder = root } })
            store.SaveSession(null, item);

        using var archive = store.CreateArchive([leaf, selected], [branch, child], false, false);
        Check(archive.Folders.Length == 5 && archive.Folders.ToHashSet().SetEquals([root, branch, child, empty, peer]),
            "Archive lost required ancestors, selected descendants or empty folders.");
        Check(archive.Sessions.Length == 3 && archive.Sessions.Select(s => (s.Folder, s.Name)).ToHashSet()
            .SetEquals([(child, leaf.Name), (peer, selected.Name), (branch, Saved.Name)]),
            "Overlapping selection duplicated sessions or included siblings.");
        RejectArchive(() => store.CreateArchive([], [], false, false).Dispose());
        RejectArchive(() => store.CreateArchive([], ["missing"], false, false).Dispose());
        RejectArchive(() => store.CreateArchive([leaf with { Host = "stale.invalid" }], [], false, false).Dispose());
    }

    private static void ArchivePrivacy()
    {
        using var dir = new Fixture();
        var store = ArchiveSource(dir);
        var path = Path.Combine(dir.Root, "public.relayterm");
        using var plain = store.CreateArchive(store.Profiles, [], false, false);
        plain.Save(path, null);
        Check(!SessionArchive.IsEncrypted(path), "Unexpected encryption on plain export.");
        var before = File.ReadAllBytes(path);
        var raw = Encoding.UTF8.GetString(before);
        var key = store.Profiles.Single(p => p.Identity != null).Identity!;
        var credential = store.Profiles.Single(p => p.CredentialId != null).CredentialId!.Value;
        foreach (var privateValue in new[] { Path.GetFileName(dir.Root), Path.GetFileName(key), credential.ToString(),
                     "synthetic-export", Convert.ToBase64String(Encoding.UTF8.GetBytes(DummyPassword)),
                     "BEGIN RSA PRIVATE KEY", Convert.ToBase64String(File.ReadAllBytes(key)) })
            Check(!raw.Contains(privateValue, StringComparison.OrdinalIgnoreCase), "Private field in metadata-only export.");
        using var loaded = SessionArchive.Load(path, null);
        Check(loaded.Keys.Length == 0 && loaded.Sessions.All(s => s.Password == null && s.KeyIndex == null) &&
              loaded.Sessions.Select(s => s.Auth).ToHashSet().SetEquals([AuthMode.Password, AuthMode.PublicKey]),
            "Export must retain authentication modes while omitting secrets.");

        Check(before.AsSpan().IndexOf(credential.ToByteArray()) < 0, "Export leaked a local credential ID.");
        foreach (bool passwords in new[] { false, true })
        {
            using var one = store.CreateArchive(store.Profiles, [], passwords, !passwords);
            Check(one.Sessions.Count(s => s.Password != null) == (passwords ? 1 : 0) &&
                  one.Sessions.Count(s => s.KeyIndex != null) == (passwords ? 0 : 1) && one.Keys.Length == (passwords ? 0 : 1),
                "Password and key inclusion must be independent.");
            RejectArchive(() => one.Save(path, null));
            Check(before.SequenceEqual(File.ReadAllBytes(path)), "Failed save damaged the previous export.");
        }
        var corrupt = before.ToArray();
        corrupt[^1] ^= 1;
        File.WriteAllBytes(path, corrupt);
        RejectArchive(() => SessionArchive.Load(path, null).Dispose());
        plain.Save(path, null);
        using var replaced = SessionArchive.Load(path, null);
        Check(replaced.Sessions.SequenceEqual(plain.Sessions), "Could not overwrite a damaged export.");

        var shared = store.Profiles.Single(p => p.Identity == key);
        store.SaveSession(null, shared with { Name = "shared" });
        using var withKeys = store.CreateArchive(store.Profiles, [], false, true);
        Check(withKeys.Keys.Length == 1 && withKeys.Sessions.Count(s => s.KeyIndex == 0) == 2,
            "A shared key should be exported only once.");
        File.Delete(key);
        RejectArchive(() => store.CreateArchive(store.Profiles, [], false, true).Dispose());
        using var noKeys = store.CreateArchive(store.Profiles, [], false, false);
        Check(noKeys.Sessions.Length == 3, "A missing key prevented metadata-only export.");
    }

    private static void ArchiveEncryption()
    {
        using var source = new Fixture();
        var store = ArchiveSource(source);
        var path = Path.Combine(source.Root, "보호됨.relayterm");
        var passphrase = "integration-test-archive-passphrase"u8.ToArray();
        using (var archive = store.CreateArchive([], store.Folders, true, true))
            archive.Save(path, passphrase);
        Check(SessionArchive.IsEncrypted(path), "Encrypted export was not identified.");
        RejectArchive(() => SessionArchive.Load(path, null).Dispose());
        RejectArchive(() => SessionArchive.Load(path, "invalid-fixture-passphrase"u8.ToArray()).Dispose());
        var damaged = File.ReadAllBytes(path);
        damaged[^1] ^= 1;
        var altered = Path.Combine(source.Root, "damaged.relayterm");
        File.WriteAllBytes(altered, damaged);
        RejectArchive(() => SessionArchive.Load(altered, passphrase).Dispose());

        var oldPassword = store.Profiles.Single(p => p.Auth == AuthMode.Password);
        string oldKey = store.Profiles.Single(p => p.Auth == AuthMode.PublicKey).Identity!;
        using var decoded = SessionArchive.Load(path, passphrase);
        var password = decoded.Sessions.Single(s => s.Auth == AuthMode.Password).Password!;
        var key = decoded.Keys.Single();
        Check(password.SequenceEqual(Encoding.UTF8.GetBytes(DummyPassword)) &&
              key.SequenceEqual(File.ReadAllBytes(oldKey)), "Decrypted credentials differ from the source.");
        foreach (bool portable in new[] { false, true })
        {
            using var target = new Fixture();
            var destination = ArchiveStoreFor(target, portable);
            destination.RestoreArchive(decoded, ImportMode.Add);
            var restored = ArchiveStoreFor(target, portable);
            var login = restored.Profiles.Single(p => p.Auth == AuthMode.Password);
            Check(login.CredentialId != null && login.CredentialId != oldPassword.CredentialId &&
                  (login with { CredentialId = null }) == (oldPassword with { CredentialId = null }),
                "Restored password needs its own local credential ID and the original SSH endpoint.");
            var bytes = PasswordVault.Read(login, ArchiveVault(target));
            try { Check(bytes != null && bytes.SequenceEqual(password), "Password missing from destination vault."); }
            finally { if (bytes != null) CryptographicOperations.ZeroMemory(bytes); }
            var pem = restored.Profiles.Single(p => p.Auth == AuthMode.PublicKey).Identity;
            Check(pem != null && pem.StartsWith(target.Root + "\\", StringComparison.OrdinalIgnoreCase) &&
                  File.ReadAllBytes(pem).SequenceEqual(key), "Restored key must be recreated under the new installation.");
        }
        decoded.Dispose();
        Check(password.All(b => b == 0) && key.All(b => b == 0), "Disposal retained decrypted credential buffers.");
    }

    private static void ArchiveImportModes()
    {
        using var source = new Fixture();
        var origin = ArchiveStoreFor(source);
        origin.SaveFolder(null, "", Saved.Folder);
        origin.SaveFolder(null, "", "빈 폴더");
        origin.SaveSession(null, Saved);
        var added = Saved with { Name = "added", Port = 2022 };
        origin.SaveSession(null, added);
        using var archive = origin.CreateArchive([], origin.Folders, false, false);
        foreach (var mode in new[] { ImportMode.Add, ImportMode.Update, ImportMode.Replace })
        {
            using var target = new Fixture();
            var store = ArchiveStoreFor(target);
            store.SaveFolder(null, "", Saved.Folder);
            var conflict = Saved with { Host = "before.invalid" };
            var unrelated = Saved with { Folder = "", Name = "local" };
            store.SaveSession(null, conflict);
            store.SaveSession(null, unrelated);
            var before = File.ReadAllBytes(store.FilePath);
            store.RestoreArchive(archive, mode);
            Check(store.LastBackup != null && File.ReadAllBytes(store.LastBackup).SequenceEqual(before),
                $"Missing pre-import backup in {mode}.");
            var saved = ArchiveStoreFor(target);
            Check(saved.Folders.Contains("빈 폴더") && saved.Profiles.Contains(added) &&
                  saved.Profiles.Contains(mode == ImportMode.Add ? conflict : Saved) &&
                  saved.Profiles.Contains(unrelated) == (mode != ImportMode.Replace) &&
                  saved.Profiles.Count == (mode == ImportMode.Replace ? 2 : 3), $"Incorrect archive merge in {mode}.");
        }
    }

    private static void ArchiveUpdateCredentials()
    {
        using var dir = new Fixture();
        var store = ArchiveStoreFor(dir);
        store.SaveFolder(null, "", Saved.Folder);
        var original = store.SaveWithPassword(null, Saved with { Identity = FixturePem(dir) }, "existing"u8.ToArray());
        var item = new ArchiveSession(original.Name, original.Folder, original.Host, original.Port, original.User,
            AuthMode.Password, null, null);
        void Update(ArchiveSession session)
        {
            using var archive = new SessionArchive([Saved.Folder], [session], []);
            store.RestoreArchive(archive, ImportMode.Update);
            store.Load();
        }
        Update(item);
        Check(store.Profiles.Single() == original && PasswordVault.Exists(original, ArchiveVault(dir)),
            "Updating an unchanged endpoint with metadata lost local credentials.");
        Update(item with { Password = "replacement"u8.ToArray() });
        var replacement = store.Profiles.Single();
        var bytes = PasswordVault.Read(replacement, ArchiveVault(dir));
        try
        {
            Check(replacement.CredentialId != original.CredentialId && !PasswordVault.Exists(original, ArchiveVault(dir))
                  && bytes != null && bytes.AsSpan().SequenceEqual("replacement"u8),
                "Explicitly supplied password did not replace the existing credential.");
        }
        finally { if (bytes != null) CryptographicOperations.ZeroMemory(bytes); }
        Update(item with { Auth = AuthMode.PublicKey });
        var changed = store.Profiles.Single();
        Check(changed.Auth == AuthMode.PublicKey && changed.Identity == original.Identity &&
              changed.CredentialId == null && !PasswordVault.Exists(replacement, ArchiveVault(dir)),
            "Authentication mode change should preserve the key and remove the password.");
        Update(item with { Port = 2222, Auth = AuthMode.PublicKey });
        Check(store.Profiles.Single().Identity == null && File.Exists(original.Identity),
            "A different endpoint inherited the existing key or deleted its source file.");
    }

    private static void ArchiveRollback()
    {
        using var source = new Fixture();
        using var destination = new Fixture();
        var origin = ArchiveSource(source);
        using var archive = origin.CreateArchive(origin.Profiles, [], true, true);
        var live = ArchiveStoreFor(destination);
        var previous = live.SaveWithPassword(null, Saved with { Folder = "" }, "existing"u8.ToArray());
        var stale = ArchiveStoreFor(destination);
        live.SaveFolder(null, "", "concurrent edit");
        var before = destination.Snapshot();
        RejectArchive(() => stale.RestoreArchive(archive, ImportMode.Replace));
        Check(stale.Profiles.Single() == previous && before.SequenceEqual(destination.Snapshot()),
            "Failed import left keys, passwords or partial settings in the destination.");

        var invalid = new ArchiveSession("bad", "", Saved.Host, 22, Saved.User, AuthMode.PublicKey, null, 0);
        using var missingKey = new SessionArchive([], [invalid], []);
        RejectArchive(() => live.RestoreArchive(missingKey, ImportMode.Replace));
        Check(before.SequenceEqual(destination.Snapshot()), "Invalid key reference changed the store.");
    }
}
