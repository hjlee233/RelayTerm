using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayTerm;

public partial class MainWindow
{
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
    private void ScopeChanged(object sender, RoutedEventArgs e) { UpdateTargets(); Input.Focus(); }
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
        if (Mode != Scope.Current || command.Count(ch => ch == '\r') > 1)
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
        var heading = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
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

    private void CopySelection(object sender, RoutedEventArgs e)
    {
        var text = active?.Terminal.SelectedText();
        if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
        else Status.Text = "터미널에서 복사할 내용을 먼저 선택하세요.";
    }
    private void Paste(object sender, RoutedEventArgs e)
    {
        if (active is not { } tab || !tab.Terminal.IsRunning || !Clipboard.ContainsText()) return;
        string text = Clipboard.GetText();
        if (string.IsNullOrEmpty(text)) return;
        if (text.Any(char.IsControl) && !ConfirmDelivery("제어 문자 또는 줄바꿈을 포함한 내용을 붙여넣을까요?", tab.Name, text)) return;
        try { tab.Terminal.Send(text.ReplaceLineEndings("\r")); tab.Terminal.FocusTerminal(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Alert(ex.Message); }
    }
    private void ClearTerminal(object sender, RoutedEventArgs e) => active?.Terminal.ClearScreen();
}
