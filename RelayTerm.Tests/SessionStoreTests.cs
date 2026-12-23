using System.Text.Json;
using RelayTerm;

internal static partial class Program
{
    // Explicitly seed tests that need a nonempty first launch.
    private static SessionStore OpenStore(Fixture install, Fixture source, bool portable = false)
    {
        var store = new SessionStore(Path.Combine(install.Root, "Config"), portable);
        store.Load(source.Root);
        return store;
    }

    private static void FirstRunOnly()
    {
        foreach (bool portable in new[] { false, true })
        {
            using var adjacent = new Fixture();
            adjacent.Add(@"Other\unexpected", Session);
            File.WriteAllText(Path.Combine(adjacent.Root, "KeyLinks.json"), "invalid");
            var fresh = new SessionStore(adjacent.Root, portable);
            fresh.Load();
            Check(fresh.Profiles.Count == 0 && fresh.Folders.Count == 0 && fresh.Warnings.Count == 0,
                "Startup must ignore adjacent INI sessions and legacy key links.");
            fresh.SaveFolder(null, "", Saved.Folder);
            fresh.SaveSession(null, Saved);
            var reopened = new SessionStore(adjacent.Root, portable);
            reopened.Load();
            Check(reopened.Profiles.SequenceEqual([Saved]), "Startup did not preserve the user's own session.");
        }
        using var source = new Fixture();
        using var install = new Fixture();
        using (var missingKey = new Fixture())
        {
            missingKey.Add("missing", Session + "\r\nS:\"Identity Filename V2\"=" + Path.Combine(missingKey.Root, "missing.pem"));
            var incoming = Catalog.Load(missingKey.Root);
            Check(incoming.Profiles.Single().Auth == AuthMode.Ask &&
                incoming.Warnings.Single().Contains("연결할 때 인증 방식을 선택"),
                "A missing PEM must explain the new session's actual login prompt.");
        }
        source.Add("original", Session);
        var before = source.Snapshot();
        var store = OpenStore(install, source);
        Check(store.Profiles.Single().Name == "original" && File.Exists(store.FilePath), "First import failed.");
        Check(!File.ReadAllText(store.FilePath).Contains("SAMPLE_DO_NOT_USE"), "Copied private fields.");
        Check(before.SequenceEqual(source.Snapshot()), "Initial import changed source files.");

        source.Add("original", Session.Replace("node.example", "changed.invalid"));
        source.Add("extra", Session);
        before = source.Snapshot();
        store.Load(source.Root);
        Check(store.Profiles.Single().Host == "node.example", "Refresh unexpectedly imported external changes.");
        store.DeleteSession(store.Profiles.Single());
        store.Load(source.Root);
        Check(store.Profiles.Count == 0 && OpenStore(install, source).Profiles.Count == 0,
            "Deleted sessions were reimported on refresh or restart.");
        Check(before.SequenceEqual(source.Snapshot()), "An edit changed source files.");
    }

    private static void SessionAndFolderEdits()
    {
        using var source = new Fixture();
        using var install = new Fixture();
        Directory.CreateDirectory(Path.Combine(source.Root, "Sessions", "빈 폴더"));
        var store = OpenStore(install, source);
        Check(store.Folders.Contains("빈 폴더"), "Lost empty source folder.");
        var parent = store.SaveFolder(null, "", "개발");
        var child = store.SaveFolder(null, parent, "API");
        var peer = store.SaveFolder(null, "", "개발2");
        var item = Saved with { Folder = child };
        var other = Saved with { Folder = peer };
        store.SaveSession(null, item);
        store.SaveSession(null, other);
        var moved = store.SaveFolder(parent, "빈 폴더", "테스트");
        store = OpenStore(install, source);
        Check(moved == @"빈 폴더\테스트" && store.Folders.Contains(moved + @"\API") &&
              !store.Folders.Contains(parent) && !store.Folders.Contains(child), "Nested move lost folder structure.");
        var nested = item with { Folder = moved + @"\API" };
        Check(store.Profiles.Contains(nested) && store.Profiles.Contains(other), "Moved an unrelated prefix.");
        var edited = other with { Folder = "", Name = "운영", Host = "new.invalid", User = "app", Port = 2201 };
        store.SaveSession(other, edited);
        store.DeleteFolder(moved);
        store = OpenStore(install, source);
        Check(store.Profiles.Single() == edited && store.Folders.ToHashSet().SetEquals([peer, "빈 폴더"]),
            "Folder removal or session edit did not persist correctly.");
    }

    private static void SessionTreeMoves()
    {
        using var install = new Fixture();
        string vault = Path.Combine(install.Root, "vault");
        var store = new SessionStore(install.Root, false, vault);
        store.Load();
        var a = Saved with { Folder = "", Name = "A", Sftp = new("~/custom", HideDialog: true) };
        var b = Saved with { Folder = "A", Name = "B" };
        var c = Saved with { Folder = @"A\Sub", Name = "C" };
        store.Import(new Catalog([a, b, c], []) { Folders = ["A", @"A\Sub", "B"] }, ImportMode.Add);
        byte[] password = "tree-move-fixture"u8.ToArray();
        c = store.SaveWithPassword(c, c, password);
        Check(!File.ReadAllText(store.FilePath).Contains("TreeOrder"), "Legacy uncustomized order needs no extra metadata.");
        store.MoveItems([a], new("", "A"));
        store.MoveItems(["B"], new("", a));
        store.Load();
        Check(store.TreePosition("B") < store.TreePosition(a) && store.TreePosition(a) < store.TreePosition("A"),
            "Session and folder with the same name have independent positions.");
        store.MoveItems([b], new("A", @"A\Sub"));
        store.MoveItems(["A"], new("B"));
        store.Load();
        b = b with { Folder = @"B\A" };
        c = c with { Folder = @"B\A\Sub" };
        Check(store.Profiles.Contains(a) && store.Profiles.Contains(b) && store.Profiles.Contains(c) &&
            store.TreePosition(b) < store.TreePosition(c.Folder), "Folder move preserves subtree order and unrelated names.");
        store.SaveFolder(@"B\A", "B", "Moved");
        b = b with { Folder = @"B\Moved" };
        c = c with { Folder = @"B\Moved\Sub" };
        store.SaveSession(b, b with { Name = "Renamed" });
        b = b with { Name = "Renamed" };
        store.Load();
        Check(store.TreePosition(b) < store.TreePosition(c.Folder), "Renames keep custom positions.");
        store.MoveItems([a, c], new(b.Folder, b, true));
        a = a with { Folder = b.Folder };
        c = c with { Folder = b.Folder };
        store.Load();
        Check(store.Profiles.SequenceEqual([b, a, c]), "Multiple items moved after a sibling in display order.");
        store.MoveItems([a], new("B"));
        store.MoveItems([a with { Folder = "B" }], new(""));
        store.Load();
        Check(store.Profiles.Last() == a with { Folder = "" }, "Move to ancestor then root preserves session settings.");
        Check(store.Profiles.Contains(c) && PasswordVault.Read(c, vault)!.SequenceEqual(password),
            "Folder and multiple session moves keep the same credential usable.");
        store.DeleteSession(b);
        store.Load();
        Check(store.TreePosition(b) == int.MaxValue, "Deletion prunes stored order.");
    }

    private static void SessionSorting()
    {
        using var install = new Fixture();
        var store = new SessionStore(install.Root, false);
        store.Load();
        var labels = new[] { "10.0.0.2", "10.0.0.10", "10.0.0.100", "10.0.2.1", "10.0.10.1", "10.1.0.1", "10.10.0.1", "100.0.0.1" };
        var sessions = labels.Reverse().Select(s => Saved with { Name = s, Folder = "운영" }).ToArray();
        store.Import(new Catalog(sessions, []) { Folders = ["운영", @"운영\Web10", @"운영\Web2", "품질"] }, ImportMode.Add);
        string[] Names() => store.SortSiblings("운영", store.Profiles, p => p).Select(p => p.Name).ToArray();
        store.SortSessions("운영", SessionSort.Ascending);
        store.Load();
        Check(Names().SequenceEqual(labels) && store.SortMode("") == SessionSort.Custom &&
            store.SortMode("품질") == SessionSort.Custom && store.SortMode(@"운영\Web2") == SessionSort.Custom &&
            store.SortMode(null) == null, "Sort only immediate children and compare every IPv4 octet numerically.");
        var children = store.Folders.Where(f => f.StartsWith(@"운영\")).Cast<object>().Concat(store.Profiles);
        Check(store.SortSiblings("운영", children, item => item).Take(2).SequenceEqual(new object[] { @"운영\Web2", @"운영\Web10" }),
            "Natural folder order before sessions.");
        store.SortSessions(null, SessionSort.Descending);
        store.Load();
        Check(Names().SequenceEqual(labels.Reverse()) && store.SortMode(null) == SessionSort.Descending &&
            store.SortMode("") == SessionSort.Descending && store.SortMode(@"운영\Web2") == SessionSort.Descending,
            "Global sort replaces overrides, including root and nested folders.");
        store.SortSessions(null, SessionSort.Ascending);
        store.MoveItems([sessions[0]], new("운영", sessions[^1]));
        store.Load();
        Check(Names().SequenceEqual(labels.TakeLast(1).Concat(labels.SkipLast(1))) &&
            store.SortMode("운영") == SessionSort.Custom && store.SortMode("품질") == SessionSort.Ascending,
            "Dragging in a sorted folder starts from visible order, keeping other folders sorted.");
        store.SortSessions("운영", SessionSort.External);
        Check(Names().SequenceEqual(labels.Reverse()), "External import sequence retained after drag.");
        store.SortSessions("운영", SessionSort.Custom);
        Check(Names().SequenceEqual(labels.TakeLast(1).Concat(labels.SkipLast(1))), "Restore mixed manual order.");
        store.SaveFolder("운영", "", "Production");
        store.MoveItems(["Production"], new("품질"));
        store.Load();
        Check(store.SortMode(@"품질\Production") == SessionSort.Custom &&
            store.SortMode("운영") == SessionSort.Ascending, "Sort overrides follow a folder rename and move.");
        store.DeleteFolder(@"품질\Production");
        Check(!File.ReadAllText(store.FilePath).Contains("Production"), "Deleted folders leave no sort metadata.");
    }

    private static void ExternalSorting()
    {
        using var install = new Fixture();
        using var source = new Fixture();
        var store = new SessionStore(install.Root, false);
        store.Load();
        var original = new[] { 54, 56, 55, 52, 51, 53 }.Select(n => $"172.16.104.{n}").ToArray();
        foreach (var label in original) source.Add(@"운영\" + label, Session);
        source.Add(@"운영\__FolderData__", "S:\"Session List\"=" + string.Join(':', original));
        var manual = original.TakeLast(1).Concat(original.SkipLast(1)).ToArray();
        foreach (var label in manual)
        {
            if (store.Folders.Count == 0) store.SaveFolder(null, "", "운영");
            store.SaveSession(null, Saved with { Folder = "운영", Name = label });
        }
        var old = store.Profiles.ToArray();
        string[] Names() => store.SortSiblings("운영", store.Profiles, p => p).Select(p => p.Name).ToArray();
        Check(!store.HasExternalOrder, "Legacy configuration has no original INI sequence.");
        ExpectStoreError(() => store.SortSessions("운영", SessionSort.External, new Catalog([], [])));
        store.SortSessions("운영", SessionSort.External, Catalog.Load(source.Root));
        store.Load();
        Check(store.HasExternalOrder && Names().SequenceEqual(original) && old.SequenceEqual(store.Profiles),
            "Read only the external order, without replacing saved endpoints or manual order.");
        store.SortSessions("운영", SessionSort.Ascending);
        Check(Names().SequenceEqual(original.Order()), "Sort production addresses from .51 through .56.");
        store.SortSessions(null, SessionSort.Custom);
        Check(Names().SequenceEqual(manual), "Manual sequence restored.");
        store.Import(new Catalog(old.Reverse().ToArray(), []) { Folders = ["운영"] }, ImportMode.Add);
        Check(Names().SequenceEqual(manual), "Refreshing INI metadata leaves manual order alone.");
        store.SortSessions(null, SessionSort.External);
        store.Load();
        Check(Names().SequenceEqual(manual.Reverse()), "Add-only import refreshes source positions for known sessions.");
    }

    private static void InvalidTreeMoves()
    {
        using var install = new Fixture();
        var store = new SessionStore(install.Root, false);
        store.Load();
        var a = Saved with { Folder = "A" };
        var b = a with { Folder = "B", Name = a.Name.ToUpperInvariant() };
        store.Import(new Catalog([a, b], []) { Folders = ["A", @"A\Sub", "B", @"B\sub"] }, ImportMode.Add);
        var before = File.ReadAllBytes(store.FilePath);
        ExpectStoreError(() => store.MoveItems(["A"], new(@"A\Sub")));
        ExpectStoreError(() => store.MoveItems(["A"], new("A")));
        ExpectStoreError(() => store.MoveItems([@"A\Sub"], new("B")));
        ExpectStoreError(() => store.MoveItems([a], new("B")));
        ExpectStoreError(() => store.MoveItems([a, b], new("")));
        ExpectStoreError(() => store.MoveItems([a], new("A", a)));
        ExpectStoreError(() => store.MoveItems([a], new("", b)));
        ExpectStoreError(() => store.MoveItems([a with { Host = "stale.invalid" }], new("")));
        Check(before.SequenceEqual(File.ReadAllBytes(store.FilePath)), "Rejected drops changed saved data.");
        var other = new SessionStore(install.Root, false);
        other.Load();
        other.SaveFolder(null, "", "Other");
        ExpectStoreError(() => store.MoveItems([a], new("")));
        Check(store.Profiles.Contains(a) && store.TreePosition(a) == int.MaxValue, "Stale drop changed memory.");
        store.Load();
        Check(store.Folders.Contains("Other") && store.Profiles.Contains(a), "Stale drop overwrote another window.");
    }

    private static void ExpectStoreError(Action operation)
    {
        try { operation(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidDataException or JsonException)
        {
            return;
        }
        throw new InvalidOperationException("Invalid store operation succeeded.");
    }

    private static void InvalidEdits()
    {
        using var source = new Fixture();
        using var install = new Fixture();
        source.Add(@"Parent\Child\Demo", Session);
        var store = OpenStore(install, source);
        var profile = store.Profiles.Single();
        var before = File.ReadAllBytes(store.FilePath);
        ExpectStoreError(() => store.SaveFolder("Parent", profile.Folder, "Loop"));
        ExpectStoreError(() => store.SaveFolder(null, "", "parent"));
        ExpectStoreError(() => store.SaveFolder(null, "Parent", ".."));
        ExpectStoreError(() => store.SaveFolder(null, "", @"nested\folder"));
        ExpectStoreError(() => store.SaveSession(null, profile with { Name = "demo" }));
        ExpectStoreError(() => store.SaveSession(profile, profile with { Name = " " }));
        ExpectStoreError(() => store.SaveSession(profile, profile with { Host = "-V" }));
        ExpectStoreError(() => store.SaveSession(profile, profile with { Port = 0 }));
        Check(store.Profiles.Single() == profile && store.Folders.ToHashSet().SetEquals(["Parent", profile.Folder]) &&
              before.SequenceEqual(File.ReadAllBytes(store.FilePath)), "Invalid edit mutated the store.");
    }

    private static void ImportConflicts()
    {
        using var source = new Fixture();
        source.Add(@"팀\demo", Session);
        source.Add(@"기존\old", Session);
        var incoming = new Catalog([Saved with { Folder = "팀" }, Saved], []) { Folders = ["팀", Saved.Folder, "빈 폴더"] };
        foreach (var mode in new[] { ImportMode.Add, ImportMode.Update, ImportMode.Replace })
        {
            using var install = new Fixture();
            var store = OpenStore(install, source);
            store.Import(incoming, mode);
            store = OpenStore(install, source);
            var conflict = store.Profiles.Single(p => p.Folder == "팀");
            Check(conflict.Host == (mode == ImportMode.Add ? "node.example" : Saved.Host),
                $"Unexpected conflict resolution in {mode}.");
            var keepOld = mode != ImportMode.Replace;
            Check(store.Profiles.Contains(Saved) && store.Folders.Contains("빈 폴더") &&
                  store.Profiles.Count == (keepOld ? 3 : 2) && store.Folders.Contains("기존") == keepOld &&
                  store.Profiles.Any(p => p.Name == "old") == keepOld, $"Incorrect merge in {mode}.");
        }
    }

    private static void CorruptStore()
    {
        using var source = new Fixture();
        using var install = new Fixture();
        source.Add("one", Session);
        var store = OpenStore(install, source);
        foreach (var corrupt in new[] { "{broken", "null" })
        {
            File.WriteAllText(store.FilePath, corrupt);
            ExpectStoreError(() => OpenStore(install, source));
            Check(File.ReadAllText(store.FilePath) == corrupt, "Damaged data was overwritten by fallback import.");
        }
    }

    private static void ConcurrentEdit()
    {
        using var source = new Fixture();
        using var install = new Fixture();
        var first = OpenStore(install, source);
        var second = OpenStore(install, source);
        first.SaveFolder(null, "", "first");
        ExpectStoreError(() => second.SaveFolder(null, "", "second"));
        second.Load(source.Root);
        Check(second.Folders.SequenceEqual(["first"]), "A stale window overwrote a newer edit.");
    }

    private static void ImportKeysAndBackup()
    {
        using var install = new Fixture();
        using var source = new Fixture();
        string key = Path.Combine(install.Root, "test.pem");
        File.WriteAllText(key, "placeholder");
        var store = OpenStore(install, source, true);
        store.SaveFolder(null, "", Saved.Folder);
        store.SaveSession(null, Saved with { Identity = key });
        var original = File.ReadAllText(store.FilePath);
        store.Import(new Catalog([Saved], []), ImportMode.Update);
        Check(File.ReadAllText(store.LastBackup!) == original && store.Profiles.Single().Identity == key,
            "Missing backup or a matching endpoint lost its key.");
        store.Import(new Catalog([Saved with { Port = 2222 }], []), ImportMode.Update);
        Check(store.Profiles.Single().Identity == null, "Key silently migrated to a different endpoint.");
        ExpectStoreError(() => store.Import(new Catalog([Saved], ["incomplete"]), ImportMode.Replace));
        Check(File.Exists(key) && store.Profiles.Single().Port == 2222, "Unsafe replacement changed data.");
    }

    private static void PortableSessionMove()
    {
        using var first = new Fixture();
        using var second = new Fixture();
        using var source = new Fixture();
        source.Add("explicit", Session);
        const string relative = @"Keys\테스트 키.pem";
        foreach (var install in new[] { first, second })
        {
            Directory.CreateDirectory(Path.Combine(install.Root, "Keys"));
            Directory.CreateDirectory(Path.Combine(install.Root, "Config"));
            File.WriteAllText(Path.Combine(install.Root, relative), "SAMPLE_KEY_CONTENT");
        }
        var store = OpenStore(first, source, portable: true);
        var initial = store.Profiles.Single();
        Check(initial.Name == "explicit", "Portable store ignored an explicit first-run source.");
        var edited = initial with { Identity = Path.Combine(first.Root, relative) };
        store.SaveSession(initial, edited);
        Check(store.Profiles.Single() == edited, "In-memory identity must be absolute.");
        var text = File.ReadAllText(store.FilePath);
        Check(!text.Contains("SAMPLE_KEY_CONTENT") && !text.Contains(Path.GetFileName(first.Root)),
            "Portable store persisted key content or an installation-specific path.");
        File.Copy(store.FilePath, Path.Combine(second.Root, "Config", Path.GetFileName(store.FilePath)));
        var moved = OpenStore(second, source, portable: true);
        Check(moved.Profiles.Single().Identity == Path.Combine(second.Root, relative),
            "Moved portable store did not resolve its relative identity.");
    }

    private static void MigratePortableLinks()
    {
        using var install = new Fixture();
        using var source = new Fixture();
        source.Add("other", Session);
        var folder = Directory.CreateDirectory(Path.Combine(install.Root, "Config", "Sessions", "그룹"));
        File.WriteAllText(Path.Combine(folder.FullName, "saved.ini"), Session);
        var profile = new Profile("saved", "그룹", ShellKind.Ssh, "node.example", 2222, "tester");
        var key = Path.Combine(install.Root, "test.pem");
        File.WriteAllText(key, "placeholder");
        KeysAt(install.Root).Set(profile, key);
        var store = new SessionStore(Path.Combine(install.Root, "Config"), portable: true);
        store.Load();
        Check(store.Profiles.Count == 0, "Portable startup automatically applied adjacent INI sessions.");
        store.Import(store.ReadImport(Path.Combine(install.Root, "Config")), ImportMode.Add);
        var migrated = store.Profiles.Single();
        Check(migrated == profile with { Identity = key, Auth = AuthMode.Auto } &&
            Arguments(migrated).TakeLast(4).SequenceEqual(["-i", key, "--", profile.Host]),
            "Portable source or legacy PEM link was ignored.");
        store.SaveSession(migrated, profile);
        Check(OpenStore(install, source, portable: true).Profiles.Single() == profile && File.Exists(key),
            "Removed link reappeared on reload or the key file was deleted.");
    }
}
