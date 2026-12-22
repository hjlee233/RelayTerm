using System.Windows;
using Renci.SshNet.Common;

namespace RelayTerm;

internal partial class SftpBrowserPane
{
    private bool CanRename => CanWrite && Files.SelectedItems.Count == 1 &&
        Files.SelectedItem is Row { Entry.IsLink: false };
    private bool CanDelete => CanWrite && Files.SelectedItems.Count > 0 &&
        Files.SelectedItems.Cast<Row>().All(row => !row.Entry.IsLink);

    private void NewFolderClick(object sender, RoutedEventArgs e) => Edit(RemoteAction.Create);
    private void RenameClick(object sender, RoutedEventArgs e) => Edit(RemoteAction.Rename);
    private void DeleteClick(object sender, RoutedEventArgs e) => Edit(RemoteAction.Delete);

    private async void Edit(RemoteAction action)
    {
        if (!CanWrite || directory is not { } path || action == RemoteAction.Rename && !CanRename ||
            action == RemoteAction.Delete && !CanDelete) return;
        // The address bar may contain unsubmitted text. Pin the actual listing,
        // including its account, until the dialog and operation have both finished.
        RemoteEntry[] targets = action == RemoteAction.Create ? [] :
            Files.SelectedItems.Cast<Row>().Select(row => row.Entry).ToArray();
        string server = $"{TabLabel.Text}   ·   {listedUser}@{Profile.Host}:{Profile.Port}";
        string name;
        choosingTarget = true;
        try
        {
            var dialog = new RemoteEditDialog(DialogOwner, action, server, path, targets, Files.Items.Cast<Row>().Select(r => r.Name));
            if (dialog.ShowDialog() != true) return;
            name = dialog.EntryName.Text;
        }
        finally
        {
            choosingTarget = false;
            if (pending != null) _ = Dispatcher.InvokeAsync(RunNext, System.Windows.Threading.DispatcherPriority.Background);
        }
        if (!CanWrite || directory != path) return;

        using var stop = operation = new CancellationTokenSource();
        Editing = true;
        CurrentPath(path);
        UpdateActions();
        Count.Text = action switch
        {
            RemoteAction.Create => "새 폴더 만드는 중…",
            RemoteAction.Rename => "이름 변경 중…",
            _ => "삭제 대상 확인 중…"
        };
        Message(path);
        TransferStateChanged?.Invoke(this, Count.Text);
        bool error = false;
        string result;
        try
        {
            var progress = new Progress<int>(count =>
            {
                if (!disposed && operation == stop && !stop.IsCancellationRequested)
                    Count.Text = $"{count:N0}개 삭제됨";
            });
            await Task.Run(() => action switch
            {
                RemoteAction.Create => files.CreateAsync(path, name, stop.Token),
                RemoteAction.Rename => files.RenameAsync(path, targets[0], name, stop.Token),
                RemoteAction.Delete => files.DeleteAsync(path, targets, progress, stop.Token),
                _ => throw new InvalidOperationException()
            }, stop.Token);
            result = action switch
            {
                RemoteAction.Create => $"폴더 생성 완료 · {name}",
                RemoteAction.Rename => $"이름 변경 완료 · {name}",
                _ => $"선택 항목 {targets.Length:N0}개 삭제 완료"
            };
        }
        catch (Exception ex)
        {
            error = true;
            result = stop.IsCancellationRequested ? "작업을 중단했습니다." : ex switch
            {
                SftpPermissionDeniedException => "서버에서 변경 권한을 거부했습니다.",
                SftpPathNotFoundException => "대상 파일 또는 폴더가 없습니다.",
                _ => $"SFTP 작업 실패 · {ex.Message}"
            };
            if (action == RemoteAction.Delete) result += " 이미 삭제된 항목은 복구되지 않습니다.";
        }
        Editing = false;
        Message(result, error);
        if (shown && !disposed && (pending == null || pending.Path == path))
            pending = new Request(path, false, error || action == RemoteAction.Delete ? null : name, result, error);
        FinishOperation();
        TransferStateChanged?.Invoke(this, result);
    }
}
