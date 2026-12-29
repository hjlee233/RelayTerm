using System.Runtime.InteropServices;
using System.Text;
using RelayTerm;

internal static partial class Program
{
    private static int Main()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Action[] cases =
        [
            AppearancePersistence, AppearanceValidation, AppearanceRecovery, AppearanceSuggestions, AppearanceHsv,
            ImportSessions, SkipInvalidSessions, IdentityPaths, MissingConfig, QuickConnect, RejectBadArguments,
            LocalShells, InvalidBundle, PortableKeyLink, PortableKeyMove, PortableMissingKey,
            ConcurrentEdit, ImportKeysAndBackup, AuthRouting, V2Settings, PasswordLifecycle, CheckServerKey,
            BatchPreview, BatchLifecycle, BatchInvalidInputs, BatchStaleRollback,
            ArchiveSelection, ArchivePrivacy, ArchiveEncryption, ArchiveImportModes,
            ArchiveUpdateCredentials, ArchiveRollback,
            SftpValidation, SftpPersistence, SftpBatch, SftpServerChange, SftpArchiveRoundTrip, SftpArchiveV1,
            BookmarkPersistence, BookmarkArchive, ShellReadiness, ReleaseVersions, ReleaseAssets,
            UpdateDownloadChecks, UpdateArchiveChecks, UpdatePreservesData, UpdateInterrupted, UpdatePartialFailure,
            FirstRunOnly, SessionAndFolderEdits, SessionTreeMoves, InvalidTreeMoves, SessionSorting, ExternalSorting,
            InvalidEdits, ImportConflicts, CorruptStore,
            PortableSessionMove, MigratePortableLinks, PortableCredentialIsolation, ExternalImportImpact, ChangedArchiveTarget,
            MatrixDefaultsAndDigits, MatrixImportAndReset, MatrixInvalidInput,
            OscDirectory, LinuxDirectory, DirectoryPriority, DirectoryTimeout, DirectoryRevalidation, DetectedDestination, IntegratedKeyProfile,
            UploadTree, UploadInvalidSelection, UploadDestinations, UploadConflicts, UploadRollback,
            DownloadTree, DownloadCollisions, DownloadNamesAndLinks, DownloadInterrupted,
            RemoteCreateRename, RemoteEditSafety, RemoteDeleteTree, RemoteDeletePreflight, RemoteDeleteInterrupted,
            RemoteMoveTree, RemoteMoveSafety, RemoteMoveConflicts, RemoteMoveInterrupted,
            WheelScreenModes, WheelMouseReports, WheelPrecision, WheelControlStrings, WheelConPty,
            SearchOutput, SearchLimits, SearchMatches, InputSettingsBindings, InputSettingsPersistence, TabCycle, TabReject,
            FileCommands, TextDetection, ViewCleanup, RouteCommands, NoActiveSession, FormatCommands, RejectControlCharacters
        ];
        var failures = 0;
        foreach (var test in cases)
        {
            try
            {
                test();
                Console.WriteLine($"PASS  {test.Method.Name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL  {test.Method.Name}\n{ex}");
            }
        }
        Console.WriteLine($"{cases.Length - failures}/{cases.Length} passed");
        return failures == 0 ? 0 : 1;
    }

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException(message);
    }

    private const string Session = """
        S:"Protocol Name"=SSH2
        S:"Hostname"=node.example
        S:"Username"=tester
        D:"[SSH2] Port"=000008ae
        S:"Firewall Name"=None
        S:"Password V2"=SAMPLE_DO_NOT_USE
        S:"Script Filename"=SAMPLE_DO_NOT_USE
        """;

    private static void ImportSessions()
    {
        using var config = new Fixture();
        const string folder = @"테스트\개발";
        config.Add("Default", Session);
        config.Add(@"테스트\__FolderData__", "S:\"Folder List\"=개발:");
        config.Add(folder + @"\__FolderData__", "S:\"Session List\"=서버B:서버A:", Encoding.GetEncoding(949));
        config.Add(folder + @"\서버A", Session, Encoding.Unicode);
        config.Add(folder + @"\서버B", Session, new UTF8Encoding(true));
        var before = config.Snapshot();
        var catalog = Catalog.Load(config.Root);
        Check(catalog.Profiles.Select(p => p.Name).SequenceEqual(["서버B", "서버A"]),
            "Unexpected sessions or order. Check template exclusion, folder metadata and text encodings.");
        foreach (var profile in catalog.Profiles)
        {
            Check(profile == new Profile(profile.Name, folder, ShellKind.Ssh, "node.example", 2222, "tester"),
                "Nested folder or SSH2 fields were imported incorrectly.");
            var args = Arguments(profile);
            Check(Path.IsPathFullyQualified(args[0]) && Path.GetFileName(args[0]) == "ssh.exe",
                "Expected absolute OpenSSH path.");
            Check(args.Skip(1).SequenceEqual(["-p", "2222", "-l", "tester", "--", "node.example"]),
                "Unexpected SSH arguments.");
        }
        Check(!catalog.Warnings.Any(w => w.Contains("SAMPLE_DO_NOT_USE")), "Warning includes a private field.");
        Check(before.SequenceEqual(config.Snapshot()), "Import changed source files.");
    }

    private static void SkipInvalidSessions()
    {
        using var config = new Fixture();
        config.Add("valid", Session);
        config.Add("broken", Session.Replace("000008ae", "00010000"));
        config.Add("option", Session.Replace("node.example", "-V"));
        config.Add("proxy", Session.Replace("=None", "=CustomProxy"));
        config.Add("telnet", Session.Replace("=SSH2", "=Telnet"));
        var catalog = Catalog.Load(config.Root);
        Check(catalog.Profiles.Single().Name == "valid", "Invalid profiles must not connect directly.");
        Check(catalog.Warnings.Count > 0, "Invalid entries should be reported.");
    }

    private static void IdentityPaths()
    {
        using var config = new Fixture();
        var path = Path.Combine(config.Root, "키 경로.test");
        File.WriteAllText(path, "placeholder");
        var session = Session + "\r\nS:\"Identity Filename V2\"=" + path;
        config.Add("explicit", session + "\r\nD:\"Use Global Public Key\"=00000000");
        config.Add("global", session + "\r\nD:\"Use Global Public Key\"=00000001");
        config.Add("missing", session + ".missing");
        var catalog = Catalog.Load(config.Root);
        var profiles = catalog.Profiles.ToDictionary(p => p.Name);
        Check(profiles["explicit"].Identity == path &&
            Arguments(profiles["explicit"]).TakeLast(4).SequenceEqual(["-i", path, "--", "node.example"]),
            "Identity path with spaces must be one argument.");
        Check(profiles["global"].Identity == null && profiles["missing"].Identity == null,
            "Global or missing keys should not override OpenSSH defaults.");
        Check(catalog.Warnings.Count > 0, "Missing key should be reported.");
        var invalid = profiles["explicit"] with { Identity = path + "\" -v" };
        Reject(() => invalid.CommandLine(), "Unexpected characters accepted in identity path.");
    }

    private static void MissingConfig()
    {
        using var config = new Fixture();
        var catalog = Catalog.Load(Path.Combine(config.Root, "missing"));
        Check(catalog.Profiles.Count == 0, "Missing config should not fall back to live data.");
    }

    private static readonly Profile Saved = new("demo", "테스트", ShellKind.Ssh, "test.invalid", 22, "dev");

    private static PortableKeys KeysAt(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Config"));
        var map = new PortableKeys(root);
        Check(map.Reload() == null, "Cannot load portable key map.");
        return map;
    }

    private static void PortableKeyLink()
    {
        using var install = new Fixture();
        using var external = new Fixture();
        string pem = Path.Combine(external.Root, "test key.pem");
        File.WriteAllText(pem, "only a placeholder");
        KeysAt(install.Root).Set(Saved, pem);
        var reloaded = KeysAt(install.Root);
        Check(reloaded.Apply(Saved).Identity == pem, "Absolute external key path did not persist.");
        Check(reloaded.Apply(Saved with { Host = "another.invalid" }).Identity == null, "Host mismatch.");
        Check(reloaded.Apply(Saved with { Folder = "other" }).Identity == null, "Folder mismatch.");
        Check(reloaded.Apply(Saved with { IsQuick = true }).Identity == null, "Quick connect inherited a key.");
        Check(Arguments(reloaded.Apply(Saved)).TakeLast(6).SequenceEqual(
            ["-o", "IdentitiesOnly=yes", "-i", pem, "--", Saved.Host]), "Unexpected key arguments.");
        reloaded.Set(Saved, null);
        Check(KeysAt(install.Root).Apply(Saved).Identity == null && File.Exists(pem), "Unlink touched the key.");
    }

    private static void PortableKeyMove()
    {
        using var first = new Fixture();
        using var second = new Fixture();
        const string relative = @"Keys\테스트 키.pem";
        foreach (var root in new[] { first.Root, second.Root })
        {
            Directory.CreateDirectory(Path.Combine(root, "Keys"));
            Directory.CreateDirectory(Path.Combine(root, "Config"));
            File.WriteAllText(Path.Combine(root, relative), "SAMPLE_CONTENT");
        }
        KeysAt(first.Root).Set(Saved, Path.Combine(first.Root, relative));
        const string mapFile = @"Config\KeyLinks.json";
        string json = File.ReadAllText(Path.Combine(first.Root, mapFile));
        Check(!json.Contains("SAMPLE_CONTENT") && !json.Contains(Path.GetFileName(first.Root)), "Saved non-portable data.");
        File.WriteAllText(Path.Combine(second.Root, mapFile), json);
        Check(KeysAt(second.Root).Apply(Saved).Identity == Path.Combine(second.Root, relative), "Moved key not found.");
    }

    private static void PortableMissingKey()
    {
        using var install = new Fixture();
        var map = KeysAt(install.Root);
        using (var original = new Fixture())
        {
            string pem = Path.Combine(original.Root, "key.pem");
            File.WriteAllText(pem, "test-only");
            map.Set(Saved, pem);
        }
        try { KeysAt(install.Root).Apply(Saved); throw new Exception("Silent fallback on missing key."); }
        catch (InvalidOperationException) { }
        File.WriteAllText(Path.Combine(install.Root, @"Config\KeyLinks.json"), "{broken");
        Check(map.Reload() != null, "Corrupt map went unnoticed.");
        try { map.Apply(Saved); throw new Exception("Silent fallback on corrupt map."); }
        catch (InvalidOperationException) { }
    }

    private static void InvalidBundle()
    {
        using var config = new Fixture();
        var dir = Directory.CreateDirectory(Path.Combine(config.Root, "OpenSSH"));
        foreach (bool fake in new[] { false, true })
        {
            if (fake) File.WriteAllText(Path.Combine(dir.FullName, "ssh.exe"), "not a client");
            try { SshClient.Resolve(config.Root); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Missing or corrupt portable client was not rejected.");
        }
    }

    private static void QuickConnect()
    {
        var alias = Profile.Quick("dev-box");
        Check(alias is { Kind: ShellKind.Ssh, Host: "dev-box", User: "", Port: 22 }, "Incorrect SSH defaults.");
        Check(Profile.Quick("demo@node.example:2201") is { Host: "node.example", User: "demo", Port: 2201 },
            "Incorrect custom destination.");
        Check(Profile.Quick("demo@[2001:db8::12]:2222") is { Host: "2001:db8::12", User: "demo", Port: 2222 },
            "Bracketed IPv6 with port failed.");
        Check(Profile.Quick("2001:db8::22") is { Host: "2001:db8::22", Port: 22 },
            "Unbracketed IPv6 was split as host and port.");
    }

    private static void RejectBadArguments()
    {
        foreach (var text in new[] { "", " ", "-V", "-p23", "node -v", "node\ncommand", "node:0",
                     "node:65536", "node:abc", "host;command", "a\"b@localhost", "[::1]:-1" })
            Reject(() => Profile.Quick(text).CommandLine(), $"Invalid destination accepted: {text}");
        var valid = Profile.Quick("node.example");
        foreach (var profile in new[] { valid with { Host = "-V" }, valid with { Host = "node extra" },
                     valid with { User = "name\" -v" }, valid with { Port = -1 } })
            Reject(() => profile.CommandLine(), "Unsafe manually constructed profile accepted.");
    }

    private static void LocalShells()
    {
        foreach (var (kind, file) in new[] { (ShellKind.Cmd, "cmd.exe"), (ShellKind.PowerShell, "powershell.exe") })
        {
            var args = Arguments(new Profile("display name", "", kind));
            Check(Path.IsPathFullyQualified(args[0]) &&
                  Path.GetFileName(args[0]).Equals(file, StringComparison.OrdinalIgnoreCase),
                $"Unexpected executable for {kind}.");
            Check(args.Contains(kind == ShellKind.Cmd ? "/d" : "-NoProfile", StringComparer.OrdinalIgnoreCase),
                $"Unexpected startup flags for {kind}.");
        }
    }

    private static void MatrixDefaultsAndDigits()
    {
        using var dir = new Fixture();
        var sessions = Path.Combine(dir.Root, "RelayTerm.json");
        const string expected = "Look again at that dot. That's here. That's home. That's us.";
        Check(MatrixText.FileName(sessions) == Path.Combine(dir.Root, "MatrixText.txt"), "Wrong Matrix text path.");
        Check(MatrixText.DefaultText == expected && MatrixText.Load(sessions).SequenceEqual(Encoding.UTF8.GetBytes(expected)),
            "Wrong fallback when no custom text exists.");

        var bytes = "한"u8.ToArray();
        const string bits = "111011011001010110011100"; // UTF-8 ED 95 9C
        foreach (long offset in new[] { 0L, 24L, long.MaxValue - bits.Length + 1 })
            for (int i = 0; i < bits.Length; i++)
                Check(MatrixText.Digit(bytes, offset + i) == bits[(int)((offset + i) % bits.Length)],
                    "Matrix digits must cycle MSB first, including at large bit offsets.");
        Reject(() => MatrixText.Digit([], 0), "Empty bit stream accepted.");
        Reject(() => MatrixText.Digit(bytes, -1), "Negative bit index accepted.");
    }

    private static void MatrixImportAndReset()
    {
        using var dir = new Fixture();
        var sessions = Path.Combine(dir.Root, "RelayTerm.json");
        var source = Path.Combine(dir.Root, "원본.txt");
        var replacement = Path.Combine(dir.Root, "replacement.txt");
        var target = MatrixText.FileName(sessions);
        File.WriteAllText(sessions, "{}");
        File.WriteAllText(replacement, "replacement");
        const string text = "  한글 🌌\r\nsecond line\n끝  ";
        var expected = Encoding.UTF8.GetBytes(text);
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true),
                     Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true, true) })
        {
            File.WriteAllText(source, text, encoding);
            var before = dir.Snapshot();
            Check(MatrixText.Import(sessions, source).SequenceEqual(expected) &&
                  File.ReadAllBytes(target).SequenceEqual(expected) && MatrixText.Load(sessions).SequenceEqual(expected),
                $"Expected BOM-free UTF-8 preserving whitespace and Unicode from {encoding.WebName}.");

            // Windows permits in-place writes here but blocks an atomic rename onto the open file.
            using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                try { MatrixText.Import(sessions, replacement); throw new Exception("Expected a sharing violation."); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Check(File.ReadAllBytes(target).SequenceEqual(expected), "Failed replacement lost the original text.");
            }
            MatrixText.Import(sessions, replacement);
            Check(File.ReadAllText(target) == "replacement", "Unlocked Matrix text could not be replaced.");
            MatrixText.Reset(sessions);
            Check(before.SequenceEqual(dir.Snapshot()) && !File.Exists(target) &&
                  MatrixText.Load(sessions).SequenceEqual(Encoding.UTF8.GetBytes(MatrixText.DefaultText)),
                "Reset must remove only the private Matrix text copy and restore the default.");
        }
    }

    private static void MatrixInvalidInput()
    {
        using var dir = new Fixture();
        var sessions = Path.Combine(dir.Root, "RelayTerm.json");
        var source = Path.Combine(dir.Root, "input.txt");
        var target = MatrixText.FileName(sessions);
        const int limit = 1024 * 1024;
        File.WriteAllText(source, new string('A', limit), new UTF8Encoding(false));
        Check(MatrixText.Import(sessions, source).Length == limit && MatrixText.Load(sessions).Length == limit,
            "Exactly one MiB of UTF-8 should be accepted.");
        File.WriteAllText(source, "previous");
        MatrixText.Import(sessions, source);
        byte[][] invalid =
        [
            [], " \t\r\n"u8.ToArray(), [0xef, 0xbb, 0xbf], [0xc3, 0x28], [0xff, 0xfe, 0x41],
            [0x41, 0x00, 0x42], Encoding.UTF8.GetBytes(new string('x', limit + 1)),
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(new string('한', limit / 3 + 1))]
        ];
        foreach (var data in invalid)
        {
            File.WriteAllBytes(source, data);
            ExpectStoreError(() => MatrixText.Import(sessions, source));
            Check(File.ReadAllText(target) == "previous", "Rejected import replaced the last good Matrix text.");
        }
        File.WriteAllBytes(target, [0xc3, 0x28]);
        Check(MatrixText.Load(sessions).SequenceEqual(Encoding.UTF8.GetBytes(MatrixText.DefaultText)),
            "Damaged Matrix text should fall back to the default.");
    }

    private static readonly Endpoint[] Tabs =
    [
        new(7, true, true), new(4, false, true), new(3, true, false), new(1, true, true), new(9, false, false)
    ];

    private static void RouteCommands()
    {
        Check(Dispatch.Targets(Tabs, 1, Scope.Current).SequenceEqual([1]), "Current tab only.");
        Check(Dispatch.Targets(Tabs, 1, Scope.Visible).SequenceEqual([7, 1]), "Visible running tabs in order.");
        Check(Dispatch.Targets(Tabs, 1, Scope.All).SequenceEqual([7, 4, 1]), "All running tabs in order.");
    }

    private static void NoActiveSession()
    {
        foreach (int? id in new int?[] { null, 99, 4, 3 })
            Check(Dispatch.Targets(Tabs, id, Scope.Current).Length == 0,
                "No fallback target if active tab is missing, hidden or stopped.");
        foreach (var scope in Enum.GetValues<Scope>())
            Check(Dispatch.Targets([], null, scope).Length == 0, $"Empty tab list in {scope}.");
    }

    private static void FormatCommands()
    {
        Check(Dispatch.Format("  echo 한글\t ") == "  echo 한글\t \r", "Whitespace must be preserved.");
        Check(Dispatch.Format("a\r\nb\nc\rd") == "a\rb\rc\rd\r", "Normalize line endings.");
        Check(Dispatch.Format("a\r\n") == "a\r", "No duplicate final Enter.");
        Check(Dispatch.Format("a\n\nb") == "a\r\rb\r", "Keep internal blank lines.");
    }

    private static void RejectControlCharacters()
    {
        foreach (var text in new[] { "", "  \t\r\n", "a\0", "\u001b[A", "x\b", "a\u007f", "a\u2028b", "a\u2029b" })
            Reject(() => Dispatch.Format(text), "Unsafe or blank input accepted.");
    }

    // Use Windows argument splitting without starting ssh.exe or a shell.
    private static string[] Arguments(Profile profile)
    {
        var ptr = CommandLineToArgvW(profile.CommandLine(), out int count);
        if (ptr == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            return Enumerable.Range(0, count)
                .Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr, i * IntPtr.Size))!).ToArray();
        }
        finally { LocalFree(ptr); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr ptr);

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("RelayTerm.Tests-").FullName;
        public void Add(string name, string content, Encoding? encoding = null)
        {
            var path = Path.Combine(Root, "Sessions", name + ".ini");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, encoding ?? new UTF8Encoding(false));
        }

        public string[] Snapshot() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Order().Select(path => path + "|" + Convert.ToBase64String(File.ReadAllBytes(path))).ToArray();

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
