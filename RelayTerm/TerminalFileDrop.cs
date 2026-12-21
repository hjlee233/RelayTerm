using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using OleData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace RelayTerm;

// IDropTarget is called on the registering WPF STA. POINTL is two 32-bit coordinates
// passed by value; they are not used because each terminal has its own HWND.
[ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleDropTarget
{
    [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] OleData? data, uint keys, long point, ref uint effect);
    [PreserveSig] int DragOver(uint keys, long point, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] OleData? data, uint keys, long point, ref uint effect);
}

// The WPF pane owns this target. OLE holds another reference only between successful
// RegisterDragDrop and RevokeDragDrop calls on the native terminal window.
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class TerminalFileDrop : IOleDropTarget
{
    private const uint Copy = (uint)DragDropEffects.Copy;
    private readonly FrameworkElement owner;
    private readonly Func<bool> enabled;
    private readonly Action<bool> hover;
    private readonly Action<string[]> dropped;
    private nint registered;
    private bool offeredFiles;
    private bool hovering;

    internal TerminalFileDrop(FrameworkElement owner, Func<bool> enabled, Action<bool> hover, Action<string[]> dropped)
    {
        this.owner = owner;
        this.enabled = enabled;
        this.hover = hover;
        this.dropped = dropped;
        owner.AllowDrop = true;
        owner.PreviewDragEnter += WpfOver;
        owner.PreviewDragOver += WpfOver;
        owner.PreviewDragLeave += (_, e) => { e.Handled = true; Leave(); };
        owner.PreviewDrop += WpfDrop;
    }

    internal void Attach(nint hwnd)
    {
        if (hwnd == 0 || registered == hwnd) return;
        Detach();
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA || OleInitialize(0) < 0) return;
        try
        {
            if (RegisterDragDrop(hwnd, this) == 0) registered = hwnd;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidCastException)
        {
            // A drop registration failure must not prevent the terminal from starting.
        }
        finally
        {
            // Both S_OK and S_FALSE from OleInitialize require a matching OleUninitialize.
            if (registered == 0) OleUninitialize();
        }
    }

    internal void Detach()
    {
        Leave();
        if (registered == 0) return;
        nint hwnd = registered;
        registered = 0;
        try { RevokeDragDrop(hwnd); }
        finally { OleUninitialize(); }
    }

    private void SetHover(bool active)
    {
        if (hovering == active) return;
        hovering = active;
        hover(active);
    }

    internal void Leave()
    {
        offeredFiles = false;
        SetHover(false);
    }

    private void WpfOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        try
        {
            if ((e.AllowedEffects & DragDropEffects.Copy) != 0 && enabled() &&
                e.Data.GetDataPresent(DataFormats.FileDrop, false)) e.Effects = DragDropEffects.Copy;
        }
        catch (ExternalException) { }
        SetHover(e.Effects == DragDropEffects.Copy);
    }

    private void WpfDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        try
        {
            if ((e.AllowedEffects & DragDropEffects.Copy) != 0 && enabled() && e.Data is ITypedDataObject data &&
                data.TryGetData<string[]>(DataFormats.FileDrop, false, out var paths) && Queue(paths))
                e.Effects = DragDropEffects.Copy;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException) { }
        finally { Leave(); }
    }

    private bool Queue(string[] paths)
    {
        if (paths.Length == 0 || paths.Any(p => !Path.IsPathFullyQualified(p)) ||
            owner.Dispatcher.HasShutdownStarted || !enabled()) return false;
        // Copy the paths before returning to Explorer. Do not retain the COM data object,
        // prompt, transfer, or send anything to the shell inside the drag/drop callback.
        string[] files = paths.Select(p => Path.GetFullPath(p)).ToArray();
        owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (enabled()) dropped(files);
        });
        return true;
    }

    private static FORMATETC FileFormat() => new()
    {
        cfFormat = 15, // CF_HDROP
        dwAspect = DVASPECT.DVASPECT_CONTENT,
        lindex = -1,
        tymed = TYMED.TYMED_HGLOBAL
    };

    int IOleDropTarget.DragEnter(OleData? data, uint keys, long point, ref uint effect)
    {
        try
        {
            var format = FileFormat();
            offeredFiles = enabled() && data?.QueryGetData(ref format) == 0;
        }
        catch (Exception) { offeredFiles = false; }
        return ((IOleDropTarget)this).DragOver(keys, point, ref effect);
    }

    int IOleDropTarget.DragOver(uint keys, long point, ref uint effect)
    {
        try
        {
            effect = offeredFiles && enabled() ? effect & Copy : 0;
            SetHover(effect != 0);
        }
        catch (Exception) { effect = 0; }
        return 0;
    }

    int IOleDropTarget.DragLeave()
    {
        Leave();
        return 0;
    }

    int IOleDropTarget.Drop(OleData? data, uint keys, long point, ref uint effect)
    {
        bool canCopy = (effect & Copy) != 0;
        effect = 0;
        try
        {
            if (!canCopy || !offeredFiles || !enabled() || data == null) return 0;
            var format = FileFormat();
            data.GetData(ref format, out var medium);
            try
            {
                if (medium.tymed == TYMED.TYMED_HGLOBAL && Queue(ReadPaths(medium.unionmember))) effect = Copy;
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        catch (Exception) { effect = 0; }
        finally { Leave(); }
        return 0;
    }

    // Legacy WM_DROPFILES transfers ownership of the HDROP, unlike OLE's STGMEDIUM.
    internal void LegacyDrop(nint handle)
    {
        if (handle == 0) return;
        try { if (enabled()) Queue(ReadPaths(handle)); }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException) { }
        finally { DragFinish(handle); Leave(); }
    }

    private static string[] ReadPaths(nint handle)
    {
        if (handle == 0) return [];
        uint count = DragQueryFileW(handle, uint.MaxValue, null, 0);
        if (count is 0 or > 65535) return [];
        var paths = new string[count];
        for (uint i = 0; i < count; i++)
        {
            uint length = DragQueryFileW(handle, i, null, 0);
            if (length is 0 or > 32767) return [];
            var buffer = new StringBuilder((int)length + 1);
            if (DragQueryFileW(handle, i, buffer, length + 1) != length) return [];
            paths[i] = buffer.ToString();
        }
        return paths;
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("ole32.dll")] private static extern int RegisterDragDrop(nint hwnd, [MarshalAs(UnmanagedType.Interface)] IOleDropTarget target);
    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(nint hwnd);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint DragQueryFileW(nint handle, uint index, StringBuilder? buffer, uint capacity);
    [DllImport("shell32.dll")] private static extern void DragFinish(nint handle);
}
