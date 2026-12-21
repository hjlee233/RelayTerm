using System.IO;
using System.Windows;

namespace RelayTerm;

internal partial class ImportDialog : Window
{
    private readonly int added, matched, removed;
    private readonly bool hasItems, canReplace;
    private ImportMode mode;
    private bool fromArchive;

    public static ImportMode? Choose(Window owner, string source, IReadOnlyList<Profile> current, Catalog incoming,
        SessionArchive? archive = null)
    {
        var dialog = new ImportDialog(source, current, incoming) { Owner = owner, Icon = owner.Icon };
        if (archive != null)
        {
            dialog.fromArchive = true;
            dialog.Title = "세션 파일 가져오기";
            dialog.Summary.Text += $"   ·   비밀번호 {archive.Sessions.Count(s => s.Password != null)}개   ·   개인 키 {archive.Keys.Length}개";
            int automatic = incoming.Profiles.Count(p => p.Sftp.HideDialog);
            int overwrite = incoming.Profiles.Count(p => p.Sftp.Conflict == SftpConflict.Replace);
            if (automatic > 0 || overwrite > 0)
                dialog.Summary.Text += $"\nSFTP 창 숨김 {automatic}개   ·   확인 없이 덮어쓰기 {overwrite}개";
            var paths = current.Select(p => Path.Combine(p.Folder, p.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string Label(Profile p)
            {
                string user = p.User.Length == 0 ? "" : p.User + "@";
                string host = p.Host.Contains(':') ? $"[{p.Host}]" : p.Host;
                return $"{Path.Combine(p.Folder, p.Name)}   ·   {user}{host}:{p.Port}";
            }
            dialog.NewItems.ItemsSource = incoming.Profiles.Where(p => !paths.Contains(Path.Combine(p.Folder, p.Name))).Select(Label);
            dialog.ConflictItems.ItemsSource = incoming.Profiles.Where(p => paths.Contains(Path.Combine(p.Folder, p.Name))).Select(Label);
            dialog.ModeChanged(dialog.Add, new RoutedEventArgs());
        }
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
            ImportMode.Update when fromArchive => $"세션 {added}개를 추가하고 같은 경로의 {matched}개를 덮어씁니다. " +
                "접속 대상과 인증 방식이 같으면 파일에 없는 기존 비밀번호를 유지합니다. 접속 대상이 바뀌면 기존 인증 정보 연결을 해제합니다.",
            ImportMode.Replace when fromArchive => $"파일에 없는 세션 {removed}개와 폴더를 삭제합니다. " +
                "같은 경로와 접속 대상에서는 파일에 없는 키 연결과 동일 방식의 비밀번호를 유지합니다. 삭제된 비밀번호는 백업으로 복구할 수 없습니다.",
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
        if (fromArchive && mode == ImportMode.Update && matched > 0 &&
            MessageBox.Show(this, $"{Description.Text}\n\n백업에는 비밀번호가 저장되지 않습니다. 계속할까요?",
                "세션 업데이트 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (mode == ImportMode.Replace && MessageBox.Show(this,
                $"{Description.Text}\n\n백업을 만든 뒤 전체 목록을 교체할까요?",
                "세션 전체 교체 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        DialogResult = true;
    }
}
