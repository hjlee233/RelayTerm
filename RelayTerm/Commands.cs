using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayTerm;

public partial class MainWindow
{
    // This warning belongs to the current app run, not to any tab or saved profile.
    private static bool allSessionsWarningShown;
    private Scope Mode => AllTabs.IsChecked == true ? Scope.All : OnlyVisible.IsChecked == true ? Scope.Visible : Scope.Current;

    private Tab[] Targets()
    {
        var ids = Dispatch.Targets(tabs.Select(t => new Endpoint(t.Id, visible.Contains(t), t.Terminal.IsRunning)), active?.Id, Mode);
        return tabs.Where(t => ids.Contains(t.Id)).ToArray();
    }

    private void UpdateTargets()
    {
        var targets = Targets();
        TargetLabel.Text = targets.Length switch
        {
            0 => "전송 대상 없음",
            1 => targets[0].Name,
            _ => $"{targets.Length}개 세션"
        };
        TargetLabel.ToolTip = string.Join("\n", targets.Select(t => t.Name));
        SendButton.IsEnabled = targets.Length > 0 && !string.IsNullOrWhiteSpace(Input.Text);
    }
    private void InputChanged(object sender, TextChangedEventArgs e)
    {
        InputHint.Visibility = Shown(Input.Text.Length == 0);
        UpdateTargets();
    }
    private void ScopeChanged(object sender, RoutedEventArgs e)
    {
        UpdateTargets();
        if (Mode == Scope.All && !allSessionsWarningShown)
        {
            allSessionsWarningShown = true;
            MessageBox.Show(this,
                "숨겨진 탭과 로컬 셸을 포함해 실행 중인 모든 세션에 명령을 보냅니다.\n\n" +
                "여러 줄의 명령도 추가 확인 없이 전송되므로 전송 전에 대상을 확인하세요. " +
                "이 경고는 앱을 다시 시작할 때까지 표시되지 않습니다.",
                "모든 세션에 명령 전송", MessageBoxButton.OK, MessageBoxImage.Warning);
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
        var targets = Targets();
        if (targets.Length == 0) { Status.Text = "실행 중인 전송 대상이 없습니다."; return; }
        if (string.IsNullOrWhiteSpace(Input.Text)) return;
        string command;
        try { command = Dispatch.Format(Input.Text); }
        catch (ArgumentException ex) { Alert(ex.Message); return; }
        if (Mode == Scope.Visible || (Mode == Scope.Current && command.Count(ch => ch == '\r') > 1))
        {
            string names = string.Join("\n", targets.Select(t => $"{t.Name}   ·   {Description(t.Profile)}"));
            if (!ConfirmDelivery($"세션 {targets.Length}개에 명령을 보낼까요?", names, command)) return;
        }
        var failures = new List<string>();
        foreach (var tab in targets)
        {
            try { tab.Terminal.Send(command); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                failures.Add(tab.Name);
            }
        }
        int count = targets.Length - failures.Count;
        if (count > 0) Input.Clear();
        if (failures.Count > 0) Alert("전송 실패\n" + string.Join("\n", failures));
        Status.Text = $"{count}개 세션에 입력을 전송했습니다.";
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
