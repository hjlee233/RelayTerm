using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EasyWindowsTerminalControl;
using RelayTerm;

internal static partial class TabTests
{
    private static MainWindow window;
    private static readonly string Log = Path.Combine(AppContext.BaseDirectory, "tab-tests.log");
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static T Find<T>(string id) => (T)window.FindName(id);
    private static object Field(object owner, string name) => owner.GetType().GetField(name, Flags).GetValue(owner);
    private static object Call(string method, params object[] args) =>
        typeof(MainWindow).GetMethod(method, Flags).Invoke(window, args);
    private static Border[] Headers => Find<StackPanel>("Strip").Children.Cast<Border>().ToArray();
    private static TerminalPane[] Panes => Find<Grid>("Screen").Children.Cast<Border>()
        .Select(b => ((DockPanel)b.Child).Children.OfType<TerminalPane>().Single()).ToArray();
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        File.AppendAllText(Log, "PASS " + name + Environment.NewLine);
    }

    private delegate bool WindowCallback(nint hwnd, nint state);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint process);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint hWnd, int id);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hWnd, int msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    private static MenuItem Menu(ContextMenu menu, string name)
    {
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        return menu.Items.OfType<MenuItem>().Single(i => i.Header.ToString().Contains(name));
    }

    // Only answer a Yes/No message box owned by this test's own window.
    private static void CloseByMenu(int index, string name, bool accept = true)
    {
        var item = Menu(Headers[index].ContextMenu, name);
        Check(item.IsEnabled, name);
        var owner = new WindowInteropHelper(window).Handle;
        uint thread = GetWindowThreadProcessId(owner, out uint pid);
        if (pid != Environment.ProcessId) throw new Exception("Invalid test window");
        using var stop = new CancellationTokenSource();
        var prompts = new HashSet<nint>();
        var responder = Task.Run(() =>
        {
            while (!stop.Token.WaitHandle.WaitOne(50))
            {
                EnumThreadWindows(thread, (dialog, _) =>
                {
                    if (GetWindow(dialog, 4) != owner || GetDlgItem(dialog, 6) == 0 ||
                        GetDlgItem(dialog, 7) == 0 || !prompts.Add(dialog)) return true;
                    PostMessageW(dialog, 0x111, accept ? 6 : 7, 0);
                    return true;
                }, 0);
            }
        });
        try { item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
        finally { stop.Cancel(); responder.Wait(); }
        Check(prompts.Count == 1, $"one confirmation (saw {prompts.Count})");
    }

    private static async Task CheckRunning(int count)
    {
        var panes = Panes;
        Check(Headers.Length == count && panes.Length == count, $"opened {count} tabs");
        for (int i = 0; i < 80 && panes.Any(p => !p.IsRunning); i++) await Task.Delay(100);
        if (panes.Any(p => !p.IsRunning))
            throw new Exception(string.Join(", ", panes.Select(p => p.State + "/" + p.IsVisible)));
        await Task.Delay(350);
        var output = panes.Select(p =>
        {
            var buffer = new StringBuilder();
            ((TermPTY)Field(p, "pty")).TerminalOutput += (_, e) => { lock (buffer) buffer.Append(e.Data); };
            p.Send("echo TABS^_OK\r");
            return buffer;
        }).ToList();
        bool Received(StringBuilder b) { lock (b) return b.ToString().Contains("TABS_OK"); }
        for (int i = 0; i < 45 && !output.All(Received); i++) await Task.Delay(100);
        Check(output.All(Received), "all local shells including background tabs return echo");
    }

    private static object[] TabOrder() => ((System.Collections.IEnumerable)Field(window, "tabs")).Cast<object>().ToArray();

    // Always return to the default so a second run starts from the same theme.
    private static readonly (string Name, string Background)[] Themes =
    [
        ("Cyberpunk", "#0C0B19"), ("Matrix", "#010804"), ("Jarvis", "#030E19"), ("Enterprise", "#111923")
    ];

    private static MenuItem ThemeItem(string id, MainWindow target = null) =>
        ((MenuItem)(target ?? window).FindName("ThemeMenu")).Items.OfType<MenuItem>()
            .Single(item => item.Tag is UiTheme theme && theme.Id == id);

    private static void ChooseTheme(string name)
    {
        ThemeItem(name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        window.UpdateLayout();
    }

    private static void CheckThemeIcon(MainWindow target, string theme)
    {
        uint expected = theme switch
        {
            "Enterprise" => 0xFF145DA9,
            "Cyberpunk" => 0xFFF5F337,
            "Matrix" => 0xFFA3FFB3,
            "Jarvis" => 0xFF59E5FF,
            _ => throw new ArgumentOutOfRangeException(nameof(theme))
        };

        void CheckBackground(ImageSource icon, string label)
        {
            // Test the flat fill, avoiding dependence on glyph alignment or edge antialiasing at different DPIs.
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen()) dc.DrawImage(icon, new Rect(0, 0, 32, 32));
            var rendered = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(drawing);
            var pixels = new uint[32 * 32];
            rendered.CopyPixels(pixels, 32 * 4, 0);
            Check(pixels.Count(p => p == expected) >= pixels.Length / 4,
                $"{theme} {label} background #{expected & 0xFFFFFF:X6}");
        }

        var mark = (Image)target.FindName("BrandMark");
        var hwnd = new WindowInteropHelper(target).Handle;
        Check(target.Icon != null && mark is { Visibility: Visibility.Visible } &&
              ReferenceEquals(mark.Source, target.Icon) &&
              (hwnd == 0 || (mark.IsVisible && mark.ActualWidth > 0 && mark.ActualHeight > 0)),
              $"{theme} brand image displays the window icon");
        CheckBackground(target.Icon, "Window.Icon");
        if (target == window) Check(hwnd != 0, "main window has a native handle");
        if (hwnd == 0) return;

        const uint WM_GETICON = 0x007F;
        foreach (var (size, label) in new[] { (0, "small"), (1, "big") })
        {
            // WM_GETICON returns a borrowed HICON. It must not be destroyed by the test.
            var icon = SendMessageW(hwnd, WM_GETICON, size, 0);
            Check(icon != 0, $"{theme} native {label} icon present");
            CheckBackground(Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions()), $"native {label} icon");
        }
    }

    private static async Task CheckThemeMenu()
    {
        var menu = Find<MenuItem>("ThemeMenu");
        var view = (MenuItem)menu.Parent;
        try
        {
            view.IsSubmenuOpen = true;
            await Task.Delay(100);
            menu.IsSubmenuOpen = true;
            await Task.Delay(100);
            Check(menu.IsVisible && menu.Items.OfType<MenuItem>().Count(i => i.IsCheckable) == Themes.Length &&
                Themes.All(t => ThemeItem(t.Name) is { IsVisible: true, IsEnabled: true, ActualWidth: > 90 }) &&
                menu.Items.OfType<MenuItem>().Where(i => !i.IsCheckable).Select(i => i.Header)
                    .SequenceEqual(["테마 폴더 열기", "테마 새로 고침"]), "Bundled themes and folder/reload commands");
        }
        finally
        {
            menu.IsSubmenuOpen = false;
            view.IsSubmenuOpen = false;
        }
    }

    private static void CheckThemeDialogs(object store)
    {
        var sample = new Profile("test", "Lab", ShellKind.Ssh, "demo.invalid");
        void Verify(string name, params object[] args)
        {
            var type = typeof(MainWindow).Assembly.GetType("RelayTerm." + name, true);
            var dialog = (Window)type.GetConstructors(Flags).Single().Invoke(args);
            try
            {
                var content = (FrameworkElement)dialog.Content;
                content.Measure(new Size(660, 660));
                content.Arrange(new Rect(0, 0, 660, 660));
                Check(dialog.Background == window.FindResource("Surface") && dialog.Foreground == window.FindResource("Ink"),
                    name + " uses current theme");
            }
            finally { dialog.Close(); }
        }
        Verify("SessionDialog", window, new[] { "Lab" }, "Lab", sample, false, null);
        Verify("LoginDialog", window, sample, false, null);
        Verify("BatchAuthDialog", window, store, new[] { sample }, "Lab");
        Verify("ImportDialog", "Lab", Array.Empty<Profile>(), new Catalog([sample], []));
        Verify("ArchiveDialog", store, Array.Empty<Profile>(), new[] { "Lab" }, "Lab", null);
        Verify("ArchiveDialog", store, Array.Empty<Profile>(), Array.Empty<string>(), "Open", "test.relayterm");
    }

    private static async Task CheckFallingDigits(MatrixRain rain, string label)
    {
        var viewport = new Rect(rain.RenderSize);
        bool OnScreen(DrawingVisual row)
        {
            var bounds = VisualTreeHelper.GetContentBounds(row);
            if (bounds.IsEmpty || row.Opacity <= 0) return false;
            bounds.Offset(row.Offset);
            return viewport.IntersectsWith(bounds);
        }

        // Track the same visible drawing across real dispatcher ticks. New text is
        // consumed only when another row enters, so the bit cursor need not change.
        var positions = new Dictionary<DrawingVisual, double>();
        for (int attempt = 0; attempt < 100; attempt++)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(rain); i++)
            {
                if (VisualTreeHelper.GetChild(rain, i) is not DrawingVisual row || !OnScreen(row)) continue;
                if (positions.TryGetValue(row, out var y) && row.Offset.Y >= y + 1)
                {
                    Check(rain.IsVisible && ((DispatcherTimer)Field(rain, "timer")).IsEnabled,
                        $"{label} visible digits move downward");
                    return;
                }
                positions.TryAdd(row, row.Offset.Y);
            }
            await Task.Delay(25);
        }
        throw new Exception($"{label} rain did not move downward in view");
    }

    private static async Task CheckMatrixText(string file)
    {
        var config = Path.GetDirectoryName(file);
        string saved = Path.Combine(config, "MatrixText.txt");
        var original = File.ReadAllBytes(file);
        var rain = Find<MatrixRain>("BinaryRain");
        var timer = (DispatcherTimer)Field(rain, "timer");
        var sample = string.Concat(Enumerable.Range(0, 100).Select(i => $"별빛 {i} 🌏\r\n"));
        var data = Encoding.UTF8.GetBytes(sample);
        Check(!File.Exists(saved), "isolated background fixture");
        try
        {
            ChooseTheme("Matrix");
            var initial = (byte[])Field(rain, "text");
            Check(rain.IsVisible && initial.Length > 0 && timer.IsEnabled,
                  "default binary background starts animating");
            await CheckFallingDigits(rain, "default");
            ChooseTheme("Enterprise");
            File.WriteAllBytes(saved, data);
            ChooseTheme("Matrix");
            Check(File.ReadAllBytes(saved).SequenceEqual(data) && timer.IsEnabled &&
                  ((byte[])Field(rain, "text")).SequenceEqual(data), "previously saved background still animates");
            await CheckFallingDigits(rain, "custom");
            try
            {
                window.WindowState = WindowState.Minimized;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(window.WindowState == WindowState.Minimized && !timer.IsEnabled, "minimizing pauses rain");
            }
            finally
            {
                window.WindowState = WindowState.Normal;
                window.Left = -4000;
                window.UpdateLayout();
            }
            await CheckFallingDigits(rain, "restored window");
            Check(((byte[])Field(rain, "text")).SequenceEqual(data), "restore preserves custom text");
            ChooseTheme("Cyberpunk");
            Check(!timer.IsEnabled && !rain.IsVisible, "other themes stop rain");
            ChooseTheme("Matrix");
            Check(timer.IsEnabled && ((byte[])Field(rain, "text")).SequenceEqual(data) && File.ReadAllBytes(saved).SequenceEqual(data),
                "custom text survives theme switch");
            ChooseTheme("Enterprise");
            File.Delete(saved);
            ChooseTheme("Matrix");
            Check(!File.Exists(saved) && ((byte[])Field(rain, "text")).SequenceEqual(initial) && timer.IsEnabled &&
                  original.SequenceEqual(File.ReadAllBytes(file)), "missing custom text restores default and preserves sessions");
            await CheckFallingDigits(rain, "fallback default");
        }
        finally
        {
            File.Delete(saved);
            ChooseTheme("Enterprise");
        }
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T item) yield return item;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    private static void CheckScrollbars(object store, Profile[] original)
    {
        var profiles = store.GetType().GetProperty("Profiles");
        var tree = Find<TreeView>("Sessions");
        var input = Find<TextBox>("Input");
        try
        {
            profiles.SetValue(store, Enumerable.Range(1, 40).Select(i =>
                new Profile(i == 7 ? "local-development-application-server-east-07" : $"dev-node-{i:00}",
                            @"Lab\Sub", ShellKind.Cmd)).ToArray());
            Call("FillTree", new object[] { null });
            input.Text = string.Join(Environment.NewLine, Enumerable.Repeat("echo RelayTerm", 20));
            window.UpdateLayout();
            var viewer = Visuals<ScrollViewer>(tree).First();
            var bars = Visuals<ScrollBar>(tree).Concat(Visuals<ScrollBar>(input)).Where(b => b.IsVisible).ToArray();
            Check(bars.Length == 3 && bars.Count(b => b.Orientation == Orientation.Horizontal) == 1,
                "overflow in sessions and command input shows three scrollbars");
            foreach (var (name, _) in Themes)
            {
                ChooseTheme(name);
                CheckThemeIcon(window, name);
                foreach (var bar in bars)
                {
                    var vertical = bar.Orientation == Orientation.Vertical;
                    var track = Visuals<Track>(bar).Single();
                    var grip = track.Thumb.Template.FindName("Grip", track.Thumb) as Border;
                    Check(grip?.Background == window.FindResource("ScrollGrip") &&
                          (vertical ? bar.ActualWidth : bar.ActualHeight) == 12 &&
                          track.IsDirectionReversed == vertical && track.ViewportSize > 0 &&
                          track.Thumb.ActualWidth > 0 && track.Thumb.ActualHeight > 0,
                          $"{name} themed {bar.Orientation} thumb and viewport");
                }
            }
            CaptureThemes();
            Check(Visuals<System.Windows.Shapes.Rectangle>(viewer)
                .Where(r => Grid.GetRow(r) == 1 && Grid.GetColumn(r) == 1)
                .All(r => r.Fill is null or SolidColorBrush { Color.A: 0 }), "scroll corner is transparent");
            Check(bars.All(b => b.Orientation == Orientation.Vertical
                ? Visuals<Track>(b).Single().Thumb.ActualHeight >= 20
                : Visuals<Track>(b).Single().Thumb.ActualWidth >= 20), "usable minimum thumb size");
            foreach (var bar in bars)
            {
                var track = Visuals<Track>(bar).Single();
                var page = track.IncreaseRepeatButton;
                ((RoutedCommand)page.Command).Execute(null, page);
                window.UpdateLayout();
                Check(bar.Value > 0, $"page forward {bar.Orientation}");
                page = track.DecreaseRepeatButton;
                ((RoutedCommand)page.Command).Execute(null, page);
                window.UpdateLayout();
                Check(bar.Value == 0, $"page back {bar.Orientation}");
                var thumb = track.Thumb;
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                thumb.RaiseEvent(new DragDeltaEventArgs(14, 14) { RoutedEvent = Thumb.DragDeltaEvent });
                thumb.RaiseEvent(new DragCompletedEventArgs(14, 14, false) { RoutedEvent = Thumb.DragCompletedEvent });
                window.UpdateLayout();
                Check(bar.Value > 0, $"drag {bar.Orientation}");
            }
            viewer.ScrollToHome();
            window.UpdateLayout();
            viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                { RoutedEvent = Mouse.MouseWheelEvent });
            window.UpdateLayout();
            Check(viewer.VerticalOffset > 0, "session tree scrolls with mouse wheel");
            viewer.ScrollToEnd();
            window.UpdateLayout();
            Check(viewer.VerticalOffset > 0, "end of long session list is reachable");
            viewer.ScrollToHome();
        }
        finally
        {
            input.Clear();
            profiles.SetValue(store, original);
            Call("FillTree", new object[] { null });
            ChooseTheme("Enterprise");
        }
        Check(!Visuals<ScrollBar>(tree).Concat(Visuals<ScrollBar>(input)).Any(b => b.IsVisible),
            "scrollbars disappear when content fits");
    }

    private static void SavePng(RenderTargetBitmap image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void CaptureRain(string directory)
    {
        var rain = Find<MatrixRain>("BinaryRain");
        var advance = typeof(MatrixRain).GetMethod("Advance", Flags);
        const int width = 532, height = 648;
        var bounds = new Rect(0, 0, width, height);
        var layer = new DrawingVisual();
        using (var dc = layer.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(1, 8, 4)), null, bounds);
            dc.DrawRectangle(new VisualBrush(rain)
            {
                AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds
            }, null, bounds);
        }
        var first = new int[width * height];
        // Stay on the UI thread without yielding, so only these fixed steps advance the rain.
        for (int i = 0; i < 96; i++)
        {
            advance.Invoke(rain, [1.0 / 24]);
            var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            frame.Render(layer);
            if (i == 0) frame.CopyPixels(first, width * 4, 0);
            if (i == 95)
            {
                var last = new int[first.Length];
                frame.CopyPixels(last, width * 4, 0);
                Check(first.Any(pixel => ((pixel >> 8) & 255) > 64) && !first.SequenceEqual(last),
                    "captured rain is visible and changes over four seconds");
            }
            SavePng(frame, Path.Combine(directory, $"rain{i:000}.png"));
        }
    }

    private static void CaptureThemes()
    {
        string directory = Environment.GetEnvironmentVariable("RELAYTERM_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Check(Panes.Length == 0 && Headers.Length == 0, "only capture the synthetic welcome screen");
        Directory.CreateDirectory(directory);
        var root = (FrameworkElement)window.Content;
        Find<TextBlock>("Status").Text = "준비";
        var icons = new DrawingVisual();
        using (var row = icons.RenderOpen())
        foreach (var (name, _) in Themes)
        {
            ChooseTheme(name);
            int slot = name == "Enterprise" ? 0 : 1 + Array.FindIndex(Themes, t => t.Name == name);
            row.DrawImage(window.Icon, new Rect(slot * 80, 0, 64, 64));
            var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),
                (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            image.Render(root);
            SavePng(image, Path.Combine(directory, name + ".png"));
            if (name == "Matrix" && Environment.GetEnvironmentVariable("RELAYTERM_CAPTURE_RAIN") == "1")
                CaptureRain(directory);
        }
        var preview = new RenderTargetBitmap(80 * Themes.Length - 16, 64, 96, 96, PixelFormats.Pbgra32);
        preview.Render(icons);
        SavePng(preview, Path.Combine(directory, "ThemeIcons.png"));
    }

    private static async Task CheckThemes(object store, string file, Profile[] fixture)
    {
        var config = Path.GetDirectoryName(file);
        var original = File.ReadAllBytes(file);
        var tabs = TabOrder();
        var active = Field(window, "active");
        var panes = Panes;
        var visible = panes.Select(p => p.IsVisible).ToArray();
        var tree = Find<TreeView>("Sessions");
        var selection = ((TreeViewItem)tree.SelectedItem).Tag;
        foreach (var (name, background) in Themes)
        {
            ChooseTheme(name);
            await CheckRunning(4);
            var rain = Find<MatrixRain>("BinaryRain");
            Check(!rain.IsVisible && !((DispatcherTimer)Field(rain, "timer")).IsEnabled,
                $"{name} terminal tabs keep rain hidden and stopped");
            if (name == "Jarvis")
            {
                var art = Find<WelcomeImage>("WelcomeArt");
                Check(!art.IsVisible && !((DispatcherTimer)Field(art, "timer")).IsEnabled, "Open tabs prevent reactor startup");
            }
            Check(panes.Where(p => p.IsVisible).All(p => Visuals<ScrollBar>(p).Any(b =>
                b.Style == window.FindResource(typeof(ScrollBar)))), $"{name} terminal uses shared scroll style");
            Check(Themes.All(t => ThemeItem(t.Name).IsChecked == (name == t.Name)) &&
                  File.ReadAllText(Path.Combine(config, "Theme.txt")).Trim() == name,
                  $"{name} selected exclusively and saved");
            var expected = (Color)ColorConverter.ConvertFromString(background);
            Check(((SolidColorBrush)window.FindResource("TerminalBackground")).Color == expected &&
                  panes.All(p => p.Background is SolidColorBrush brush && brush.Color == expected &&
                                 !(bool)Field(p, "themePending")),
                  $"{name} applied to terminal resource and visible and hidden panes");
            var sessions = (IEnumerable<Profile>)store.GetType().GetProperty("Profiles").GetValue(store);
            Check(sessions.SequenceEqual(fixture) && original.SequenceEqual(File.ReadAllBytes(file)) &&
                  Equals((tree.SelectedItem as TreeViewItem)?.Tag, selection) &&
                  TabOrder().SequenceEqual(tabs) && Field(window, "active") == active &&
                  Panes.SequenceEqual(panes) && panes.Select(p => p.IsVisible).SequenceEqual(visible),
                  $"{name} preserves session list, selection, live tabs and layout");
        }
    }

    private static void Drag(int from, int to, bool cancel = false)
    {
        var scroll = Find<ScrollViewer>("TabScroll");
        window.UpdateLayout();
        var original = Headers;
        var order = TabOrder();
        var active = Field(window, "active");
        var panes = Panes;
        var layout = panes.Select(p => p.IsVisible).ToArray();
        var start = original[from].TranslatePoint(new Point(12, 15), scroll);
        var end = original[to].TranslatePoint(new Point(to < from ? 2 : original[to].ActualWidth - 2, 15), scroll);
        Call("BeginTabDrag", order[from], start);
        Check(original[from].IsMouseCaptured, "capture tab on press");
        Call("TrackTabDrag", end);
        Check(Headers.SequenceEqual(original) && original[from].Opacity < 1, "preview before drop");
        if (cancel) Call("Shortcut", window, new RoutedEventArgs(), Key.Escape);
        else Call("FinishTabDrag", end);
        window.UpdateLayout();
        var expected = original.ToList();
        var model = order.ToList();
        if (!cancel)
        {
            expected.RemoveAt(from);
            expected.Insert(to, original[from]);
            model.RemoveAt(from);
            model.Insert(to, order[from]);
        }
        Check(Headers.SequenceEqual(expected) && TabOrder().SequenceEqual(model) &&
              Headers.All(h => !h.IsMouseCaptured && h.Opacity == 1 && h.RenderTransform.Value.IsIdentity),
              cancel ? "escape cancels preview" : $"move tab {from} to {to}");
        Check(Field(window, "active") == active && Panes.SequenceEqual(panes) &&
              Panes.Select(p => p.IsVisible).SequenceEqual(layout) && panes.All(p => p.IsRunning),
              "drag keeps active tab and live terminals in place");
    }

    private static void CheckTabOverflow()
    {
        var scroll = Find<ScrollViewer>("TabScroll");
        var original = Headers;
        scroll.Width = 160;
        scroll.ScrollToLeftEnd();
        window.UpdateLayout();
        Check(scroll.ScrollableWidth > 0, "overflow tabs available");
        Call("BeginTabDrag", TabOrder()[0], new Point(12, 15));
        Call("ScrollDuringDrag", new Point(scroll.ActualWidth - 1, 15));
        window.UpdateLayout();
        Check(scroll.HorizontalOffset > 0, "edge scroll during drag");
        Call("FinishTabDrag", new Point(scroll.ActualWidth - 1, 90));
        Check(Headers.SequenceEqual(original) && !original[0].IsMouseCaptured, "outside drop cancels drag");
        scroll.ClearValue(FrameworkElement.WidthProperty);
        window.UpdateLayout();
    }

    private static async Task Run()
    {
        await Task.Delay(200);
        // Replace the isolated, empty session list with local shells. No SSH connections.
        var store = Field(window, "store");
        var file = (string)store.GetType().GetProperty("FilePath").GetValue(store);
        Check(Path.GetDirectoryName(file) == Path.Combine(AppContext.BaseDirectory, "Config"),
            "theme settings use test config");
        CheckSessionDrag((SessionStore)store);
        CheckSessionMenus(store, file);
        var profiles = new[] { new Profile("a", "Lab", ShellKind.Cmd), new Profile("b", @"Lab\Sub", ShellKind.Cmd),
            new Profile("c", "Lab", ShellKind.Cmd), new Profile("d", "Lab", ShellKind.Cmd),
            new Profile("e", "LabOther", ShellKind.Cmd) };
        store.GetType().GetProperty("Profiles").SetValue(store, profiles);
        store.GetType().GetProperty("Folders").SetValue(store, new[] { "Lab", @"Lab\Sub", "LabOther", "Empty" });
        Call("FillTree", new object[] { null });
        CheckThemeCatalog();
        Check(ThemeItem("Enterprise").IsChecked, "Enterprise is the default theme");
        CheckThemeIcon(window, "Enterprise");
        await CheckStartupUpdates();
        CheckArchiveControls();
        CheckSftpEditors(store);
        await CheckThemeMenu();
        await CheckWelcomeThemes();
        await CheckMatrixText(file);
        ChooseTheme("Matrix");
        try
        {
            var reopened = new MainWindow();
            Check(ThemeItem("Matrix", reopened).IsChecked, "reopened window loads Matrix preference");
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            CheckThemeIcon(reopened, "Matrix");
            reopened.Close();
            CheckThemeDialogs(store);
        }
        finally { ChooseTheme("Enterprise"); }
        CheckScrollbars(store, profiles);
        var roots = Find<TreeView>("Sessions").Items.Cast<TreeViewItem>().ToArray();
        Check(!Menu(roots[2].ContextMenu, "모두 새 탭").IsEnabled, "empty folder disabled");
        var lab = roots[0];
        lab.IsExpanded = false;
        lab.IsSelected = true;
        Menu(lab.ContextMenu, "모두 새 탭").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await CheckRunning(4);
        await CheckAppearance();
        CheckFolderAppearance((SessionStore)store);
        await CheckAllScope();
        Check(Panes.Count(p => p.IsVisible) == 1, "single layout");
        var dropTargets = Panes.Select(pane => Field(pane, "fileDrop")).ToArray();
        await CheckTerminalFileDrop(Panes.Single(pane => pane.IsVisible));
        await CheckTerminalTab(Panes.Single(pane => pane.IsVisible));
        await CheckTerminalNavigation(Panes.Single(pane => pane.IsVisible));
        await CheckTerminalSearch(Panes.Single(pane => pane.IsVisible));
        await CheckInputSettings(Panes.Single(pane => pane.IsVisible));
        try
        {
            await CheckThemes(store, file, profiles.ToArray());
            await CheckCustomTheme(file);
        }
        finally { if (!ThemeItem("Enterprise").IsChecked) ChooseTheme("Enterprise"); }
        roots = Find<TreeView>("Sessions").Items.Cast<TreeViewItem>().ToArray();
        lab = roots[0];
        CheckTabOverflow();
        CheckSplitControls();
        Drag(0, 3, cancel: true);
        Drag(0, 3);
        Drag(3, 0);
        Drag(2, 1);
        var reordered = TabOrder();
        Call("Cycle", 1);
        Check(Field(window, "active") == reordered[1], "keyboard navigation follows reordered headers");
        Call("Cycle", -1);
        await CheckRunning(4);
        var before = Headers;
        Check(!Menu(before[0].ContextMenu, "왼쪽").IsEnabled &&
              !Menu(before[^1].ContextMenu, "오른쪽").IsEnabled, "empty ranges disabled");
        CloseByMenu(1, "오른쪽", false);
        Check(Headers.SequenceEqual(before) && Panes.All(p => p.IsRunning), "cancel preserves all");
        CloseByMenu(1, "오른쪽");
        Check(Headers.SequenceEqual(before.Take(2)) && Panes[0].IsVisible, "keep active tab left of anchor");
        CloseByMenu(1, "왼쪽");
        Check(Headers.SequenceEqual(before.Skip(1).Take(1)) && Panes[0].IsVisible, "anchor replaces closed active");
        lab.IsExpanded = true;
        var a = lab.Items.Cast<TreeViewItem>().Single(r => r.Tag is Profile { Name: "a" });
        var e = (TreeViewItem)roots[1].Items[0];
        a.IsSelected = true;
        Call("PickSession", e, ModifierKeys.Control);
        Check(Find<MenuItem>("ExportPicked").IsEnabled && Menu(a.ContextMenu, "선택 항목 내보내기").Visibility == Visibility.Visible,
              "multiple selected sessions can be exported from the menu and context menu");
        var multi = Menu(a.ContextMenu, "각각 새 탭");
        Check(multi.Visibility == Visibility.Visible && Find<Button>("ConnectSelection").IsEnabled, "multi connect action");
        multi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await CheckRunning(3);
        CheckSplitReplacement();
        Find<MenuItem>("FourMode").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(Panes.Count(p => p.IsVisible) == 3, "split layout");
        await CheckTerminalWheel();
        await CheckTerminalPaste();
        await CheckSplitUpload();
        CloseByMenu(1, "왼쪽");
        Check(Panes.Length == 2 && Panes.All(p => p.IsVisible), "split after close");

        // Close both sides of an inactive middle tab via its own context menu.
        Call("OpenGroup", (object)new[] { profiles[2], profiles[3] });
        await CheckRunning(4);
        Drag(3, 1);
        Check(PaneOrder().SequenceEqual(TabOrder()), "four-way layout follows tab drag in reading order");
        var splitHeaders = Headers;
        var splitPanes = Panes;
        var splitTabs = ((System.Collections.IEnumerable)Field(window, "tabs")).Cast<object>().ToArray();
        var priorActive = Field(window, "active");
        int keepIndex = splitTabs[1] == priorActive ? 2 : 1;
        var keepTab = splitTabs[keepIndex];
        var keepPane = (TerminalPane)keepTab.GetType().GetProperty("Terminal", Flags).GetValue(keepTab);
        const string closeOthers = "다른 탭 모두 닫기";
        Check(splitTabs.Contains(priorActive) && keepTab != priorActive && splitPanes.All(p => p.IsVisible),
              "inactive anchor in four-way split");
        CloseByMenu(keepIndex, closeOthers, false);
        Check(Headers.SequenceEqual(splitHeaders) && Panes.SequenceEqual(splitPanes) &&
              Field(window, "active") == priorActive && Panes.All(p => p.IsVisible && p.IsRunning),
              "cancel close others preserves split, active tab and all running sessions");
        CloseByMenu(keepIndex, closeOthers);
        await CheckRunning(1);
        var screenAfterClose = Find<Grid>("Screen");
        Check(Headers.Single() == splitHeaders[keepIndex] && Panes.Single() == keepPane &&
              Field(window, "active") == keepTab && keepPane.IsVisible && keepPane.IsRunning &&
              splitPanes.Where(p => p != keepPane).All(p => !p.IsRunning) &&
              screenAfterClose.RowDefinitions.Count == 1 && screenAfterClose.ColumnDefinitions.Count == 1,
              "close others preserves the clicked shell, activates it and collapses the split");
        Check(!Menu(Headers.Single().ContextMenu, closeOthers).IsEnabled, "close others disabled on last tab");

        Call("OpenGroup", (object)new[] { profiles[0] });
        await CheckRunning(2);
        CloseByMenu(0, "모든 탭");
        Check(Headers.Length == 0 && Panes.Length == 0 && Find<RadioButton>("OnlyCurrent").IsChecked == true,
            "empty screen and command scope reset");
        Check(dropTargets.All(target => (nint)Field(target, "registered") == 0),
            "closing original terminal panes revokes every native drop registration");

        await CheckReconnect(profiles[0], profiles[1]);
        await CheckMenuAvailability(profiles[0], profiles[1]);
        await CheckDirectoryFollower();
        await CheckBrowserNavigation();
        await CheckBrowserLogin();
        await CheckFileBrowser(profiles[0], profiles[1]);

        // Neither interactive session authenticates. Skip the first, then skip the rest.
        int dialogs = 0;
        void SkipPrompt()
        {
            var login = window.OwnedWindows.OfType<Window>().Single();
            dialogs++;
            Check(login.Title.Contains($"{dialogs} / 3"), "group login progress");
            if (dialogs == 1)
            {
                window.Dispatcher.InvokeAsync(SkipPrompt);
                login.DialogResult = false;
            }
            else ((Button)login.FindName("SkipRest")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var ask = new Profile("ask", "Lab", ShellKind.Ssh, "demo.invalid");
        _ = window.Dispatcher.InvokeAsync(SkipPrompt);
        Call("OpenGroup", (object)new[] { ask, ask with { Name = "ask2" }, profiles[0] });
        Check(dialogs == 2 && Headers.Length == 0, "skip one and skip remaining sessions");
        window.Close();
    }

    [STAThread]
    private static void Main()
    {
        File.WriteAllText(Log, "UI tests" + Environment.NewLine);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "portable.flag"), "RelayTerm UI tests");
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "Config"));
        var app = new App();
        app.InitializeComponent();
        app.StartupUri = new Uri("pack://application:,,,/RelayTerm;component/MainWindow.xaml");
        EventManager.RegisterClassHandler(typeof(MainWindow), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(async (sender, _) =>
            {
                if (window != null) return;
                window = (MainWindow)sender;
                window.FetchRelease = FetchStartupRelease;
                window.ShowInTaskbar = false;
                window.Left = -4000;
                try { await Run(); }
                catch (Exception ex)
                {
                    File.AppendAllText(Log, ex.ToString());
                    foreach (var pane in Panes) pane.Dispose();
                    Environment.Exit(1);
                }
            }));
        app.Run();
    }
}
