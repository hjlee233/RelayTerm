using System.Windows;

namespace RelayTerm;

internal enum RemoteAction { Create, Rename, Delete, Compress }

internal partial class RemoteEditDialog : Window
{
    internal RemoteEditDialog(Window owner, RemoteAction action, string connection, string directory,
        RemoteEntry[] selected, IEnumerable<string> existing)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        MaxHeight = SystemParameters.WorkArea.Height * 0.92;
        Connection.Text = connection;
        Location.Text = directory;
        if (action == RemoteAction.Delete)
        {
            Title = "SFTP 항목 삭제";
            Heading.Text = $"서버에서 선택한 항목 {selected.Length:N0}개를 삭제할까요?";
            NameField.Visibility = Visibility.Collapsed;
            Targets.Visibility = Visibility.Visible;
            Targets.ItemsSource = selected.Select(s => s.Name + (s.IsDirectory ? "/" : "")).ToArray();
            Warning.Text = (selected.Any(s => s.IsDirectory) ? "폴더 안의 모든 파일과 하위 폴더도 삭제됩니다. " : "") +
                "휴지통으로 이동하지 않으며 복구할 수 없습니다.";
            ApplyButton.Content = "삭제";
            ApplyButton.SetResourceReference(BackgroundProperty, "Danger");
            ApplyButton.SetResourceReference(ForegroundProperty, "Surface");
            CancelButton.IsDefault = true;
            Loaded += (_, _) => CancelButton.Focus();
            return;
        }

        var names = existing.ToHashSet(StringComparer.Ordinal);
        var original = action == RemoteAction.Rename ? selected.Single() : null;
        Title = original == null ? "SFTP 새 폴더 만들기" : "SFTP 이름 변경";
        Heading.Text = original == null ? "새 폴더 이름" : original.IsDirectory ? "폴더 이름 변경" : "파일 이름 변경";
        ApplyButton.Content = original == null ? "만들기" : "변경";
        ApplyButton.IsDefault = true;
        EntryName.Text = original?.Name ?? "";
        bool compress = action == RemoteAction.Compress;
        if (compress)
        {
            Title = "SFTP 압축";
            Heading.Text = $"압축 파일 이름 (선택 {selected.Length:N0}개 · .tar.gz, .tgz, .tar, .zip)";
            ApplyButton.Content = "명령 입력";
            EntryName.Text = (selected.Length == 1 ? selected[0].Name : "archive") + ".tar.gz";
        }
        void Validate()
        {
            string name = EntryName.Text;
            bool unchanged = name == original?.Name;
            string? error = RemoteEdits.NameError(name) ??
                (!unchanged && names.Contains(name) ? "같은 이름의 항목이 이미 있습니다." : null);
            if (compress && error == null && !ShellCommands.CanCompress(name))
                error = "이름은 .tar.gz, .tgz, .tar, .zip 중 하나로 끝나야 합니다.";
            Warning.Text = error ?? "";
            ApplyButton.IsEnabled = !unchanged && error == null;
        }
        EntryName.TextChanged += (_, _) => Validate();
        ApplyButton.IsEnabled = false;
        if (compress) Validate();
        Loaded += (_, _) =>
        {
            EntryName.Focus();
            int dot = compress ? EntryName.Text.Length - ".tar.gz".Length : EntryName.Text.LastIndexOf('.');
            EntryName.Select(0, (compress || original is { IsDirectory: false }) && dot > 0 ? dot : EntryName.Text.Length);
        };
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (ApplyButton.IsEnabled) DialogResult = true;
    }
}
