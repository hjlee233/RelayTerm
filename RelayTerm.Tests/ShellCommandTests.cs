using System.Text;
using RelayTerm;

internal static partial class Program
{
    private static void FileCommands()
    {
        Check(ShellCommands.Vi("/a/it's $x") == @"vi '/a/it'\''s $x'", "shell command");
        Check(ShellCommands.List("/a/x.zip") == "unzip -l '/a/x.zip'", "shell command");
        Check(ShellCommands.List("/a/x.tar.gz") == "tar -tvf '/a/x.tar.gz'", "shell command");
        Check(ShellCommands.Extract("/a", "x.tar.gz") == "mkdir '/a/x' && tar -xf '/a/x.tar.gz' -C '/a/x'", "shell command");
        Check(ShellCommands.Extract("/", "x.ZIP") == "mkdir '/x' && unzip -n '/x.ZIP' -d '/x'", "shell command");
        foreach (var (suffix, tool, output) in new[] { ("tar.gz", "tar -czf", "out.tar"), ("tgz", "tar -czf", "out.tar"),
            ("tar", "tar -cf", "out.tar"), ("zip", "zip -ry", "out.zip") })
        {
            string command = ShellCommands.Compress("/a b", $"it's.{suffix}", ["-f", "b c"]);
            string temp = $"\"$rt_tmp/{output}\"";
            Check(command.StartsWith("(cd '/a b' && rt_tmp=$(mktemp -d ") &&
                command.Contains($"trap 'rm -f {temp}; rmdir \"$rt_tmp\"' EXIT && {tool} {temp} ") &&
                command.EndsWith($"'./-f' 'b c' && ln -T -- {temp} './it'\\''s.{suffix}')"), $"safe {suffix} creation");
        }
        Check(ShellCommands.IsArchive("a.tgz") && !ShellCommands.IsArchive("a.gz") && !ShellCommands.IsArchive(".zip"), "shell command");
        Check(ShellCommands.List("/a/x.jar") == "unzip -l '/a/x.jar'", "jar list");
        Check(ShellCommands.Extract("/a", "x.WAR") == "mkdir '/a/x' && unzip -n '/a/x.WAR' -d '/a/x'", "war extract");
        Check(ShellCommands.CanCompress("a.zip") && !ShellCommands.CanCompress("a.jar") && !ShellCommands.CanCompress("a.tar.xz"), "formats");
        Reject(() => ShellCommands.Vi("/a/b\nrm -rf c"), "Control character accepted.");
    }

    private static void ViewCleanup()
    {
        using var fixture = new Fixture();
        using var copies = new ViewCopies(fixture.Root);
        var stale = Directory.CreateDirectory(Path.Combine(fixture.Root, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(stale, ".lock"), "");
        string abandoned = Path.Combine(stale, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(abandoned, "old");
        File.SetAttributes(abandoned, FileAttributes.ReadOnly);
        string unrelated = Path.Combine(fixture.Root, "other.txt");
        File.WriteAllText(unrelated, "keep");
        string active = copies.SaveAsync("data"u8.ToArray(), default).GetAwaiter().GetResult();
        using var other = new ViewCopies(fixture.Root);
        other.Sweep();
        Check(!Directory.Exists(stale) && File.Exists(unrelated), "sweep removes only abandoned view files");
        Check(new FileInfo(active).IsReadOnly && File.ReadAllText(active) == "data", "another instance retains its copy");
        copies.Dispose();
        Check(!File.Exists(active), "view file deleted on exit");
    }

    private static void TextDetection()
    {
        Check(ShellCommands.IsText("hello\n한글"u8), "shell command");
        Check(ShellCommands.IsText([]), "shell command");
        Check(ShellCommands.IsText([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("a")]), "shell command");
        Check(!ShellCommands.IsText([1, 0, 2]), "shell command");
        Check(!ShellCommands.IsText([1, 2, 3]) && !ShellCommands.IsText([0xC0, 0x80]), "binary without NUL");
        Check(!ShellCommands.IsText([0xFF, 0xFE, 1]) && !ShellCommands.IsText([0xFF, 0xFE, 0, 0]), "invalid UTF-16");
        Check(ShellCommands.IsText([0xFE, 0xFF, 0, 65, 0, 10]), "UTF-16 BE");
    }
}
