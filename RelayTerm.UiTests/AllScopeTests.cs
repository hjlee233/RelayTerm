using System.Text;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using EasyWindowsTerminalControl;
using Microsoft.Terminal.Wpf;
using RelayTerm;

internal static partial class TabTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);

    private static async Task CheckAllScope()
    {
        var input = Find<TextBox>("Input");
        var all = Find<RadioButton>("AllTabs");
        var current = Find<RadioButton>("OnlyCurrent");
        var visible = Find<RadioButton>("OnlyVisible");
        var owner = new WindowInteropHelper(window).Handle;
        uint thread = GetWindowThreadProcessId(owner, out uint process);
        if (process != Environment.ProcessId) throw new InvalidOperationException("Not the test window");
        if (TabOrder().Any(tab => ((Profile)tab.GetType().GetProperty("Profile", Flags).GetValue(tab)).Kind != ShellKind.Cmd))
            throw new InvalidOperationException("Scope test requires only local CMD tabs");

        var output = Panes.Select(pane =>
        {
            var pty = (TermPTY)Field(pane, "pty");
            var text = new StringBuilder();
            void Observe(object sender, TerminalOutputEventArgs e) { lock (text) text.Append(e.Data); }
            pty.TerminalOutput += Observe;
            return (pane, text, Detach: (Action)(() => pty.TerminalOutput -= Observe));
        }).ToArray();
        bool Received(string marker) => output.All(item =>
        {
            lock (item.text) return item.text.ToString().Contains(marker);
        });

        // Answer only native OK-only dialogs owned by this test's MainWindow.
        using var stop = new CancellationTokenSource();
        int allWarnings = 0, visibleWarnings = 0;
        var responder = Task.Run(() =>
        {
            var title = new StringBuilder(96);
            while (!stop.Token.WaitHandle.WaitOne(30))
            {
                EnumThreadWindows(thread, (dialog, _) =>
                {
                    if (GetWindow(dialog, 4) != owner) return true;
                    GetWindowText(dialog, title, title.Capacity);
                    var warning = title.ToString();
                    if (warning is not ("모든 세션에 명령 전송" or "보이는 세션에 명령 전송")) return true;
                    // OK-only message boxes may expose their single button
                    // as IDCANCEL so that Escape closes the dialog as well.
                    int button = GetDlgItem(dialog, 1) != 0 ? 1 : 2;
                    if (GetDlgItem(dialog, button) == 0) return true;
                    if (warning == "모든 세션에 명령 전송") Interlocked.Increment(ref allWarnings);
                    else Interlocked.Increment(ref visibleWarnings);
                    PostMessageW(dialog, 0x111, button, 0);
                    return true;
                }, 0);
            }
        });
        int confirmations = 0;
        void Send(string text)
        {
            input.Text = text;
            // Cancel any WPF send confirmation in its nested dispatcher.
            var response = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().SingleOrDefault(w => w.Title == "전송 확인");
                if (dialog == null) return;
                confirmations++;
                dialog.DialogResult = false;
            }, DispatcherPriority.Loaded);
            try { Find<Button>("SendButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            finally { response.Abort(); }
        }

        try
        {
            all.IsChecked = true;
            Check(allWarnings == 1 && visibleWarnings == 0 && all.IsChecked == true,
                "all-session warning appears on first selection before sending");
            Send("echo SCOPE^_FIRST");
            current.IsChecked = true;
            all.IsChecked = true;
            Send("echo SCOPE^_SECOND\necho SCOPE^_THIRD");
            Check(allWarnings == 1 && visibleWarnings == 0 && confirmations == 0 && input.Text.Length == 0,
                "all-session reselection and single/multiple lines skip repeated warnings and confirmations");
            for (int i = 0; i < 60 && !Received("SCOPE_THIRD"); i++) await Task.Delay(50);
            Check(output.Length == 4 && Received("SCOPE_FIRST") && Received("SCOPE_SECOND") && Received("SCOPE_THIRD"),
                "all-session commands reach visible and hidden CMD tabs");

            // ConPTY can redraw previous output during a resize. Count retries before changing layout.
            CheckCommandTargets();
            for (int i = 0; i < 60 && !Received("RETRY_ONCE"); i++) await Task.Delay(50);
            Check(output.All(item =>
            {
                lock (item.text) return item.text.ToString().Split("RETRY_ONCE").Length == 2;
            }), "manual failure retry delivers once per CMD, without repeating successful targets");
            Find<RadioButton>("TwoMode").RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            visible.IsChecked = true;
            Check(visibleWarnings == 1 && allWarnings == 1 && visible.IsChecked == true,
                "visible-session warning is independent and appears before the first send");
            Send("echo VISIBLE^_FIRST");
            current.IsChecked = true;
            visible.IsChecked = true;
            Send("echo VISIBLE^_SECOND\necho VISIBLE^_THIRD");
            Check(visibleWarnings == 1 && confirmations == 0 && input.Text.Length == 0,
                "visible-session reselection and single/multiple lines skip repeated warnings and confirmations");
            // Wait for a subsequent marker from every CMD before checking hidden tab output.
            all.IsChecked = true;
            Send("echo SCOPE^_AFTER");
            for (int i = 0; i < 60 && !Received("SCOPE_AFTER"); i++) await Task.Delay(50);
            Check(Received("SCOPE_AFTER") && output.Count(item => item.pane.IsVisible) == 2 && output.All(item =>
            {
                lock (item.text)
                {
                    string text = item.text.ToString();
                    return new[] { "VISIBLE_FIRST", "VISIBLE_SECOND", "VISIBLE_THIRD" }
                        .All(marker => text.Contains(marker) == item.pane.IsVisible);
                }
            }), "visible-session commands reach both split panes and neither hidden CMD tab");
            Find<RadioButton>("SingleMode").RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            visible.IsChecked = true;
            Check(allWarnings == 1 && visibleWarnings == 1 && confirmations == 0,
                "scope and layout changes preserve both one-time warnings");
            current.IsChecked = true;
            Send("echo CURRENT\necho SECOND");
            Check(confirmations == 1 && input.Text.Length > 0, "current session still confirms multiline input");
        }
        finally
        {
            stop.Cancel();
            await responder;
            foreach (var item in output) item.Detach();
            current.IsChecked = true;
            input.Clear();
            Panes.Single(p => p.IsVisible).FocusTerminal();
        }
    }
}
