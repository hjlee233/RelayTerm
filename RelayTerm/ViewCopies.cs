using System.IO;

namespace RelayTerm;

// The exclusive handle is released by Windows even if RelayTerm crashes.
internal sealed class ViewCopies(string root) : IDisposable
{
    internal static readonly ViewCopies Current = new(Path.Combine(Path.GetTempPath(), "RelayTerm-view"));
    private readonly string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
    private FileStream? lease;

    private static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    internal async Task<string> SaveAsync(byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (lease == null)
        {
            Directory.CreateDirectory(root);
            if (Linked(root)) throw new IOException("임시 폴더가 링크입니다.");
            Directory.CreateDirectory(folder);
            if (Linked(folder)) throw new IOException("임시 폴더가 링크입니다.");
            lease = File.Open(Path.Combine(folder, ".lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        string path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".txt");
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            await file.WriteAsync(data, token);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        return path;
    }

    internal void Sweep()
    {
        try
        {
            if (!Directory.Exists(root) || Linked(root)) return;
            foreach (string dir in Directory.EnumerateDirectories(root))
                if (Guid.TryParseExact(Path.GetFileName(dir), "N", out _)) Clean(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Clean(string dir)
    {
        try
        {
            string marker = Path.Combine(dir, ".lock");
            if (!Directory.Exists(dir) || Linked(dir) || !File.Exists(marker) || Linked(marker)) return;
            using (File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                foreach (string path in Directory.EnumerateFiles(dir, "*.txt"))
                {
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _) || Linked(path)) continue;
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
            }
            File.Delete(marker);
            Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (lease == null) return;
        lease.Dispose();
        lease = null;
        Clean(folder);
    }
}
