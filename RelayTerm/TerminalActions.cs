using System.IO;
using System.Windows;

namespace RelayTerm;

public partial class MainWindow
{
    private InputSettings inputOptions = new();

    private void ApplyInputSettings(InputSettings options)
    {
        inputOptions = options;
        foreach (var tab in tabs)
        {
            tab.Terminal.CancelCompletion();
            tab.Terminal.InputOptions = options;
        }
        KeyQuickConnect.InputGestureText = options.Label(InputAction.QuickConnect);
        KeyPowerShell.InputGestureText = options.Label(InputAction.PowerShell);
        KeyCloseTab.InputGestureText = options.Label(InputAction.CloseTab);
        KeyCopy.InputGestureText = options.Label(InputAction.Copy);
        KeyPaste.InputGestureText = options.Label(InputAction.Paste);
        KeyNextTab.InputGestureText = options.Label(InputAction.NextTab);
        KeyPreviousTab.InputGestureText = options.Label(InputAction.PreviousTab);
        KeyFocusCommands.InputGestureText = options.Label(InputAction.FocusCommands);
        ShowTree.InputGestureText = options.Label(InputAction.ToggleTree);
        KeyZoomIn.InputGestureText = options.Label(InputAction.ZoomIn);
        KeyZoomOut.InputGestureText = options.Label(InputAction.ZoomOut);
        KeyZoomReset.InputGestureText = options.Label(InputAction.ZoomReset);
        KeySearch.InputGestureText = options.Label(InputAction.Search);
        QuickHint.Text = KeyQuickConnect.InputGestureText;
        static string Hint(string name, string label) => label.Length == 0 ? name : $"{name} ({label})";
        QuickButton.ToolTip = Hint("새 SSH 연결", QuickHint.Text);
        TreeToggleButton.ToolTip = Hint("왼쪽 패널 열기 / 닫기", ShowTree.InputGestureText);
        PowerButton.ToolTip = Hint("새 PowerShell", KeyPowerShell.InputGestureText);
    }

    private void EditInputSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new InputSettingsDialog(inputOptions, store.FilePath) { Owner = this };
        if (dialog.ShowDialog() == true) ApplyInputSettings(dialog.Result);
    }

    private void FindOutput(object sender, RoutedEventArgs e)
    {
        if (active is { } tab) tab.Terminal.ShowSearch(this, tab.Name);
    }

    private void ZoomIn(object sender, RoutedEventArgs e) => active?.Terminal.Zoom(1);
    private void ZoomOut(object sender, RoutedEventArgs e) => active?.Terminal.Zoom(-1);
    private void ZoomReset(object sender, RoutedEventArgs e) => active?.Terminal.Zoom(0);

    private void SetupCompletion(object sender, RoutedEventArgs e)
    {
        if (active is not { Terminal: { IsSsh: true, IsRunning: true } } tab) return;
        if (tab.Terminal.IsFullScreen)
        {
            Alert("전체 화면 프로그램을 종료하고 빈 셸 프롬프트에서 다시 시도하세요.");
            return;
        }
        // This explicit action changes only the current interactive shell.
        // Never run the snippet on login or in response to terminal output.
        const string command = """
            if [ -n "${ZSH_VERSION-}" ]; then builtin bindkey '^I' menu-complete && builtin bindkey '^[[Z' reverse-menu-complete; elif [ -n "${BASH_VERSION-}" ]; then builtin bind '"\C-i": menu-complete' && builtin bind '"\e[Z": menu-complete-backward'; fi
            """;
        if (!ConfirmDelivery("Bash 또는 Zsh의 빈 프롬프트에서만 전송하세요.",
            $"{tab.Name}   ·   {Description(tab.Profile)}\n\nTab은 다음 후보, Shift+Tab은 이전 후보로 이동합니다. 현재 셸에만 적용되며 명령 기록에 남을 수 있습니다.",
            command)) return;
        if (active != tab || !tab.Terminal.IsRunning || tab.Terminal.IsFullScreen) return;
        try
        {
            tab.Terminal.Send(command + "\r");
            tab.Terminal.FocusTerminal();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Alert(ex.Message); }
    }
}
