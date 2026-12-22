using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RelayTerm;

internal partial class SftpBrowserPane
{
    private bool dropHover;
    private ListBoxItem? dropFolder;

    private void EnableFileDrop()
    {
        // The parent also receives drops on the empty-directory message.
        DropArea.AllowDrop = true;
        DropArea.PreviewDragEnter += BrowserDragOver;
        DropArea.PreviewDragOver += BrowserDragOver;
        DropArea.PreviewDragLeave += (_, e) => { e.Handled = true; EndFileHover(); };
        DropArea.PreviewDrop += BrowserDrop;
        DropArea.IsVisibleChanged += (_, _) => { if (!DropArea.IsVisible) EndFileHover(); };
    }

    private string? UploadTarget(DragEventArgs e)
    {
        if (ExplorerDrag.Active || !CanWrite || directory == null || Files.ContextMenu.IsOpen ||
            (e.AllowedEffects & DragDropEffects.Copy) == 0 || e.Data is not ITypedDataObject ||
            !e.Data.GetDataPresent(DataFormats.FileDrop, false)) return null;

        // Target the displayed listing, never uncommitted address-bar text
        // or the potentially newer working directory of the terminal.
        var row = e.OriginalSource is DependencyObject source
            ? ItemsControl.ContainerFromElement(Files, source) as ListBoxItem : null;
        if (row == null && Files.InputHitTest(e.GetPosition(Files)) is DependencyObject hit)
            row = ItemsControl.ContainerFromElement(Files, hit) as ListBoxItem;
        string path = directory;
        if (row?.DataContext is Row { Entry: { IsDirectory: true, IsLink: false } folder })
            path = folder.Path;
        else row = null;

        if (dropFolder != row)
        {
            dropFolder?.ClearValue(Control.BorderBrushProperty);
            dropFolder = row;
            row?.SetResourceReference(Control.BorderBrushProperty, "Link");
        }
        dropHover = true;
        DropFrame.Visibility = row == null ? Visibility.Visible : Visibility.Collapsed;
        DropHint.Visibility = Visibility.Visible;
        if (DropPath.Text != path)
        {
            DropPath.Text = path;
            DropPathScroll.ScrollToRightEnd();
        }
        return path;
    }

    private void EndFileHover()
    {
        if (!dropHover) return;
        dropHover = false;
        dropFolder?.ClearValue(Control.BorderBrushProperty);
        dropFolder = null;
        DropFrame.Visibility = DropHint.Visibility = Visibility.Collapsed;
        DropPath.Text = "";
        // WPF may send Leave and Enter between rows in the same drag.
        // Resume a queued shell navigation only after the drop callback.
        if (pending != null) Dispatcher.InvokeAsync(RunNext, DispatcherPriority.Background);
    }

    private void BrowserDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        try
        {
            if (UploadTarget(e) != null) e.Effects = DragDropEffects.Copy;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException) { }
        if (e.Effects == DragDropEffects.None) EndFileHover();
    }

    private void BrowserDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        try
        {
            if (UploadTarget(e) is not { } destination || e.Data is not ITypedDataObject data ||
                !data.TryGetData<string[]>(DataFormats.FileDrop, false, out var paths) || paths.Length == 0 ||
                paths.Any(path => string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
                    !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.Length <= 3 || path.AsSpan(2).Contains(':')))
                return;
            // Only hand off a snapshot. No OLE object may outlive this callback.
            QueueUpload(paths.Select(path => Path.GetFullPath(path)).ToArray(), destination);
            e.Effects = DragDropEffects.Copy;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException
            or IOException or NotSupportedException) { }
        finally { EndFileHover(); }
    }
}
