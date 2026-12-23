using System.Security.Cryptography;
using System.Text;
using RelayTerm;

internal static partial class Program
{
    private static readonly SftpSettings CustomSftp = new("~/공유 자료/배포", PreferCurrent: false,
        HideDialog: true, KeepAlive: false, UseSshAuth: false, Conflict: SftpConflict.Replace, User: @"TEAM\배포");

    private static void SftpValidation()
    {
        Check(Saved.Sftp == new SftpSettings("~", true, false, true, true, SftpConflict.Ask, ""),
            "New sessions need safe SFTP defaults.");
        foreach (var path in new[] { "~", "~/target", "/home/dev", "release/내 파일", "/C:/Users/demo", "/" })
            new SftpSettings(path).Validate();
        foreach (var path in new[] { "", " ", "../parent", "/dest/../temp", "~/..", "a\\b", "a\nb", "/a\u202eb",
                     "sftp://host/file", "C:/temp", "/a//b", "target\0", "a\u2028b", new string('a', 4097) })
            Reject(new SftpSettings(path).Validate, "Unsafe SFTP destination.");
        foreach (var user in new[] { "a b", "-bad", "user@host", "x\n", "a|b" })
            Reject(new SftpSettings(User: user).Validate, "Unsafe SFTP username.");
        Reject(new SftpSettings(Conflict: (SftpConflict)3).Validate, "Invalid conflict policy.");
    }

    private static void SftpPersistence()
    {
        foreach (var portable in new[] { false, true })
        {
            using var dir = new Fixture();
            var store = ArchiveStoreFor(dir, portable);
            var original = store.SaveWithPassword(null, Saved with { Folder = "", Identity = FixturePem(dir) },
                "fixture-password"u8.ToArray());
            var stale = ArchiveStoreFor(dir, portable);
            var updated = store.SaveSftp(original, CustomSftp);
            Check(updated == (original with { Sftp = CustomSftp }) && PasswordVault.Exists(original, ArchiveVault(dir)),
                "An SFTP-only edit changed SSH credentials.");
            ExpectStoreError(() => stale.SaveSftp(original, new SftpSettings("/stale")));
            ExpectStoreError(() => store.SaveSftp(original, new SftpSettings("/also-stale")));
            ExpectStoreError(() => store.SaveSftp(updated, CustomSftp with { Folder = "../bad" }));
            Check(ArchiveStoreFor(dir, portable).Profiles.Single() == updated &&
                  Directory.GetFiles(ArchiveVault(dir)).Length == 1 &&
                  !File.ReadAllText(store.FilePath).Contains("fixture-password"),
                "SFTP persistence lost data or added a separate secret.");
            store.Import(new Catalog([Saved with { Folder = "" }], []), ImportMode.Update);
            Check(store.Profiles.Single() == updated, "INI refresh discarded local SFTP preferences.");
            store.Import(new Catalog([Saved with { Folder = "", Host = "changed.invalid" }], []), ImportMode.Update);
            Check(store.Profiles.Single() == (Saved with { Folder = "", Host = "changed.invalid" }),
                "INI refresh reused another endpoint's credentials or preferences.");
        }
    }

    private static void SftpBatch()
    {
        using var dir = new Fixture();
        var store = ArchiveStoreFor(dir);
        var first = store.SaveWithPassword(null, Saved with { Folder = "" }, "fixture"u8.ToArray());
        var other = Saved with { Folder = "", Name = "other" };
        store.SaveSession(null, other);
        var all = new BatchSftp(CustomSftp.Folder, CustomSftp.PreferCurrent, CustomSftp.HideDialog,
            CustomSftp.KeepAlive, CustomSftp.UseSshAuth, CustomSftp.Conflict, CustomSftp.User);
        var changes = new BatchAuth { Sftp = all };
        store.ApplyBatch([first], changes, null);
        var selected = first with { Sftp = CustomSftp };
        Check(ArchiveStoreFor(dir).Profiles.SequenceEqual([selected, other]) && changes.Preview(first) == selected &&
              new BatchAuth().Preview(selected) == selected, "Batch selection or SFTP preview changed unrelated data.");
        var before = dir.Snapshot();
        ExpectStoreError(() => store.ApplyBatch([selected, other],
            changes with { Sftp = all with { User = "-bad" } }, null));
        Check(before.SequenceEqual(dir.Snapshot()), "Invalid SFTP batch changed local files.");
        var hideOnly = new BatchAuth { Sftp = new BatchSftp(HideDialog: true) };
        store.ApplyBatch([selected, other], hideOnly, null);
        var hidden = other with { Sftp = other.Sftp with { HideDialog = true } };
        Check(ArchiveStoreFor(dir).Profiles.SequenceEqual([selected, hidden]) &&
              PasswordVault.Exists(selected, ArchiveVault(dir)), "Changing just visibility reset unrelated SFTP or SSH fields.");
        var rename = new BatchAuth { Sftp = new BatchSftp(User: "just-sftp") };
        Check(rename.Preview(selected).Sftp == (CustomSftp with { User = "just-sftp" }) &&
              rename.Preview(hidden) == hidden && new BatchSftp(User: "").Apply(CustomSftp).User == "",
              "SFTP username edit affected SSH authentication or did not clear the separate username.");
        var combined = new BatchAuth(User: "changed") { Sftp = new BatchSftp(Folder: "/new", HideDialog: true) };
        Check(combined.Preview(selected).Sftp == (CustomSftp with { Folder = "/new", HideDialog = false }),
            "Simultaneous account and SFTP path edits must show the upload dialog.");
        store.ApplyBatch([selected, hidden], new BatchAuth { Sftp = new BatchSftp(HideDialog: false) }, null);
        selected = store.Profiles[0];
        Check(selected.Sftp == (CustomSftp with { HideDialog = false }) && store.Profiles[1] == other,
            "Explicit false must not be treated as unchanged.");
        selected = store.SaveSftp(selected, CustomSftp);
        store.ApplyBatch([selected, other], new BatchAuth(User: "another"), null);
        Check(store.Profiles[0].Sftp == (CustomSftp with { HideDialog = false }) &&
              store.Profiles[1].Sftp == other.Sftp, "Changing accounts silently reused an upload target.");
    }

    private static void SftpServerChange()
    {
        using var dir = new Fixture();
        var store = ArchiveStoreFor(dir);
        var first = Saved with { Folder = "", Identity = FixturePem(dir), Sftp = CustomSftp };
        store.SaveSession(null, first);
        var expected = CustomSftp with { HideDialog = false };
        foreach (var next in new[] { first with { Host = "new.invalid" }, first with { Port = 2022 }, first with { User = "new" } })
        {
            store.SaveSession(first, next);
            Check(store.Profiles.Single() == (next with { Sftp = expected }), "Endpoint edit lost a PEM or bypassed confirmation.");
            store.SaveSession(store.Profiles.Single(), first);
            Check(store.Profiles.Single() == (first with { Sftp = expected }),
                "Returning to the old address also needs confirmation before automatic upload.");
            // Re-enable automatic uploads on the now unchanged address for the next case.
            store.SaveSftp(store.Profiles.Single(), CustomSftp);
        }
        var saved = store.SaveWithPassword(first, first with { Port = 2222 }, "fixture"u8.ToArray());
        Check(saved.Sftp == expected && saved == ArchiveStoreFor(dir).Profiles.Single(),
            "Password-save result disagreed with stored SFTP settings.");
    }

    private static void SftpArchiveRoundTrip()
    {
        using var source = new Fixture();
        var origin = ArchiveStoreFor(source);
        var session = Saved with { Folder = "", Sftp = CustomSftp };
        origin.SaveSession(null, session);
        using var archive = origin.CreateArchive([session], [], false, false);
        string path = Path.Combine(source.Root, "sftp.relayterm");
        foreach (var passphrase in new byte[]?[] { null, "test-export-passphrase"u8.ToArray() })
        {
            archive.Save(path, passphrase);
            Check(File.ReadAllBytes(path).AsSpan().StartsWith("RLYTERM2"u8), "Missing v2 archive marker.");
            using var loaded = SessionArchive.Load(path, passphrase);
            Check(loaded.Sessions.Single().Sftp == CustomSftp && loaded.Keys.Length == 0 &&
                  loaded.Sessions.Single().Password == null, "SFTP archive lost metadata or included a secret.");
            using var target = new Fixture();
            var destination = ArchiveStoreFor(target);
            destination.SaveSession(null, session with { Sftp = new SftpSettings() });
            destination.RestoreArchive(loaded, ImportMode.Update);
            Check(ArchiveStoreFor(target).Profiles.Single() == session, "Imported SFTP preferences were not applied.");
        }
    }

    private static SftpSettings NavigationSettings => new()
    {
        PathSync = PathSyncMode.Both,
        Bookmarks = [new("로그", "/app/logs"), new("배포", "/srv/it's here"), new("루트", "/")]
    };

    private static void BookmarkPersistence()
    {
        using var dir = new Fixture();
        var store = ArchiveStoreFor(dir);
        var p = Saved with { Folder = "", Sftp = NavigationSettings };
        store.SaveSession(null, p);
        var other = p with { Name = "second", Sftp = new() };
        store.SaveSession(null, other);
        store.SaveFolder(null, "", "prod");
        store.MoveItems([p], new("prod"));
        store = ArchiveStoreFor(dir);
        Check(store.Profiles.Single(x => x.Name == p.Name).Sftp == NavigationSettings &&
            store.Profiles.Contains(other), "Navigation isolated by session, including after move and reload.");
        var moved = p with { Folder = "prod" };
        var prior = File.ReadAllBytes(store.FilePath);
        foreach (var path in new[] { "../etc", "/a/../b", "/a\nb", "/abc/", "/a\u202eb" })
            ExpectStoreError(() => store.SaveSftp(moved, NavigationSettings with { Bookmarks = [new("test", path)] }));
        ExpectStoreError(() => store.SaveSftp(moved, NavigationSettings with { Bookmarks = [new("a", "/a"), new("b", "/a")] }));
        ExpectStoreError(() => store.SaveSftp(moved, NavigationSettings with { PathSync = (PathSyncMode)10 }));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(prior), "Invalid bookmarks cannot alter the document.");
        var updated = moved with { Host = "changed.invalid" };
        store.SaveSession(moved, updated);
        Check(store.Profiles.Single(x => x.Name == p.Name).Sftp.PathSync == PathSyncMode.SshToSftp,
            "Endpoint change requires opt-in before sending cd.");
    }

    private static void BookmarkArchive()
    {
        using var dir = new Fixture();
        var store = ArchiveStoreFor(dir);
        var p = Saved with { Folder = "", Sftp = NavigationSettings };
        store.SaveSession(null, p);
        using var export = store.CreateArchive([p], [], false, false);
        var file = Path.Combine(dir.Root, "navigation.relayterm");
        foreach (var pass in new byte[]?[] { null, "test-export-passphrase"u8.ToArray() })
        {
            export.Save(file, pass);
            Check(File.ReadAllBytes(file).AsSpan().StartsWith("RLYTERM3"u8), "Expected v3 navigation data.");
            using var imported = SessionArchive.Load(file, pass);
            using var copy = new Fixture();
            ArchiveStoreFor(copy).RestoreArchive(imported, ImportMode.Add);
            Check(ArchiveStoreFor(copy).Profiles.Single() == p, "Bookmark order and sync mode round trip.");
        }
        using var old = new SessionArchive([], [new(p.Name, "", p.Host, p.Port, p.User, p.Auth, null, null, new())], []);
        old.Save(file, null);
        using var legacy = SessionArchive.Load(file, null);
        store.RestoreArchive(legacy, ImportMode.Update);
        Check(store.Profiles.Single() == p, "Matching older exports preserve existing navigation metadata.");
    }

    private static void ShellReadiness()
    {
        var dir = new RemoteDirectory();
        dir.Observe("\x1b]7;file://host/app\a");
        Check(!dir.ShellState.Ready, "A path is not a prompt.");
        dir.Observe("\x1b]133;A\a\x1b]133;B");
        Check(!dir.ShellState.Ready, "A truncated marker must not authorize input.");
        dir.Observe("ogus\a");
        Check(!dir.ShellState.Ready, "Malformed prompt marker.");
        dir.Observe("\x1b]13");
        dir.Observe("3;A\a$ \x1b]133;B\a");
        Check(dir.ShellState.Ready && dir.Current == "/app", "Split shell prompt markers preserve cwd.");
        dir.ObserveInput("draft");
        Check(dir.ShellState.Draft && !dir.ShellState.Ready, "Preserve partial shell input.");
        dir.ObserveInput("\r");
        dir.Observe("\x1b]633;C\a");
        Check(!dir.ShellState.Ready && dir.ShellState.Executing, "Executing is not a prompt.");
        dir.Observe("\x1b]633;D;0\a\x1b]633;A\a$\x1b]633;B\a");
        Check(dir.ShellState.Ready && !dir.ShellState.Executing, "Completed command returns to prompt.");
        Check(RemoteDirectory.CdCommand("/a b/it's $HOME;다") == "cd '/a b/it'\\''s $HOME;다'\r",
            "The path is a single quoted literal.");
        foreach (var path in new[] { "home", "/a\nb", "/a\rb", "/a\u001bb", "/a/../b", "/x\u2028y" })
            ExpectStoreError(() => RemoteDirectory.CdCommand(path));
        ExpectStoreError(() => RemoteDirectory.CdCommand("/" + new string('\'', 1000)));
    }

    private static void SftpArchiveV1()
    {
        using var dir = new Fixture();
        // Encode the old layout independently; its session data ends with the password length.
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true);
        void Text(string text)
        {
            byte[] value = Encoding.UTF8.GetBytes(text);
            writer.Write(value.Length);
            writer.Write(value);
        }
        writer.Write(0); writer.Write(1); writer.Write(0);
        Text(Saved.Name); Text(""); Text(Saved.Host); Text(Saved.User);
        writer.Write(Saved.Port); writer.Write((int)Saved.Auth); writer.Write(-1); writer.Write(-1);
        writer.Flush();
        var bytes = payload.ToArray();
        var path = Path.Combine(dir.Root, "legacy.relayterm");
        File.WriteAllBytes(path, [.. "RLYTERM1"u8, 0, .. BitConverter.GetBytes(bytes.Length), .. SHA256.HashData(bytes), .. bytes]);
        using var archive = SessionArchive.Load(path, null);
        var store = ArchiveStoreFor(dir);
        store.RestoreArchive(archive, ImportMode.Add);
        var restored = store.Profiles.Single();
        Check(restored == (Saved with { Folder = "" }), "Legacy session did not receive SFTP defaults.");
        var changed = store.SaveSftp(restored, CustomSftp);
        store.RestoreArchive(archive, ImportMode.Update);
        Check(store.Profiles.Single() == changed, "Legacy metadata reset an unchanged endpoint's SFTP preferences.");
    }
}
