using System.Text;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using EasyWindowsTerminalControl;
using Microsoft.Terminal.Wpf;
using RelayTerm;

internal static partial class TabTests
{
    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] keys);

    // The modifier state belongs to this test thread. Never send keyboard
    // events to another window or touch the system clipboard.
    private static void ClipboardShortcut(Action action)
    {
        var saved = new byte[256];
        if (!GetKeyboardState(saved)) throw new InvalidOperationException();
        var simulated = new byte[256];
        simulated[0x10] = simulated[0x11] = simulated[0xa0] = simulated[0xa2] = 0x80;
        if (!SetKeyboardState(simulated)) throw new InvalidOperationException();
        try { action(); }
        finally { SetKeyboardState(saved); }
    }

    private static async Task CheckTerminalPaste()
    {
        var original = Field(window, "active");
        var other = TabOrder().First(t => t != original);
        var pane = (TerminalPane)other.GetType().GetProperty("Terminal", Flags).GetValue(other);
        var host = (HwndHost)Field(pane, "container");
        var view = (TerminalControl)Field(pane, "view");
        var pty = (TermPTY)Field(pane, "pty");
        var sink = new TerminalInputSink();
        var read = typeof(MainWindow).GetField("readClipboard", Flags);
        var write = typeof(MainWindow).GetField("writeClipboard", Flags);
        var oldRead = read.GetValue(window);
        var oldWrite = write.GetValue(window);
        var originalOptions = Field(window, "inputOptions");
        var oldConnection = (ITerminalConnection)pty;
        var observed = new StringBuilder();
        void Observe(object sender, TerminalOutputEventArgs e) { lock (observed) observed.Append(e.Data); }
        bool Contains(string marker) { lock (observed) return observed.ToString().Contains(marker); }
        int reads = 0;
        string clipboard = "echo PASTE^_CANCEL\r\n", copied = null;
        void RightClick()
        {
            SendMessageW(host.Handle, 0x0204, 2, 0x60006);
            SendMessageW(host.Handle, 0x0205, 0, 0x60006);
        }
        int dialogs = 0;
        string preview = null;
        void Respond(bool accept)
        {
            _ = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().SingleOrDefault(w => w.Title == "전송 확인");
                if (dialog == null) return;
                dialogs++;
                preview = ((DockPanel)dialog.Content).Children.OfType<TextBox>().Single().Text;
                dialog.DialogResult = accept;
            }, DispatcherPriority.Loaded);
        }
        try
        {
            view.Connection = sink;
            read.SetValue(window, (Func<string>)(() => { reads++; return clipboard; }));
            write.SetValue(window, (Action<string>)(s => copied = s));
            pty.TerminalOutput += Observe;
            Respond(false);
            RightClick();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Check(dialogs == 1 && reads == 1 && preview.Contains("PASTE^_CANCEL") &&
                preview.Contains((string)other.GetType().GetProperty("Name", Flags).GetValue(other)) &&
                Field(window, "active") == other, "right-click on an inactive split previews that tab once");

            clipboard = "echo PASTE^_MENU\u2028";
            Respond(false);
            Call("Paste", window, new RoutedEventArgs());
            Check(dialogs == 2 && reads == 2 && preview.Contains("PASTE^_MENU"),
                "menu paste warns on Unicode line breaks");

            clipboard = "echo PASTE^_ACCEPT\r\n";
            Respond(true);
            RightClick();
            for (int i = 0; i < 50 && !Contains("PASTE_ACCEPT"); i++) await Task.Delay(40);
            Check(dialogs == 3 && reads == 3 && Contains("PASTE_ACCEPT") &&
                !Contains("PASTE_CANCEL") && !Contains("PASTE_MENU") &&
                sink.Keys.ToString().Replace("\x1b[I", "").Replace("\x1b[O", "").Length == 0,
                "confirmed paste reaches only the requested local CMD and cancelled paste is discarded");

            clipboard = "";
            sink.Emit("\x1b[2J\x1b[Halpha bravo charlie");
            await Task.Delay(70);
            SendMessageW(host.Handle, 0x0201, 1, 0x60002);
            SendMessageW(host.Handle, 0x0200, 1, 0x6004A);
            SendMessageW(host.Handle, 0x0202, 0, 0x6004A);
            RightClick();
            Check(!string.IsNullOrEmpty(copied) && copied.StartsWith("alp") && reads == 3,
                "right-click with a selection copies it without reading the clipboard");

            ClipboardShortcut(() =>
            {
                var key = new MSG { hwnd = host.Handle, message = 0x0100, wParam = 'V', lParam = 0x002F0001 };
                Check(ComponentDispatcher.RaiseThreadMessage(ref key) && reads == 4,
                    "terminal Ctrl+Shift+V reads from the same clipboard exactly once");
                foreach (var id in new[] { "Input", "Address", "Search" })
                {
                    var box = Find<TextBox>(id);
                    // Prevent the default WPF editing command from accessing
                    // the real clipboard. A leaked terminal command increments reads.
                    bool wasReadOnly = box.IsReadOnly;
                    try
                    {
                        box.IsReadOnly = true;
                        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box),
                            Environment.TickCount, Key.V) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                        box.RaiseEvent(args);
                        Check(args.Handled && reads == 4, id + " clipboard shortcut never reaches the terminal");
                    }
                    finally { box.IsReadOnly = wasReadOnly; }
                }
            });
            var custom = Activator.CreateInstance(originalOptions.GetType());
            void Option(string name, bool value) => custom.GetType().GetProperty(name).SetValue(custom, value);
            Option("CopyOnSelect", true);
            Option("MiddlePaste", true);
            Option("RightPaste", false);
            Call("ApplyInputSettings", custom);
            RightClick();
            Check(reads == 4, "disabled right paste leaves clipboard alone");
            SendMessageW(host.Handle, 0x0207, 16, 0x60006);
            SendMessageW(host.Handle, 0x0208, 0, 0x60006);
            Check(reads == 5, "middle button uses configured paste path");
            copied = null;
            SendMessageW(host.Handle, 0x0201, 1, 0x60002);
            SendMessageW(host.Handle, 0x0200, 1, 0x6004A);
            SendMessageW(host.Handle, 0x0202, 0, 0x6004A);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Check(!string.IsNullOrEmpty(copied) && reads == 5, "selection automatically copies when enabled");
        }
        finally
        {
            Call("ApplyInputSettings", originalOptions);
            pty.TerminalOutput -= Observe;
            read.SetValue(window, oldRead);
            write.SetValue(window, oldWrite);
            view.Connection = oldConnection;
            pty.Win32DirectInputMode(true);
            Call("Select", original, true);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        }
    }
}
