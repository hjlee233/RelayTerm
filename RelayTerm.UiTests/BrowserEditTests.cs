using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckBrowserEdits(SftpBrowserPane pane, TestBrowserFiles server)
    {
        var list = pane.Files;
        void Refresh() => pane.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Respond(MenuItem item, Action<RemoteEditDialog> inspect, bool accept = true)
        {
            var response = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<RemoteEditDialog>().Single(w => w.IsVisible);
                try
                {
                    inspect(dialog);
                    if (accept)
                    {
                        Check(dialog.ApplyButton.IsEnabled, "SFTP edit accepts valid request");
                        dialog.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.Background);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await response.Task;
            for (int i = 0; i < 100 && (pane.Editing || !list.IsEnabled); i++) await Task.Delay(25);
            Check(!pane.Editing && list.IsEnabled, "SFTP edit returns control to browser");
        }

        server.Editable = [];
        Refresh();
        Check(list.Items.Count == 0 && Menu(list.ContextMenu, "새 폴더").IsEnabled &&
            pane.RenameItem.Visibility == Visibility.Collapsed && pane.DeleteItem.Visibility == Visibility.Collapsed,
            "SFTP edit empty folder offers creation without stale actions");
        pane.PathBox.Text = "/typed-but-not-open";
        await Respond(pane.NewFolderItem, dialog =>
        {
            Check(dialog.Location.Text == "/home/lab" && dialog.Connection.Text.Contains("lab@lab.example"),
                "SFTP edit uses the displayed directory and connected account");
            dialog.EntryName.Text = "../escape";
            Check(!dialog.ApplyButton.IsEnabled && dialog.Warning.Text.Length > 0, "SFTP edit validates a single path component");
            dialog.EntryName.Text = "새 폴더";
        });
        Check(server.Edits.Single() == ("/home/lab", "새 폴더") && list.SelectedItem?.ToString() == "새 폴더",
            "SFTP edit creates and selects a folder");
        server.Editable.Add(new("readme.txt", "/home/lab/readme.txt", false, 42, default));
        server.Editable.Add(new("link", "/home/lab/link", false, 0, default, true));
        Refresh();
        list.SelectedIndex = 2;
        Check(!Menu(list.ContextMenu, "이름 변경").IsEnabled && !pane.DeleteItem.IsEnabled, "SFTP edit protects links");
        list.SelectedIndex = 1;
        list.UpdateLayout();
        var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        void RightClick(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
            Environment.TickCount, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        RightClick(list);
        Check(list.SelectedItems.Count == 0, "SFTP edit right-click on background clears prior selection");
        RightClick(row);
        Check(list.SelectedIndex == 0 && Menu(list.ContextMenu, "이름 변경").IsEnabled, "SFTP edit right-click targets the clicked row");
        await Respond(pane.RenameItem, dialog =>
        {
            Check(dialog.EntryName.SelectedText == "새 폴더", "SFTP edit selects the entire folder name");
            dialog.EntryName.Text = "readme.txt";
            Check(!dialog.ApplyButton.IsEnabled, "SFTP edit rejects conflicting names");
            dialog.EntryName.Text = "자료";
            dialog.UpdateLayout();
            CaptureSettings((FrameworkElement)dialog.Content, "RenameFolder");
        });
        Check(list.SelectedItem?.ToString() == "자료", "SFTP edit selects renamed folder");
        list.SelectedIndex = 1;
        await Respond(Menu(list.ContextMenu, "이름 변경"), dialog =>
        {
            Check(dialog.EntryName.SelectedText == "readme", "SFTP edit preserves file extension when typing");
            dialog.EntryName.SelectedText = "문서";
        });
        Check(list.SelectedItem?.ToString() == "문서.txt", "SFTP edit selects renamed file");
        list.SelectedItems.Add(list.Items[0]);
        RightClick((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0));
        Check(Menu(list.ContextMenu, "삭제").IsEnabled && !pane.RenameItem.IsEnabled && list.SelectedItems.Count == 2,
            "SFTP edit multiselect permits deletion and prevents rename");
        await Respond(pane.DeleteItem, dialog =>
        {
            Check(dialog.CancelButton.IsDefault && !dialog.ApplyButton.IsDefault && dialog.Targets.Items.Count == 2 &&
                dialog.Warning.Text.Contains("하위 폴더"), "SFTP edit warns about recursive deletion with safe default");
            CaptureSettings((FrameworkElement)dialog.Content, "DeleteSelection");
        }, false);
        Check(server.Edits.Count == 3 && list.SelectedItems.Count == 2, "SFTP edit cancel leaves the server unchanged");
        await Respond(pane.DeleteItem, _ => { });
        Check(server.Edits.Count == 5 && list.Items.Count == 1 && list.Items[0].ToString() == "link",
            "SFTP edit performs confirmed deletion and refreshes");
        server.Editable = null;
        Refresh();
    }
}
