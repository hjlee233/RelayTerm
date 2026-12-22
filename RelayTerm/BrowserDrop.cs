using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RelayTerm;

internal partial class SftpBrowserPane
{
    private bool dropHover;
    private Control? dropFolder;
    private ExplorerDrag? outbound;
    private readonly DispatcherTimer moveScroll = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private int scrollDirection;

    private void EnableFileDrop()
    {
        moveScroll.Tick += ScrollDuringMove;
        // The parent also receives drops on the empty-directory message.
        foreach (UIElement area in new UIElement[] { DropArea, UpButton })
        {
            area.AllowDrop = true;
            area.PreviewDragEnter += BrowserDragOver;
            area.PreviewDragOver += BrowserDragOver;
            area.PreviewDragLeave += (_, e) => { e.Handled = true; EndFileHover(); };
            area.PreviewDrop += BrowserDrop;
        }
        DropArea.IsVisibleChanged += (_, _) => { if (!DropArea.IsVisible) EndFileHover(); };
    }

    private void ScrollDuringMove(object? sender, EventArgs e)
    {
        if (outbound == null || !shown || disposed || operation?.IsCancellationRequested != false ||
            MainWindow.FindScrollViewer(Files) is not { } viewer ||
            (scrollDirection < 0 ? viewer.VerticalOffset <= 0 : viewer.VerticalOffset >= viewer.ScrollableHeight))
        {
            moveScroll.Stop();
            return;
        }
        if (scrollDirection < 0) viewer.LineUp();
        else viewer.LineDown();
    }

    private bool AtScrollingEdge(DragEventArgs e)
    {
        double y = e.GetPosition(Files).Y;
        int direction = y < 11 ? -1 : y > Files.ActualHeight - 11 ? 1 : 0;
        if (direction == 0 || MainWindow.FindScrollViewer(Files) is not { } viewer) return false;
        bool canScroll = direction < 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight;
        if (!canScroll) return false;
        scrollDirection = direction;
        return true;
    }

    private string? DropTarget(object sender, DragEventArgs e)
    {
        if (directory == null || Files.ContextMenu.IsOpen || (e.AllowedEffects & DragDropEffects.Copy) == 0) return null;
        var drag = outbound;
        if (drag == null)
        {
            if (sender == UpButton || ExplorerDrag.Active || !CanWrite || e.Data is not ITypedDataObject ||
                !e.Data.GetDataPresent(DataFormats.FileDrop, false)) return null;
        }
        else if (!shown || disposed || operation?.IsCancellationRequested != false || MayWrite?.Invoke() == false)
            return null;

        // Target the displayed listing, never uncommitted address-bar text
        // or the potentially newer working directory of the terminal.
        string path;
        Control? target;
        if (sender == UpButton)
        {
            if (ParentPath is not { } parent) return null;
            path = parent;
            target = UpButton;
        }
        else
        {
            var row = e.OriginalSource is DependencyObject source
                ? ItemsControl.ContainerFromElement(Files, source) as ListBoxItem : null;
            if (row == null && Files.InputHitTest(e.GetPosition(Files)) is DependencyObject hit)
                row = ItemsControl.ContainerFromElement(Files, hit) as ListBoxItem;
            if (row?.DataContext is Row { Entry: { IsDirectory: true, IsLink: false } folder })
            {
                path = folder.Path;
                target = row;
            }
            else
            {
                if (drag != null) return null;
                path = directory;
                target = null;
            }
        }
        if (drag != null)
        {
            if (!drag.CanMoveTo(path)) return null;
            drag.OverMoveTarget = true;
        }

        if (dropFolder != target)
        {
            dropFolder?.ClearValue(Control.BorderBrushProperty);
            dropFolder = target;
            target?.SetResourceReference(Control.BorderBrushProperty, "Link");
        }
        dropHover = true;
        DropAction.Text = drag == null ? "이 폴더에 업로드" : target == UpButton ? "상위 폴더로 이동" : "이 폴더로 이동";
        DropFrame.Visibility = target == null ? Visibility.Visible : Visibility.Collapsed;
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
        moveScroll.Stop();
        if (!dropHover) return;
        if (outbound != null) outbound.OverMoveTarget = false;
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
        if (outbound != null && sender == DropArea && AtScrollingEdge(e))
        {
            // Never treat a recycled row sliding under the pointer as a drop target.
            if (dropHover) EndFileHover();
            if (!moveScroll.IsEnabled) moveScroll.Start();
            return;
        }
        moveScroll.Stop();
        try
        {
            if (DropTarget(sender, e) != null) e.Effects = DragDropEffects.Copy;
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
            if (moveScroll.IsEnabled) return;
            if (DropTarget(sender, e) is not { } destination) return;
            if (outbound is { } drag)
            {
                // Only the originating pane may request a move. Commit after OLE
                // returns success, never based on data supplied by a drop target.
                if (!drag.Released || drag.MoveDestination != null) return;
                drag.MoveDestination = destination;
                e.Effects = DragDropEffects.Copy;
                return;
            }
            if (e.Data is not ITypedDataObject data ||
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
