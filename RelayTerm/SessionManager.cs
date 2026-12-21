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

    private bool RunChange(Action operation)
    {
        try { operation(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidDataException or InvalidOperationException or NotSupportedException or JsonException or System.Security.Cryptography.CryptographicException)
        {
            Status.Text = "세션 설정을 처리하지 못했습니다.";
            Alert($"{Status.Text}\n\n{ex.Message}\n\nRelayTerm 설정\n{store.FilePath}");
            return false;
        }
    }

    private void Reload()
    {
        object? selected = Selected;
        if (RunChange(() => store.Load()))
            Status.Text = $"저장된 SSH2 세션 {store.Profiles.Count}개  ·  폴더 {store.Folders.Count}개";
        FillTree(selected);
        UpdateUi();
    }

    private void RefreshAfterChange(string message, object? selected = null)
    {
        if (Search.Text.Length > 0) Search.Clear();
        FillTree(selected);
        Status.Text = message;
    }

    private void FillTree(object? selected = null)
    {
        RefreshSavedTransfers();
        var collapsed = folders.Where(t => !t.IsExpanded).Select(t => (string)t.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SelectOne(null);
        Sessions.Items.Clear();
        folders.Clear();
        EditItem.IsEnabled = DeleteItem.IsEnabled = false;
        string filter = Search.Text.Trim().Replace('/', '\\');
        bool Match(string text) => text.Contains(filter, StringComparison.OrdinalIgnoreCase);
        matches = store.Profiles.Where(p => Match(Path.Combine(p.Folder, p.Name)) || Match(p.Host)).ToList();
        var nodes = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase);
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
                Children(Path.GetDirectoryName(folder) ?? "").Add(node);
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
                Open(profile);
            };
            SelectOnRightClick(leaf);
            leaf.ContextMenu = SessionMenu(profile);
            Children(profile.Folder).Add(leaf);
            if (selected is Profile target && profile == target) focus = leaf;
        }
        if (focus != null)
        {
            for (var parent = focus.Parent as TreeViewItem; parent != null; parent = parent.Parent as TreeViewItem)
                parent.IsExpanded = true;
            focus.IsSelected = true;
            Dispatcher.InvokeAsync(() => focus.BringIntoView());
        }
        SessionCount.Text = matches.Count.ToString();
        EmptyList.Visibility = Shown(Sessions.Items.Count == 0);
        EmptyList.Text = filter.Length > 0 ? "검색 결과가 없습니다." : "새 세션을 만들거나 외부 설정을 가져오세요.";
        ImportStatus.Content = store.Warnings.Count > 0 ? $"가져오기 경고 {store.Warnings.Count}개  ·  자세히"
            : store.Portable ? "RelayTerm  ·  포터블 설정" : "RelayTerm  ·  내 설정";
        ImportStatus.ToolTip = store.FilePath;
    }

    private static MenuItem ActionItem(string text, Action action)
    {
        var item = new MenuItem { Header = text };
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

    private ContextMenu FolderMenu(string path) => new()
    {
        Items =
        {
            ConnectMenuItem("하위 세션 모두 새 탭에서 연결", store.Profiles.Any(p => SessionStore.Under(p.Folder, path))),
            new Separator(),
            ActionItem("새 세션…", () => EditProfile(null, path)),
            ActionItem("새 하위 폴더…", () => EditDirectory(null, path)),
            new Separator(),
            BatchMenuItem("하위 세션 인증 및 SFTP 일괄 설정…", store.Profiles.Any(p => SessionStore.Under(p.Folder, path))),
            ActionItem("폴더 내보내기…", () => ExportScope([], [path], $"{path}  ·  하위 폴더 전체 내보내기")),
            ActionItem("폴더 편집 및 이동…", () => EditDirectory(path, Path.GetDirectoryName(path) ?? "")),
            ActionItem("폴더 삭제…", () => Remove(path))
        }
    };

    private ContextMenu SessionMenu(Profile p)
    {
        var menu = new ContextMenu();
        menu.Items.Add(ActionItem("새 탭에서 연결", () => Open(p)));
        menu.Items.Add(ActionItem("인증 방식 선택 후 연결…", () => Open(p, true)));
        menu.Items.Add(ActionItem("세션 편집 및 이동…", () => EditProfile(p, p.Folder)));
        if (p.CredentialId != null)
            menu.Items.Add(ActionItem("저장한 비밀번호 삭제…", () =>
            {
                if (!Confirm($"{p.Name} 세션에서 저장한 비밀번호를 삭제할까요?")) return;
                var updated = p with { CredentialId = null };
                if (RunChange(() => store.SaveSession(p, updated))) RefreshAfterChange("저장한 비밀번호를 삭제했습니다.", updated);
            }));
        menu.Items.Add(ActionItem("호스트 복사", () => Clipboard.SetText(p.Host)));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionItem(p.Identity == null ? "PEM 키 지정…" : "PEM 키 변경…", () => ChooseKey(p, false)));
        menu.Items.Add(ActionItem("PEM 키 지정 후 연결…", () => ChooseKey(p, true)));
        if (p.Identity != null) menu.Items.Add(ActionItem("PEM 키 지정 해제", () => SetKey(p, null, false)));
        menu.Items.Add(new Separator());
        menu.Items.Add(ActionItem("세션 삭제…", () => Remove(p)));
        var singleActions = menu.Items.Cast<Control>().ToList();
        var batch = BatchMenuItem("인증 및 SFTP 일괄 설정…", true);
        menu.Items.Insert(3, batch);
        var export = new MenuItem { Header = "선택 항목 내보내기…" };
        export.Click += ExportSelection;
        menu.Items.Insert(4, export);
        var connect = ConnectMenuItem("각각 새 탭에서 연결", true);
        menu.Items.Insert(0, connect);
        menu.Opened += (_, _) =>
        {
            foreach (var item in singleActions) item.Visibility = Shown(picked.Count <= 1);
            connect.Visibility = Shown(picked.Count > 1);
            connect.Header = $"선택한 세션 {picked.Count}개를 각각 새 탭에서 연결";
            batch.Header = $"인증 및 SFTP 일괄 설정…  ({picked.Count}개)";
        };
        return menu;
    }

    private void ChooseKey(Profile profile, bool connect)
    {
        var picker = new OpenFileDialog
        {
            Title = $"{profile.Name}에 사용할 개인 키 선택",
            Filter = "PEM 개인 키 (*.pem)|*.pem|모든 파일 (*.*)|*.*",
            AddToRecent = false, CheckFileExists = true
        };
        var keys = Path.Combine(AppContext.BaseDirectory, "Keys");
        if (store.Portable && Directory.Exists(keys)) picker.InitialDirectory = keys;
        if (picker.ShowDialog(this) == true) SetKey(profile, picker.FileName, connect);
    }

    private void SetKey(Profile profile, string? file, bool connect)
    {
        if (file != null && profile.CredentialId != null &&
            !Confirm("공개 키 인증으로 전환하면 저장한 비밀번호가 삭제됩니다. 계속할까요?")) return;
        var updated = file == null ? profile with { Identity = null } :
            profile with { Identity = file, Auth = AuthMode.PublicKey, CredentialId = null };
        if (!RunChange(() => store.SaveSession(profile, updated))) return;
        RefreshAfterChange(file == null ? "키 지정을 해제했습니다." : "개인 키 경로를 저장했습니다.", updated);
        if (connect) Open(updated);
    }

    private void NewSession(object sender, RoutedEventArgs e) => EditProfile(null, SelectedFolder);
    private void NewFolder(object sender, RoutedEventArgs e) => EditDirectory(null, SelectedFolder);
    private void EditSelected(object sender, RoutedEventArgs e)
    {
        if (Selected is Profile p) EditProfile(p, p.Folder);
        else if (Selected is string path) EditDirectory(path, Path.GetDirectoryName(path) ?? "");
        else Status.Text = "편집할 세션이나 폴더를 선택하세요.";
    }

    private void EditProfile(Profile? old, string parent)
    {
        var updated = SessionDialog.EditSession(this, store.Folders, parent, old, out var password);
        if (updated == null) return;
        try
        {
            if (!RunChange(() =>
            {
                if (password != null) updated = store.SaveWithPassword(old, updated, password);
                else store.SaveSession(old, updated);
            })) return;
            RefreshAfterChange($"{updated.Name} 세션을 저장했습니다.", updated);
        }
        finally { if (password != null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(password); }
    }

    private void EditDirectory(string? old, string parent)
    {
        if (SessionDialog.EditFolder(this, store.Folders, parent, old) is not { } edit) return;
        string? selected = null;
        if (RunChange(() => selected = store.SaveFolder(old, edit.Parent, edit.Name)))
            RefreshAfterChange($"{selected} 폴더를 저장했습니다.", selected);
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

    private void ImportFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "외부 설정 가져오기 · INI 파일이 있는 Sessions 폴더 또는 상위 폴더 선택" };
        if (picker.ShowDialog(this) != true) return;
        string source = picker.FolderName;
        if (Path.GetFileName(source).Equals("Sessions", StringComparison.OrdinalIgnoreCase))
            source = Path.GetDirectoryName(source)!;
        if (!Directory.Exists(Path.Combine(source, "Sessions"))) { Alert("Sessions 폴더 또는 그 상위 폴더를 선택하세요."); return; }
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
            "편집한 내용은 RelayTerm에서만 관리합니다. 세션 메뉴에서 원본을 다시 가져올 수 있습니다.\n" +
            "삭제, 일괄 설정 및 다시 가져오기 전의 설정은 Backups에 보관합니다. 비밀번호는 백업하지 않습니다.\n" +
            string.Join("\n", store.Warnings.Take(12)) + (store.Warnings.Count > 12 ? $"\n외 {store.Warnings.Count - 12}건" : ""));
}
