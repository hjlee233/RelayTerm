using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace RelayTerm;

internal partial class SftpBrowserPane
{
    private const long ViewLimit = 10 * 1024 * 1024;

    // Set by the window: puts a command into its input box without sending it.
    internal Func<string, bool>? InsertCommand { get; set; }

    private Row? SingleFile => Files.SelectedItems.Count == 1 &&
        Files.SelectedItem is Row { Entry: { IsDirectory: false, IsLink: false } } row ? row : null;

    private void UpdateCommandItems()
    {
        var file = CanSelect ? SingleFile : null;
        ViewItem.Visibility = EditItem.Visibility = Shown(file != null);
        ListArchiveItem.Visibility = ExtractItem.Visibility = Shown(file != null && ShellCommands.IsArchive(file.Name));
        CompressItem.Visibility = Shown(CanSelect && Files.SelectedItems.Count > 0 &&
            Files.SelectedItems.Cast<Row>().All(r => !r.Entry.IsLink));
        static Visibility Shown(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || e.ChangedButton != MouseButton.Left || !CanSelect) return;
        for (var node = e.OriginalSource as DependencyObject; node != null && node != sender;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ListBoxItem or ScrollBar or ButtonBase) return;
        e.Handled = true;
        ParentClick(sender, e);
    }

    private void Type(Func<string> build)
    {
        string command;
        try { command = build(); }
        catch (ArgumentException ex) { Message(ex.Message, true); return; }
        if (InsertCommand?.Invoke(command) != true) return;
        Message(terminal.IsFullScreen ? "터미널에서 전체 화면 프로그램이 실행 중입니다. 종료한 뒤 전송하세요."
            : "명령을 입력란에 넣었습니다. Enter로 전송하고, 끝나면 F5로 새로 고치세요.", terminal.IsFullScreen);
    }

    private void EditClick(object sender, RoutedEventArgs e)
    {
        if (CanSelect && SingleFile is { } row) Type(() => ShellCommands.Vi(row.Entry.Path));
    }

    private void ListArchiveClick(object sender, RoutedEventArgs e)
    {
        if (CanSelect && SingleFile is { } row) Type(() => ShellCommands.List(row.Entry.Path));
    }

    private void ExtractClick(object sender, RoutedEventArgs e)
    {
        if (CanSelect && SingleFile is { } row) Type(() => ShellCommands.Extract(directory!, row.Name));
    }

    private void CompressClick(object sender, RoutedEventArgs e)
    {
        if (!CanSelect || Files.SelectedItems.Count == 0) return;
        var selected = Files.SelectedItems.Cast<Row>().Select(r => r.Entry).ToArray();
        var path = directory!;
        var dialog = new RemoteEditDialog(DialogOwner, RemoteAction.Compress, tabLabel, path, selected,
            Files.Items.Cast<Row>().Select(r => r.Name));
        choosingTarget = true;
        bool accepted;
        try { accepted = dialog.ShowDialog() == true; }
        finally { choosingTarget = false; }
        if (accepted && shown && !disposed)
            Type(() => ShellCommands.Compress(path, dialog.EntryName.Text, selected.Select(s => s.Name)));
        RunNext();
    }

    private async void ViewClick(object sender, RoutedEventArgs e)
    {
        if (!CanSelect || !shown || SingleFile is not { Entry: var entry }) return;
        if (entry.Size > ViewLimit) { Message("10 MiB를 넘는 파일은 메모장으로 열 수 없습니다.", true); return; }
        using var stop = operation = new CancellationTokenSource();
        Downloading = true;
        Count.Text = "파일 여는 중…";
        UpdateActions();
        Message(entry.Name);
        string outcome;
        bool error = false;
        try
        {
            TransferStateChanged?.Invoke(this, Info.Text);
            var bytes = await Task.Run(async () =>
            {
                using var content = new MemoryStream((int)entry.Size);
                await files.WriteAsync(entry, content, _ => { }, stop.Token);
                if (!ShellCommands.IsText(content.GetBuffer().AsSpan(0, (int)content.Length)))
                    throw new InvalidDataException("UTF-8 또는 BOM이 있는 UTF-16 텍스트만 열 수 있습니다.");
                return content.ToArray();
            }, stop.Token);
            var path = await ViewCopies.Current.SaveAsync(bytes, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"));
            start.ArgumentList.Add(path);
            Process.Start(start)?.Dispose();
            outcome = "메모장에서 읽기 전용으로 열었습니다. 수정해도 서버에 반영되지 않습니다.";
        }
        catch (Exception ex)
        {
            error = true;
            outcome = stop.IsCancellationRequested ? "열기를 취소했습니다." : $"열기 실패 · {ex.Message}";
        }
        Downloading = false;
        Message(outcome, error);
        FinishOperation();
        TransferStateChanged?.Invoke(this, outcome);
    }
}
