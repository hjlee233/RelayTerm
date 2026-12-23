using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RelayTerm;

public partial class MainWindow
{
    private sealed class Tab(int id, Profile profile, TerminalPane terminal)
    {
        public SftpSession Transfer { get; } = new();
        public SftpBrowserPane? Browser { get; set; }
        public Profile? StoredProfile { get; set; }
        public Profile? DetachedSession { get; set; }
        public bool ExcludeFromGroupSend { get; set; }
        public RemoteDirectory Directory => Terminal.Directory;
        public UploadLookup? Preview { get; set; }
        public UploadLookup? PendingDrop { get; set; }
        public int Id { get; } = id;
        public Profile Profile { get; set; } = profile;
        public TerminalPane Terminal { get; } = terminal;
        public Border Frame { get; } = new() { BorderThickness = new Thickness(1), Padding = new Thickness(3) };
        public ThemeBorder Header { get; } = new() { BorderThickness = new Thickness(0, 3, 0, 0), Cursor = Cursors.Hand };
        public Button Close { get; } = new() { Content = "\uE711", FontSize = 10, ToolTip = "탭 닫기", Margin = new Thickness(7, 4, 5, 4) };
        public TextBlock Label { get; } = new() { MaxWidth = 185, TextTrimming = TextTrimming.CharacterEllipsis };
        public TextBlock Caption { get; } = new() { Margin = new Thickness(7, 2, 7, 4), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        public Ellipse Dot { get; } = new() { Width = 7, Height = 7, Margin = new Thickness(13, 0, 8, 0) };
        public Border Marker { get; } = new() { Width = 5, Height = 19, Margin = new Thickness(7,0,-5,0), CornerRadius = new CornerRadius(2) };
        public Border PaneMarker { get; } = new() { Width = 5, Margin = new Thickness(2,3,0,5), CornerRadius = new CornerRadius(2) };
        public string Name => $"{Id}  {Profile.Name}";
    }

    private readonly List<Tab> tabs = [];
    private readonly List<Tab> visible = [];
    private int serial;
    private Tab? active;
    private static string Description(Profile p) => p.Kind != ShellKind.Ssh ? $"로컬 {p.Name}" :
        $"SSH2   {(p.User.Length == 0 ? "" : p.User + "@")}{(p.Host.Contains(':') ? $"[{p.Host}]" : p.Host)}:{p.Port}";

    private static string AuthLabel(Profile p) => p.Auth switch
    {
        AuthMode.Password => PasswordVault.Exists(p) ? "비밀번호 · 이 PC에 저장됨" : "비밀번호",
        AuthMode.PublicKey => "공개 키",
        AuthMode.IntegratedKey => "PEM 키 (내장 SSH)",
        AuthMode.Interactive => "키보드 대화형",
        AuthMode.Ask => "연결할 때 선택",
        _ => "자동 (OpenSSH 기본)"
    };

    private void Open(Profile profile, bool prompt = false, string? warning = null)
    {
        if (!closingTabs && PrepareTab(profile, prompt, warning, null) is { } tab)
        {
            AttachTab(tab);
            Select(tab);
        }
    }

    private sealed class GroupOpen(int total)
    {
        public int Position { get; set; }
        public string Progress => $"{Position} / {total}";
        public bool Stop { get; set; }
        public List<string> Errors { get; } = [];
    }

    private void OpenGroup(IReadOnlyList<Profile> profiles)
    {
        // Finish interactive choices before starting connections so fingerprints and logins never compete.
        var ready = new List<Tab>();
        var group = new GroupOpen(profiles.Count);
        foreach (var profile in profiles)
        {
            if (closingTabs || group.Stop) break;
            group.Position++;
            if (PrepareTab(profile, false, null, group) is { } tab) ready.Add(tab);
        }
        if (closingTabs)
        {
            foreach (var tab in ready) tab.Terminal.Dispose();
            return;
        }
        var errors = group.Errors;
        if (errors.Count > 0)
            Alert($"세션 {errors.Count}개를 열 수 없습니다.\n\n" + string.Join("\n", errors.Take(10)) +
                (errors.Count > 10 ? $"\n외 {errors.Count - 10}개" : ""));
        if (ready.Count == 0) return;
        foreach (var tab in ready) AttachTab(tab);
        Select(ready[0]);
    }

    // SSH.NET invokes the verifier on worker threads. Serialize only the host-key check.
    private readonly object fingerprintGate = new();
    private bool VerifyServer(Tab? tab, Profile profile, string algorithm, string fingerprint)
    {
        lock (fingerprintGate)
        {
            return Dispatcher.Invoke(() =>
            {
                if (tab == null || !tabs.Contains(tab)) return false;
                try { return HostTrust.Verify(profile, algorithm, fingerprint, Confirm); }
                catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
                {
                    Alert(ex.Message);
                    return false;
                }
            });
        }
    }

    private Tab? PrepareTab(Profile profile, bool prompt, string? warning, GroupOpen? group, int? reuseId = null)
    {
        byte[]? secret = null;
        Tab? pending = null;
        bool grouped = group != null;
        var source = profile;
        bool savedSession = !profile.IsQuick && profile.Kind == ShellKind.Ssh && store.Profiles.Contains(profile);
        try
        {
            bool remember = false, save = false;
            if (profile.Auth == AuthMode.Password && !prompt)
            {
                try { secret = PasswordVault.Read(profile); }
                catch (InvalidOperationException ex) { warning = ex.Message; }
            }
            if (prompt || profile.Auth == AuthMode.Ask || (profile.Auth == AuthMode.Password && secret == null) ||
                IntegratedSshConnection.NeedsKeyPrompt(profile))
            {
                if (LoginDialog.Prompt(this, profile, savedSession, warning, group?.Progress,
                    group == null ? null : () => group.Stop = true) is not { } choice) return null;
                (profile, secret, remember, save) = choice;
                profile = profile with { Sftp = profile.Sftp.ForEdit(source, profile) };
                if (remember && source.CredentialId != null && !save &&
                    !Confirm("인증 설정을 변경하면 기존에 저장한 비밀번호가 삭제됩니다. 계속할까요?")) return null;
            }
            TerminalPane pane;
            if (profile.UsesIntegratedSsh)
            {
                if (profile.Auth == AuthMode.IntegratedKey) secret ??= [];
                if (secret == null) throw new InvalidOperationException("비밀번호를 입력하세요.");
                var connection = new IntegratedSshConnection(profile, secret,
                    (algorithm, fingerprint) => VerifyServer(pending, profile, algorithm, fingerprint),
                    bytes => Dispatcher.Invoke(() =>
                    {
                        if (pending == null || !tabs.Contains(pending)) return;
                        if (!remember)
                        {
                            pending.Transfer.RememberLogin(profile, bytes);
                            return;
                        }
                        if (RunChange(() =>
                        {
                            if (save && profile.Auth == AuthMode.Password) profile = store.SaveWithPassword(source, profile, bytes);
                            else store.SaveSession(source, profile);
                        }))
                        {
                            pending.Profile = profile;
                            pending.StoredProfile = profile;
                            pending.Transfer.RememberLogin(profile, bytes);
                            FillTree(profile);
                        }
                    }));
                pane = new TerminalPane(connection);
                secret = null; // IntegratedSshConnection clears the buffer on completion or cancellation.
                pane.AuthenticationFailed += (_, _) =>
                {
                    if (pending == null || !tabs.Contains(pending)) return;
                    if (!closingTabs && !grouped && active == pending)
                    {
                        Restart(pending, source, profile.Auth == AuthMode.IntegratedKey
                            ? "PEM 파일과 사용자 이름을 확인하세요. 암호화된 키는 키 암호를 입력하세요."
                            : "인증 실패 · 사용자 이름과 비밀번호 또는 서버의 인증 방식을 확인하세요.");
                    }
                };
            }
            else
            {
                string cmd = profile.CommandLine();
                if (remember)
                {
                    if (!RunChange(() => store.SaveSession(source, profile))) return null;
                    FillTree(profile);
                }
                pane = new TerminalPane(cmd);
            }
            pending = new Tab(reuseId ?? ++serial, profile, pane)
            {
                StoredProfile = savedSession ? (remember && !profile.UsesIntegratedSsh ? profile : source) : null
            };
            ApplyAppearance(pending);
            return pending;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.IOException or NotSupportedException)
        {
            if (group == null) Alert(ex.Message);
            else group.Errors.Add($"{profile.Name}  ·  {ex.Message}");
            return null;
        }
        finally { if (secret != null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret); }
    }

    private void AttachTab(Tab t, int? position = null)
    {
        t.Label.Text = t.Name;
        t.Header.SetResourceReference(ThemeBorder.CutProperty, "Bevel");
        var close = t.Close;
        close.Style = (Style)FindResource("Small");
        close.Click += (_, _) => CloseTab(t);
        t.Header.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { t.Marker, t.Dot, t.Label, close } };
        EnableTabDrag(t);
        EnableUploads(t);
        t.Terminal.InputOptions = inputOptions;
        t.Terminal.IsSsh = t.Profile.Kind == ShellKind.Ssh;
        t.Terminal.ReconnectRequested += () =>
        {
            if (active == t && !closingTabs && !reconnecting)
                Dispatcher.InvokeAsync(() =>
                {
                    if (active == t && t.Terminal.CanReconnect) Restart(t);
                });
        };
        t.Terminal.ClipboardRequested += selection =>
        {
            if (IsEnabled && active == t && visible.Contains(t))
            {
                if (selection.Length != 0) CopyText(selection);
                else PasteInto(t);
            }
        };
        t.Header.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(t); };
        t.Header.ContextMenu = TabMenu(t);
        var dock = new DockPanel();
        var heading = new DockPanel { Children = { t.PaneMarker, t.Caption } };
        DockPanel.SetDock(heading, Dock.Top);
        dock.Children.Add(heading);
        dock.Children.Add(t.Terminal);
        t.Caption.MouseLeftButtonDown += (_, _) => Select(t);
        t.Frame.Child = dock;
        t.Terminal.Activated += (_, _) =>
        {
            if (!applyingPaneOrder && active != t && visible.Contains(t)) Select(t, false);
        };
        t.Terminal.StateChanged += (_, _) =>
        {
            if (!tabs.Contains(t)) return;
            if (!t.Terminal.IsRunning && t.Terminal.State != "인증 중") EndUpload(t);
            if (!visible.Contains(t)) t.Frame.Visibility = Visibility.Collapsed;
            Status.Text = $"{t.Name}  ·  {t.Terminal.State}";
            UpdateUi();
        };
        int index = position ?? tabs.Count;
        tabs.Insert(index, t);
        Strip.Children.Insert(index, t.Header);
        Screen.Children.Add(t.Frame);
    }

    private void Select(Tab tab, bool focus = true)
    {
        if (!visible.Contains(tab))
        {
            if (visible.Count >= capacity) visible[Math.Max(0, visible.IndexOf(active!))] = tab;
            else visible.Add(tab);
        }
        active = tab;
        Status.Text = $"{Description(tab.Profile)}  ·  {tab.Terminal.State}";
        ArrangePanes();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (active != tab) return;
            tab.Header.BringIntoView();
            if (focus) tab.Terminal.FocusTerminal();
        });
    }

    private void ArrangePanes()
    {
        while (visible.Count > capacity)
            visible.Remove(visible.Last(t => t != active));
        foreach (var t in tabs)
            if (visible.Count < capacity && !visible.Contains(t)) visible.Add(t);
        if (visible.Count < 2) customOrder = false;
        if (!customOrder) visible.Sort((a, b) => tabs.IndexOf(a).CompareTo(tabs.IndexOf(b)));
        var layout = CurrentLayout;
        if (layout != appliedLayout)
        {
            layout.Configure(Screen);
            appliedLayout = layout;
        }
        EditLayoutButton.IsEnabled = visible.Count > 1;
        foreach (var t in tabs)
        {
            int index = visible.IndexOf(t);
            // The native terminal needs a layout pass to initialize, including background tabs.
            t.Frame.Visibility = index >= 0 ? Visibility.Visible :
                t.Terminal.State == "시작 중" ? Visibility.Hidden : Visibility.Collapsed;
            if (index < 0) continue;
            layout.Cells[index].Place(t.Frame);
        }
        UpdateUi();
    }

    private static bool CanRestart(TerminalPane? pane) =>
        pane is { IsRunning: false, State: "종료" or "실행 실패" };

    // Font size, full-screen mode and the session list can change without
    // a tab transition. Re-evaluate these actions when the menu opens too.
    private void RefreshMenuActions(object sender, RoutedEventArgs e) => UpdateMenuActions();

    private void UpdateMenuActions()
    {
        var pane = active?.Terminal;
        KeyCloseTab.IsEnabled = DuplicateMenu.IsEnabled = pane != null;
        ReconnectMenu.IsEnabled = CanRestart(pane);
        KeyNextTab.IsEnabled = KeyPreviousTab.IsEnabled = tabs.Count > 1;
        ExportAllMenu.IsEnabled = store.Profiles.Count > 0 || store.Folders.Count > 0;

        // Ended terminals keep their last output. A failed start shows only an error panel.
        bool output = pane is { State: "실행 중" or "종료" };
        KeyCopy.IsEnabled = KeySearch.IsEnabled = ClearScreenMenu.IsEnabled = output;
        KeyPaste.IsEnabled = pane?.IsRunning == true;
        KeyZoomIn.IsEnabled = output && pane!.TerminalFontSize < 36;
        KeyZoomOut.IsEnabled = output && pane!.TerminalFontSize > 8;
        KeyZoomReset.IsEnabled = output && pane!.TerminalFontSize != pane.BaseFontSize;
        CycleShellMenu.IsEnabled = pane is { IsSsh: true, IsRunning: true, IsFullScreen: false };
        UploadMenu.IsEnabled = active != null && CanUpload(active);
    }

    private void UpdateUi()
    {
        Welcome.Visibility = WelcomeLabel.Visibility = LandingArtwork.Visibility = Shown(tabs.Count == 0);
        UpdateMenuActions();
        Summary.Text = $"실행 중 {tabs.Count(t => t.Terminal.IsRunning)}   /   열린 탭 {tabs.Count}";
        LayoutLabel.Text = $"표시 {visible.Count}   ·   전체 {tabs.Count}     |     UTF-8";
        foreach (var t in tabs)
        {
            bool selected = active == t;
            var accent = ThemeBrush("TerminalAccent");
            t.Header.Background = ThemeBrush(selected ? "TabActive" : visible.Contains(t) ? "TabVisible" : "TabIdle");
            t.Header.BorderBrush = selected ? accent : Brushes.Transparent;
            t.Label.Foreground = t.Close.Foreground = ThemeBrush(selected ? "TabSelectedInk" : "TabInk");
            t.Label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            t.Label.Text = ThemeManager.Current.Appearance.NumberedTabs ? $"[{t.Id}] {t.Profile.Name}" : t.Name;
            t.Dot.Fill = ThemeBrush(t.Terminal.IsRunning ?
                selected ? "TabActiveSignal" : "Signal" :
                t.Terminal.State is "시작 중" or "인증 중" ? "TerminalAccent" : "TerminalError");
            t.Header.ToolTip = $"{t.Name}\n{Description(t.Profile)}  ·  {t.Terminal.State}";
            UpdatePaneDecoration(t);
        }
        UpdateTargets();
        RefreshTransferStatus();
        UpdateBrowser();
    }

    private void UpdatePaneDecoration(Tab t)
    {
        var accent = ThemeBrush("TerminalAccent");
        bool dropping = tabDrag?.Pane == t;
        t.Frame.BorderBrush = dropping || t == hoverTarget || (visible.Count > 1 && active == t)
            ? accent : visible.Count > 1 ? ThemeBrush("TerminalLine") : Brushes.Transparent;
        string hint = t.Terminal.CanReconnect ? "   ·   Enter로 다시 연결" : "";
        t.Caption.Text = dropping ? $"여기에 놓기  ·  {tabDrag!.Tab.Name}" : $"{t.Name}   ·   {t.Terminal.State}{hint}";
        t.Caption.ToolTip = t.Terminal.DisconnectReason;
        t.Caption.Background = dropping ? accent : null;
        t.Caption.Foreground = dropping ? ThemeBrush("TerminalBackground") : active == t ? accent : ThemeBrush("TabInk");
        t.Caption.Visibility = Shown(visible.Count > 1 || t.Terminal.State is "종료" or "실행 실패");
        t.PaneMarker.Visibility = Shown(t.PaneMarker.Background != null && t.Caption.Visibility == Visibility.Visible);
    }

    private void Cycle(int step)
    {
        if (active != null) Select(tabs[(tabs.IndexOf(active) + step + tabs.Count) % tabs.Count]);
    }
    private void NextTab(object sender, RoutedEventArgs e) => Cycle(1);
    private void PreviousTab(object sender, RoutedEventArgs e) => Cycle(-1);
    private void ScrollRight(object sender, RoutedEventArgs e) => TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset + 180);
    private void ScrollLeft(object sender, RoutedEventArgs e) => TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - 180);
    private void TabWheel(object sender, MouseWheelEventArgs e) { TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta); e.Handled = true; }
    private void CloseActive(object sender, RoutedEventArgs e) { if (active != null) CloseTab(active); }
    private void Duplicate(object sender, RoutedEventArgs e) { if (active != null) DuplicateTab(active); }
    private void DuplicateTab(Tab tab)
    {
        if (ResolveTarget(tab, null) is { } profile && tabs.Contains(tab)) Open(profile);
    }

    // A live shell stays on its original host. A new connection must not
    // silently follow either a changed saved entry or a stale tab snapshot.
    private Profile? ResolveTarget(Tab tab, Profile? retry)
    {
        var previous = retry ?? tab.Profile;
        if ((tab.StoredProfile ?? tab.DetachedSession) is not { } original) return previous;
        var saved = store.Profiles.FirstOrDefault(p =>
            p.Folder.Equals(original.Folder, StringComparison.OrdinalIgnoreCase) &&
            p.Name.Equals(original.Name, StringComparison.OrdinalIgnoreCase));
        if (saved != null && original.SameTarget(saved))
        {
            // Preserve a one-off login chosen for just this tab.
            return tab.DetachedSession != null && previous.SameTarget(saved) ? saved : previous;
        }
        var dialog = new ReconnectTargetDialog(this, System.IO.Path.Combine(original.Folder, original.Name),
            Description(previous), saved == null ? null : Description(saved));
        if (dialog.ShowDialog() != true) return null;
        if (dialog.UseSaved) return saved;
        return previous with { CredentialId = null, Sftp = previous.Sftp with { HideDialog = false } };
    }
    private void Reconnect(object sender, RoutedEventArgs e) { if (active != null) Restart(active); }
    private bool reconnecting;
    private void Restart(Tab t, Profile? retry = null, string? warning = null)
    {
        if (closingTabs || reconnecting || !tabs.Contains(t)) return;
        if (!CanRestart(t.Terminal)) { Status.Text = "종료된 탭만 다시 연결할 수 있습니다."; return; }
        reconnecting = true;
        try
        {
            // Credentials may require a modal dialog. Keep the original pane
            // intact until the user completes it and check ownership again.
            var profile = ResolveTarget(t, retry);
            var next = profile == null || closingTabs || !tabs.Contains(t) ? null :
                PrepareTab(profile, retry != null, warning, null, t.Id);
            if (next == null)
            {
                if (active == t) t.Terminal.FocusTerminal();
                return;
            }
            int index = tabs.IndexOf(t);
            if (closingTabs || index < 0)
            {
                next.Terminal.Dispose();
                return;
            }
            CancelTabDrag();
            var layout = visible.Select(tab => tab == t ? next : tab).ToArray();
            var previous = active;
            next.ExcludeFromGroupSend = t.ExcludeFromGroupSend;
            int zoom = t.Terminal.TerminalFontSize - t.Terminal.BaseFontSize;
            if (zoom != 0) next.Terminal.Zoom(zoom);
            tabs.RemoveAt(index);
            DetachTabs([t]);
            visible.AddRange(layout);
            active = previous == t ? next : previous;
            AttachTab(next, index);
            Select(next);
        }
        finally { reconnecting = false; }
    }

    private enum TabRange { Left, Right, Others, All }
    private bool closingTabs;

    private ContextMenu TabMenu(Tab anchor)
    {
        var menu = new ContextMenu();
        MenuItem Item(string title, Action action)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => { if (!closingTabs && tabs.Contains(anchor)) action(); };
            menu.Items.Add(item);
            return item;
        }

        var upload = Item("파일 업로드…", () => PickUpload(anchor));
        Item("탭 복제", () => DuplicateTab(anchor));
        var reconnect = Item("다시 연결", () => Restart(anchor));
        menu.Items.Add(new Separator());
        Item("닫기", () => CloseTab(anchor));
        var left = Item("왼쪽 탭 닫기", () => CloseRange(anchor, TabRange.Left));
        var right = Item("오른쪽 탭 닫기", () => CloseRange(anchor, TabRange.Right));
        var others = Item("다른 탭 모두 닫기", () => CloseRange(anchor, TabRange.Others));
        Item("모든 탭 닫기", () => CloseRange(anchor, TabRange.All));
        menu.Opened += (_, _) =>
        {
            int index = tabs.IndexOf(anchor);
            upload.IsEnabled = CanUpload(anchor);
            reconnect.IsEnabled = CanRestart(anchor.Terminal);
            left.IsEnabled = index > 0;
            right.IsEnabled = index >= 0 && index < tabs.Count - 1;
            others.IsEnabled = index >= 0 && tabs.Count > 1;
        };
        return menu;
    }

    private void CloseTab(Tab t)
    {
        if (!tabs.Contains(t)) return;
        CloseTabs([t], null, t.Terminal.IsRunning ? $"{t.Name} 세션을 종료하고 탭을 닫을까요?" : null);
    }

    private void CloseRange(Tab anchor, TabRange range)
    {
        int index = tabs.IndexOf(anchor);
        if (index < 0) return;
        var (scope, targets) = range switch
        {
            TabRange.Left => ($"{anchor.Name} 왼쪽의", tabs.Take(index).ToArray()),
            TabRange.Right => ($"{anchor.Name} 오른쪽의", tabs.Skip(index + 1).ToArray()),
            TabRange.Others => ($"{anchor.Name} 탭을 제외한 나머지", tabs.Where(t => t != anchor).ToArray()),
            _ => ("열려 있는 모든", tabs.ToArray())
        };
        int running = targets.Count(t => t.Terminal.IsRunning);
        CloseTabs(targets, anchor, $"{scope} 탭 {targets.Length}개를 닫을까요?\n실행 중인 세션 {running}개가 종료됩니다.");
    }

    private void CloseTabs(Tab[] targets, Tab? anchor, string? prompt)
    {
        if (closingTabs || targets.Length == 0) return;
        CancelTabDrag();
        closingTabs = true;
        try
        {
            // The confirmation dialog pumps messages. Only remove the original tab instances.
            if (targets.Any(t => uploads.GetValueOrDefault(t)?.Busy == true || t.Browser?.Uploading == true)) prompt += "\n진행 중인 업로드도 취소됩니다.";
            if (targets.Any(t => t.Browser?.Downloading == true)) prompt += "\n진행 중인 다운로드도 취소됩니다.";
            if (targets.Any(t => t.Browser?.Editing == true)) prompt += "\nSFTP 작업을 중단합니다. 이미 변경하거나 삭제한 항목은 복구되지 않습니다.";
            if (prompt != null && !Confirm(prompt)) return;
            var closing = targets.ToHashSet();
            int first = tabs.FindIndex(closing.Contains);
            if (first < 0) return;
            var removed = tabs.Where(closing.Contains).ToArray();
            tabs.RemoveAll(closing.Contains);
            var remainingPanes = visible.Where(t => !closing.Contains(t)).ToArray();
            var next = active != null && tabs.Contains(active) ? active
                : anchor != null && tabs.Contains(anchor) ? anchor
                : remainingPanes.FirstOrDefault() ?? tabs.ElementAtOrDefault(Math.Min(first, tabs.Count - 1));

            int failures = DetachTabs(removed);
            visible.AddRange(remainingPanes);
            if (next != null) Select(next);
            else
            {
                OnlyCurrent.IsChecked = true;
                Status.Text = "준비";
                ArrangePanes();
            }
            if (failures > 0) Status.Text = $"탭을 닫았지만 세션 {failures}개의 종료 상태를 확인하지 못했습니다.";
        }
        finally
        {
            closingTabs = false;
            UploadMenu.IsEnabled = active != null && CanUpload(active);
        }
    }

    private int DetachTabs(Tab[] removed)
    {
        // Detaching native windows can transfer focus to another pane synchronously.
        active = null;
        visible.Clear();
        int failures = 0;
        foreach (var tab in removed)
        {
            EndUpload(tab);
            Strip.Children.Remove(tab.Header);
            try { tab.Terminal.Dispose(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException
                or System.Runtime.InteropServices.ExternalException or ArgumentException)
            {
                failures++;
            }
            finally { Screen.Children.Remove(tab.Frame); }
        }
        return failures;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (waitingForTransfers && uploads.Count == 0 && browserTransfers.Count == 0) return;
        if (closingTabs) { e.Cancel = true; return; }
        CancelTabDrag();
        closingTabs = true;
        int count = tabs.Count(t => t.Terminal.IsRunning);
        string warning = uploads.Values.Any(d => d.Busy) || browserTransfers.Any(b => b.Uploading)
            ? "\n진행 중인 업로드도 취소됩니다." : "";
        if (browserTransfers.Any(b => b.Downloading)) warning += "\n진행 중인 다운로드도 취소됩니다.";
        if (browserTransfers.Any(b => b.Editing)) warning += "\nSFTP 작업을 중단합니다. 이미 변경하거나 삭제한 항목은 복구되지 않습니다.";
        string prompt = pendingRestart != null
            ? $"실행 중인 세션 {count}개를 종료하고 업데이트 후 재시작할까요?\n현재 연결과 실행 중인 명령은 복원되지 않습니다."
            : $"실행 중인 세션 {count}개를 모두 종료할까요?" + warning;
        if (((count > 0 || warning.Length > 0) && !Confirm(prompt)) ||
            (pendingRestart != null && (!pendingRestart.Running || uploads.Count != 0 || browserTransfers.Count != 0 || UpdateWorker.OtherInstance())))
        {
            closingTabs = false;
            e.Cancel = true;
            return;
        }
        var removed = tabs.ToArray();
        tabs.Clear();
        DetachTabs(removed);
        if (uploads.Count > 0 || browserTransfers.Count > 0) waitingForTransfers = e.Cancel = true;
    }
}
