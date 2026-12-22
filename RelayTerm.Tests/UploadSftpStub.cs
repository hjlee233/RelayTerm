// Offline stand-in for the SSH.NET members consumed by transfers and remote edits.
// The application project compiles against the actual package. No sockets are used here.
namespace Renci.SshNet.Common
{
    internal class SshException : Exception { }
    internal sealed class SftpPathNotFoundException : SshException { }
}

namespace Renci.SshNet.Sftp
{
    internal sealed record ISftpFile(string FullName, bool IsDirectory, long Length, bool IsSymbolicLink)
    {
        public string Name => FullName[(FullName.LastIndexOf('/') + 1)..];
        public bool IsRegularFile => !IsDirectory && !IsSymbolicLink;
        public DateTime LastWriteTimeUtc => DateTime.UnixEpoch;
    }
}

namespace Renci.SshNet
{
    using Common;
    using Sftp;

    internal sealed class SftpClient
    {
        public string WorkingDirectory => "/home/test";
        public bool IsConnected => true;
        internal HashSet<string> Folders { get; } = ["/", "/home", "/home/test"];
        internal Dictionary<string, byte[]> Files { get; } = [];
        internal HashSet<string> Links { get; } = [];
        internal List<string> Deleted { get; } = [];
        internal List<(string From, string To, bool Posix)> Renamed { get; } = [];
        internal bool SupportPosix { get; init; } = true;
        internal bool SimulateCollision { get; init; }
        internal Action? AfterWrite { get; init; }
        internal Func<string, Stream>? ReadStream { get; init; }

        public async IAsyncEnumerable<ISftpFile> ListDirectoryAsync(string path,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Folders.Contains(path)) throw new SftpPathNotFoundException();
            var prefix = path.TrimEnd('/') + "/";
            foreach (string item in Folders.Concat(Files.Keys).Concat(Links))
                if (item.StartsWith(prefix, StringComparison.Ordinal) && item.Length > prefix.Length &&
                    !item.AsSpan(prefix.Length).Contains('/'))
                    yield return await GetAsync(item, token);
        }

        public Task<ISftpFile> GetAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Folders.Contains(path) && !Files.ContainsKey(path) && !Links.Contains(path))
                throw new SftpPathNotFoundException();
            return Task.FromResult(new ISftpFile(path, Folders.Contains(path),
                Files.GetValueOrDefault(path)?.Length ?? 0, Links.Contains(path)));
        }

        public Task CreateDirectoryAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RequireParent(path);
            if (Files.ContainsKey(path) || !Folders.Add(path)) throw new IOException("Existing path");
            return Task.CompletedTask;
        }

        public Task<Stream> OpenAsync(string path, FileMode mode, FileAccess access, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RequireParent(path);
            if (mode == FileMode.Open && access == FileAccess.Read)
                return Task.FromResult(ReadStream?.Invoke(path) ?? new MemoryStream(Files[path], writable: false));
            if (mode != FileMode.CreateNew || access != FileAccess.Write)
                throw new InvalidOperationException("Must use exclusive creation.");
            if (SimulateCollision) Files.Add(path, [99]);
            if (!Files.TryAdd(path, [])) throw new IOException("Already exists");
            return Task.FromResult<Stream>(new UploadStream(data => Files[path] = data, AfterWrite));
        }

        public void RenameFile(string from, string to, bool isPosix)
        {
            RequireParent(to);
            if (isPosix && !SupportPosix) throw new NotSupportedException("No POSIX rename");
            if (Folders.Contains(to) || Links.Contains(to) || !isPosix && Files.ContainsKey(to))
                throw new IOException("Already exists");
            Renamed.Add((from, to, isPosix));
            if (Folders.Remove(from))
            {
                Folders.Add(to);
                foreach (var child in Folders.Where(p => p.StartsWith(from + "/", StringComparison.Ordinal)).ToArray())
                {
                    Folders.Remove(child);
                    Folders.Add(to + child[from.Length..]);
                }
                foreach (var child in Files.Keys.Where(p => p.StartsWith(from + "/", StringComparison.Ordinal)).ToArray())
                {
                    Files[to + child[from.Length..]] = Files[child];
                    Files.Remove(child);
                }
                return;
            }
            Files[to] = Files[from];
            Files.Remove(from);
        }

        public Task DeleteFileAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Deleted.Add(path);
            Files.Remove(path);
            return Task.CompletedTask;
        }

        public Task DeleteDirectoryAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Folders.Concat(Files.Keys).Concat(Links).Any(p => p.StartsWith(path + "/", StringComparison.Ordinal)))
                throw new IOException("Not empty");
            if (!Folders.Remove(path)) throw new SftpPathNotFoundException();
            Deleted.Add(path);
            return Task.CompletedTask;
        }

        private void RequireParent(string path)
        {
            if (!Folders.Contains(path[..Math.Max(1, path.LastIndexOf('/'))]))
                throw new SftpPathNotFoundException();
        }

        private sealed class UploadStream(Action<byte[]> save, Action? afterWrite) : MemoryStream
        {
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
            {
                await base.WriteAsync(buffer, token);
                afterWrite?.Invoke();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) save(ToArray());
                base.Dispose(disposing);
            }
        }
    }
}
