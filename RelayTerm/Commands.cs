using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayTerm;

public partial class MainWindow
{
    // Each group scope gets its own warning for the lifetime of this app run.
    private static readonly HashSet<Scope> warnedScopes = [];
    private Scope Mode => AllTabs.IsChecked == true ? Scope.All : OnlyVisible.IsChecked == true ? Scope.Visible : Scope.Current;

    // Reconnect can reuse the same number and profile, but never the same Tab.
    private WeakReference<Tab>? sftpCommandTab;
    private bool WrongCommandTarget => sftpCommandTab != null &&
        (Mode != Scope.Current || !sftpCommandTab.TryGetTarget(out var source) || source != active);

    private Tab[] Candidates()
    {
        var ids = Dispatch.Targets(tabs.Select(t => new Endpoint(t.Id, visible.Contains(t), t.Terminal.IsRunning)), active?.Id, Mode).ToHashSet();
        return tabs.Where(t => ids.Contains(t.Id)).ToArray();
    }

    private bool Included(Tab tab) => Mode == Scope.Current || !tab.ExcludeFromGroupSend;
    private Tab[] Targets() => Candidates().Where(Included).ToArray();

    private string TargetInfo(Tab tab) => $"{tab.Name}   ·   {Description(tab.Profile)}" +
        (visible.Contains(tab) ? "" : "   ·   숨겨진 탭") +
        (tab.Terminal.LoginUnverified ? "   ·   OpenSSH 로그인 미확인" : "");

    private void UpdateTargets()
    {
        if (tabs.Count == 0 && failedSend != null) SetFailure(null);
        var candidates = Candidates();
        var targets = candidates.Where(Included).ToArray();
        int unknown = targets.Count(t => t.Terminal.LoginUnverified);
        TargetLabel.Text = targets.Length != candidates.Length
            ? $"대상 {targets.Length}/{candidates.Length}개" : targets.Length switch
        {
            0 => "전송 대상 없음",
            1 when Mode == Scope.Current => targets[0].Name,
            _ => $"전송 대상 {targets.Length}개"
        };
        LoginNotice.Text = unknown == 0 ? "" : $"  ·  로그인 미확인 {unknown}";
        TargetButton.IsEnabled = candidates.Length > 0;
        TargetButton.ToolTip = candidates.Length == 0 ? "이 범위에 실행 중인 탭이 없습니다." :
            "클릭하여 대상 확인 및 일괄 전송 제외 설정\n" +
            string.Join("\n", candidates.Take(8).Select(t => (Included(t) ? "" : "[제외] ") + TargetInfo(t))) +
            (candidates.Length > 8 ? $"\n외 {candidates.Length - 8}개" : "");
        OnlyVisible.IsEnabled = AllTabs.IsEnabled = sftpCommandTab == null;
        if (WrongCommandTarget) LoginNotice.Text = "  ·  SFTP 원래 탭에서만 전송 가능";
        SendButton.IsEnabled = !WrongCommandTarget && targets.Length > 0 && !string.IsNullOrWhiteSpace(Input.Text);
    }

    private void ShowTargets(object sender, RoutedEventArgs e)
    {
        var snapshot = Candidates();
        if (snapshot.Length == 0) return;
        var dialog = new CommandTargetsDialog(this, Mode);
        foreach (var tab in snapshot)
            dialog.AddTarget(TargetInfo(tab), !tab.ExcludeFromGroupSend, true, tab.Terminal.LoginUnverified);
        if (dialog.ShowDialog() == true)
        {
            for (int i = 0; i < snapshot.Length; i++)
                if (tabs.Contains(snapshot[i])) snapshot[i].ExcludeFromGroupSend = !dialog.Selected(i);
            UpdateTargets();
        }
        Input.Focus();
    }

    private void InputChanged(object sender, TextChangedEventArgs e)
    {
        InputHint.Visibility = Shown(Input.Text.Length == 0);
        if (sftpCommandTab != null && Input.Text.Length == 0)
        {
            sftpCommandTab = null;
            UpdateTargets();
            // Undo must not bring back an unbound server command after clearing the box.
            Dispatcher.InvokeAsync(() => { Input.IsUndoEnabled = false; Input.IsUndoEnabled = true; });
        }
        SendButton.IsEnabled = !WrongCommandTarget && !string.IsNullOrWhiteSpace(Input.Text) && Targets().Length > 0;
    }
    private void ScopeChanged(object sender, RoutedEventArgs e)
    {
        UpdateTargets();
        var scope = Mode;
        if (scope is Scope.All or Scope.Visible && warnedScopes.Add(scope))
        {
            string audience = scope == Scope.All
                ? "숨겨진 탭과 로컬 셸을 포함해 실행 중인 모든 세션에 명령을 보냅니다."
                : "전송할 때 화면에 보이는 실행 중인 세션에 명령을 보냅니다. 탭이나 분할 화면을 바꾸면 전송 대상도 달라집니다.";
            string title = scope == Scope.All ? "모든 세션에 명령 전송" : "보이는 세션에 명령 전송";
            MessageBox.Show(this, audience + "\n" +
                "로그인을 마치지 않은 탭은 전송 대상 버튼을 눌러 제외하세요.\n\n" +
                "여러 줄의 명령도 추가 확인 없이 전송되므로 전송 전에 대상을 확인하세요. " +
                "이 경고는 앱을 다시 시작할 때까지 표시되지 않습니다.",
                title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Input.Focus();
    }
    private void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        SendClick(sender, e);
    }

    private void SendClick(object sender, RoutedEventArgs e)
    {
        if (WrongCommandTarget)
        {
            Status.Text = "SFTP 명령을 만든 탭으로 돌아가거나 입력란을 비우고 다시 선택하세요.";
            return;
        }
        var targets = Targets();
        if (targets.Length == 0)
        {
            Status.Text = Candidates().Length == 0 ? "실행 중인 전송 대상이 없습니다." : "모두 제외했습니다. 전송 대상 버튼에서 탭을 선택하세요.";
            return;
        }
        var source = Input.Text;
        if (string.IsNullOrWhiteSpace(source)) return;
        var scope = Mode;
        string command;
        try { command = Dispatch.Format(source); }
        catch (ArgumentException ex) { Alert(ex.Message); return; }
        if (scope == Scope.Current && command.Count(ch => ch == '\r') > 1)
        {
            string names = string.Join("\n", targets.Select(TargetInfo));
            if (!ConfirmDelivery($"세션 {targets.Length}개에 명령을 보낼까요?", names, command)) return;
        }
        DeliverCommand(targets, source, command, scope);
    }

    private void DeliverCommand(Tab[] targets, string source, string command, Scope scope)
    {
        var failures = new List<FailedTab>();
        foreach (var tab in targets)
        {
            if (!TryDeliver(tab, command))
                failures.Add(new FailedTab(new(tab), TargetInfo(tab), tab.Terminal.LoginUnverified));
        }
        int count = targets.Length - failures.Count;
        if (count > 0 && Input.Text == source) Input.Clear();
        SetFailure(failures.Count == 0 ? null : new FailedCommand(source, command, scope, failures.ToArray()));
        Status.Text = $"입력 전달 {count}개  ·  실패 {failures.Count}개";
        if (failedSend != null) ShowFailedCommand();
        Input.Focus();
    }

    private bool ConfirmDelivery(string title, string targets, string command)
    {
        var dialog = new Window
        {
            Title = "전송 확인", Owner = this, Icon = this.Icon, Width = 560, Height = 390, MinWidth = 400, MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        dialog.SetResourceReference(FontFamilyProperty, "UiFont");
        dialog.SetResourceReference(BackgroundProperty, "Surface");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        var root = new DockPanel { Margin = new Thickness(20) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Content = "취소", IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button { Content = "전송", Style = (Style)FindResource("Accent"), MinWidth = 80 };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var heading = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var preview = new TextBox
        {
            IsReadOnly = true, Padding = new Thickness(12), TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = "대상\n" + targets + "\n\n전송 내용\n" + command.ReplaceLineEndings("\n")
        };
        preview.SetResourceReference(BackgroundProperty, "Panel");
        preview.SetResourceReference(ForegroundProperty, "Ink");
        root.Children.Add(preview);
        dialog.Content = root;
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }

    private readonly Func<string> readClipboard = Clipboard.GetText;
    private readonly Action<string> writeClipboard = Clipboard.SetText;
    private bool pasting;

    private void CopyText(string text)
    {
        try { writeClipboard(text); }
        catch (ExternalException) { Status.Text = "클립보드에 복사할 수 없습니다. 다시 시도하세요."; }
    }

    private void CopySelection(object sender, RoutedEventArgs e)
    {
        var text = active?.Terminal.SelectedText();
        if (!string.IsNullOrEmpty(text)) CopyText(text);
        else Status.Text = "터미널에서 복사할 내용을 먼저 선택하세요.";
    }

    private void Paste(object sender, RoutedEventArgs e)
    {
        if (active is { } tab) PasteInto(tab);
    }

    private void PasteInto(Tab tab)
    {
        if (pasting || !tab.Terminal.IsRunning) return;
        pasting = true;
        try
        {
            string text = readClipboard();
            if (string.IsNullOrEmpty(text)) return;
            if (text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029') &&
                !ConfirmDelivery("줄바꿈이나 제어 문자가 있어 명령이 실행될 수 있습니다.",
                    $"{tab.Name}   ·   {Description(tab.Profile)}", text)) return;
            // A modal dialog runs a nested message loop. Never retarget a paste
            // if the user closed or switched sessions while it was open.
            if (active != tab || !visible.Contains(tab) || !tab.Terminal.IsRunning) return;
            tab.Terminal.Paste(text);
            tab.Terminal.FocusTerminal();
        }
        catch (ExternalException) { Status.Text = "클립보드를 읽을 수 없습니다. 다시 시도하세요."; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Alert(ex.Message); }
        finally { pasting = false; }
    }
    private void ClearTerminal(object sender, RoutedEventArgs e) => active?.Terminal.ClearScreen();
}
