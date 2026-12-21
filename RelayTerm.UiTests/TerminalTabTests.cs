using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using EasyWindowsTerminalControl;
using Microsoft.Terminal.Wpf;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckTerminalTab(TerminalPane pane)
    {
        // Exercise the test CMD's real filename completion. With two candidates, a
        // duplicate key would select the second one. No desktop input is synthesized.
        var host = (HwndHost)Field(pane, "container");
        var pty = (TermPTY)Field(pane, "pty");
        var source = PresentationSource.FromVisual(pane);
        var active = Field(window, "active");
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Config",
            "tab-" + Guid.NewGuid().ToString("N"))).FullName;
        var first = Path.Combine(folder, "RTCOMP_A.txt");
        var last = Path.Combine(folder, "RTCOMP_B.txt");
        var output = new StringBuilder();
        void Observe(object sender, TerminalOutputEventArgs e)
        {
            lock (output) output.Append(e.Data);
        }
        async Task Expect(string marker)
        {
            for (int i = 0; i < 80; i++)
            {
                lock (output)
                    if (output.ToString().Contains(marker, StringComparison.OrdinalIgnoreCase)) return;
                await Task.Delay(50);
            }
            throw new Exception("Missing CMD completion marker " + marker);
        }
        KeyEventArgs RoutedTab() => new(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Tab)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        bool NativeTab(int message)
        {
            var input = new MSG { hwnd = host.Handle, message = message, wParam = 9,
                lParam = message == 0x0100 ? 0x000F0001 : unchecked((int)0xC00F0001) };
            return ComponentDispatcher.RaiseThreadMessage(ref input);
        }
        bool ModifiedTab(ModifierKeys modifiers) => (bool)typeof(TerminalPane)
            .GetMethod("TryTerminalTab", Flags).Invoke(pane, [modifiers]);

        pty.TerminalOutput += Observe;
        try
        {
            File.WriteAllText(first, "");
            File.WriteAllText(last, "");
            pane.Send($"pushd \"{folder}\"\r");
            try
            {
                pane.Send("echo RT^_READY\r");
                await Expect("RT_READY");
                var focused = Keyboard.FocusedElement;
                pane.Send("echo RT^_NATIVE RTCOMP");
                Check(NativeTab(0x0100) && NativeTab(0x0101), "native Tab press and release consumed");
                pane.Send("\r");
                await Expect("RT_NATIVE RTCOMP_A.txt");
                Check(Field(window, "active") == active && Keyboard.FocusedElement == focused,
                    "native Tab completes once without moving focus");

                pane.Send("echo RT^_CYCLE RTCOMP");
                NativeTab(0x0100);
                NativeTab(0x0101);
                NativeTab(0x0100);
                NativeTab(0x0101);
                pane.Send("\r");
                await Expect("RT_CYCLE RTCOMP_B.txt");
                Check(Keyboard.FocusedElement == focused, "second Tab cycles to next local CMD candidate");

                pane.Send("echo RT^_WPF RTCOMP");
                var routed = RoutedTab();
                pane.RaiseEvent(routed);
                pane.Send("\r");
                await Expect("RT_WPF RTCOMP_A.txt");
                Check(routed.Handled && Field(window, "active") == active && Keyboard.FocusedElement == focused,
                    "WPF pane Tab completes once without leaving the terminal");

                pane.Send("echo RT^_BACK RTCOMP");
                Check(ModifiedTab(ModifierKeys.Shift), "Shift+Tab handled by the terminal");
                pane.Send("\r");
                await Expect("RT_BACK RTCOMP_B.txt");
                Check(!ModifiedTab(ModifierKeys.Control) &&
                      !ModifiedTab(ModifierKeys.Control | ModifierKeys.Shift) &&
                      !ModifiedTab(ModifierKeys.Alt), "Ctrl+Tab, Ctrl+Shift+Tab and Alt+Tab bypass completion");
                foreach (var id in new[] { "Address", "Search", "Input" })
                {
                    var args = RoutedTab();
                    Find<TextBox>(id).RaiseEvent(args);
                    Check(!args.Handled, id + " keeps WPF Tab handling");
                }
            }
            finally
            {
                pane.Send("\rpopd\recho RT^_DONE\r");
                await Expect("RT_DONE");
            }
        }
        finally
        {
            pty.TerminalOutput -= Observe;
            File.Delete(first);
            File.Delete(last);
            Directory.Delete(folder);
        }
    }
}
