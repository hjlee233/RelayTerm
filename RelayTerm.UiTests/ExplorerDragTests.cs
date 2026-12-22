using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Controls;
using RelayTerm;

internal static partial class TabTests
{
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out IOleDropTarget target);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);

    private static void ShellDrop(string root)
    {
        var server = new TestBrowserFiles();
        RemoteEntry[] selection = [
            new("reports", "/reports", true, 0, default),
            new("테스트 파일.txt", "/테스트 파일.txt", false, 3, default),
            new("skip", "/skip", false, 0, default, true)];
        var progress = new Progress<DownloadProgress>();
        using (var cancelled = new ExplorerDrag(server, selection, progress, new CancellationToken(true)))
            Check(!cancelled.Run() && !ExplorerDrag.Active && server.Rendered.Count == 0,
                "Explorer drag skips an already cancelled request without entering the mouse loop");
        using var drag = new ExplorerDrag(server, selection, progress, default);
        var formats = drag.EnumFormatEtc(DATADIR.DATADIR_GET);
        var entries = new FORMATETC[3];
        Check(formats.Next(3, entries, new int[1]) == 0 && entries[1].tymed == TYMED.TYMED_ISTREAM &&
              entries.All(f => f.cfFormat != 15), "Explorer drag declares virtual files and no local file paths");
        Check(drag.QueryContinueDrag(true, 1) == 0x40101 && server.Rendered.Count == 0,
            "Explorer drag Escape cancels without reading remote file data");
        var iid = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(root, 0, in iid, out var item);
        var handler = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");
        var drop = typeof(IOleDropTarget).GUID;
        item.BindToHandler(0, in handler, in drop, out var target);
        try
        {
            uint effect = 1;
            Marshal.ThrowExceptionForHR(target.DragEnter(drag, 1, 0, ref effect));
            Check(effect == 1 && server.Rendered.Count == 0, "Explorer folder accepts Copy without reading file contents on hover");
            Check(drag.QueryContinueDrag(false, 0) == 0x40100, "Explorer drag commits only on mouse release");
            effect = 1;
            Marshal.ThrowExceptionForHR(target.Drop(drag, 0, 0, ref effect));
            Check(effect == 1 && drag.Skipped == 1 && drag.FilesRead == 2, "Explorer folder requests both remote streams and skips a link");
            Check(Directory.Exists(Path.Combine(root, "reports", "empty")) &&
                File.ReadAllBytes(Path.Combine(root, "reports", "한글.txt")).SequenceEqual(new byte[]{1,3,5}) &&
                File.ReadAllBytes(Path.Combine(root, "테스트 파일.txt")).SequenceEqual(new byte[]{1,3,5}) &&
                server.Rendered.OrderBy(p => p).SequenceEqual(new[] { "/reports/한글.txt", "/테스트 파일.txt" }.OrderBy(p => p)),
                "Explorer folder creates empty directory and nested Unicode files using native drop handler");
        }
        finally
        {
            Marshal.ReleaseComObject(target);
            Marshal.ReleaseComObject(item);
        }
    }

    private static async Task CheckExplorerDrops(SftpBrowserPane page, TestBrowserFiles server)
    {
        var folder = Directory.CreateTempSubdirectory("RelayTerm-drag-");
        try
        {
            var root = folder.FullName;
            ShellDrop(root);
            var paths = new[] { Path.Combine(root, "테스트 파일.txt"), Path.Combine(root, "reports") };
            var data = new DataObject(DataFormats.FileDrop, paths, false);
            DragDropEffects Route(UIElement source, RoutedEvent type, DragDropEffects allowed = DragDropEffects.Copy)
            {
                var args = (DragEventArgs)typeof(DragEventArgs).GetConstructors(Flags).Single().Invoke(
                    [data, DragDropKeyStates.LeftMouseButton, allowed, page.Files, new Point(1, page.Files.ActualHeight - 5)]);
                args.RoutedEvent = type;
                source.RaiseEvent(args);
                return args.Effects;
            }
            async Task Complete()
            {
                for (int i = 0; i < 150 && (page.Transferring || !page.Files.IsEnabled); i++) await Task.Delay(30);
                Check(!page.Transferring && page.Files.IsEnabled, "Explorer drop finishes and refreshes file list");
                page.Files.UpdateLayout();
            }
            page.Files.UpdateLayout();
            var row = (ListBoxItem)page.Files.ItemContainerGenerator.ContainerFromIndex(0);
            Check(Route(row, DragDrop.PreviewDragEnterEvent, DragDropEffects.Move) == DragDropEffects.None,
                "Explorer drop never accepts Move");
            Check(Route(row, DragDrop.PreviewDragEnterEvent) == DragDropEffects.Copy &&
                page.DropPath.Text == "/home/lab/Documents", "Explorer drop highlights exact child folder");
            CaptureSettings(Find<Grid>("SidePanel"), "DropFolder");
            Check(Route(row, DragDrop.PreviewDropEvent) == DragDropEffects.Copy && page.Uploading && server.Uploaded.Count == 0,
                "Explorer drop reserves this SFTP session and defers upload beyond OLE");
            await Complete();
            Check(server.Uploaded.Count == 1 && server.Uploaded[0].Directory == "/home/lab/Documents" &&
                server.Uploaded[0].Names.Contains("테스트 파일.txt") &&
                server.Uploaded[0].Names.Contains("reports/empty") &&
                server.Uploaded[0].Names.Contains("reports/한글.txt"), "Explorer drop preserves folders, files and Unicode paths");
            page.PathBox.Text = "/typed-but-not-opened";
            Check(Route(page.Files, DragDrop.PreviewDragEnterEvent) == DragDropEffects.Copy &&
                page.DropPath.Text == "/home/lab", "Explorer drop ignores uncommitted address bar");
            ((Action<string>)Field((TerminalPane)Field(page, "terminal"), "OutputObserved"))("\x1b]7;file://lab.example/srv/changed\a");
            await Task.Delay(500);
            Check(Route(page.Files, DragDrop.PreviewDropEvent) == DragDropEffects.Copy, "Explorer drop accepts blank list area");
            await Complete();
            Check(server.Uploaded.Count == 2 && server.Uploaded[1].Directory == "/home/lab" && page.PathBox.Text == "/srv/changed",
                "Explorer drop pins original directory, then follows shell navigation");
        }
        finally
        {
            // Only the private fixture created above, never the user's Explorer directory.
            if (folder.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
                folder.Name.StartsWith("RelayTerm-drag-", StringComparison.Ordinal) &&
                !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                folder.Delete(true);
        }
    }
}
