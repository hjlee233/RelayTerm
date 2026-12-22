using RelayTerm;
using Renci.SshNet;

internal static partial class Program
{
    private static void LinuxDirectory()
    {
        const string header = "RelayTerm-CWD\n";
        foreach (var path in new[] { "/", "/tmp/한글 name", "/srv/it's $100", "/home/테스트/Downloads" })
            Check(LinuxDirectoryProbe.Parse(header + path + "\n") == path, "Valid directory rejected.");
        foreach (var text in new[] { "", header, "/tmp\n", header + "/tmp", "banner\n" + header + "/tmp\n",
            header + "../bad\n", header + "/a\n/b\n", header + "/gone (deleted)\n", header + "/tmp\n\n",
            header + "/foo/\u001b[31m\n", header + "/a/../b\n", header + "/" + new string('x', 4100) + "\n" })
            Check(LinuxDirectoryProbe.Parse(text) == null, "Ambiguous or partial directory accepted.");
    }

    private static void DirectoryPriority()
    {
        var profile = Saved with { Sftp = new("~/default", HideDialog: true) };
        int probes = 0;
        Task<string?> Probe(CancellationToken _)
        {
            probes++;
            return Task.FromResult<string?>("/tmp/current");
        }
        using var off = new UploadLookup(profile with { Sftp = profile.Sftp with { PreferCurrent = false } }, "/old", Probe);
        using var osc = new UploadLookup(profile, "/tmp/shell", Probe);
        Check(off.Result.Result == new UploadLocation("~/default", PathSource.Default) &&
            osc.Result.Result == new UploadLocation("/tmp/shell", PathSource.Shell) && probes == 0,
            "Preference or OSC priority failed.");
        using var linux = new UploadLookup(profile, null, Probe);
        Check(linux.Result.Result == new UploadLocation("/tmp/current", PathSource.Linux) && probes == 1,
            "First drop must use this tab's working directory.");
        using var noChannel = new UploadLookup(profile, null, null);
        using var failed = new UploadLookup(profile, null, _ => throw new IOException());
        using var bad = new UploadLookup(profile, null, _ => Task.FromResult<string?>("/tmp/../escape"));
        foreach (var lookup in new[] { noChannel, failed, bad })
            Check(lookup.Result.Result is { Path: "~/default", Confirm: true },
                "Never silently upload to an unconfirmed fallback.");
    }

    private static void DirectoryTimeout()
    {
        var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken query = default;
        using var lookup = new UploadLookup(Saved, null, token => { query = token; return late.Task; },
            TimeSpan.FromMilliseconds(50));
        Check(lookup.Result.Wait(2000) && query.IsCancellationRequested, "Lookup did not time out.");
        late.SetResult("/too-late");
        Check(lookup.Result.Result is { Path: "~", Confirm: true }, "Late reply replaced the fallback.");
    }

    private static void ChangedArchiveTarget()
    {
        using var source = new Fixture();
        var origin = ArchiveStoreFor(source);
        var saved = Saved with { Folder = "", Sftp = CustomSftp };
        origin.SaveSession(null, saved);
        using var archive = origin.CreateArchive([saved], [], false, false);
        foreach (var mode in new[] { ImportMode.Update, ImportMode.Replace })
        {
            using var target = new Fixture();
            var store = ArchiveStoreFor(target);
            store.SaveSession(null, saved with { Host = "previous.invalid", Sftp = new() });
            store.RestoreArchive(archive, mode);
            Check(store.Profiles.Single().Sftp == (CustomSftp with { HideDialog = false }),
                "An archive overwriting a different host enabled automatic uploads.");
        }
    }

    private static void DirectoryRevalidation()
    {
        var osc = new RemoteDirectory();
        foreach (string enter in new[] { "\r", "\n", "\x1b[13;28;13;1;0;1_" })
        {
            osc.Observe("\x1b]7;file://other.example/srv/test\a");
            Check(osc.CurrentFor("OTHER.example") == "/srv/test" && osc.CurrentFor("first.example") == null,
                "A nested host's working directory leaked into the outer upload destination.");
            osc.ObserveInput(enter);
            Check(osc.Current == null, "Previous directory reused across a command.");
        }
        var expected = new UploadLocation("/srv/test", PathSource.Linux);
        bool Verify(string? fresh) => UploadLookup.VerifyAsync(Saved, expected, null,
            _ => Task.FromResult(fresh), default).GetAwaiter().GetResult();
        Check(Verify("/srv/test") && !Verify(null) && !Verify("/different"),
            "Changed or unverified working folder reached a background upload.");
        Check(!UploadLookup.VerifyAsync(Saved, expected, "/stale", _ => Task.FromResult<string?>("/srv/test"),
            default).GetAwaiter().GetResult(), "Conflicting shell report assumed safe.");
    }

    private static void DetectedDestination()
    {
        using var files = new Fixture();
        var plan = UploadPlan.Create([Directory.CreateDirectory(Path.Combine(files.Root, "empty")).FullName], default);
        var client = new SftpClient();
        void Run(string path) => UploadTransfer.RunAsync(client, plan, path, new ProgressLog(),
            _ => OverwriteChoice.Cancel, default, requireExistingRoot: true).GetAwaiter().GetResult();
        UploadThrows<IOException>(() => Run("/unmapped/home/test"));
        Check(!client.Folders.Contains("/unmapped"), "SFTP created an unmapped shell path.");
        Run("/home/test");
        Check(client.Folders.Contains("/home/test/empty"), "Creating a dropped folder should still work.");
    }

    private static void IntegratedKeyProfile()
    {
        using var dir = new Fixture();
        var store = ArchiveStoreFor(dir);
        var key = Path.Combine(dir.Root, "fixture.pem");
        File.WriteAllText(key, "fixture only");
        var original = Saved with { Folder = "", Auth = AuthMode.PublicKey, Identity = key };
        store.SaveSession(null, original);
        var selected = new BatchAuth(AuthMode.IntegratedKey).Preview(original);
        Check(selected.UsesIntegratedSsh && !original.UsesIntegratedSsh && selected.Identity == key,
            "Existing OpenSSH and integrated key modes must be distinct.");
        ExpectStoreError(() => selected.CommandLine());
        store.SaveSession(original, selected);
        var reloaded = ArchiveStoreFor(dir).Profiles.Single();
        Check(reloaded == selected, "Integrated PEM selection or key path lost.");
        using var archive = store.CreateArchive([selected], [], false, false);
        string path = Path.Combine(dir.Root, "settings.relayterm");
        archive.Save(path, null);
        using var read = SessionArchive.Load(path, null);
        Check(read.Sessions.Single().Auth == AuthMode.IntegratedKey && read.Keys.Length == 0 &&
            read.Sessions.Single().Password == null, "Unexpected key or credential in metadata-only archive.");
    }
}
