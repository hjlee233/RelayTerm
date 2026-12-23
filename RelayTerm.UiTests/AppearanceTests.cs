using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckAppearance()
    {
        var panes = Panes;
        var original = new AppearanceBook();
        AppearanceBook saved = null;
        var dlg = new AppearanceDialog(window, original, [""], "", "전체 터미널", book =>
        {
            saved = book;
            var style = book.Resolve(null);
            foreach (var pane in panes) pane.Configure(style, book.Palette(style));
        });
        try
        {
            dlg.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(dlg.Face.Items.Contains("Consolas") && !dlg.Face.Items.Contains("Arial"), "fixed width font list");
            dlg.Face.SelectedItem = "Consolas";
            dlg.PointSize.SelectedItem = "16";
            dlg.Shape.SelectedItem = "블록";
            dlg.Blink.SelectedItem = "켜기";
            CaptureSettings((FrameworkElement)dlg.Content, "AppearanceFont");
            dlg.PaletteTab.IsSelected = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            CheckPalettePicker(dlg);
            dlg.Schemes.SelectedItem = "Nord";
            dlg.Manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dlg.PresetName.Text = "운영 서버";
            dlg.SavePreset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            CaptureSettings((FrameworkElement)dlg.Content, "AppearancePalette");
            Check(dlg.Ansi.Children.Count == 16 && dlg.Basics.Children.Count == 3 &&
                dlg.Remove.IsEnabled && original.Presets.Count == 0, "custom palette draft isolated");
            var picker = new ColorPicker(dlg, "강조색", "#112233");
            picker.Show();
            picker.Hex.Text = "#12";
            Check(!picker.Ok.IsEnabled, "incomplete hex blocked");
            picker.Hex.Text = "#aa33ff";
            Check(picker.Ok.IsEnabled && picker.Value == "#AA33FF", "hex normalization");
            CaptureSettings((FrameworkElement)picker.Content, "AppearanceColor");
            picker.Close();
            dlg.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(saved?.Resolve(null) is { Font: "Consolas", Size: 16, Blink: true, Cursor: "Block", Scheme: "운영 서버" } &&
                panes.All(p => p.TerminalFontSize == 16), "apply appearance including hidden terminals");
            var active = panes.Single(p => p.IsVisible);
            active.Zoom(1);
            ChooseTheme("Matrix");
            Check(active.TerminalFontSize == 17 && active.StyleOptions.Scheme == "운영 서버", "theme preserves zoom and scheme");
            active.Zoom(0);
            Check(active.TerminalFontSize == 16, "reset uses configured base");
            dlg.Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(saved.Resolve(null).Size == 16, "unapplied reset keeps saved settings");
        }
        finally
        {
            dlg.Close();
            foreach (var pane in panes) pane.Configure(TerminalStyle.Default, null);
            ChooseTheme("Enterprise");
        }
        var source = new AppearanceBook();
        source.Set("A", new(Size: 21, Accent: "#FF7700"));
        source.Set("B", new(Size: 10, Scheme: "Amber"));
        var batch = new AppearanceDialog(window, source, ["A", "B"], "", "선택한 세션 2개", book => saved = book);
        try
        {
            batch.Show();
            batch.Width = batch.MinWidth;
            batch.Height = batch.MinHeight;
            batch.Shape.SelectedItem = "밑줄";
            batch.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(saved.Get("A") is { Cursor: "Underline", Size: 21, Accent: "#FF7700" } &&
                saved.Get("B") is { Cursor: "Underline", Size: 10, Scheme: "Amber" }, "batch leaves unselected fields intact");
            batch.PointSize.SelectedItem = "36";
            batch.PaletteTab.IsSelected = true;
            batch.AnsiToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(batch.Apply.IsVisible && batch.Ansi.ActualWidth > 0 && batch.Sample.ActualHeight > 150, "large preview at minimum size");
            batch.Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            batch.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(saved.Styles.Count == 0 && source.Styles.Count == 2, "batch reset restores inheritance");
        }
        finally { batch.Close(); }
        var live = ((SessionStore)Field(window, "store")).Appearance;
        var prior = live.Get("");
        try
        {
            live.Set("", new(Accent: "#FF7700", Scheme: "Light"));
            Call("RefreshAppearance");
            Check(TabOrder().All(tab =>
            {
                var marker = (Border)tab.GetType().GetProperty("Marker", Flags).GetValue(tab);
                var split = (Border)tab.GetType().GetProperty("PaneMarker", Flags).GetValue(tab);
                return marker.Visibility == Visibility.Visible && marker.Background?.ToString() == "#FFFF7700" &&
                    marker.Background == split.Background;
            }), "matching tab and split accent");
            Check(panes.All(p => p.Background.ToString() == "#FFFFFFFF"), "custom background across tabs");
        }
        finally
        {
            live.Set("", prior);
            Call("RefreshAppearance");
        }
        await CheckRunning(4);
    }

    private static void CheckPickerDrag(AppearanceDialog dlg, FrameworkElement target, double? start, double end)
    {
        // Send client coordinates only to this test dialog. Leave the desktop cursor alone.
        target.BringIntoView();
        dlg.UpdateLayout();
        const uint down = 0x201, move = 0x200, up = 0x202;
        var handle = new WindowInteropHelper(dlg).Handle;
        void MouseMessage(uint id, double x, double y)
        {
            var p = target.PointToScreen(new Point(target.ActualWidth * x, target.ActualHeight * y)) -
                dlg.PointToScreen(new Point());
            SendMessageW(handle, id, id == up ? 0 : 1, ((int)p.Y << 16) | ((int)p.X & 0xffff));
            dlg.UpdateLayout();
        }
        var before = dlg.HexValue.Text;
        try
        {
            bool onThumb = start == null;
            if (onThumb)
            {
                var slider = (Slider)target;
                var thumb = ((Track)slider.Template.FindName("PART_Track", slider)).Thumb;
                start = thumb.TranslatePoint(new Point(thumb.ActualWidth * .7, 0), slider).X / slider.ActualWidth;
            }
            // Route the first synthetic press into the dialog even when the desktop
            // pointer is elsewhere. The picker must still capture and release it itself.
            if (!Mouse.Capture(dlg, CaptureMode.SubTree)) throw new Exception("Cannot route picker input");
            MouseMessage(down, start.Value, .5);
            string first = dlg.HexValue.Text;
            Check(target.IsMouseCaptureWithin, target.Name + " captures mouse on press");
            if (onThumb) Check(first == before, target.Name + " pressing thumb preserves color");
            MouseMessage(move, end, .3);
            string second = dlg.HexValue.Text;
            if (end > 1 && target is Slider s) Check(s.Value == s.Maximum, "drag past end clamps to maximum");
            MouseMessage(move, .45, .6);
            Check(first != second && second != dlg.HexValue.Text, target.Name + " tracks movement throughout drag");
        }
        finally
        {
            MouseMessage(up, .45, .6);
            if (dlg.IsMouseCaptured) dlg.ReleaseMouseCapture();
        }
        Check(!target.IsMouseCaptureWithin, target.Name + " releases mouse");
        dlg.UndoColor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dlg.HexValue.Text == before, target.Name + " one undo per drag");
    }

    private static void CheckPalettePicker(AppearanceDialog dlg)
    {
        static void Click(object button) => ((Button)button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(dlg.BackSample);
        CheckPickerDrag(dlg, dlg.Hue, .2, .8);
        CheckPickerDrag(dlg, dlg.Saturation, .8, .2);
        CheckPickerDrag(dlg, dlg.Brightness, .7, .2);
        CheckPickerDrag(dlg, dlg.Plane, .2, .8);
        dlg.HexValue.Focus();
        dlg.HexValue.Text = "#407DC9";
        CheckPickerDrag(dlg, dlg.Hue, null, 1.1);
        CheckPickerDrag(dlg, dlg.Saturation, null, 1.1);
        CheckPickerDrag(dlg, dlg.Brightness, null, 1.1);
        Click(dlg.UndoColor);
        dlg.HexValue.Text = "#4CCC83";
        Click(dlg.Basics.Children[0]);
        Check(dlg.Corrections.IsVisible && dlg.Error.Visibility == Visibility.Collapsed,
            "low contrast offers choices without blocking save");
        CaptureSettings((FrameworkElement)dlg.Content, "AppearanceBefore");
        Click(dlg.Recommended.Children[0]);
        Check(dlg.HexValue.Text == "#152664", "recommendation follows background");
        Click(dlg.FixAll);
        Check(!dlg.Corrections.IsVisible, "fix visible colors including selection");
        Click(dlg.UndoColor);
        Check(dlg.Corrections.IsVisible && dlg.HexValue.Text == "#152664", "undo whole correction in one step");
        Click(dlg.UndoColor);
        Click(dlg.UndoColor);
        Check(dlg.Schemes.SelectedItem.Equals(TerminalPalette.Theme), "undo restores inherited scheme");
        Click(dlg.AnsiToggle);
        dlg.UpdateLayout();
        for (int i = 0; i < 16; i++)
        {
            Click(dlg.Ansi.Children[i]);
            Check((int)Field(dlg, "slot") == i + 3 && (dlg.ExtraSample.IsVisible || i is 2 or 9 or 11 or 14),
                "live sample for ANSI " + i);
        }
        Click(dlg.Ansi.Children[12]);
        Click(dlg.AnsiToggle);
        CaptureSettings((FrameworkElement)dlg.Content, "AppearanceInline");
        var box = (Border)dlg.BackSample.Template.FindName("Box", dlg.BackSample);
        Check(box.BorderBrush.ToString() == "#00FFFFFF" &&
            dlg.Basics.Children.Cast<Button>().All(b => ((Border)b.Template.FindName("Box", b)).BorderBrush.ToString() == "#00FFFFFF"),
            "no persistent outline on preview or basic swatches");
        Check(dlg.BackSample.InputHitTest(new Point(dlg.BackSample.ActualWidth - 6, 12)) != null,
            "preview background can be picked");
        Check(dlg.Saturation.Template.FindName("PART_Track", dlg.Saturation) is System.Windows.Controls.Primitives.Track
            { Thumb.ActualWidth: > 0, ActualWidth: > 60 }, "saturation slider has a usable drag track");
        var h = dlg.Hue.Value;
        var s = dlg.Saturation.Value;
        dlg.Brightness.Value = 64;
        Check(dlg.Saturation.Value == s && dlg.Hue.Value == h && dlg.HexValue.Text == "#5F81A3", "brightness only");
        dlg.Saturation.Value = 74;
        Check(dlg.Brightness.Value == 64 && dlg.Hue.Value == h && dlg.HexValue.Text == "#2A67A3", "saturation only");
        Click(dlg.UndoColor);
        Check(dlg.HexValue.Text == "#5F81A3", "slider undo");
        Click(dlg.RestoreTone);
        Check(dlg.HexValue.Text == "#95CAFF", "restore base color");
        Click(dlg.SelectedSample);
        Check(dlg.HexValue.Text == "#345978", "click selected text edits selection background");
        Click(dlg.ErrorSample);
        Check(dlg.HexValue.Text == "#FF9584", "click preview token edits matching ANSI slot");
        Click(dlg.Basics.Children[0]);
    }
}
