using System.IO.Compression;
using System.Security.Cryptography;
using RelayTerm;

internal static partial class Program
{
    private static void ExpectInvalid(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid update accepted");
    }

    private static void UpdateDownloadChecks()
    {
        byte[] data = [1, 2, 3];
        var package = new SignedPackage("0.8", data.Length, Convert.ToHexString(SHA256.HashData(data)), new string('A', 88));
        Check(!package.Authentic(), "forged signature");
        Check(SignedPackage.Read("0.8", 3, "sha256:" + package.Hash,
            "<!-- RelayTerm-Signature-v1: " + package.Signature + " -->") == null, "reject unsigned update");
        void Copy(byte[] source, CancellationToken token = default) => package.CopyAsync(
            new MemoryStream(source), Stream.Null, new Progress<long>(), token).GetAwaiter().GetResult();
        Copy(data);
        ExpectInvalid(() => Copy([1, 2]));
        ExpectInvalid(() => Copy([1, 2, 3, 4]));
        ExpectInvalid(() => Copy([3, 1, 2]));
        try { Copy(data, new CancellationToken(true)); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Ignored cancel");
    }

    private static ZipArchive TestPackage(string? extra = null, string? missing = null)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            string[] names = [..PortableUpdate.Files, "Config/", "Keys/", "portable.flag"];
            if (extra != null) names = [..names, extra];
            foreach (string file in names.Where(f => f != missing))
            {
                var entry = zip.CreateEntry("RelayTerm-Portable-0.8/" + file);
                if (file.EndsWith('/')) continue;
                using var output = new StreamWriter(entry.Open());
                output.Write("new");
            }
        }
        stream.Position = 0;
        return new ZipArchive(stream, ZipArchiveMode.Read);
    }

    private static void UpdateArchiveChecks()
    {
        using var fixture = new Fixture();
        var plan = new PortableUpdate(fixture.Root, Guid.NewGuid().ToString("N"));
        foreach (string bad in new[] { "../x", "Config/RelayTerm.json", "Keys/secret", "Themes/new.json",
            "RelayTerm.exe", "RELAYTERM.EXE", "docs\\test", "OpenSSH/x.dll" })
        {
            using var zip = TestPackage(bad);
            ExpectInvalid(() => plan.Extract(zip, "0.8"));
        }
        using var truncated = TestPackage(missing: "portable.flag");
        ExpectInvalid(() => plan.Extract(truncated, "0.8"));
        using var wrong = TestPackage();
        ExpectInvalid(() => plan.Extract(wrong, "0.9"));
        ExpectInvalid(() => _ = new PortableUpdate(fixture.Root, "../"));
        Check(!Directory.Exists(plan.Work), "reject before extracting");
    }

    private static PortableUpdate PrepareUpdate(string root)
    {
        foreach (string file in new[] { "Config/RelayTerm.json", "Keys/my.pem", "portable.flag", "Themes/MyTheme.json",
            "Themes/Jarvis.json", "Themes/Jarvis.png", "local.txt", "RelayTerm.exe", "README.md", "OpenSSH/ssh.exe" })
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "old");
        }
        using (var theme = typeof(Program).Assembly.GetManifestResourceStream("RelayTerm.Themes.Enterprise.json")!)
        using (var output = File.Create(Path.Combine(root, "Themes/Enterprise.json"))) theme.CopyTo(output);
        var plan = new PortableUpdate(root, Guid.NewGuid().ToString("N"));
        plan.Prepare(200);
        using var zip = TestPackage();
        plan.Extract(zip, "0.8");
        return plan;
    }

    private static void UpdatePreservesData()
    {
        using var fixture = new Fixture();
        var plan = PrepareUpdate(fixture.Root);
        plan.Install();
        plan.Commit();
        plan.Clean();
        Check(!File.Exists(plan.Pending) && !Directory.Exists(plan.Work), "commit and clean");
        foreach (string file in new[] { "Config/RelayTerm.json", "Keys/my.pem", "portable.flag", "Themes/MyTheme.json",
            "Themes/Jarvis.json", "Themes/Jarvis.png", "local.txt" })
            Check(File.ReadAllText(Path.Combine(fixture.Root, file)) == "old", "preserved " + file);
        foreach (string file in new[] { "RelayTerm.exe", "Themes/Enterprise.json", "README.md", "OpenSSH/ssh.exe" })
            Check(File.ReadAllText(Path.Combine(fixture.Root, file)) == "new", "updated " + file);
    }

    private static void UpdateInterrupted()
    {
        using var fixture = new Fixture();
        var plan = PrepareUpdate(fixture.Root);
        plan.Install();
        plan.Clean();
        var recovery = PortableUpdate.PendingUpdate(fixture.Root)!;
        recovery.Restore();
        recovery.Clean();
        Check(File.ReadAllText(plan.Program) == "old" && !File.Exists(Path.Combine(fixture.Root, "LICENSE")) &&
            !File.Exists(plan.Pending) && !Directory.Exists(plan.Work), "interrupted startup rollback");
    }

    private static void UpdatePartialFailure()
    {
        using var fixture = new Fixture();
        var plan = PrepareUpdate(fixture.Root);
        File.WriteAllText(Path.Combine(plan.Work, "new", "RelayTerm.exe"), "modified");
        try { plan.Install(); throw new InvalidOperationException("staged tampering"); }
        catch (IOException) { }
        Check(File.Exists(plan.Pending) && File.ReadAllText(Path.Combine(fixture.Root, "README.md")) == "new",
            "partial install");
        plan.Restore();
        Check(File.ReadAllText(plan.Program) == "old" && File.ReadAllText(Path.Combine(fixture.Root, "README.md")) == "old",
            "rollback after partial install");
    }
}
