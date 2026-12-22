using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayTerm;

internal partial class InputSettingsDialog : Window
{
    private readonly string sessions;
    private readonly Dictionary<InputAction, Button> buttons = new();
    private InputAction editing;
    internal InputSettings Result { get; private set; }

    internal InputSettingsDialog(InputSettings settings, string sessions)
    {
        InitializeComponent();
        this.sessions = sessions;
        Result = settings with { Shortcuts = new(settings.Shortcuts) };
        foreach (var action in Result.Shortcuts.Keys.Order()) AddRow(action);
        Populate();
    }

    private static string TitleFor(InputAction action) => action switch
    {
        InputAction.QuickConnect => "SSH 빠른 연결",
        InputAction.ToggleTree => "왼쪽 패널 열기 및 닫기",
        InputAction.PowerShell => "새 PowerShell",
        InputAction.CloseTab => "현재 탭 닫기",
        InputAction.Copy => "터미널 선택 복사",
        InputAction.Paste => "터미널에 붙여넣기",
        InputAction.NextTab => "다음 탭",
        InputAction.PreviousTab => "이전 탭",
        InputAction.FocusCommands => "명령 입력으로 이동",
        InputAction.Search => "터미널 출력 검색",
        InputAction.ZoomIn => "글꼴 확대",
        InputAction.ZoomOut => "글꼴 축소",
        InputAction.ZoomReset => "기본 글꼴 크기",
        _ => ""
    };

    private void AddRow(InputAction action)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var clear = new Button { Content = "해제", MinWidth = 55, Margin = new Thickness(6, 0, 0, 0) };
        var binding = new Button { Width = 166, BorderThickness = new Thickness(1) };
        buttons.Add(action, binding);
        string title = TitleFor(action);
        AutomationProperties.SetName(clear, title + " 단축키 해제");
        clear.Click += (_, _) =>
        {
            Result.Shortcuts[action] = default;
            Edit(InputAction.None);
        };
        binding.Click += (_, _) => Edit(editing == action ? InputAction.None : action);
        binding.LostKeyboardFocus += (_, _) => { if (editing == action) Edit(InputAction.None); };
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(binding, Dock.Right);
        row.Children.Add(clear);
        row.Children.Add(binding);
        row.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        Rows.Children.Add(row);
    }

    private void Populate()
    {
        CopyOnSelect.IsChecked = Result.CopyOnSelect;
        RightPaste.IsChecked = Result.RightPaste;
        MiddlePaste.IsChecked = Result.MiddlePaste;
        CycleTab.IsChecked = Result.CycleTab;
        Edit(InputAction.None);
    }

    private void Edit(InputAction action)
    {
        Error.Visibility = Visibility.Collapsed;
        ScopeHint.Visibility = Visibility.Collapsed;
        editing = action;
        foreach (var (id, button) in buttons)
        {
            string label = Result.Label(id);
            button.ToolTip = PriorityHint(Result.Shortcuts[id]);
            button.Content = editing == id ? "키를 누르세요" : label.Length == 0 ? "미지정" : label;
            button.SetResourceReference(BorderBrushProperty, editing == id ? "Teal" : "Line");
            button.SetResourceReference(BackgroundProperty, editing == id ? "Hover" : "FieldBackground");
            AutomationProperties.SetName(button, TitleFor(id) + " 단축키 " + button.Content);
        }
    }

    private static string? PriorityHint(InputChord chord) => !chord.IsTextEditing() ? null
        : chord.Key == Key.A ? "세션 목록에서는 Ctrl+A로 검색 결과 전체를 선택하고, 입력란에서는 텍스트 전체를 선택합니다."
        : $"입력란에서는 {chord}로 기존 텍스트 편집 기능을 사용합니다.";

    private void CaptureKey(object sender, KeyEventArgs e)
    {
        if (editing == InputAction.None) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;
        if (e.IsRepeat || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        if (key == Key.Escape) { Edit(InputAction.None); return; }

        var chord = InputChord.From(key, Keyboard.Modifiers);
        if (!chord.Allowed())
        {
            ShowError("Ctrl 또는 Alt와 영문자, 숫자, 기능 키 등을 조합하세요. F10과 시스템·메뉴 예약 키는 사용할 수 없습니다.");
            return;
        }
        var conflict = Result.Match(key, Keyboard.Modifiers);
        if (conflict != InputAction.None && conflict != editing)
        {
            ShowError($"{chord} 조합은 ‘{TitleFor(conflict)}’에서 사용 중입니다. 해당 단축키를 먼저 해제하세요.");
            return;
        }
        Result.Shortcuts[editing] = chord;
        Edit(InputAction.None);
        if (PriorityHint(chord) is { } hint)
        {
            ScopeHint.Text = hint;
            ScopeHint.Visibility = Visibility.Visible;
        }
    }

    private void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
    }

    private void Restore(object sender, RoutedEventArgs e)
    {
        Result = new InputSettings();
        Populate();
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        Result = Result with
        {
            CopyOnSelect = CopyOnSelect.IsChecked == true,
            MiddlePaste = MiddlePaste.IsChecked == true,
            RightPaste = RightPaste.IsChecked == true,
            CycleTab = CycleTab.IsChecked == true
        };
        try { Result.Save(sessions); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("입력 설정을 저장하지 못했습니다. " + ex.Message);
            return;
        }
        DialogResult = true;
    }
}
