using System.IO;
using System.Windows;

namespace RelayTerm;

internal partial class ImportDialog : Window
{
    private readonly int added, matched, removed;
    private readonly bool hasItems, canReplace;
    private ImportMode mode;

    public static ImportMode? Choose(Window owner, string source, IReadOnlyList<Profile> current, Catalog incoming)
    {
        var dialog = new ImportDialog(source, current, incoming) { Owner = owner, Icon = owner.Icon };
        return dialog.ShowDialog() == true ? dialog.mode : null;
    }

    private ImportDialog(string source, IReadOnlyList<Profile> current, Catalog incoming)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        SourcePath.Text = source;
        SourcePath.ToolTip = source;

        static string SessionPath(Profile p) => Path.Combine(p.Folder, p.Name);
        var existing = current.Select(SessionPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = incoming.Profiles.Select(SessionPath).ToArray();
        var conflicts = paths.Where(existing.Contains).ToArray();
        var additions = paths.Where(path => !existing.Contains(path)).ToArray();
        added = additions.Length;
        matched = conflicts.Length;
        removed = existing.Except(paths, StringComparer.OrdinalIgnoreCase).Count();
        hasItems = paths.Length > 0 || incoming.Folders.Count > 0;
        canReplace = hasItems && incoming.Warnings.Count == 0;

        Summary.Text = $"세션 {paths.Length}개  ·  폴더 {incoming.Folders.Count}개";
        NewTab.Header = $"새 세션 {added}";
        ConflictTab.Header = $"같은 경로 {matched}";
        FolderTab.Header = $"폴더 {incoming.Folders.Count}";
        WarningTab.Header = $"경고 {incoming.Warnings.Count}";
        NewItems.ItemsSource = additions;
        ConflictItems.ItemsSource = conflicts;
        FolderItems.ItemsSource = incoming.Folders;
        WarningItems.ItemsSource = incoming.Warnings;
        Preview.SelectedItem = incoming.Warnings.Count > 0 ? WarningTab
            : added > 0 ? NewTab : matched > 0 ? ConflictTab : FolderTab;

        Replace.IsEnabled = canReplace;
        Replace.Opacity = canReplace ? 1 : .45;
        Restriction.Visibility = canReplace ? Visibility.Collapsed : Visibility.Visible;
        Restriction.Text = !hasItems
            ? "가져올 세션이나 폴더가 없습니다. 원본 위치와 파일 형식을 확인하세요."
            : "경고가 있어 전체 교체를 사용할 수 없습니다. 경고 탭에서 내용을 확인하세요.";
        Add.IsEnabled = Update.IsEnabled = hasItems;
        Add.IsChecked = true;
    }

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        mode = sender == Replace ? ImportMode.Replace : sender == Update ? ImportMode.Update : ImportMode.Add;
        Description.Text = mode switch
        {
            ImportMode.Add => $"새 세션 {added}개와 새 폴더(빈 폴더 포함)를 추가합니다. " +
                $"폴더 경로와 이름이 같은 세션 {matched}개는 기존 설정을 유지합니다.",
            ImportMode.Update => $"새 세션 {added}개와 새 폴더를 추가하고 같은 경로의 세션 {matched}개를 덮어씁니다. " +
                "접속 대상이 같으면 기존 PEM 경로와 인증 설정을 유지합니다.",
            _ => $"현재 목록을 가져온 내용으로 교체합니다. 원본에 없는 세션 {removed}개와 폴더가 삭제됩니다. " +
                "같은 경로와 접속 대상의 PEM 연결은 유지합니다. 저장한 비밀번호는 삭제됩니다."
        };
        bool destructive = mode == ImportMode.Replace;
        Apply.Content = destructive ? "전체 교체…" : "가져오기";
        Apply.SetResourceReference(BackgroundProperty, destructive ? "Danger" : "Teal");
        Description.SetResourceReference(ForegroundProperty, destructive ? "Danger" : "Mute");
        Apply.IsEnabled = hasItems && (!destructive || canReplace);
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!hasItems || (mode == ImportMode.Replace && !canReplace)) return;
        if (mode == ImportMode.Replace && MessageBox.Show(this,
                $"{Description.Text}\n\n백업을 만든 뒤 전체 목록을 교체할까요?",
                "세션 전체 교체 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        DialogResult = true;
    }
}
