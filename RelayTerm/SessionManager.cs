using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace RelayTerm;

public partial class MainWindow
{
    private object? Selected => picked.Count > 1 ? null : (Sessions.SelectedItem as TreeViewItem)?.Tag;
    private string SelectedFolder => Selected switch { string folder => folder, Profile p => p.Folder, _ => "" };

    internal static bool IsSettingsError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException
        or InvalidDataException or InvalidOperationException or NotSupportedException or JsonException or System.Security.Cryptography.CryptographicException;

    private bool RunChange(Action operation)
    {
        try { operation(); return true; }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            Status.Text = "세션 설정을 처리하지 못했습니다.";
            if (!App.Trial) Alert($"{Status.Text}\n\n{ex.Message}\n\nRelayTerm 설정\n{store.FilePath}");
            return false;
        }
    }

    internal bool SettingsLoaded { get; private set; }

    private void Reload()
    {
        object? selected = Selected;
        SettingsLoaded = RunChange(() => store.Load());
        if (SettingsLoaded)
            Status.Text = $"저장된 SSH2 세션 {store.Profiles.Count}개  ·  폴더 {store.Folders.Count}개";
        FillTree(selected);
        RefreshAppearance();
    }

    private void RefreshAfterChange(string message, object? selected = null)
    {
        if (Search.Text.Length > 0) Search.Clear();
        FillTree(selected);
        RefreshAppearance();
        Status.Text = message;
    }

    // An upload changes only SFTP preferences. Keep the live tree, selection,
    // search results and any open menu bound to the same updated profile.
    private void SyncSessionRow(Profile original, Profile updated)
    {
        int index = matches.IndexOf(original);
        if (index < 0) return; // Filtered out. The next search reads from the store.
        matches[index] = updated;
        var row = SessionRows(Sessions.Items, false).FirstOrDefault(item => Equals(item.Tag, original));
        if (row != null) row.Tag = updated;
    }

    private void FillTree(object? selected = null)
    {
        CancelSessionDrag();
        RefreshSavedTransfers();
        string filter = Search.Text.Trim().Replace('/', '\\');
        var collapsed = folders.Where(t => !t.IsExpanded).Select(t => (string)t.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SearchSnapshot? restore = null;
        if (filter.Length != 0) beforeSearch ??= CaptureTree(collapsed);
        else if (beforeSearch != null)
        {
            collapsed = beforeSearch.Collapsed;
            if (selected == null) restore = beforeSearch;
            beforeSearch = null;
        }
        SelectOne(null);
        Sessions.Items.Clear();
        folders.Clear();
        EditItem.IsEnabled = DeleteItem.IsEnabled = false;
        bool Match(string text) => text.Contains(filter, StringComparison.OrdinalIgnoreCase);
        matches = store.Profiles.Where(p => Match(Path.Combine(p.Folder, p.Name)) || Match(p.Host)).ToList();
        var nodes = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<(ItemCollection Parent, TreeViewItem Node)>();
        TreeViewItem? focus = null;

        ItemCollection Children(string folder)
        {
            if (folder.Length == 0) return Sessions.Items;
            if (!nodes.TryGetValue(folder, out var node))
            {
                node = TreeNode(Path.GetFileName(folder), true);
                node.Tag = folder;
                node.IsExpanded = filter.Length != 0 || !collapsed.Contains(folder);
                node.ContextMenu = FolderMenu(folder);
                SelectOnRightClick(node);
                rows.Add((Children(Path.GetDirectoryName(folder) ?? ""), node));
                nodes.Add(folder, node);
                folders.Add(node);
                if (selected is string path && path == folder) focus = node;
            }
            return node.Items;
        }

        foreach (var folder in store.Folders)
            if (Match(folder) || matches.Any(p => SessionStore.Under(p.Folder, folder))) Children(folder);

        foreach (var profile in matches)
        {
            var leaf = TreeNode(profile.Name, false);
            leaf.Tag = profile;
            leaf.ToolTip = Description(profile) + "\n" + AuthLabel(profile);
            if (leaf.Header is StackPanel header && (profile.Auth == AuthMode.Password ||
                profile.Identity != null && profile.Auth != AuthMode.Interactive))
            {
                if (profile.Auth != AuthMode.Password) leaf.ToolTip += $"\nPEM  {profile.Identity}";
                header.Children.Add(new TextBlock { Text = profile.Auth == AuthMode.Password
                    ? (PasswordVault.Exists(profile) ? "저장됨" : "비밀번호") : "PEM", FontSize = 10, Opacity = 0.85,
                    Margin = new Thickness(7, 0, 0, 0), FontWeight = FontWeights.Bold });
            }
            leaf.PreviewMouseLeftButtonDown += (_, e) =>
            {
                var keys = Keyboard.Modifiers;
                if ((keys & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
                {
                    e.Handled = true;
                    PickSession(leaf, keys);
                }
                else if (leaf.IsSelected) SelectOne(leaf);
            };
            leaf.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None || picked.Count > 1) return;
                e.Handled = true;
                Open((Profile)leaf.Tag);
            };
            SelectOnRightClick(leaf);
            leaf.ContextMenu = SessionMenu(leaf);
            rows.Add((Children(profile.Folder), leaf));
            if (selected is Profile target && profile == target) focus = leaf;
        }
        // Each parent has its own sort mode, including the root.
        foreach (var group in rows.GroupBy(r => SessionDrop.ParentOf(r.Node.Tag), StringComparer.OrdinalIgnoreCase))
            foreach (var row in store.SortSiblings(group.Key, group, r => r.Node.Tag))
                row.Parent.Add(row.Node);
        if (restore != null) RestoreTree(restore);
        else if (focus != null)
        {
            for (var parent = focus.Parent as TreeViewItem; parent != null; parent = parent.Parent as TreeViewItem)
                parent.IsExpanded = true;
            focus.IsSelected = true;
            Dispatcher.InvokeAsync(() => focus.BringIntoView());
        }
        SessionCount.Text = matches.Count.ToString();
        EmptyList.Visibility = Shown(Sessions.Items.Count == 0);
        EmptyList.Text = filter.Length > 0 ? "검색 결과가 없습니다."
            : "‘새 세션’으로 시작하거나\n‘가져오기’에서 .relayterm 파일을 여세요.";
        ImportStatus.Content = store.Warnings.Count > 0 ? $"설정 경고 {store.Warnings.Count}개  ·  자세히"
            : store.Portable ? "RelayTerm  ·  포터블 설정" : "RelayTerm  ·  내 설정";
        ImportStatus.ToolTip = store.FilePath;
    }

    private static MenuItem ActionItem(string text, Action action, string shortcut = "", string? icon = null)
    {
        var item = new MenuItem { Header = text, InputGestureText = shortcut };
        if (icon != null)
        {
            var glyph = new TextBlock { Text = icon, FontSize = 14, IsHitTestVisible = false };
            glyph.SetResourceReference(FontFamilyProperty, "Icons");
            item.Icon = glyph;
        }
        item.Click += (_, _) => action();
        return item;
    }

    private MenuItem BatchMenuItem(string label, bool enabled)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled };
        item.Click += EditBatch;
        return item;
    }

    private MenuItem ConnectMenuItem(string text, bool enabled)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled, InputGestureText = "Enter" };
        item.Click += OpenSelected;
        return item;
    }

    private MenuItem SortMenu(string path, bool all)
    {
        string? scope = all ? null : path;
        var menu = new MenuItem { Header = all ? "전체 목록 정렬" : "이 폴더만 정렬" };
        var current = store.SortMode(scope);
        void Add(string label, SessionSort mode)
        {
            var action = ActionItem(label, () =>
            {
                string? source = null;
                if (mode == SessionSort.External && !store.HasExternalOrder)
                {
                    source = ChooseExternalFolder("정렬 순서만 읽을 외부 Sessions 폴더 또는 상위 폴더 선택");
                    if (source == null) return;
                }
                if (!RunChange(() => store.SortSessions(scope, mode, source == null ? null : Catalog.Load(source)))) return;
                FillTree(path);
                Status.Text = $"{(all ? "전체 목록" : path)}  ·  {label}";
            });
            action.IsChecked = current == mode;
            if (mode == SessionSort.External && !store.HasExternalOrder)
                action.ToolTip = "외부 Sessions 폴더를 선택해 순서만 읽습니다. 세션 설정은 변경하지 않습니다.";
            menu.Items.Add(action);
        }
        Add("이름 오름차순", SessionSort.Ascending);
        Add("이름 내림차순", SessionSort.Descending);
        menu.Items.Add(new Separator());
        Add("사용자 지정 순서", SessionSort.Custom);
        Add("외부 설정 순서", SessionSort.External);
        return menu;
    }

    private ContextMenu FolderMenu(string path) => new()
    {
        Items =
        {
            ConnectMenuItem("하위 세션 모두 새 탭에서 연결", store.Profiles.Any(p => SessionStore.Under(p.Folder, path))),
            new Separator(),
            ActionItem("새 세션…", () => EditProfile(null, path)),
            ActionItem("새 하위 폴더…", () => EditDirectory(null, path)),
            new Separator(),
            SortMenu(path, all: false),
            SortMenu(path, all: true),
            new Separator(),
            ActionItem("폴더 터미널 꾸미기…", () => CustomizeTargets([path])),
            BatchMenuItem("하위 세션 일괄 설정…", store.Profiles.Any(p => SessionStore.Under(p.Folder, path))),
            ActionItem("폴더 내보내기…", () => ExportScope([], [path], $"{path}  ·  하위 폴더 전체 내보내기")),
            ActionItem("폴더 편집 및 이동…", () => EditDirectory(path, Path.GetDirectoryName(path) ?? "")),
            ActionItem("폴더 삭제…", () => Remove(path))
        }
    };

    private ContextMenu SessionMenu(TreeViewItem row)
    {
        var menu = new ContextMenu();
        Profile Current() => (Profile)row.Tag;
        Control[] single =
        [
            ActionItem("새 탭에서 연결", () => Open(Current()), "Enter", "\uE8A7"),
            ActionItem("세션 설정…", () => EditProfile(Current(), Current().Folder), "F2", "\uE713"),
            ActionItem("터미널 꾸미기…", () => CustomizeTargets([Current()])),
            new Separator(),
            ActionItem("호스트 복사", () => Clipboard.SetText(Current().Host), icon: "\uE8C8"),
            ActionItem("세션 내보내기…", () => ExportScope([Current()], [], "세션 내보내기"), icon: "\uEDE1"),
            new Separator(),
            ActionItem("삭제…", () => Remove(Current()), "Delete", "\uE74D")
        ];
        var connect = ActionItem("각각 새 탭에서 연결", () => OpenSelected(menu, new RoutedEventArgs()), "Enter", "\uE8A7");
        Control[] multiple =
        [
            connect,
            ActionItem("일괄 설정…", () => EditBatch(menu, new RoutedEventArgs()), "F2", "\uE713"),
            ActionItem("터미널 일괄 꾸미기…", () => CustomizeTargets(SelectedProfiles().Cast<object>().ToArray())),
            ActionItem("선택 항목 내보내기…", () => ExportSelection(menu, new RoutedEventArgs()), icon: "\uEDE1")
        ];
        foreach (var item in single.Concat(multiple)) menu.Items.Add(item);
        // The same row can be right-clicked on its own or as part of a selection.
        void UpdateActions()
        {
            bool group = picked.Count > 1;
            foreach (var item in single) item.Visibility = Shown(!group);
            foreach (var item in multiple) item.Visibility = Shown(group);
            if (group) connect.Header = $"{picked.Count}개 세션을 각각 새 탭에서 연결";
        }
        UpdateActions();
        menu.Opened += (_, _) => UpdateActions();
        return menu;
    }

    private void ChooseAuthentication(object sender, RoutedEventArgs e)
    {
        if (Selected is Profile profile) Open(profile, prompt: true);
    }

    private void NewSession(object sender, RoutedEventArgs e) => EditProfile(null, SelectedFolder);
    private void NewFolder(object sender, RoutedEventArgs e) => EditDirectory(null, SelectedFolder);
    private void EditSelected(object sender, RoutedEventArgs e)
    {
        if (Selected is Profile p) EditProfile(p, p.Folder);
        else if (Selected is string path) EditDirectory(path, Path.GetDirectoryName(path) ?? "");
        else Status.Text = "편집할 세션이나 폴더를 선택하세요.";
    }

    private void EditProfile(Profile? old, string parent, bool showBookmarks = false)
    {
        var updated = SessionDialog.EditSession(this, store, parent, old, out bool connect, showBookmarks);
        if (updated == null) return;
        if (old != null && updated.SameTarget(old) && (old.Name != updated.Name || old.Folder != updated.Folder))
            foreach (var tab in tabs.Where(t => t.StoredProfile == old))
            {
                tab.StoredProfile = old with { Name = updated.Name, Folder = updated.Folder };
                tab.Profile = tab.Profile with { Name = updated.Name, Folder = updated.Folder };
            }
        RefreshAfterChange($"{updated.Name} 세션을 저장했습니다.", updated);
        if (connect) Open(updated);
    }

    private void EditDirectory(string? old, string parent)
    {
        if (SessionDialog.EditFolder(this, store.Folders, parent, old) is not { } edit) return;
        string? selected = null;
        if (RunChange(() => selected = store.SaveFolder(old, edit.Parent, edit.Name)))
        {
            if (old != null)
                foreach (var tab in tabs)
                    if (tab.StoredProfile is { } p && SessionStore.Under(p.Folder, old))
                    {
                        tab.StoredProfile = p with { Folder = selected + p.Folder[old.Length..] };
                        tab.Profile = tab.Profile with { Folder = tab.StoredProfile.Folder };
                    }
            RefreshAfterChange($"{selected} 폴더를 저장했습니다.", selected);
        }
    }

    private void DeleteSelected(object sender, RoutedEventArgs e)
    {
        if (Selected != null) Remove(Selected);
        else Status.Text = "삭제할 세션이나 폴더를 선택하세요.";
    }

    private void Remove(object target)
    {
        string label;
        if (target is Profile p) label = $"세션 ‘{Path.Combine(p.Folder, p.Name)}’";
        else
        {
            string folder = (string)target;
            int count = store.Profiles.Count(item => SessionStore.Under(item.Folder, folder));
            int children = store.Folders.Count(path => SessionStore.Under(path, folder)) - 1;
            label = $"폴더 ‘{folder}’ 및 하위 폴더 {children}개, 세션 {count}개";
        }
        if (!Confirm($"다음 항목을 삭제할까요?\n\n{label}\n\nRelayTerm 설정을 백업한 뒤 목록에서 삭제합니다. 원본과 개인 키 파일, 열린 탭은 그대로 유지됩니다.")) return;
        if (RunChange(() =>
        {
            if (target is Profile profile) store.DeleteSession(profile);
            else store.DeleteFolder((string)target);
        })) RefreshAfterChange("삭제했습니다. 백업 위치  " + store.LastBackup);
    }

    private string? ChooseExternalFolder(string title)
    {
        var picker = new OpenFolderDialog { Title = title };
        if (picker.ShowDialog(this) != true) return null;
        string source = picker.FolderName;
        if (Path.GetFileName(source).Equals("Sessions", StringComparison.OrdinalIgnoreCase))
            source = Path.GetDirectoryName(source)!;
        if (!Directory.Exists(Path.Combine(source, "Sessions"))) { Alert("Sessions 폴더 또는 그 상위 폴더를 선택하세요."); return null; }
        return source;
    }

    private void ImportFolder(object sender, RoutedEventArgs e)
    {
        var source = ChooseExternalFolder("외부 설정 가져오기 · INI 파일이 있는 Sessions 폴더 또는 상위 폴더 선택");
        if (source == null) return;
        RunChange(() =>
        {
            var incoming = store.ReadImport(source);
            if (ImportDialog.Choose(this, source, store.Profiles, incoming) is not { } mode) return;
            store.Import(incoming, mode);
            RefreshAfterChange($"가져오기 완료  ·  세션 {store.Profiles.Count}개  ·  백업 위치  {store.LastBackup}");
        });
    }

    private void ShowImport(object sender, RoutedEventArgs e) =>
        Alert($"현재 설정\n{store.FilePath}\n\n세션 {store.Profiles.Count}개  ·  폴더 {store.Folders.Count}개  ·  키 지정 {store.Profiles.Count(p => p.Identity != null)}개\n\n" +
            "세션 목록의 ‘가져오기’에서 .relayterm 파일을 여세요. INI 폴더는 ‘세션 → 외부 설정 가져오기’에서 선택하세요.\n" +
            "삭제, 일괄 설정 및 다시 가져오기 전의 설정은 Backups에 보관합니다. 비밀번호는 백업하지 않습니다.\n" +
            string.Join("\n", store.Warnings.Take(12)) + (store.Warnings.Count > 12 ? $"\n외 {store.Warnings.Count - 12}건" : ""));
}
