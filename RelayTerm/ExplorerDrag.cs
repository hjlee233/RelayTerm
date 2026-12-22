using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Threading;

namespace RelayTerm;

[ComImport, Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleDropSource
{
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}

// Explorer consumes FileGroupDescriptorW and requests FileContents by descriptor
// index. Do not present fictitious CF_HDROP paths, move effects or a writable stream.
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class ExplorerDrag(IBrowserFiles files, RemoteEntry[] selection,
    IProgress<DownloadProgress> progress, CancellationToken token) : IDataObject, IOleDropSource, IDisposable
{
    private const int Drop = 0x40100, Cancel = 0x40101, DefaultCursors = 0x40102;
    private const int BadFormat = unchecked((int)0x80040064), BadIndex = unchecked((int)0x80040068);
    private const int Unsupported = unchecked((int)0x80040003);
    private static readonly short Descriptor = FormatId("FileGroupDescriptorW");
    private static readonly short Contents = FormatId("FileContents");
    private static readonly short Preferred = FormatId("Preferred DropEffect");
    private static short FormatId(string format) => unchecked((short)RegisterClipboardFormat(format));
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<int, string> spool = [];
    private readonly List<string> owned = [];
    private sealed record Item(string Relative, RemoteEntry Entry);
    private readonly List<Item> items = [];
    private bool ready, released, disposed, rendering;
    private Exception? failure;
    private long bytes;
    internal static bool Active { get; private set; }
    internal int Skipped { get; private set; }
    internal int FilesRead => spool.Count;
    internal bool Released => released;
    internal bool OverMoveTarget { get; set; }
    internal string? MoveDestination { get; set; }
    private readonly HashSet<string> selectedPaths = selection.Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
    private readonly bool movable = selection.Length > 0 && selection.All(item => !item.IsLink);
    internal bool CanMoveTo(string path) => movable && !selectedPaths.Contains(path);

    internal bool Run()
    {
        if (token.IsCancellationRequested || disposed) return false;
        if (Active) throw new InvalidOperationException("이미 드래그 중입니다.");
        Active = true;
        try
        {
            int hr = DoDragDrop(this, this, 1, out uint effect);
            if (failure != null) throw new IOException(failure.Message, failure);
            Marshal.ThrowExceptionForHR(hr);
            return hr == Drop && (effect & 1) != 0;
        }
        finally { Active = false; }
    }

    public int QueryContinueDrag(bool escape, uint keys)
    {
        if (escape || disposed || token.IsCancellationRequested || failure != null) return Cancel;
        if ((keys & 1) != 0) return 0;
        released = true;
        return Drop;
    }
    public int GiveFeedback(uint effect)
    {
        // The shell may only copy. Suppress its copy badge over an in-pane move target.
        if (OverMoveTarget && effect != 0 && System.Windows.Input.Mouse.SetCursor(System.Windows.Input.Cursors.Arrow))
            return 0;
        return DefaultCursors;
    }

    // The shell may ask for the tree on DragEnter. Only metadata is read here.
    private async Task DescribeAsync()
    {
        int visited = 0;
        async Task Add(IReadOnlyList<RemoteEntry> entries, string prefix, int depth)
        {
            if (depth > 64) throw new IOException("폴더 깊이가 64단계를 초과합니다.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (++visited > 100000) throw new IOException("한 번에 10만 항목까지 끌 수 있습니다.");
                if (entry.IsLink || !RemoteFiles.LocalName(entry.Name)) { Skipped++; continue; }
                string name = entry.Name;
                string extension = entry.IsDirectory ? "" : Path.GetExtension(name);
                if (extension == name) extension = "";
                for (int n = 2; !names.Add(name); n++)
                    name = $"{entry.Name[..^extension.Length]} ({n}){extension}";
                string relative = prefix + name;
                if (relative.Length >= 260 || !RemoteFiles.LocalName(name))
                    throw new IOException("경로가 너무 깁니다. 다운로드 버튼으로 저장하세요.");
                items.Add(new Item(relative, entry));
                if (entry.IsDirectory)
                    await Add(await files.ChildrenAsync(entry.Path, token), relative + "\\", depth + 1);
            }
        }
        await Add(selection, "", 0);
        if (items.Count == 0) throw new IOException("Windows에 저장할 수 있는 항목이 없습니다.");
    }

    // The shell uses synchronous OLE rendering. Keep the WPF STA responsive
    // to cancellation and shutdown while the tab's SFTP worker is busy.
    private void WaitFor(Task task)
    {
        if (!task.IsCompleted && ui.CheckAccess())
        {
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => frame.Continue = false, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
    }

    private nint Descriptors()
    {
        // FILEGROUPDESCRIPTORW = UINT count followed by packed 592-byte FILEDESCRIPTORWs.
        return Global(checked(4 + 592 * items.Count), address =>
        {
            Marshal.WriteInt32(address, items.Count);
            int index = 0;
            foreach (var (name, entry) in items)
            {
                nint p = address + 4 + index++ * 592;
                int flags = 0x4004; // FD_PROGRESSUI | FD_ATTRIBUTES
                Marshal.WriteInt32(p, 36, entry.IsDirectory ? 0x10 : 0x80);
                if (!entry.IsDirectory)
                {
                    flags |= 0x40;
                    Marshal.WriteInt32(p, 64, (int)(entry.Size >> 32));
                    Marshal.WriteInt32(p, 68, unchecked((int)entry.Size));
                }
                if (entry.ModifiedUtc.Year >= 1601)
                {
                    flags |= 0x20;
                    Marshal.WriteInt64(p, 56, entry.ModifiedUtc.ToFileTimeUtc());
                }
                Marshal.WriteInt32(p, flags);
                Marshal.Copy(name.ToCharArray(), 0, p + 72, name.Length);
            }
        });
    }

    // Cache only files requested by the destination. A fresh native IStream
    // on each request supports seeking, repeated reads and files over 4 GiB.
    private nint OpenContent(int index)
    {
        if (!released || index < 0 || index >= items.Count || items[index].Entry.IsDirectory)
            throw new COMException("Invalid file index", BadIndex);
        if (!spool.TryGetValue(index, out var path))
        {
            var entry = items[index].Entry;
            var root = Path.GetTempPath();
            UploadPlan.CheckLocal(root);
            path = Path.Combine(root, $"RelayTerm-{Guid.NewGuid():N}.tmp");
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                       FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                owned.Add(path);
                var timer = Stopwatch.StartNew();
                void Report(int n)
                {
                    bytes += n;
                    if (timer.ElapsedMilliseconds < 120) return;
                    timer.Restart();
                    progress.Report(new(entry.Name, FilesRead, bytes));
                }
                WaitFor(Task.Run(() => files.WriteAsync(entry, output, Report, token), token));
                if (output.Length != entry.Size) throw new IOException("전송한 파일 크기가 다릅니다.");
            }
            spool.Add(index, path);
        }
        Marshal.ThrowExceptionForHR(SHCreateStreamOnFileEx(path, 0x20, 0, false, 0, out var stream));
        return stream;
    }

    private static nint Global(int length, Action<nint> write)
    {
        var memory = GlobalAlloc(0x42, (nuint)length);
        if (memory == 0) throw new OutOfMemoryException();
        try
        {
            nint address = GlobalLock(memory);
            if (address == 0) throw new OutOfMemoryException();
            try { write(address); }
            finally { GlobalUnlock(memory); }
            return memory;
        }
        catch { GlobalFree(memory); throw; }
    }

    public int QueryGetData(ref FORMATETC f)
    {
        if (disposed || f.dwAspect != DVASPECT.DVASPECT_CONTENT) return BadFormat;
        if (f.cfFormat == Descriptor || f.cfFormat == Preferred)
            return (f.tymed & TYMED.TYMED_HGLOBAL) != 0 ? 0 : BadFormat;
        if (f.cfFormat != Contents || (f.tymed & TYMED.TYMED_ISTREAM) == 0) return BadFormat;
        return ready && f.lindex >= items.Count ? BadIndex : 0;
    }

    public void GetData(ref FORMATETC f, out STGMEDIUM medium)
    {
        int hr = QueryGetData(ref f);
        if (hr < 0 || rendering) throw new COMException("Unavailable format", BadFormat);
        medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL };
        if (f.cfFormat == Preferred) { medium.unionmember = Global(4, p => Marshal.WriteInt32(p, 1)); return; }
        if (f.cfFormat == Contents && !released) throw new COMException("Drop not committed", BadIndex);
        rendering = true;
        try
        {
            token.ThrowIfCancellationRequested();
            if (failure != null) throw new COMException("Transfer failed", BadFormat);
            if (!ready) { WaitFor(Task.Run(DescribeAsync, token)); ready = true; }
            if (f.cfFormat == Descriptor) medium.unionmember = Descriptors();
            else
            {
                medium.tymed = TYMED.TYMED_ISTREAM;
                medium.unionmember = OpenContent(f.lindex);
            }
        }
        catch (COMException ex) when (ex.ErrorCode == BadIndex) { throw; }
        catch (Exception ex) { failure ??= ex; throw; }
        finally { rendering = false; }
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        static FORMATETC Format(short id, TYMED kind) => new()
        { cfFormat = id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = kind };
        FORMATETC[] formats = [Format(Descriptor, TYMED.TYMED_HGLOBAL), Format(Contents, TYMED.TYMED_ISTREAM),
            Format(Preferred, TYMED.TYMED_HGLOBAL)];
        if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(formats.Length, formats, out var enumerator));
        return enumerator;
    }

    public void Dispose()
    {
        disposed = true;
        foreach (string file in owned)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
    public void SetData(ref FORMATETC f, ref STGMEDIUM medium, bool release)
    {
        // The destination can report the performed effect. Never remove a source.
        if (release) ReleaseStgMedium(ref medium);
    }
    public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) { output = input; output.ptd = 0; return 0x40130; }
    public void GetDataHere(ref FORMATETC f, ref STGMEDIUM medium) => throw new NotImplementedException();
    public int DAdvise(ref FORMATETC f, ADVF flags, IAdviseSink sink, out int cookie) { cookie = 0; return Unsupported; }
    public void DUnadvise(int cookie) => throw new COMException("No advise", Unsupported);
    public int EnumDAdvise(out IEnumSTATDATA? data) { data = null; return Unsupported; }

    [DllImport("ole32.dll")] private static extern int DoDragDrop(IDataObject data, IOleDropSource source, uint effects, out uint result);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
    [DllImport("shell32.dll")] private static extern int SHCreateStdEnumFmtEtc(int count, [In] FORMATETC[] formats, out IEnumFORMATETC result);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateStreamOnFileEx(string path, uint mode, uint attributes, bool create, nint template, out nint stream);
}
