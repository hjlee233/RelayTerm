using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.IO;

namespace RelayTerm;

public partial class MainWindow : Window
{
    private readonly SessionStore store = SessionStore.Default();
    private List<Profile> matches = [];
    private double sideWidth = 292, commandHeight = 143;
    private readonly List<TreeViewItem> folders = [];

    public MainWindow()
    {
        themeCatalog = ReadThemes();
        ThemeManager.Apply(themeCatalog.Find(ThemeManager.Load(store.FilePath)));
        InitializeComponent();
        AboutMenu.Header = $"RelayTerm 정보    v{AboutDialog.AppVersion}";
        RefreshSplitButton();
        EnableSessionDrag();
        BuildThemeMenu();
        MarkTheme();
        ApplyInputSettings(InputSettings.Load(store.FilePath));
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Loaded += (_, _) =>
        {
            ComponentDispatcher.ThreadFilterMessage += TerminalMessage;
            Reload();
        };
        Closed += (_, _) => ComponentDispatcher.ThreadFilterMessage -= TerminalMessage;
        ContentRendered += CheckAtStartup;
        Deactivated += (_, _) => CancelTabDrag();
        SizeChanged += (_, _) =>
        {
            SideColumn.MaxWidth = Math.Max(242, ActualWidth - 475);
            CommandRow.MaxHeight = Math.Max(110, ActualHeight - 370);
        };
    }

    private static Visibility Shown(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private TreeViewItem TreeNode(string name, bool folder)
    {
        var icon = new TextBlock { FontSize = 15, Margin = new Thickness(0, 0, 8, 0) };
        icon.SetResourceReference(TextBlock.TextProperty, folder ? "FolderGlyph" : "LeafGlyph");
        icon.SetResourceReference(FontFamilyProperty, "NodeFont");
        if (folder) icon.Style = (Style)FindResource("FolderIcon");
        var label = new TextBlock { Text = name, FontWeight = folder ? FontWeights.SemiBold : FontWeights.Normal };
        return new TreeViewItem { Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } } };
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Shown(Search.Text.Length == 0);
        ClearSearch.Visibility = Shown(Search.Text.Length != 0);
        FillTree();
    }
    private void ResetSearch(object sender, RoutedEventArgs e) { Search.Clear(); Search.Focus(); }
    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) ResetSearch(sender, e);
        if (e.Key == Key.Enter && matches.Count == 1) { e.Handled = true; Open(matches[0]); }
    }
    private void TreeKey(object sender, KeyEventArgs e)
    {
        if (picked.Count > 1 && e.Key is Key.F2 or Key.Delete)
        {
            e.Handled = true;
            if (e.Key == Key.F2) EditBatch(sender, e);
            return;
        }
        if (e.Key == Key.F2) { e.Handled = true; EditSelected(sender, e); return; }
        if (e.Key == Key.Delete) { e.Handled = true; DeleteSelected(sender, e); return; }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OpenSelected(sender, e);
    }
    private void OpenSelected(object sender, RoutedEventArgs e)
    {
        var targets = SelectedProfiles();
        if (targets.Count == 0) { Status.Text = "연결할 세션이 없습니다."; return; }
        if (Selected is string folder)
        {
            int hidden = targets.Count - matches.Count(p => SessionStore.Under(p.Folder, folder));
            if (hidden > 0 && !Confirm($"‘{folder}’ 폴더에 검색 결과에서 숨겨진 세션이 {hidden}개 있습니다.\n\n하위 세션 {targets.Count}개를 모두 새 탭에서 연결할까요?")) return;
        }
        if (targets.Count == 1) Open(targets[0]);
        else OpenGroup(targets);
    }
    private void ExpandFolders(object sender, RoutedEventArgs e)
    {
        bool expand = folders.Any(f => !f.IsExpanded);
        foreach (var folder in folders) folder.IsExpanded = expand;
    }
    private void RefreshSessions(object sender, RoutedEventArgs e) => Reload();

    private void ToggleTree(object sender, RoutedEventArgs e)
    {
        bool hide = SidePanel.Visibility == Visibility.Visible;
        if (hide) sideWidth = SideColumn.ActualWidth;
        SideColumn.MinWidth = hide ? 0 : 242;
        SideColumn.Width = new GridLength(hide ? 0 : sideWidth);
        SideGap.Width = new GridLength(hide ? 0 : 5);
        SidePanel.Visibility = Shown(!hide);
        ShowTree.IsChecked = !hide;
        UpdateBrowser();
    }
    private void ToggleCommands(object sender, RoutedEventArgs e)
    {
        bool hide = Commands.Visibility == Visibility.Visible;
        if (hide) commandHeight = CommandRow.ActualHeight;
        CommandRow.MinHeight = hide ? 0 : 91;
        CommandRow.Height = new GridLength(hide ? 0 : commandHeight);
        CommandGap.Height = new GridLength(hide ? 0 : 5);
        Commands.Visibility = Shown(!hide);
        ShowCommands.IsChecked = !hide;
    }
    private void FocusCommands(object sender, RoutedEventArgs e)
    {
        if (!ShowCommands.IsChecked) ToggleCommands(sender, e);
        Input.Focus();
    }
    private void AddressChanged(object sender, TextChangedEventArgs e) => AddressHint.Visibility = Shown(Address.Text.Length == 0);
    private void AddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; QuickOpen(sender, e); }
    }
    private void QuickFocus(object sender, RoutedEventArgs e) { Address.Focus(); Address.SelectAll(); }
    private void QuickOpen(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Address.Text)) { QuickFocus(sender, e); return; }
        try { Open(Profile.Quick(Address.Text)); }
        catch (ArgumentException ex) { Alert(ex.Message); QuickFocus(sender, e); }
    }
    private void Power(object sender, RoutedEventArgs e) => Open(new Profile("PowerShell", "", ShellKind.PowerShell));
    private void Cmd(object sender, RoutedEventArgs e) => Open(new Profile("CMD", "", ShellKind.Cmd));
    private void Quit(object sender, RoutedEventArgs e) => Close();

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (sessionDrag != null)
        {
            CancelSessionDrag();
            if (key == Key.Escape) { e.Handled = true; return; }
        }
        var modifiers = Keyboard.Modifiers;
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase && InputChord.From(key, modifiers).IsTextEditing())
            return;
        // PreviewKeyDown runs before the tree's KeyDown. Resolve local selection
        // here so a remapped global action cannot consume Ctrl+A first.
        if (key == Key.A && modifiers == ModifierKeys.Control && BrowserPanel.IsKeyboardFocusWithin)
            return;
        if (BrowserHost.Content is SftpBrowserPane page && page.Files.IsKeyboardFocusWithin &&
            ((key is Key.F2 or Key.Delete && modifiers == ModifierKeys.None) ||
             (key == Key.N && modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))) return;
        if (key == Key.A && modifiers == ModifierKeys.Control && e.OriginalSource is Visual source &&
            (source == Sessions || Sessions.IsAncestorOf(source)))
        {
            e.Handled = true;
            SelectAllSessions();
            return;
        }
        var action = inputOptions.Match(key, modifiers);
        if (action is InputAction.Copy or InputAction.Paste)
        {
            // WPF text fields must never send clipboard data to a session.
            if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase box)
            {
                e.Handled = true;
                if (action == InputAction.Copy) box.Copy();
                else if (!box.IsReadOnly) box.Paste();
                return;
            }
            if (active?.Terminal.IsKeyboardFocusWithin != true) return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (key == Key.Escape && Input.IsKeyboardFocusWithin && active != null && tabDrag == null)
            {
                e.Handled = true;
                active.Terminal.FocusTerminal();
                return;
            }
            if (key == Key.F6 && active?.Terminal.IsKeyboardFocusWithin == true) return;
        }
        if (Shortcut(sender, e, key)) e.Handled = true;
    }

    // Intercept wheel input before the native TerminalContainer consumes it
    // as scrollback. WM_MOUSEWHEEL targets focus, which may be another split.
    private bool RouteWheel(MSG message)
    {
        long keys = message.wParam.ToInt64();
        const int shiftOrControl = 0x0004 | 0x0008;
        bool zoom = (keys & shiftOrControl) == 8 && Keyboard.Modifiers == ModifierKeys.Control;
        if (!zoom && ((keys & shiftOrControl) != 0 || Keyboard.Modifiers != ModifierKeys.None)) return false;
        if (!visible.Any(tab => tab.Terminal.OwnsWindow(message.hwnd)) &&
            HwndSource.FromHwnd(message.hwnd)?.RootVisual != this) return false;

        long point = message.lParam.ToInt64();
        var screen = new Point(unchecked((short)point), unchecked((short)(point >> 16)));
        int delta = unchecked((short)(keys >> 16));
        foreach (var tab in visible)
            if (tab.Terminal.TryWheelAt(screen, delta, zoom)) return true;
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, int message, nint wParam, nint lParam);

    // Native terminal windows do not route all key presses through PreviewKeyDown.
    private void TerminalMessage(ref MSG msg, ref bool handled)
    {
        const int keyDown = 0x0100, keyUp = 0x0101, systemKeyDown = 0x0104, systemKeyUp = 0x0105;
        if (handled || !IsEnabled) return;
        if (msg.message == 0x020A) // WM_MOUSEWHEEL
        {
            handled = RouteWheel(msg);
            return;
        }
        if (msg.message is not (keyDown or keyUp or systemKeyDown or systemKeyUp) ||
            active?.Terminal is not { } pane || !pane.OwnsWindow(msg.hwnd)) return;
        var key = KeyInterop.KeyFromVirtualKey((int)msg.wParam);
        // Consume the original press before the native host can translate it
        // into text or pass it to a fresh login prompt.
        if (msg.message == keyDown && key == Key.Return &&
            pane.TryReconnect((msg.lParam.ToInt64() & (1L << 30)) != 0))
        {
            handled = true;
            return;
        }
        if (msg.message is keyDown or systemKeyDown && key is not (Key.Tab or Key.LeftShift or Key.RightShift))
            pane.CancelCompletion();
        if ((key == Key.F10 || key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None) && pane.IsRunning)
        {
            // Bypass WPF command focus (F6) and menu navigation (F10).
            // Retain the native VT/ConPTY translation, including WM_SYSKEY F10.
            handled = true;
            SendMessageW(msg.hwnd, msg.message is keyUp or systemKeyUp ? keyUp : keyDown, msg.wParam, msg.lParam);
            return;
        }
        if (msg.message == systemKeyUp) return;
        if (msg.message == keyUp)
        {
            // A handled Tab already supplied a complete keystroke to the terminal.
            handled = key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift;
            return;
        }
        if (msg.message == keyDown && key == Key.Tab && pane.TryTerminalTab(Keyboard.Modifiers))
        {
            // Stop before WPF navigation, TranslateMessage and native dispatch.
            handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && !(key == Key.Escape && tabDrag != null)) return;
        handled = Shortcut(this, new RoutedEventArgs(), key);
    }

    private bool Shortcut(object sender, RoutedEventArgs e, Key key)
    {
        if (key == Key.Escape && tabDrag != null) { CancelTabDrag(); return true; }
        if (key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None) { FocusCommands(sender, e); return true; }
        switch (inputOptions.Match(key, Keyboard.Modifiers))
        {
            case InputAction.QuickConnect: QuickFocus(sender, e); break;
            case InputAction.ToggleTree: ToggleTree(sender, e); break;
            case InputAction.PowerShell: Power(sender, e); break;
            case InputAction.CloseTab: CloseActive(sender, e); break;
            case InputAction.Copy: CopySelection(sender, e); break;
            case InputAction.Paste: Paste(sender, e); break;
            case InputAction.NextTab: NextTab(sender, e); break;
            case InputAction.PreviousTab: PreviousTab(sender, e); break;
            case InputAction.FocusCommands: FocusCommands(sender, e); break;
            case InputAction.Search: FindOutput(sender, e); break;
            case InputAction.ZoomIn: ZoomIn(sender, e); break;
            case InputAction.ZoomOut: ZoomOut(sender, e); break;
            case InputAction.ZoomReset: ZoomReset(sender, e); break;
            default: return false;
        }
        return true;
    }

    private void Alert(string message) => MessageBox.Show(this, message, "RelayTerm", MessageBoxButton.OK, MessageBoxImage.Information);
    private bool Confirm(string message) => MessageBox.Show(this, message, "RelayTerm", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    private void ShowAbout(object sender, RoutedEventArgs e) =>
        new AboutDialog(this, store.Portable).ShowDialog();

    private void Help(object sender, RoutedEventArgs e) =>
        Alert("왼쪽에서 새 세션 또는 새 폴더를 만드세요. 한 항목을 선택하고 F2로 편집·이동하거나 Delete로 삭제하세요.\n\n" +
            "보기 → 테마에서 기본 테마와 사용자 테마를 선택할 수 있습니다. 테마 폴더에 JSON을 추가한 후 테마 새로 고침을 누르세요.\n\n" +
            "세션을 우클릭하고 ‘세션 설정’을 열어 SSH와 SFTP를 설정하세요. 이번 연결에서만 인증 방식을 바꾸려면 상단 세션 메뉴의 ‘다른 인증으로 연결’을 선택하세요.\n\n" +
            "폴더를 선택하거나 Ctrl 또는 Shift를 누른 채 여러 세션을 클릭한 뒤 ‘일괄 설정’에서 변경할 항목만 지정하세요. 세션 목록의 Ctrl+A는 단축키를 바꿔도 검색 결과 전체를 선택합니다.\n\n" +
            "세션 메뉴에서 전체 또는 선택 항목을 .relayterm 파일로 내보낼 수 있습니다. 파일을 복원하려면 세션 목록 상단의 ‘가져오기’를 누르세요. 외부 INI 폴더는 ‘세션 → 외부 설정 가져오기’에서 선택하세요.\n\n" +
            "세션을 두 번 클릭하거나 빠른 연결에 user@host:port를 입력하세요.\n\n" +
            "왼쪽 SFTP 탭에서 터미널 경로를 따라가거나 폴더를 탐색하세요. 파일이나 폴더를 선택하고 ‘다운로드’를 눌러 PC에 저장할 수 있습니다.\n\n" +
            "폴더나 여러 세션을 선택하고 Enter를 누르면 각각 새 탭에서 연결합니다. 탭을 좌우로 끌어 순서를 바꾸거나 우클릭으로 다른 탭, 왼쪽·오른쪽 또는 모든 탭을 닫을 수 있습니다.\n\n" +
            "상단 분할 아이콘에서 단일 또는 2~4분할을 선택하세요. 탭을 원하는 칸으로 끌어 놓으면 바로 교체됩니다. 배치에서 모양을 고르고 편집에서 숨겨진 세션과 위치, 비율을 바꿀 수 있습니다.\n\n" +
            "끊어진 SSH 탭에서 Enter를 누르면 같은 자리에서 다시 연결합니다. 저장된 접속 대상이 바뀌면 연결할 주소를 선택하세요.\n\n" +
            "‘보이는 세션’과 ‘모든 세션’은 앱 실행 후 각각 처음 선택할 때 한 번만 경고합니다. 여러 줄 명령도 바로 전송합니다. ‘보이는 세션’은 전송 시 화면에 표시된 탭에, ‘모든 세션’은 숨겨진 탭과 로컬 셸까지 포함해 전송합니다.\n\n" +
            "로그인 미확인 탭은 전송 대상 버튼에서 제외할 수 있습니다. 비밀번호는 해당 터미널에 직접 입력하세요. 전송 실패 시 실패한 탭만 선택해 다시 보낼 수 있습니다.\n\n" +
            "편집 메뉴에서 터미널 출력 검색과 키보드 및 마우스 설정을 이용하세요.\n\n" +
            "보기 → 터미널 꾸미기에서 글꼴, 색상표와 커서를 선택하세요. 세션이나 폴더를 우클릭하면 따로 지정할 수 있습니다. Ctrl+휠로 확대·축소하고 Ctrl+0으로 설정한 크기를 복원합니다.");
}
