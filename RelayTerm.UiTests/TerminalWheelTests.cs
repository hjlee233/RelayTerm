using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckTerminalWheel()
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        window.UpdateLayout();
        var active = Field(window, "active");
        var focused = Keyboard.FocusedElement;
        var current = (TerminalPane)active.GetType().GetProperty("Terminal", Flags).GetValue(active);
        var target = Panes.First(p => p != current && p.IsVisible);
        static HwndHost Host(TerminalPane pane) => (HwndHost)Field(pane, "container");
        Check(new[] { current, target }.All(p => p.IsVisible && p.IsRunning && Host(p).Handle != IntPtr.Zero &&
              Host(p) is { ActualWidth: > 0, ActualHeight: > 0 }),
              "wheel test has two live split terminal handles");

        static void Alternate(TerminalPane pane, bool enabled)
        {
            var wheel = Field(pane, "wheel");
            wheel.GetType().GetMethod("Observe", Flags).Invoke(wheel, [enabled ? "\x1b[?1049h" : "\x1b[?1049l"]);
        }

        // Only send partial wheel deltas through the UI. Complete each tick in
        // the translator directly and inspect its return value instead of writing to CMD.
        static string Complete(TerminalPane pane, int delta)
        {
            var wheel = Field(pane, "wheel");
            return (string)wheel.GetType().GetMethod("Scroll", Flags).Invoke(wheel, [delta, 1, 1, false, 1, 1]);
        }

        static bool Native(TerminalPane recipient, TerminalPane underPointer, int delta, int keys = 0)
        {
            var host = Host(underPointer);
            var point = host.PointToScreen(new Point(host.ActualWidth / 2, host.ActualHeight / 2));
            var msg = new MSG
            {
                hwnd = Host(recipient).Handle, message = 0x020A,
                wParam = (delta << 16) | keys,
                lParam = ((int)point.Y << 16) | ((int)point.X & 0xFFFF)
            };
            return ComponentDispatcher.RaiseThreadMessage(ref msg);
        }

        static bool Routed(TerminalPane pane)
        {
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -8)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            pane.RaiseEvent(args);
            return args.Handled;
        }

        Check(!Native(target, target, 8) && !Routed(target), "normal screen keeps native and WPF scrollback");
        var saved = new byte[256];
        if (!GetKeyboardState(saved)) throw new InvalidOperationException();
        var ctrl = new byte[256];
        ctrl[0x11] = ctrl[0xa2] = 0x80;
        int Font(TerminalPane p) => (int)typeof(TerminalPane).GetProperty("TerminalFontSize", Flags).GetValue(p);
        try
        {
            if (!SetKeyboardState(ctrl)) throw new InvalidOperationException();
            Check(Native(current, target, 120, 8) && Font(target) == 13 && Font(current) == 12 &&
                  Native(current, target, -120, 8) && Font(target) == 12, "Ctrl+wheel zooms only the hovered split");
        }
        finally { SetKeyboardState(saved); }
        try
        {
            Alternate(target, true);
            Check(Native(target, target, 8) && Complete(target, 112) == "\x1b[5~" &&
                  Native(target, target, -8) && Complete(target, -112) == "\x1b[6~" &&
                  Routed(target) && Complete(target, -112) == "\x1b[6~",
                  "alternate screen accepts native wheel in both directions and WPF fallback");
            Check(!Native(target, target, 8, 0x0008) && !Native(target, target, -8, 0x0004),
                  "Ctrl and Shift bypass alternate-screen wheel handling");
            Check(Native(current, target, 8) && !Native(target, current, 8) && !Routed(current),
                  "wheel follows the pane under the pointer independently of the focused HWND");
            Alternate(current, true);
            Alternate(target, false);
            Check(!Native(current, target, 8) && !Routed(target) && Native(target, current, -8),
                  "leaving the alternate screen restores only that pane's scrollback");
        }
        finally
        {
            Alternate(target, false);
            Alternate(current, false);
        }
        Check(!Native(current, current, -8) && !Routed(current) &&
              Field(window, "active") == active && Keyboard.FocusedElement == focused,
              "wheel mode resets without changing tabs or focus");
    }
}
