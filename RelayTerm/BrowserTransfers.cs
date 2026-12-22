using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace RelayTerm;

internal partial class SftpBrowserPane
{
    internal Func<bool>? MayWrite { get; set; }
    private bool CanWrite => shown && !disposed && CanSelect && dragStart == null && (MayWrite?.Invoke() ?? true);

    // Pin the destination and reserve the browser transport before returning to OLE.
    // The actual work (including file access and conflict prompts) starts afterwards.
    private async void QueueUpload(string[] paths, string destination)
    {
        using var stop = operation = new CancellationTokenSource();
        Uploading = true;
        await Dispatcher.Yield(DispatcherPriority.Background);
        string result;
        bool error = false;
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            Count.Text = "업로드 준비 중…";
            CurrentPath(directory!);
            Message($"업로드 → {destination}");
            UpdateActions();
            TransferStateChanged?.Invoke(this, Info.Text);
            var plan = await Task.Run(() => UploadPlan.Create(paths, stop.Token), stop.Token);
            var progress = new Progress<UploadProgress>(p =>
            {
                if (disposed || operation != stop || stop.IsCancellationRequested) return;
                Count.Text = $"{p.Completed + p.Skipped}/{plan.FileCount} · {FormatSize(p.Bytes)}";
                Message($"↑ {p.Name}");
            });
            var skipped = new List<string>();
            int skips = 0;
            OverwriteChoice Conflict(string path)
            {
                if (stop.IsCancellationRequested) return OverwriteChoice.Cancel;
                var choice = Profile.Sftp.Conflict switch
                {
                    SftpConflict.Replace => OverwriteChoice.Replace,
                    SftpConflict.Skip => OverwriteChoice.Skip,
                    _ => Dispatcher.Invoke(() => ConfirmOverwrite(path))
                };
                if (choice == OverwriteChoice.Skip)
                {
                    skips++;
                    if (skipped.Count < 10) skipped.Add(path);
                }
                return stop.IsCancellationRequested ? OverwriteChoice.Cancel : choice;
            }
            await Task.Run(() => files.UploadAsync(plan, destination, progress, Conflict, stop.Token), stop.Token);
            result = $"업로드 완료 · 파일 {plan.FileCount - skips:N0}개 · 폴더 {plan.FolderCount:N0}개";
            if (skips > 0)
            {
                result += $" · 건너뜀 {skips:N0}개";
                if (!disposed)
                    MessageBox.Show(DialogOwner, $"{TabLabel.Text}   {Profile.Host}\n{result}\n\n" +
                        string.Join("\n", skipped) + (skips > 10 ? $"\n외 {skips - 10}개" : ""),
                        "SFTP 업로드 결과", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            error = true;
            result = ex is OperationCanceledException || stop.IsCancellationRequested
                ? "업로드 취소 · 완료된 항목은 유지됩니다." : $"업로드 실패 · {ex.Message}";
        }
        Uploading = false;
        Message(result, error);
        if (shown && !disposed && pending == null && directory != null)
            pending = new Request(directory, false);
        FinishOperation();
        TransferStateChanged?.Invoke(this, result);
    }

    private OverwriteChoice ConfirmOverwrite(string path)
    {
        if (disposed || operation?.IsCancellationRequested != false) return OverwriteChoice.Cancel;
        var answer = MessageBox.Show(DialogOwner, $"{TabLabel.Text}   {listedUser}@{Profile.Host}:{Profile.Port}\n{path}\n\n기존 파일을 교체할까요?\n아니요를 누르면 이 파일을 건너뜁니다.",
            Editing ? "이동 중 덮어쓰기 확인" : "덮어쓰기 확인", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No);
        return answer switch { MessageBoxResult.Yes => OverwriteChoice.Replace,
            MessageBoxResult.No => OverwriteChoice.Skip, _ => OverwriteChoice.Cancel };
    }

    private Window DialogOwner => Window.GetWindow(this) ?? Application.Current.MainWindow;
    private Point? dragStart;
    private Row? deferredSelection;

    private void EnableExplorerDrag()
    {
        Files.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1 || !CanSelect || ExplorerDrag.Active ||
                e.OriginalSource is not DependencyObject source ||
                ItemsControl.ContainerFromElement(Files, source) is not ListBoxItem { DataContext: Row row } item ||
                row.Entry.IsLink) return;
            dragStart = e.GetPosition(Files);
            // Preserve an existing multi-selection when the user grabs one of its rows.
            if (item.IsSelected && Files.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                deferredSelection = row;
                e.Handled = true;
                Files.Focus();
                Mouse.Capture(Files, CaptureMode.SubTree);
            }
        };
        Files.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (deferredSelection != null) { Files.SelectedItem = deferredSelection; e.Handled = true; }
            ClearDragStart();
        };
        Files.LostMouseCapture += (_, _) => ClearDragStart();
        Files.PreviewMouseMove += (_, e) =>
        {
            if (dragStart is not { } start) return;
            if (e.LeftButton != MouseButtonState.Pressed) { ClearDragStart(); return; }
            Vector delta = e.GetPosition(Files) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            e.Handled = true;
            ClearDragStart();
            _ = DragSelection(drag => drag.Run());
        };
    }

    private void ClearDragStart()
    {
        if (dragStart == null) return;
        dragStart = null;
        deferredSelection = null;
        if (Mouse.Captured == Files) Mouse.Capture(null);
        if (pending != null) Dispatcher.InvokeAsync(RunNext, DispatcherPriority.Background);
    }

    internal async Task DragSelection(Func<ExplorerDrag, bool> run)
    {
        if (!shown || disposed || !CanDownload || ExplorerDrag.Active || directory is not { } source) return;
        var selected = Files.SelectedItems.Cast<Row>().Select(r => r.Entry).ToArray();
        using var stop = operation = new CancellationTokenSource();
        Downloading = true;
        Count.Text = $"{selected.Length}개 선택";
        Message("폴더·↑로 이동  /  PC로 다운로드");
        string outcome;
        bool error = false;
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (disposed || !Downloading || operation != stop || stop.IsCancellationRequested) return;
                Count.Text = FormatSize(p.Bytes);
                Message($"↓ {p.Name}");
            });
            using var drag = outbound = new ExplorerDrag(files, selected, progress, stop.Token);
            UpdateActions();
            TransferStateChanged?.Invoke(this, Info.Text);
            bool accepted;
            try { accepted = run(drag); }
            finally { EndFileHover(); outbound = null; }
            if (!accepted) outcome = "드래그 취소";
            else if (drag.MoveDestination is { } destination)
            {
                if (disposed || !shown || directory != source || MayWrite?.Invoke() == false)
                    throw new OperationCanceledException();
                stop.Token.ThrowIfCancellationRequested();
                Downloading = false;
                Editing = true;
                UpdateActions();
                CurrentPath(source);
                Count.Text = "이동 대상 확인 중…";
                Message($"이동 → {destination}");
                TransferStateChanged?.Invoke(this, Info.Text);
                var moves = new Progress<int>(n =>
                {
                    if (!disposed && operation == stop && !stop.IsCancellationRequested)
                        Count.Text = $"{n:N0}/{selected.Length:N0}개 이동";
                });
                var result = await Task.Run(() => files.MoveAsync(source, selected, destination,
                    path => Dispatcher.Invoke(() => ConfirmOverwrite(path)), moves, stop.Token), stop.Token);
                outcome = $"이동 완료 · {result.Moved:N0}개";
                if (result.Skipped > 0) outcome += $" · 이름 중복으로 건너뜀 {result.Skipped:N0}개";
                outcome += $" → {destination}";
            }
            else
            {
                outcome = $"탐색기에 전달 · 파일 {drag.FilesRead:N0}개";
                if (drag.Skipped > 0) outcome += $" · 건너뜀 {drag.Skipped:N0}개";
            }
        }
        catch (Exception ex)
        {
            error = true;
            bool cancelled = ex is OperationCanceledException || stop.IsCancellationRequested;
            if (!Editing) outcome = cancelled ? "드래그 취소" : $"다운로드 실패 · {ex.Message}";
            else
            {
                outcome = cancelled ? "이동 취소" : ex is NotSupportedException
                    ? "서버에서 파일 교체를 지원하지 않습니다." : $"이동 실패 · {ex.Message}";
                outcome += " · 이미 이동한 항목은 유지됩니다.";
            }
        }
        if (Editing && !disposed && shown && (pending == null || pending.Path == source))
            pending = new Request(source, false, Feedback: outcome, Error: error);
        Downloading = Editing = false;
        Message(outcome, error);
        FinishOperation();
        TransferStateChanged?.Invoke(this, outcome);
    }
}
