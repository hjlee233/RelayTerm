using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using RelayTerm;

internal static partial class TabTests
{
    // Drive WPF's OLE adapter on the test HWND. This exercises native data format
    // discovery, screen hit-testing, routed events and drop effects without moving
    // the user's mouse, contacting a host or modifying any real files.
    private static async Task CheckBrowserMoves(SftpBrowserPane pane, TestBrowserFiles server)
    {
        var list = pane.Files;
        var type = typeof(DragDrop).Assembly.GetType("System.Windows.OleDropTarget", true);
        var target = type.GetConstructors(Flags).Single().Invoke([new WindowInteropHelper(window).Handle]);
        int Route(string method, params object[] args)
        {
            var m = type.GetMethods(Flags).Single(m => m.Name.EndsWith("." + method, StringComparison.Ordinal));
            var hr = (int)m.Invoke(target, args);
            if (hr < 0) throw new Exception($"{method} failed {hr:X}");
            return args.Length == 0 ? 0 : (int)args[^1];
        }

        void Refresh()
        {
            pane.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pane.UpdateLayout();
        }
        const string folder = "/home/lab";
        server.Editable = [
            new("test", folder + "/test", true, 0, default),
            new("자료", folder + "/자료", true, 0, default),
            new("まだ舞える！.srt", folder + "/まだ舞える！.srt", false, 37200, default),
            new("link", folder + "/link", false, 0, default, true)];
        Refresh();
        long At(FrameworkElement item)
        {
            var point = item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
            return ((long)(int)point.Y << 32) | (uint)(int)point.X;
        }
        long Row(int index) => At((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index));
        async Task Drag(Func<ExplorerDrag, bool> drive)
        {
            Exception failure = null;
            await pane.DragSelection(drag =>
            {
                try { pane.UpdateLayout(); return drive(drag); }
                catch (Exception ex) { failure = ex; return false; }
            });
            if (failure != null) throw failure;
            Check(!pane.Transferring && list.IsEnabled && !pane.DropHint.IsVisible, "SFTP move releases the pane");
        }

        list.SelectedIndex = 1;
        list.SelectedItems.Add(list.Items[2]);
        await Drag(drag =>
        {
            Check(Route("OleDragEnter", drag, 1, Row(1), 1) == 0 && !pane.DropHint.IsVisible,
                "SFTP move rejects dropping a folder on itself");
            Check(Route("OleDragOver", 1, Row(2), 1) == 0 && Route("OleDragOver", 1, Row(3), 1) == 0,
                "SFTP move rejects ordinary files and links as targets");
            Check(Route("OleDragOver", 1, Row(0), 1) == 1 && drag.OverMoveTarget &&
                pane.DropPath.Text == folder + "/test", "SFTP move highlights child folder");
            pane.UpdateLayout();
            CaptureSettings(Find<Grid>("SidePanel"), "MoveIntoFolder");
            Route("OleDragLeave");
            return false;
        });
        Check(server.Moves.Count == 0, "SFTP move cancel leaves all entries intact");
        pane.PathBox.Text = "/typed";
        await Drag(drag =>
        {
            Check(Route("OleDragEnter", drag, 1, Row(0), 1) == 1, "SFTP move accepts direct entry over folder");
            drag.QueryContinueDrag(false, 0);
            return Route("OleDrop", drag, 0, Row(0), 1) == 1 && server.Moves.Count == 0;
        });
        Check(server.Moves.Count == 1 && server.Moves[0].Source == folder &&
            server.Moves[0].Destination == folder + "/test" && server.Moves[0].Items.Length == 2 &&
            list.Items.Count == 2 && pane.Info.Text.Contains("이동 완료"), "SFTP move sends multiple entries and reloads actual directory");
        list.SelectedIndex = 0;
        await Drag(drag =>
        {
            long parent = At(pane.UpButton);
            Check(Route("OleDragEnter", drag, 1, parent, 1) == 1 && pane.DropPath.Text == "/home",
                "SFTP move highlights the parent button");
            drag.QueryContinueDrag(false, 0);
            return Route("OleDrop", drag, 0, parent, 1) == 1;
        });
        Check(server.Moves.Count == 2 && server.Moves[1].Destination == "/home" && list.Items.Count == 1 &&
            server.Uploaded.Count == 0 && server.Rendered.Count == 0, "SFTP move to parent avoids file transfers");
        for (int i = 0; i < 100; i++)
            server.Editable.Add(new($"dir-{i}", $"{folder}/dir-{i}", true, 0, default));
        Refresh();
        list.SelectedIndex = 1;
        await Drag(drag =>
        {
            var scroll = MainWindow.FindScrollViewer(list);
            var edge = list.PointToScreen(new Point(40, list.ActualHeight - 5));
            long bottom = ((long)(int)edge.Y << 32) | (uint)(int)edge.X;
            Route("OleDragEnter", drag, 1, bottom, 1);
            var timer = (System.Windows.Threading.DispatcherTimer)Field(pane, "moveScroll");
            Check(timer.IsEnabled && !pane.DropHint.IsVisible, "SFTP move scroll zone is not a drop target");
            typeof(SftpBrowserPane).GetMethod("ScrollDuringMove", Flags).Invoke(pane, [timer, EventArgs.Empty]);
            pane.UpdateLayout();
            Route("OleDragLeave");
            Check(scroll.VerticalOffset > 0 && !timer.IsEnabled, "SFTP move scrolls long lists and stops on leave");
            return false;
        });
        server.Editable = null;
        Refresh();
    }
}
