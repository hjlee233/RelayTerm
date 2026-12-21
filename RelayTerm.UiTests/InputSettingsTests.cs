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

        bool opened = false;
        _ = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single(w => w.GetType().Name=="InputSettingsDialog");
            opened = true;
            try
            {
                dialog.UpdateLayout();
                Capture(dialog,"InputOptions");
                var pages = Visuals<TabControl>(dialog).Single();
                pages.SelectedIndex=1;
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
            }
            finally { dialog.DialogResult=false; }
        }, DispatcherPriority.ApplicationIdle);
        Call("EditInputSettings", window, new RoutedEventArgs());
        Check(opened && Find<MenuItem>("KeySearch").InputGestureText=="Ctrl+Shift+F",
            "cancelling input settings retains previous keyboard bindings");
        pane.FocusTerminal();
    }
}
