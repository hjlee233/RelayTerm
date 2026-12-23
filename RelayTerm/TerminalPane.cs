using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EasyWindowsTerminalControl;
using Microsoft.Terminal.Wpf;

namespace RelayTerm;

public sealed partial class TerminalPane : Border, IDisposable
{
    private readonly TerminalSearch history = new();
    private int zoomRemainder;
    internal int TerminalFontSize { get; private set; } = 12;
    internal TerminalStyle StyleOptions { get; private set; } = TerminalStyle.Default;
    internal int BaseFontSize => StyleOptions.Size ?? 12;
    private TerminalPalette? palette;
    internal bool IsFullScreen => wheel.Alternate;
    internal bool IsSsh { get; set; }
    internal InputSettings InputOptions { get; set; } = new();
    internal void ShowSearch(Window owner, string title) => history.Show(owner, title);
    private readonly string commandLine;
    private readonly IntegratedSshConnection? ssh;
    internal event EventHandler? AuthenticationFailed;
    internal event Action? ReconnectRequested;
    internal bool CanReconnect => IsSsh && !disposed && !IsRunning && State is "종료" or "실행 실패";
    internal event Action<string[]>? FilesDropped;
    internal event Action<string>? ClipboardRequested;
    private bool reportingRightClick;
    internal event Action<bool>? FileDragChanged;
    internal RemoteDirectory Directory { get; } = new();
    internal event Action<string>? OutputObserved;
    internal Func<CancellationToken, Task<string?>>? DirectoryProbe { get; set; }
    internal Func<bool>? CanDropFiles { get; set; }
    private readonly TerminalFileDrop fileDrop;
    private readonly TerminalWheel wheel = new();
    private readonly SessionPty pty = new();
    private TerminalControl? view;
    private TerminalContainer? container;
    private volatile bool disposed;
    private bool focusRequested;
    private UiTheme requestedTheme = ThemeManager.Current;
    private bool themePending = true;

    public bool IsRunning => !disposed && (ssh?.Running ?? pty.Running);
    // OpenSSH owns its own login prompts. Never infer authentication from shell text.
    internal bool LoginUnverified => IsSsh && ssh == null && IsRunning;
    internal bool OwnsWindow(IntPtr hwnd) => hwnd != IntPtr.Zero && IsVisible && container?.Handle == hwnd;
    public string State { get; private set; } = "시작 중";
    public event EventHandler? StateChanged;
    public event EventHandler? Activated;

    public TerminalPane(string commandLine)
    {
        this.commandLine = commandLine;
        pty.ObserveInput = Directory.ObserveInput;
        fileDrop = new TerminalFileDrop(this,
            () => IsVisible && IsRunning && FilesDropped != null && CanDropFiles?.Invoke() == true,
            dragging => FileDragChanged?.Invoke(dragging),
            paths => FilesDropped?.Invoke(paths));
        ApplyTheme(ThemeManager.Current);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.None);
        // Keep arrows inside this pane so the native renderer can encode them
        // for the current cursor mode without moving focus to a splitter.
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
        Loaded += (_, _) => EnsureView();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) fileDrop.Leave();
            EnsureView();
            if (IsVisible && themePending)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                    () => ApplyTheme(requestedTheme));
        };
        // TerminalContainer handles the focus event itself when its HWND is clicked.
        AddHandler(GotFocusEvent, new RoutedEventHandler(Activate), handledEventsToo: true);
        PreviewMouseDown += Activate;
    }

    internal TerminalPane(IntegratedSshConnection connection) : this("")
    {
        ssh = connection;
        connection.ObserveInput = Directory.ObserveInput;
        DirectoryProbe = connection.ProbeDirectoryAsync;
    }

    private void Activate(object sender, RoutedEventArgs e)
    {
        if (view == null && CanReconnect && e is MouseButtonEventArgs) Focus();
        if (!disposed && IsVisible) Activated?.Invoke(this, EventArgs.Empty);
    }

    private static TerminalContainer? FindContainer(DependencyObject element)
    {
        if (element is TerminalContainer host) return host;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); ++i)
            if (FindContainer(VisualTreeHelper.GetChild(element, i)) is { } found) return found;
        return null;
    }

    // The native DirectX surface receives mouse input outside the WPF visual tree.
    private IntPtr NativeMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message is 0x0100 or 0x0101 && wParam == 0x79) // VK_F10
        {
            // TerminalContainer's earlier hook already sent this key to the
            // connection. DefWindowProc would also activate the window menu.
            handled = true;
            return IntPtr.Zero;
        }
        if (message == 0x0233) // WM_DROPFILES: never let the terminal paste paths into the shell.
        {
            handled = true;
            fileDrop.LegacyDrop(wParam);
            return IntPtr.Zero;
        }
        if (message == 0x0002) fileDrop.Detach(); // WM_DESTROY
        if (message is 0x0008 or 0x0201 or 0x0204 or 0x0207) CancelCompletion();
        if (message is 0x0202 or 0x0207 && IsVisible && IsEnabled && !disposed &&
            (!wheel.TracksMouse || (wParam.ToInt64() & 4) != 0))
        {
            if (message == 0x0202 && InputOptions.CopyOnSelect)
            {
                // The renderer finishes selection on left button release.
                Dispatcher.InvokeAsync(() =>
                {
                    if (IsVisible && !disposed && SelectedText() is { Length: > 0 } selection)
                        ClipboardRequested?.Invoke(selection);
                }, System.Windows.Threading.DispatcherPriority.Input);
            }
            if (message == 0x0207 && InputOptions.MiddlePaste)
            {
                handled = true;
                FocusTerminal();
                Activated?.Invoke(this, EventArgs.Empty);
                ClipboardRequested?.Invoke("");
                return IntPtr.Zero;
            }
        }
        if (message is 0x0204 or 0x0205 or 0x0206) // WM_RBUTTONDOWN / UP / DBLCLK
        {
            handled = true;
            if (IsVisible && IsEnabled && !disposed)
                RightClick(hwnd, message == 0x0205, (int)wParam, lParam.ToInt64());
            return IntPtr.Zero;
        }
        if (message == 0x0215) reportingRightClick = false; // WM_CAPTURECHANGED
        if (IsVisible && !disposed && message is 0x0007 or 0x0201)
        {
            if (message != 0x0007) FocusTerminal();
            Activated?.Invoke(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    private void RightClick(IntPtr hwnd, bool release, int keys, long point)
    {
        if (release)
        {
            if (!reportingRightClick) return;
            reportingRightClick = false;
            ReleaseCapture();
        }
        else
        {
            FocusTerminal();
            Activated?.Invoke(this, EventArgs.Empty);
            if (!wheel.TracksMouse || (keys & 4) != 0 || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                var selection = SelectedText();
                if (selection.Length > 0 || InputOptions.RightPaste) ClipboardRequested?.Invoke(selection);
                return;
            }
        }

        if (!IsRunning || container is not { } host || view is not { Columns: > 0, Rows: > 0 }) return;
        var dpi = VisualTreeHelper.GetDpi(host);
        int x = Math.Max(0, (int)unchecked((short)point));
        int y = Math.Max(0, (int)unchecked((short)(point >> 16)));
        int col = Cell(x, host.ActualWidth * dpi.DpiScaleX, view.Columns);
        int row = Cell(y, host.ActualHeight * dpi.DpiScaleY, view.Rows);
        var input = wheel.RightButton(release, (keys & 8) != 0, Keyboard.Modifiers.HasFlag(ModifierKeys.Alt),
            col, row, x + 1, y + 1);
        if (input == null) return;
        if (!release)
        {
            SetCapture(hwnd);
            reportingRightClick = true;
        }
        ITerminalConnection connection = ssh != null ? ssh : pty;
        connection.WriteInput(input);
    }

    private static int Cell(double position, double size, int count) =>
        Math.Clamp(1 + (int)(position * count / Math.Max(1, size)), 1, count);

    private void EnsureView()
    {
        if (disposed || !IsLoaded || Child != null) return;
        try
        {
            view = new TerminalControl { AutoResize = true, Focusable = true };
            view.Loaded += Start;
            Child = view;
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        var terminal = (TerminalControl)sender;
        terminal.Loaded -= Start;
        if (disposed) return;
        ITerminalConnection connection = ssh != null ? ssh : pty;
        connection.TerminalOutput += ObserveOutput;
        try
        {
            container = FindContainer(terminal);
            if (container != null)
            {
                container.MessageHook += NativeMessage;
                container.Loaded += ContainerLoaded;
                container.Unloaded += ContainerUnloaded;
                fileDrop.Attach(container.Handle);
            }
            ApplyTheme(requestedTheme);
            if (focusRequested && IsVisible) FocusTerminal();
            int columns = terminal.Columns > 0 ? terminal.Columns : 100;
            int rows = terminal.Rows > 0 ? terminal.Rows : 30;
            if (ssh != null)
            {
                SetState("인증 중");
                ssh.Ready += OnSshReady;
                try
                {
                    await ssh.RunAsync(columns, rows);
                    if (!disposed) SetState("종료");
                }
                catch (Renci.SshNet.Common.SshAuthenticationException ex)
                {
                    if (!disposed)
                    {
                        ShowError(ex);
                        AuthenticationFailed?.Invoke(this, EventArgs.Empty);
                    }
                }
                finally { ssh.Ready -= OnSshReady; }
                return;
            }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            pty.TermReady += OnReady;
            // Start blocks until the shell exits. Give each pane its own worker.
            await Task.Factory.StartNew(() =>
            {
                try { pty.Start(commandLine, columns, rows, logOutput: false, workingDirectory: home); }
                finally { pty.Running = false; }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (!disposed) SetState("종료");
        }
        catch (Exception ex)
        {
            if (!disposed) ShowError(ex);
        }
        finally
        {
            connection.TerminalOutput -= ObserveOutput;
            pty.TermReady -= OnReady;
        }
    }

    private void ContainerLoaded(object sender, RoutedEventArgs e)
    {
        if (!disposed && container != null) fileDrop.Attach(container.Handle);
    }

    private void ContainerUnloaded(object sender, RoutedEventArgs e) => fileDrop.Detach();

    private void DetachContainer()
    {
        fileDrop.Detach();
        if (container == null) return;
        container.MessageHook -= NativeMessage;
        container.Loaded -= ContainerLoaded;
        container.Unloaded -= ContainerUnloaded;
        container = null;
    }

    // VT parsing runs on the connection's output thread. Never buffer terminal text here.
    private void ObserveOutput(object? sender, TerminalOutputEventArgs e)
    {
        if (disposed || string.IsNullOrEmpty(e.Data)) return;
        wheel.Observe(e.Data);
        history.Observe(e.Data);
        if (IsSsh) ObserveCompletion(e.Data);
        try { OutputObserved?.Invoke(e.Data); }
        catch (Exception) { /* A failed observer must not interrupt the terminal read loop. */ }
    }

    private void OnSshReady(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (disposed || view == null || ssh == null) return;
            view.Connection = ssh;
            ((ITerminalConnection)ssh).Resize((uint)view.Rows, (uint)view.Columns);
            SetState("실행 중");
        });
    }

    private void OnReady(object? sender, EventArgs e)
    {
        // Attach the renderer before the first byte of console output is read.
        Dispatcher.Invoke(() =>
        {
            if (disposed)
            {
                pty.Stop();
                return;
            }
            pty.Running = true;
            view!.Connection = pty;
            pty.Win32DirectInputMode(true);
            if (view.Columns > 0 && view.Rows > 0) pty.Resize(view.Columns, view.Rows);
            SetState("실행 중");
        });
    }

    private void SetState(string state)
    {
        if (!IsRunning) fileDrop.Leave();
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowError(Exception ex)
    {
        // Preserve the terminal HWND, focus and last output when an established
        // SSH stream ends with an error instead of a clean EOF.
        if (IsSsh && State == "실행 중" && view != null)
        {
            DisconnectReason = ex.GetBaseException().Message;
            SetState("종료");
            return;
        }
        bool refocus = IsKeyboardFocusWithin || OwnsWindow(GetFocus());
        DetachContainer();
        ssh?.Dispose();
        if (view != null) view.Connection = null;
        view = null;
        Child = new TextBlock
        {
            Text = $"터미널을 열 수 없습니다.\n{ex.GetBaseException().Message}",
            Margin = new Thickness(20), Foreground = Brushes.LightSalmon,
            TextWrapping = TextWrapping.Wrap
        };
        Focusable = IsSsh;
        SetState("실행 실패");
        if (refocus && CanReconnect && IsVisible) Focus();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    internal string? DisconnectReason { get; private set; }

    internal bool TryReconnect(bool repeat)
    {
        if (!CanReconnect || !IsVisible || Keyboard.Modifiers != ModifierKeys.None) return false;
        if (!repeat) ReconnectRequested?.Invoke();
        return true;
    }

    public void FocusTerminal()
    {
        if (disposed) return;
        if (view == null && CanReconnect) { if (IsVisible) Focus(); return; }
        focusRequested = view?.IsLoaded != true;
        if (!focusRequested && IsVisible) view!.Focus();
    }

    internal void Zoom(int change)
    {
        int size = change == 0 ? BaseFontSize : Math.Clamp(TerminalFontSize + change, 8, 36);
        if (size == TerminalFontSize) return;
        TerminalFontSize = size;
        themePending = true;
        ApplyTheme(requestedTheme);
    }

    private void ZoomWheel(int delta)
    {
        zoomRemainder += delta;
        int steps = zoomRemainder / 120;
        zoomRemainder %= 120;
        if (steps != 0) Zoom(steps);
    }

    internal bool TryWheelAt(Point screen, int delta, bool zoom)
    {
        if (container is not { IsVisible: true, IsLoaded: true } host || (!zoom && !IsRunning) ||
            PresentationSource.FromVisual(host) == null) return false;
        var point = host.PointFromScreen(screen);
        if (zoom)
        {
            if (!new Rect(host.RenderSize).Contains(point)) return false;
            ZoomWheel(delta);
            return true;
        }
        return TryWheel(host, point, delta);
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        // Fallback for WPF-routed input. A message handled in the thread
        // filter is never dispatched here. Leave the adjacent scrollbar alone.
        if (!e.Handled && Keyboard.Modifiers == ModifierKeys.Control && container is { IsVisible: true } zoomHost &&
            new Rect(zoomHost.RenderSize).Contains(e.GetPosition(zoomHost)))
        {
            ZoomWheel(e.Delta);
            e.Handled = true;
        }
        if (!e.Handled && Keyboard.Modifiers == ModifierKeys.None && IsRunning &&
            container is { IsVisible: true } host)
        {
            var position = e.OriginalSource == this
                ? new Point(host.ActualWidth / 2, host.ActualHeight / 2) : e.GetPosition(host);
            if (TryWheel(host, position, e.Delta)) e.Handled = true;
        }
        base.OnPreviewMouseWheel(e);
    }

    private bool TryWheel(TerminalContainer host, Point p, int delta)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= host.ActualWidth || p.Y >= host.ActualHeight ||
            view is not { Columns: > 0, Rows: > 0 }) return false;
        int column = Cell(p.X, host.ActualWidth, view.Columns);
        int row = Cell(p.Y, host.ActualHeight, view.Rows);
        var dpi = VisualTreeHelper.GetDpi(host);
        string? data = wheel.Scroll(delta, column, row, ssh == null,
            1 + (int)(p.X * dpi.DpiScaleX), 1 + (int)(p.Y * dpi.DpiScaleY));
        if (data == null) return false;
        if (data.Length > 0)
        {
            ITerminalConnection connection = ssh != null ? ssh : pty;
            connection.WriteInput(data);
        }
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Return && TryReconnect(e.IsRepeat))
        {
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Tab or Key.LeftShift or Key.RightShift)) CancelCompletion();
        // Only routed input from this pane can reach this fallback. Text boxes and
        // dialogs outside the terminal keep their own Tab navigation.
        if (!e.Handled && e.Key == Key.Tab && TryTerminalTab(e.KeyboardDevice.Modifiers))
            e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    internal bool TryTerminalTab(ModifierKeys modifiers)
    {
        if (!IsVisible || !IsRunning || modifiers is not (ModifierKeys.None or ModifierKeys.Shift))
            return false;

        bool reverse = modifiers == ModifierKeys.Shift;
        if (IsSsh && InputOptions.CycleTab && !IsFullScreen && !wheel.TracksMouse && CycleCompletion(reverse))
            return true;
        if (ssh != null)
        {
            // SSH.NET takes VT input directly: HT or CSI back-tab.
            ((ITerminalConnection)ssh).WriteInput(reverse ? "\x1b[Z" : "\t");
        }
        else
        {
            // Match Win32DirectInputMode: VK_TAB, scan 15, Unicode HT, key down/up,
            // SHIFT_PRESSED (16) or no modifiers, repeat count 1.
            ((ITerminalConnection)pty).WriteInput(reverse
                ? "\x1b[9;15;9;1;16;1_\x1b[9;15;0;0;16;1_"
                : "\x1b[9;15;9;1;0;1_\x1b[9;15;0;0;0;1_");
        }
        return true;
    }

    internal void Paste(string text)
    {
        string input = wheel.FormatPaste(text);
        if (input.Length != 0) Send(input);
    }

    public void Send(string input)
    {
        CancelCompletion();
        if (!IsRunning) throw new InvalidOperationException("실행 중인 세션이 아닙니다.");
        if (ssh != null) ssh.Send(input);
        else
        {
            Directory.ObserveInput(input);
            pty.WriteToTerm(input);
        }
    }

    public string SelectedText() => !disposed && view?.IsLoaded == true ? view.GetSelectedText() ?? "" : "";

    public void ClearScreen()
    {
        CancelCompletion();
        history.Clear();
        if (disposed || view?.IsLoaded != true) return;
        if (ssh != null) ssh.ClearScreen();
        else pty.ClearUITerminal();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CancelCompletion();
        history.Close();
        DetachContainer();
        ssh?.Dispose();
        if (view != null)
        {
            view.Loaded -= Start;
            view.Connection = null;
        }
        if (pty.Running) pty.Stop();
        Child = null;
        view = null;
        State = "종료";
    }

    internal void Configure(TerminalStyle options, TerminalPalette? colors)
    {
        if (options == StyleOptions && colors == palette) return;
        if (options.Size != BaseFontSize) TerminalFontSize = options.Size ?? 12;
        StyleOptions = options;
        palette = colors;
        themePending = true;
        ApplyTheme(requestedTheme);
    }

    internal void ApplyTheme(UiTheme theme)
    {
        if (disposed || (!themePending && requestedTheme == theme)) return;
        requestedTheme = theme;
        themePending = true;
        var colors = theme.Colors;
        var background = palette == null ? colors["TerminalBackground"] : TerminalPalette.Parse(palette.Background);
        Background = new SolidColorBrush(background);

        // Hidden tabs keep their HWND and connection. Only defer if the HWND is not ready.
        try
        {
            if (view is not { IsLoaded: true } terminal || container == null ||
                container.Handle == IntPtr.Zero || PresentationSource.FromVisual(terminal) == null) return;
            var nativeTheme = new TerminalTheme
            {
                DefaultBackground = EasyTerminalControl.ColorToVal(background),
                DefaultForeground = EasyTerminalControl.ColorToVal(palette == null ? colors["TerminalForeground"] : TerminalPalette.Parse(palette.Foreground)),
                DefaultSelectionBackground = EasyTerminalControl.ColorToVal(palette == null ? colors["TerminalSelection"] : TerminalPalette.Parse(palette.Selection)),
                CursorStyle = (StyleOptions.Cursor, StyleOptions.Blink) switch
                {
                    ("Block", true) => CursorStyle.BlinkingBlock,
                    ("Block", _) => CursorStyle.SteadyBlock,
                    ("Underline", true) => CursorStyle.BlinkingUnderline,
                    ("Underline", _) => CursorStyle.SteadyUnderline,
                    (_, true) => CursorStyle.BlinkingBar,
                    _ => CursorStyle.SteadyBar
                },
                ColorTable = Array.ConvertAll(palette == null ? theme.Ansi : Array.ConvertAll(palette.Ansi, TerminalPalette.Parse),
                    EasyTerminalControl.ColorToVal)
            };
            terminal.SetTheme(nativeTheme, TerminalFonts.Resolve(StyleOptions.Font!), (short)TerminalFontSize, background);
            themePending = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            // A transient renderer failure must not terminate the shell or reconnect SSH.
            System.Diagnostics.Debug.WriteLine($"Terminal theme deferred: {ex.GetType().Name}");
        }
    }

    // The renderer calls Start() on attachment, but TermPTY.Start(command) also
    // starts a reader. Use exactly one background reader so the shell worker can
    // wait for process exit, close the pseudoconsole and unblock the reader.
    private sealed class SessionPty : TermPTY, ITerminalConnection
    {
        public Action<string>? ObserveInput { get; set; }
        public volatile bool Running;
        void ITerminalConnection.Start() { }

        protected override void ReadOutputLoop()
        {
            _ = Task.Factory.StartNew(() =>
            {
                try { base.ReadOutputLoop(); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { Stop(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        void ITerminalConnection.Resize(uint rows, uint columns)
        {
            if (Running && rows > 0 && columns > 0) Resize((int)columns, (int)rows);
        }

        void ITerminalConnection.WriteInput(string data)
        {
            if (!Running) return;
            ObserveInput?.Invoke(data);
            try { WriteToTerm(data); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { Stop(); }
        }

        public void Stop()
        {
            Running = false;
            try { StopExternalTermOnly(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
            {
                // The shell may have exited between the status check and Kill.
                ((ITerminalConnection)this).Close();
            }
        }
    }
}
