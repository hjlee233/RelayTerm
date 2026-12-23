using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static void CheckFolderAppearance(SessionStore store)
    {
        var original = File.ReadAllBytes(store.FilePath);
        var profiles = store.Profiles;
        var folders = store.Folders;
        var selection = ((TreeViewItem)Find<TreeView>("Sessions").SelectedItem).Tag;
        var search = Find<TextBox>("Search");
        var root = new Profile("direct", "Test", ShellKind.Ssh, "test.invalid", 22, "tester");
        var child = root with { Folder = @"Test\Sub", Name = "child" };
        var deep = root with { Folder = @"Test\Sub\Inner", Name = "deep", Sftp = new SftpSettings("~/files") };
        var outside = root with { Folder = "TestOther", Name = "outside" };
        var active = Field(window, "active");
        var stored = active.GetType().GetProperty("StoredProfile", Flags);
        var pane = Panes.Single(p => p.IsVisible);

        static void Inspect<T>(Window owner, Action open, Action<T> inspect) where T : Window
        {
            var task = owner.Dispatcher.InvokeAsync(() =>
            {
                var dialog = owner.OwnedWindows.OfType<T>().Single(w => w.IsVisible);
                try { inspect(dialog); }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            try
            {
                open();
                if (!task.Task.IsCompleted) throw new Exception("Dialog did not open " + typeof(T).Name);
                task.Task.GetAwaiter().GetResult();
            }
            finally { task.Abort(); }
        }
        static void Click(Button button)
        {
            if (!button.IsEnabled || !button.IsVisible) throw new Exception("Unavailable " + button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void FolderAction<T>(string folder, string label, Action<T> inspect) where T : Window
        {
            window.UpdateLayout();
            var row = Visuals<TreeViewItem>(Find<TreeView>("Sessions")).Single(i => Equals(i.Tag, folder));
            row.IsSelected = true;
            var item = Menu(row.ContextMenu, label);
            Inspect(window, () => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), inspect);
        }
        static void Edit(BatchAuthDialog batch, Action<AppearanceDialog> set)
        {
            batch.AppearanceTab.IsSelected = true;
            batch.UpdateLayout();
            var edit = Visuals<Button>(batch.AppearanceTab.Content as FrameworkElement).Single();
            Inspect<AppearanceDialog>(batch, () => Click(edit), dlg =>
            {
                set(dlg);
                Click(dlg.Accept);
            });
        }
        try
        {
            store.Import(new Catalog([root, child, deep, outside], []), ImportMode.Replace);
            var book = store.Appearance.Copy();
            book.Set(SessionStore.TreeKeyOf(child), new(Size: 11));
            store.SaveAppearance(book);
            // Use a running local shell as a renderer, without contacting any server.
            stored.SetValue(active, deep);
            Call("FillTree", "Test");
            FolderAction<AppearanceDialog>("Test", "폴더 터미널 꾸미기", dlg =>
            {
                dlg.PointSize.SelectedItem = "17";
                dlg.Schemes.SelectedItem = "Nord";
                Click(dlg.Accept);
            });
            Check(pane.IsRunning && pane.TerminalFontSize == 17 && pane.StyleOptions.Scheme == "Nord",
                "folder style reaches live grandchild terminal");
            Call("Reload");
            Check(store.Appearance.Resolve(root).Size == 17 && store.Appearance.Resolve(child) is { Size: 11, Scheme: "Nord" } &&
                store.Appearance.Resolve(deep).Size == 17 && store.Appearance.Resolve(outside) == TerminalStyle.Default,
                "folder inheritance persists, preserves overrides and excludes similar sibling");
            var before = File.ReadAllBytes(store.FilePath);
            FolderAction<BatchAuthDialog>(deep.Folder, "하위 세션 일괄 설정", batch =>
            {
                Check(!batch.Review.IsEnabled && batch.TargetList.Items.Count == 1, "single target starts unchanged");
                Edit(batch, _ => { });
                Check(!batch.Review.IsEnabled, "unchanged appearance does not trigger a save");
                Edit(batch, dlg => dlg.Face.SelectedItem = "Consolas");
                Check(batch.Review.IsEnabled, "appearance alone enables batch review for one session");
                Click(batch.Review);
                batch.UpdateLayout();
                Check(batch.Save.IsVisible && File.ReadAllBytes(store.FilePath).SequenceEqual(before),
                    "review keeps appearance pending until batch save");
            });
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(before) && pane.TerminalFontSize == 17,
                "cancel batch leaves configuration and live tab alone");
            FolderAction<BatchAuthDialog>(deep.Folder, "하위 세션 일괄 설정", batch =>
            {
                Edit(batch, dlg => dlg.Face.SelectedItem = "Consolas");
                Click(batch.Review);
                batch.UpdateLayout();
                Check(batch.Summary.Text.Contains("글꼴"), "single session review lists font change");
                Click(batch.Save);
            });
            Call("Reload");
            Check(pane.StyleOptions.Font == "Consolas" && store.Appearance.Get(SessionStore.TreeKeyOf(deep)).Font == "Consolas",
                "single session appearance persists after batch save and reload");
            search.Text = "direct";
            FolderAction<BatchAuthDialog>("Test", "하위 세션 일괄 설정", batch =>
            {
                Check(batch.TargetList.Items.Count == 3, "folder batch includes descendants hidden by filter");
                Edit(batch, dlg =>
                {
                    dlg.PointSize.SelectedItem = "19";
                    dlg.Schemes.SelectedItem = "Light";
                });
                Check(batch.Review.IsEnabled, "appearance alone enables batch review for multiple sessions");
                batch.UpdateLayout();
                CaptureSettings((FrameworkElement)batch.Content, "FolderAppearance");
                Click(batch.Review);
                batch.UpdateLayout();
                Check(batch.Summary.Text.Contains("3개 세션") && batch.Summary.Text.Contains("꾸미기") &&
                    batch.Summary.Text.Contains("기본 크기") && batch.Summary.Text.Contains("색상표"), "review reports appearance changes");
                CaptureSettings((FrameworkElement)batch.Content, "FolderAppearanceReview");
                Click(batch.Save);
            });
            Check(pane.IsRunning && pane.TerminalFontSize == 19 && pane.Background.ToString() == "#FFFFFFFF" &&
                !(bool)Field(pane, "themePending"),
                "batch immediately updates live grandchild size and background");
            search.Clear();
            Call("Reload");
            Check(new[] { root, child, deep }.All(p => store.Appearance.Get(SessionStore.TreeKeyOf(p)) is { Size: 19, Scheme: "Light" })
                && store.Appearance.Resolve(deep).Font == "Consolas" && store.Appearance.Resolve(outside) == TerminalStyle.Default
                && store.Profiles.SequenceEqual(new[] { root, child, deep, outside }),
                "batch styles persist without changing SSH or SFTP or siblings");
            FolderAction<BatchAuthDialog>("Test", "하위 세션 일괄 설정", batch =>
            {
                Edit(batch, dlg =>
                {
                    dlg.PaletteTab.IsSelected = true;
                    dlg.UpdateLayout();
                    Click(dlg.BackSample);
                    dlg.HexValue.Text = "#172311";
                    Click((Button)dlg.Basics.Children[0]);
                    dlg.HexValue.Text = "#F5F5F5";
                    Click(dlg.ErrorSample);
                    dlg.HexValue.Text = "#FA8964";
                });
                Check(batch.Review.IsEnabled, "inline color-only edits enable batch review");
                Click(batch.Review);
                batch.UpdateLayout();
                Click(batch.Save);
            });
            Check(pane.Background.ToString() == "#FF172311" && pane.IsRunning && !(bool)Field(pane, "themePending"),
                "live nested terminal uses custom background");
            Call("Reload");
            Check(new[] { root, child, deep }.All(p => store.Appearance.Resolve(p).Custom is
                { Foreground: "#F5F5F5", Background: "#172311" } palette && palette.Ansi[9] == "#FA8964") &&
                store.Appearance.Resolve(outside) == TerminalStyle.Default, "inline palette persisted in subtree only");
            var added = deep with { Name = "later" };
            store.SaveSession(null, added);
            Check(store.Appearance.Resolve(added) is { Size: 17, Scheme: "Nord" },
                "future session inherits folder instead of previous batch");
            Call("Reload");
            FolderAction<BatchAuthDialog>(deep.Folder, "하위 세션 일괄 설정", batch =>
            {
                Edit(batch, dlg => Click(dlg.Reset));
                Click(batch.Review);
                batch.UpdateLayout();
                Click(batch.Save);
            });
            Call("Reload");
            Check(store.Appearance.Get(SessionStore.TreeKeyOf(deep)) == new TerminalStyle() &&
                pane.StyleOptions is { Size: 17, Scheme: "Nord" } && store.Appearance.Resolve(child).Size == 19,
                "reset restores folder style only for the selected subtree");
        }
        finally
        {
            stored.SetValue(active, null);
            search.Clear();
            File.WriteAllBytes(store.FilePath, original);
            store.Load();
            store.GetType().GetProperty("Profiles").SetValue(store, profiles);
            store.GetType().GetProperty("Folders").SetValue(store, folders);
            Call("FillTree", selection);
            Call("RefreshAppearance");
        }
    }
}
