using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Renci.SshNet.Common;

namespace RelayTerm;

internal partial class SftpBrowserPane : UserControl, IDisposable
{
    private readonly IBrowserTerminal terminal;
    private readonly IBrowserFiles files;
    private readonly DirectoryFollower follower = new();
    private CancellationTokenSource? operation;
    private record Request(string Path, bool Prompt, string? SelectName = null, string? Feedback = null,
        bool Error = false, int? ShellRevision = null);
    private Request? pending;
    private bool shown, disposed, needsLogin, choosingTarget;
    private string? directory, lastShell, deniedPath;
    private string listedUser = "";
    private bool followOnce, refreshAfterResume;
    internal Profile Profile { get; private set; }
    private readonly string tabLabel;
    internal bool Downloading { get; private set; }
    internal bool Uploading { get; private set; }
    internal bool Editing { get; private set; }
    internal bool Transferring => Downloading || Uploading || Editing;
    internal event Action<SftpBrowserPane, string>? TransferStateChanged;

    private static string FormatSize(long size) => size switch
    {
        >= 1073741824 => $"{size / 1073741824d:N1} GiB",
        >= 1048576 => $"{size / 1048576d:N1} MiB",
        >= 1024 => $"{size / 1024d:N1} KiB",
        _ => $"{size} B"
    };

    private sealed record Row(RemoteEntry Entry)
    {
        public string Name => Entry.Name;
        public string Size => Entry.IsLink ? "링크/기타" : Entry.IsDirectory ? "" : FormatSize(Entry.Size);
        public string Glyph => Entry.IsLink ? "\uE71B" : Entry.IsDirectory ? "\uE8B7" : "\uE8A5";
        public string Details => Entry.Path + "\n" + (Entry.IsLink ? "링크와 특수 파일은 다운로드할 수 없습니다."
            : $"수정  {Entry.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}   {Size}");
        public override string ToString() => Name;
    }

    internal SftpBrowserPane(string label, IBrowserTerminal terminal, Profile profile, IBrowserFiles files)
    {
        InitializeComponent();
        Profile = profile;
        this.terminal = terminal;
        this.files = files;
        EnableFileDrop();
        EnableExplorerDrag();
        tabLabel = label;
        PathBox.TextChanged += (_, _) => UpdateStar();
        UpdateNavigation();
        CurrentPath(profile.Sftp.Folder);
        EmptyText.Text = "터미널 경로 확인 중…";
        UpdateActions();
    }

    private void CurrentPath(string path)
    {
        PathBox.Text = path;
        PathBox.CaretIndex = path.Length;
        PathBox.ToolTip = path;
    }

    internal void Resume()
    {
        if (shown || disposed) return;
        shown = true;
        terminal.OutputObserved += follower.ObserveOutput;
        if (FollowsShell)
        {
            refreshAfterResume = directory != null && !Transferring;
            Track();
        }
        else if (!Transferring) Navigate(directory ?? Profile.Sftp.Folder);
    }

    internal void Pause()
    {
        if (!shown) return;
        shown = false;
        terminal.OutputObserved -= follower.ObserveOutput;
        follower.Stop();
        pending = null;
        ClearDragStart();
        EndFileHover();
        if (!Transferring)
        {
            operation?.Cancel();
            if (directory != null) CurrentPath(directory);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Pause();
        follower.Dispose();
        if (operation != null) operation.Cancel();
        else files.Dispose();
    }

    private void Track(bool once = false)
    {
        followOnce = once;
        follower.Start(Profile, terminal.Directory, terminal.DirectoryProbe, ShellChanged);
    }

    private void ShellChanged(string? path)
    {
        if (!shown || disposed) return;
        bool force = followOnce;
        bool refresh = refreshAfterResume;
        refreshAfterResume = false;
        if (force) { follower.Stop(); followOnce = false; }
        var previous = lastShell;
        lastShell = path;
        if (path == null)
        {
            if (directory == null && !needsLogin) Navigate(Profile.Sftp.Folder);
            else if (refresh && directory != null) Navigate(directory);
            else if (operation == null && !needsLogin) Message("터미널 경로 미확인 · 현재 목록 유지");
            return;
        }
        // Manual browsing stays in place until the shell actually moves.
        if (!force && path == previous && directory != null && path != directory)
        {
            if (refresh) Navigate(directory);
            return;
        }
        if (needsLogin && operation == null) { CurrentPath(path); return; }
        if (!force && !refresh && !needsLogin && path == directory) return;
        Navigate(path);
    }

    internal void UploadedTo(string path)
    {
        if (shown && path == directory && operation == null && !choosingTarget && Files.SelectedItems.Count == 0)
            Navigate(path);
    }

    private void Browse(string path)
    {
        if (!shown || disposed || operation != null) return;
        pending = new Request(path, true, ShellRevision: SendsToShell ? terminal.Directory.ShellState.Revision : null);
        RunNext();
    }

    private void Navigate(string path, bool prompt = false)
    {
        if (!shown || disposed) return;
        pending = new Request(path, prompt);
        RunNext();
    }

    private async void RunNext()
    {
        if (disposed || !shown || choosingTarget || dropHover || dragStart != null || Files.ContextMenu.IsOpen ||
            operation != null || pending is not { } request) return;
        pending = null;
        using var stop = operation = new CancellationTokenSource();
        // Keep the address and the displayed rows together until the server accepts the new path.
        CurrentPath(directory ?? request.Path);
        Message("폴더를 불러오는 중…");
        EmptyText.Text = Info.Text;
        Login.Visibility = Visibility.Collapsed;
        UpdateActions();
        try
        {
            var result = await files.ReadAsync(request.Path, request.Prompt, stop.Token);
            if (stop.IsCancellationRequested || pending != null) return;
            deniedPath = null;
            needsLogin = result == null;
            if (result == null)
            {
                CurrentPath(request.Path);
                Files.ItemsSource = null;
                directory = null;
                EmptyText.Text = "SFTP 인증이 필요합니다.";
                Login.Content = "SFTP 연결…";
                Login.Visibility = Visibility.Visible;
                Message($"{Profile.Host}:{Profile.Port}");
                return;
            }
            directory = result.Directory;
            listedUser = result.User;
            CurrentPath(directory);
            UpdateNavigation();
            Files.ItemsSource = result.Entries.Select(e => new Row(e)).ToArray();
            if (request.SelectName != null && directory == request.Path)
                Files.SelectedItem = Files.Items.Cast<Row>().FirstOrDefault(r => r.Name == request.SelectName);
            if (Files.Items.Count > 0) Files.ScrollIntoView(Files.SelectedItem ?? Files.Items[0]);
            EmptyText.Text = "빈 폴더입니다.";
            if (request.Feedback != null) Message(request.Feedback, request.Error);
            else Message(FollowsShell && lastShell == null
                ? "터미널 경로 미확인 · SFTP 폴더 표시"
                : $"{result.User}@{Profile.Host}");
            if (request.ShellRevision is int revision && SendsToShell)
                await SendDirectoryAsync(directory, revision, false, stop.Token);
        }
        catch (Exception ex)
        {
            if (stop.IsCancellationRequested || pending != null) return;
            if (ex is SftpPermissionDeniedException)
            {
                needsLogin = false;
                if (directory != null && request.Path.TrimEnd('/') != directory.TrimEnd('/'))
                {
                    // A failed navigation must not discard the last successful listing or selection.
                    CurrentPath(directory);
                    EmptyText.Text = "빈 폴더입니다.";
                }
                else
                {
                    // First listing or access revoked on refresh. Allow going up without
                    // treating an unreadable folder as a valid file operation target.
                    deniedPath = request.Path.TrimEnd('/');
                    directory = null;
                    Files.ItemsSource = null;
                    EmptyText.Text = "상위 폴더나 홈 또는 다른 경로를 선택하세요.";
                }
                Message($"폴더를 읽을 권한이 없습니다. · {request.Path}", true);
                return;
            }
            deniedPath = null;
            CurrentPath(request.Path);
            directory = null;
            Files.ItemsSource = null;
            EmptyText.Text = "폴더를 열 수 없습니다.";
            Login.Content = "다시 연결";
            Login.Visibility = Visibility.Visible;
            Message(ex switch
            {
                SftpPathNotFoundException => "폴더가 없습니다. 홈 또는 다른 경로를 선택하세요.",
                _ => ex.Message
            }, true);
        }
        finally { FinishOperation(); }
    }

    private void FinishOperation()
    {
        operation = null;
        if (disposed) { files.Dispose(); return; }
        UpdateActions();
        RunNext();
    }

    private void Message(string text, bool error = false)
    {
        Info.Text = text;
        Info.SetResourceReference(ForegroundProperty, error ? "Danger" : "Mute");
    }

    private bool CanSelect => operation == null && !choosingTarget && directory != null;
    private bool CanDownload => CanSelect && Files.SelectedItems.Cast<Row>().Any(r => !r.Entry.IsLink);

    private void UpdateActions()
    {
        bool idle = operation == null && !choosingTarget;
        PathBox.IsReadOnly = !idle;
        HomeButton.IsEnabled = GoButton.IsEnabled = RefreshButton.IsEnabled = SyncNow.IsEnabled = Follow.IsEnabled = idle;
        BookmarkButton.IsEnabled = idle;
        UpdateStar();
        // Keep the actual row and parent button hit-testable inside the OLE drag loop.
        UpButton.IsEnabled = (idle || outbound != null) && ParentPath != null;
        Files.IsEnabled = CanSelect || outbound != null;
        Empty.Visibility = Files.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Busy.Visibility = operation != null ? Visibility.Visible : Visibility.Collapsed;
        Download.Visibility = Transferring ? Visibility.Collapsed : Visibility.Visible;
        Download.IsEnabled = CanDownload;
        Cancel.Visibility = operation == null ? Visibility.Collapsed : Visibility.Visible;
        if (!Transferring)
            Count.Text = Files.SelectedItems.Count == 0 ? $"항목 {Files.Items.Count:N0}개" : $"{Files.SelectedItems.Count:N0}개 선택";
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateActions();
    private void RefreshClick(object sender, RoutedEventArgs e) => Navigate(directory ?? PathBox.Text, needsLogin);
    private void LoginClick(object sender, RoutedEventArgs e) => Navigate(PathBox.Text, true);
    private void HomeClick(object sender, RoutedEventArgs e) => Browse("~");
    private string? ParentPath => (directory ?? deniedPath) is { Length: > 1 } path && path.StartsWith('/')
        ? path[..Math.Max(1, path.LastIndexOf('/'))] : null;
    private void ParentClick(object sender, RoutedEventArgs e)
    {
        if (operation == null && ParentPath is { } parent) Browse(parent);
    }
    private void GoClick(object sender, RoutedEventArgs e)
    {
        string path = PathBox.Text;
        if (string.IsNullOrWhiteSpace(path)) path = "~";
        if (!path.StartsWith('/') && path != "~" && !path.StartsWith("~/") && directory != null)
            path = directory.TrimEnd('/') + "/" + path;
        Browse(path);
    }
    private void PathKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; GoClick(sender, e); }
        if (e.Key == Key.Escape && directory != null) { e.Handled = true; CurrentPath(directory); Files.Focus(); }
    }

    private void BrowserKey(object sender, KeyEventArgs e)
    {
        if (operation != null) return;
        if (e.Key == Key.F5) { e.Handled = true; RefreshClick(sender, e); }
        if (e.SystemKey == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt)
        { e.Handled = true; ParentClick(sender, e); }
    }

    private void FileKey(object sender, KeyEventArgs e)
    {
        if (CanSelect && e.Key == Key.N && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        { e.Handled = true; NewFolderClick(sender, e); return; }
        if (!CanSelect || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.F2) { e.Handled = true; RenameClick(sender, e); }
        if (e.Key == Key.Delete) { e.Handled = true; DeleteClick(sender, e); }
        if (e.Key == Key.Back) { e.Handled = true; ParentClick(sender, e); }
        if (e.Key == Key.Enter) { e.Handled = true; ActivateRow(); }
    }
    private void RowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CanSelect && e.ChangedButton == MouseButton.Left)
        { e.Handled = true; ActivateRow(); }
    }
    private void ListRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(Files, source) is ListBoxItem item)
        {
            if (!item.IsSelected) Files.SelectedItem = item.DataContext;
            item.Focus();
            e.Handled = true;
        }
        else Files.UnselectAll();
    }
    private void MenuOpened(object sender, RoutedEventArgs e)
    {
        bool selected = Files.SelectedItems.Count > 0;
        var visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        OpenFolderItem.Visibility = DownloadItem.Visibility = CopyPathItem.Visibility = SelectionSeparator.Visibility = visibility;
        RenameItem.Visibility = DeleteItem.Visibility = visibility;
        NewFolderItem.IsEnabled = CanWrite;
        RenameItem.IsEnabled = CanRename;
        DeleteItem.IsEnabled = CanDelete;
        OpenFolderItem.IsEnabled = CanSelect && Files.SelectedItems.Count == 1 && Files.SelectedItem is Row { Entry.IsDirectory: true };
        CopyPathItem.IsEnabled = CanSelect && Files.SelectedItems.Count > 0;
        DownloadItem.IsEnabled = CanDownload;
    }
    private void MenuClosed(object sender, RoutedEventArgs e)
    {
        // Let the menu command capture the displayed path before following the shell.
        if (pending != null) Dispatcher.InvokeAsync(RunNext, System.Windows.Threading.DispatcherPriority.Background);
    }
    private void CopyClick(object sender, RoutedEventArgs e)
    {
        if (!CanSelect || Files.SelectedItems.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, Files.SelectedItems.Cast<Row>().Select(r => r.Entry.Path))); }
        catch (ExternalException) { Message("클립보드에 복사할 수 없습니다.", true); }
    }
    private void OpenFolderClick(object sender, RoutedEventArgs e) => ActivateRow();
    private void ActivateRow()
    {
        if (Files.SelectedItems.Count == 1 && Files.SelectedItem is Row { Entry.IsDirectory: true } row)
            Browse(row.Entry.Path);
        else if (CanDownload) DownloadClick(this, new RoutedEventArgs());
        else if (Files.SelectedItems.Count > 0) Message("링크와 특수 파일은 열 수 없습니다.", true);
    }

    private async void DownloadClick(object sender, RoutedEventArgs e)
    {
        if (!CanDownload || !shown) return;
        var selected = Files.SelectedItems.Cast<Row>().Select(r => r.Entry).ToArray();
        var picker = new OpenFolderDialog { Title = $"선택한 {selected.Length}개 항목을 저장할 폴더 선택", AddToRecent = false };
        choosingTarget = true;
        bool accepted;
        try { accepted = picker.ShowDialog(Window.GetWindow(this)) == true; }
        catch (Exception ex) { Message(ex.Message, true); accepted = false; }
        finally { choosingTarget = false; }
        if (accepted && shown && !disposed) await SaveAsync(selected, picker.FolderName);
        else RunNext();
    }

    internal async Task SaveAsync(RemoteEntry[] selected, string destination)
    {
        if (disposed || !shown || !CanSelect) return;
        using var stop = operation = new CancellationTokenSource();
        Downloading = true;
        Count.Text = "다운로드 준비 중…";
        UpdateActions();
        Message("같은 이름은 번호를 붙여 저장합니다.");
        TransferStateChanged?.Invoke(this, Count.Text);
        string outcome;
        bool error = false;
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (disposed || stop != operation || stop.IsCancellationRequested) return;
                Count.Text = $"{p.Files}개 · {FormatSize(p.Bytes)}";
                Message(p.Name);
            });
            var result = await files.DownloadAsync(selected, destination, progress, stop.Token);
            outcome = $"다운로드 완료 · 파일 {result.Files:N0}개 · {FormatSize(result.Bytes)}";
            if (result.Skipped > 0) outcome += $" · {result.Skipped:N0}개 건너뜀";
        }
        catch (Exception ex)
        {
            error = true;
            outcome = stop.IsCancellationRequested ? "다운로드 취소 · 완료된 항목은 유지됩니다." : $"다운로드 실패 · {ex.Message}";
        }
        Downloading = false;
        Message(outcome, error);
        FinishOperation();
        TransferStateChanged?.Invoke(this, outcome);
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        // Stopping a download must not discard a newer path received from the shell.
        if (Editing) Message("SFTP 작업 중단 중…");
        else if (Transferring) Message(Uploading ? "업로드 취소 중…" : "다운로드 취소 중…");
        else
        {
            pending = null;
            if (directory != null) CurrentPath(directory);
            EmptyText.Text = "조회가 취소되었습니다.";
            Message("폴더 조회를 취소했습니다.");
        }
        operation?.Cancel();
    }
}
