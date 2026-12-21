using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using EasyWindowsTerminalControl;
using Microsoft.Terminal.Wpf;
using RelayTerm;

internal static partial class TabTests
{
    [DllImport("user32.dll")]
    private static extern nint GetFocus();

    private sealed class TerminalInputSink : ITerminalConnection
    {
        public event EventHandler<TerminalOutputEventArgs> TerminalOutput;
        public readonly StringBuilder Keys = new();
        public void WriteInput(string data) => Keys.Append(data);
        public void Emit(string data) => TerminalOutput?.Invoke(this, new TerminalOutputEventArgs(data));
        public void Start() => Emit("\x1b[?9001l");
        public void Resize(uint rows, uint columns) { }
        public void Close() { }
    }

    private static async Task CheckTerminalNavigation(TerminalPane pane)
    {
        var host = (HwndHost)Field(pane, "container");
        var view = (TerminalControl)Field(pane, "view");
        var pty = (TermPTY)Field(pane, "pty");
        var sink = new TerminalInputSink();
        var row = Find<RowDefinition>("CommandRow");
        var col = Find<ColumnDefinition>("SideColumn");
        void Press(int vk, int scan, bool system = false)
        {
            int bits = (scan << 16) | 1;
            PostMessageW(host.Handle, system ? 0x104 : 0x100, vk, bits);
            PostMessageW(host.Handle, system ? 0x105 : 0x101, vk, bits | unchecked((int)0xc0000000));
        }

        // Use the real renderer with a recording connection. Messages go only
        // to the test HWND, never to the desktop or the CMD input buffer.
        try
        {
            view.Connection = sink;
            window.Activate();
            pane.FocusTerminal();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var height = row.ActualHeight;
            var width = col.ActualWidth;
            sink.Keys.Clear();
            Press(40, 0x150);
            Press(40, 0x150);
            Press(37, 0x14b);
            Press(37, 0x14b);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(GetFocus() == host.Handle && height == row.ActualHeight && width == col.ActualWidth &&
                  sink.Keys.ToString() == "\x1b[B\x1b[B\x1b[D\x1b[D", "arrows stay in terminal without resizing splitters");

            sink.Keys.Clear();
            sink.Emit("\x1b[?1h");
            Press(38, 0x148);
            Press(39, 0x14d);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(GetFocus() == host.Handle && sink.Keys.ToString() == "\x1bOA\x1bOC", "application cursor mode preserved");
            sink.Keys.Clear();
            Press(117, 0x40);
            Press(121, 0x44);
            Press(121, 0x44, system: true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(GetFocus() == host.Handle && sink.Keys.ToString() == "\x1b[17~\x1b[21~\x1b[21~",
                "F6 and both F10 message paths reach terminal exactly once without opening menus");
        }
        finally
        {
            sink.Emit("\x1b[?1l");
            view.Connection = (ITerminalConnection)pty;
            pty.Win32DirectInputMode(true);
        }
    }
}
