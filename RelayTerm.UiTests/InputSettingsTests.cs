using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Terminal.Wpf;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckInputSettings(TerminalPane pane)
    {
        var view = (TerminalControl)Field(pane, "view");
        int width = view.Columns;
        Call("ZoomIn", window, new RoutedEventArgs());
        await Task.Delay(175);
        Check(view.Columns < width, $"zoom changes native terminal columns ({width} to {view.Columns})");
        Call("ZoomReset", window, new RoutedEventArgs());
        await Task.Delay(175);
        Check(view.Columns == width, "zoom restores original terminal size");

        void Capture(Window dialog, string name)
        {
            var path = Environment.GetEnvironmentVariable("RELAYTERM_CAPTURE_DIR");
            if (string.IsNullOrWhiteSpace(path)) return;
            Directory.CreateDirectory(path);
            dialog.UpdateLayout();
            var content = (FrameworkElement)dialog.Content;
            var image = new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(content);
            SavePng(image, Path.Combine(path, name + ".png"));
        }

        static bool CtrlA(UIElement target)
        {
            var saved = new byte[256];
            if (!GetKeyboardState(saved)) throw new InvalidOperationException();
            var keys = new byte[256];
            keys[0x11] = keys[0xa2] = 0x80;
            if (!SetKeyboardState(keys)) throw new InvalidOperationException();
            try
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target),
                    Environment.TickCount, Key.A) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(args);
                return args.Handled;
            }
            finally { SetKeyboardState(saved); }
        }

        var previous = Field(window, "inputOptions");
        object remapped = null;
        bool opened = false;
        var edit = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single(w => w.GetType().Name=="InputSettingsDialog");
            opened = true;
            try
            {
                dialog.UpdateLayout();
                Capture(dialog,"InputOptions");
                var pages = Visuals<TabControl>(dialog).Single();
                pages.SelectedIndex=1;
                dialog.UpdateLayout(); // Attach the shortcuts page even when screenshots are disabled.
                Capture(dialog,"KeyOptions");
                var buttons = ((StackPanel)dialog.FindName("Rows")).Children.OfType<DockPanel>().SelectMany(d => d.Children.OfType<Button>());
                var key = buttons.Single(b => b.Content?.ToString()=="Ctrl+Shift+F");
                key.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ClipboardShortcut(() =>
                {
                    var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(key),Environment.TickCount,Key.K)
                        {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                    key.RaiseEvent(args);
                });
                Check(key.Content?.ToString()=="Ctrl+Shift+K","change keyboard binding in input settings dialog");
                var toggle = buttons.Single(b => b.Content?.ToString()=="Ctrl+Shift+B");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(CtrlA(toggle) && toggle.Content?.ToString()=="Ctrl+A" &&
                    ((TextBlock)dialog.FindName("ScopeHint")).Visibility == Visibility.Visible,
                    "Ctrl+A binding explains exceptions in fields and session list");
                remapped = dialog.GetType().GetProperty("Result", Flags).GetValue(dialog);
            }
            finally { dialog.DialogResult=false; }
        }, DispatcherPriority.ApplicationIdle);
        Call("EditInputSettings", window, new RoutedEventArgs());
        await edit;
        Check(opened && Find<MenuItem>("KeySearch").InputGestureText=="Ctrl+Shift+F",
            "cancelling input settings retains previous keyboard bindings");
        var tree = Find<TreeView>("Sessions");
        var selected = (tree.SelectedItem as TreeViewItem)?.Tag;
        try
        {
            Call("ApplyInputSettings", remapped);
            Check(!CtrlA(Find<TextBox>("Search")) && Find<Grid>("SidePanel").IsVisible,
                "field keeps native Ctrl+A even when rebound");
            var matches = (List<Profile>)Field(window, "matches");
            Check(CtrlA((TreeViewItem)tree.Items[0]) && Find<Grid>("SidePanel").IsVisible &&
                matches.Count > 0 && ((List<Profile>)Call("SelectedProfiles")).Count == matches.Count,
                "Ctrl+A on a session tree row selects all results even when rebound");
        }
        finally
        {
            Call("ApplyInputSettings", previous);
            Call("FillTree", selected);
        }
        pane.FocusTerminal();
    }
}
