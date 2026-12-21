using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayTerm;

public partial class MainWindow
{
    // WPF keeps one current row for focus and keyboard navigation.
    private readonly HashSet<TreeViewItem> picked = [];
    private TreeViewItem? anchor;
    private bool movingFocus;

    private static IEnumerable<TreeViewItem> SessionRows(ItemCollection items, bool expandedOnly)
    {
        foreach (TreeViewItem row in items)
        {
            if (row.Tag is Profile) yield return row;
            else if (!expandedOnly || row.IsExpanded)
                foreach (var child in SessionRows(row.Items, expandedOnly)) yield return child;
        }
    }

    private void SelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!movingFocus) SelectOne(e.NewValue as TreeViewItem);
    }

    private void SelectOne(TreeViewItem? node)
    {
        anchor = node?.Tag is Profile ? node : null;
        SetSelection(anchor == null ? [] : [anchor], node, false);
    }

    private void SetSelection(IEnumerable<TreeViewItem> rows, TreeViewItem? current, bool focus)
    {
        var next = rows.ToHashSet();
        foreach (var row in picked.Except(next))
        {
            row.ClearValue(BackgroundProperty);
            row.ClearValue(ForegroundProperty);
        }
        foreach (var row in next.Except(picked))
        {
            row.SetResourceReference(BackgroundProperty, "Selection");
            row.SetResourceReference(ForegroundProperty, "SelectedInk");
        }
        picked.Clear();
        picked.UnionWith(next);
        if (focus)
        {
            movingFocus = true;
            try
            {
                if (current != null)
                {
                    current.IsSelected = true;
                    current.Focus();
                }
                else if (Sessions.SelectedItem is TreeViewItem previous) previous.IsSelected = false;
            }
            finally { movingFocus = false; }
        }
        ExportPicked.IsEnabled = current != null;
        EditItem.IsEnabled = DeleteItem.IsEnabled = current != null && picked.Count <= 1;
        var folder = current?.Tag as string;
        ChooseAuthMenu.IsEnabled = current?.Tag is Profile && picked.Count == 1;
        string editLabel = folder == null ? "세션 설정" : "폴더 편집 및 이동";
        EditSelectionMenu.Header = editLabel + "…";
        EditItem.ToolTip = editLabel + " (F2)";
        System.Windows.Automation.AutomationProperties.SetName(EditItem, editLabel);
        int count = folder == null ? picked.Count : store.Profiles.Count(p => SessionStore.Under(p.Folder, folder));
        BatchButton.IsEnabled = count > 0;
        BatchCount.Text = folder != null ? $"하위 포함 {count}개" :
            count > 0 ? $"{count}개 선택" : "Ctrl·Shift 선택";
        BatchCount.ToolTip = folder != null ? "검색 조건과 관계없이 모든 하위 세션 포함" :
            "Ctrl+클릭으로 추가·해제, Shift+클릭으로 범위 선택, Ctrl+A로 검색 결과 전체 선택";
    }

    private void PickSession(TreeViewItem row, ModifierKeys keys)
    {
        bool add = keys.HasFlag(ModifierKeys.Control);
        if (keys.HasFlag(ModifierKeys.Shift) && anchor != null)
        {
            var visible = SessionRows(Sessions.Items, true).ToList();
            int start = visible.IndexOf(anchor), end = visible.IndexOf(row);
            if (start >= 0 && end >= 0)
            {
                var range = visible.GetRange(Math.Min(start, end), Math.Abs(start - end) + 1);
                SetSelection(add ? picked.Concat(range) : range, row, true);
                return;
            }
        }
        if (add && picked.Contains(row))
        {
            var rest = picked.Where(item => item != row).ToArray();
            anchor = rest.LastOrDefault();
            SetSelection(rest, anchor, true);
            return;
        }
        anchor = row;
        SetSelection(add ? picked.Append(row) : [row], row, true);
    }

    private void SelectAllSessions()
    {
        var all = SessionRows(Sessions.Items, false).ToList();
        if (all.Count == 0) return;
        foreach (var folder in folders) folder.IsExpanded = true;
        anchor = all[0];
        SetSelection(all, anchor, true);
    }

    private void SelectOnRightClick(TreeViewItem node)
    {
        node.MouseRightButtonDown += (_, e) =>
        {
            if (!picked.Contains(node))
            {
                node.IsSelected = true;
                node.Focus();
            }
            e.Handled = true;
        };
    }

    private List<Profile> SelectedProfiles()
    {
        if (Selected is not string folder)
            return SessionRows(Sessions.Items, false).Where(picked.Contains).Select(row => (Profile)row.Tag).ToList();

        // Match the tree's order, even for collapsed branches. A folder includes filtered-out sessions.
        var rows = SessionRows(Sessions.Items, false).Select(row => (Profile)row.Tag);
        return rows.Concat(store.Profiles).Where(p => SessionStore.Under(p.Folder, folder)).Distinct().ToList();
    }

    private void EditBatch(object sender, RoutedEventArgs e)
    {
        string? folder = Selected as string;
        var targets = SelectedProfiles();
        if (targets.Count == 0) return;
        string? scope = null;
        if (folder != null)
        {
            int hidden = targets.Count - matches.Count(p => SessionStore.Under(p.Folder, folder));
            scope = $"‘{folder}’ 폴더의 모든 하위 세션에 적용됩니다." +
                (hidden > 0 ? $" 검색 결과에 없는 세션 {hidden}개도 포함됩니다." : "");
        }
        if (!BatchAuthDialog.Edit(this, store, targets, scope)) return;
        FillTree(folder);
        Status.Text = $"세션 {targets.Count}개의 일괄 설정을 저장했습니다. SSH 인증은 다음 연결부터 적용됩니다.";
    }
}
