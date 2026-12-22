using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using RelayTerm;

internal static partial class TabTests
{
    private const string CustomTheme = """
        {"version":1,"name":"별빛","style":"Matrix",
         "colors":{"TerminalBackground":"#121317","Teal":"#83D5FF"}}
        """;

    private static void CheckThemeCatalog()
    {
        var actual = (ThemeCatalog)Field(window, "themeCatalog");
        Check(actual.Errors.Count == 0 && actual.Themes.Count == Themes.Length && actual.Themes.All(t =>
            File.Exists(Path.Combine(actual.UserFolder, t.Id + ".json")) && t.Ansi.Length == 16 &&
            t.Colors.Count == 46 && t.Colors.Keys.ToHashSet().SetEquals(actual.Themes[0].Colors.Keys)),
            "Release includes complete and consistent default palettes");

        var root = Directory.CreateTempSubdirectory("RelayTermThemes");
        try
        {
            var user = root.CreateSubdirectory("user").FullName;
            ThemeCatalog Read() => new(root.FullName, user);
            var fallback = Read();
            Check(fallback.Themes.Count == 3 && fallback.Themes.All(t => actual.Find(t.Id).Ansi.SequenceEqual(t.Ansi) &&
                  t.Colors.All(pair => actual.Find(t.Id).Colors[pair.Key] == pair.Value)),
                  "Embedded palettes match shipped files");
            File.WriteAllText(Path.Combine(root.FullName, "Enterprise.json"), "{");
            File.WriteAllText(Path.Combine(root.FullName, "Matrix.json"), CustomTheme);
            File.WriteAllText(Path.Combine(user, "별빛.json"), CustomTheme.Replace("별빛", "하늘"));
            var loaded = Read();
            Check(loaded.Errors.Count == 1 && loaded.Themes.Count == 4 &&
                loaded.Find("missing").Id == "Enterprise" && loaded.Find("Matrix").Name == "별빛" &&
                loaded.Find("별빛").Style == ThemeStyle.Matrix && loaded.Find("별빛").Name == "하늘" &&
                loaded.Find("별빛").Ansi.SequenceEqual(fallback.Find("Matrix").Ansi),
                "User folder, edited default, inherited palette and damaged default are isolated");

            const string start = """{"name":"sky","version":1,"style":"Enterprise",""";
            string[] invalid =
            [
                "null", "{", new string(' ', 32769), CustomTheme, CustomTheme.Replace("Matrix", "unknown"),
                start + "\"name\":\"again\"}", start + "\"colors\":{\"Ink\":\"red\"}}",
                start + "\"colors\":{\"Ink\":null}}", start + "\"colors\":{\"Ink\":\"#FFFFFF\"}}",
                start + "\"colors\":{\"Ink\":\"#111111\",\"Ink\":\"#222222\"}}",
                start + "\"colors\":{\"UiFont\":\"#123456\"}}", start + "\"ansi\":[]}",
                start + "\"ansi\":null}", start + "\"xaml\":\"test\"}",
                start + "\"appearance\":{\"round\":9}}",
                start + "\"appearance\":{\"uiFont\":\"file:///fake\"}}",
                start + "\"appearance\":{\"welcome\":\"../image.png\"}}",
                start + "\"appearance\":{\"height\":12}}",
                """{"name":null,"version":1,"style":"Matrix"}""",
                """{"name":"two\nlines","version":1,"style":"Matrix"}""",
                """{"name":"future","version":2,"style":"Matrix"}"""
            ];
            foreach (string input in invalid)
            {
                File.WriteAllText(Path.Combine(user, "bad.json"), input);
                var catalog = Read();
                Check(catalog.Themes.Count == 4 && catalog.Errors.Count == 2 &&
                      catalog.Errors.Any(message => message.StartsWith("bad.json")),
                      "Rejected invalid theme " + input[..Math.Min(input.Length, 90)]);
            }
        }
        finally { root.Delete(true); }
    }

    private static async Task CheckReactor(string directory)
    {
        var image = Find<WelcomeImage>("WelcomeArt");
        var timer = (DispatcherTimer)Field(image, "timer");
        var rings = (RotateTransform[])Field(image, "rotations");
        var glow = (RadialGradientBrush)Field(image, "glow");
        for (int i = 0; i < 40 && rings[0].Angle == 0; i++) await Task.Delay(40);
        Check(image.ReactorEnabled && rings[0].Angle > 0 && rings[1].Angle < 0 &&
            rings[2].Angle > 0 && rings[0].Angle > rings[2].Angle && Math.Abs(rings[1].Angle) > rings[0].Angle,
            "Reactor rings rotate independently at three speeds");
        try
        {
            window.WindowState = WindowState.Minimized;
            await Task.Delay(120);
            var angle = rings[0].Angle;
            await Task.Delay(100);
            Check(!timer.IsEnabled && angle == rings[0].Angle, "Minimizing pauses the reactor");
        }
        finally
        {
            window.WindowState = WindowState.Normal;
            window.Left = -4000;
        }
        await Task.Delay(140);
        Check(timer.IsEnabled, "Restoring resumes the reactor");

        var phase = typeof(WelcomeImage).GetMethod("SetPhase", Flags);
        void Seek(double seconds) => phase.Invoke(image, [seconds]);
        Seek(0);
        double low = glow.Opacity;
        Seek(2.4);
        Check(low > 0 && glow.Opacity > low + .3 && glow.Opacity < .7, "Reactor core brightens gently");
        Seek(4.8);
        Check(Math.Abs(glow.Opacity - low) < .01, "Reactor glow returns to its initial intensity");

        if (!string.IsNullOrWhiteSpace(directory) && Environment.GetEnvironmentVariable("RELAYTERM_CAPTURE_REACTOR") == "1")
        {
            var content = (FrameworkElement)window.Content;
            for (int i = 0; i < 144; i++)
            {
                Seek(i / 24.0);
                var frame = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                frame.Render(content);
                SavePng(frame, Path.Combine(directory, $"reactor{i:000}.png"));
            }
        }
        ChooseTheme("Cyberpunk");
        Check(!image.ReactorEnabled && !timer.IsEnabled, "Switching themes stops the reactor");
        ChooseTheme("Jarvis");
    }

    private static async Task CheckWelcomeThemes()
    {
        var root = AppContext.BaseDirectory;
        var path = Path.Combine(root, "Themes", "Vanguard.json");
        var image = Path.ChangeExtension(path, ".png");
        var panel = Find<Grid>("LandingArtwork");
        var screen = Find<Grid>("Screen");
        var bounds = screen.RenderSize;
        Check(!File.Exists(path) && !File.Exists(image), "Isolated theme art fixture");
        File.Copy(Path.Combine(root, "docs", "Vanguard.json"), path);
        try
        {
            Call("ReloadThemes");
            ChooseTheme("Vanguard");
            Check(Visuals<Image>(panel).Single().Source is DrawingImage &&
                (double)window.FindResource("Bevel") == 7 && (double)window.FindResource("TitleStripe") == 2 &&
                !Find<MatrixRain>("BinaryRain").IsVisible && screen.RenderSize == bounds,
                "Tactical artwork, shape, stripe and independent tree style preserve the terminal area");
            var directory = Environment.GetEnvironmentVariable("RELAYTERM_CAPTURE_DIR");
            var content = (FrameworkElement)window.Content;
            void Capture(string name)
            {
                if (string.IsNullOrWhiteSpace(directory)) return;
                Directory.CreateDirectory(directory);
                var snapshot = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                snapshot.Render(content);
                SavePng(snapshot, Path.Combine(directory, name + ".png"));
            }
            Find<TextBlock>("Status").Text = "준비";
            window.UpdateLayout();
            Capture("Vanguard");
            ChooseTheme("Jarvis");
            Check(Visuals<Image>(panel).Single().Source is BitmapSource { PixelWidth: > 0, IsFrozen: true } &&
                !Find<MatrixRain>("BinaryRain").IsVisible && screen.RenderSize == bounds,
                "Jarvis loads the companion PNG without changing the terminal area");
            await CheckReactor(directory);
            Capture("Jarvis-welcome");
            var size = new Size(window.Width, window.Height);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var minimum = screen.RenderSize;
            Capture("Jarvis-min");
            foreach (var id in Themes.Select(t => t.Name).Append("Vanguard"))
            {
                ChooseTheme(id);
                var buttons = Visuals<Button>(Find<StackPanel>("Welcome")).ToArray();
                Check(screen.RenderSize == minimum && Find<TextBox>("Address").ActualWidth > 90 &&
                    buttons.Length == 3 && buttons.All(b =>
                    {
                        var p = b.TranslatePoint(new Point(), screen);
                        return p.X >= 0 && p.Y >= 0 && p.X + b.ActualWidth <= minimum.Width &&
                               p.Y + b.ActualHeight <= minimum.Height;
                    }), id + " keeps welcome controls in bounds at minimum size");
            }
            Capture("Vanguard-min");
            window.Width = size.Width;
            window.Height = size.Height;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var definition = File.ReadAllText(path).Replace("\"Radar\"", "\"Image\"");
            File.WriteAllText(path, definition);
            var sample = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            sample.Render(content);
            SavePng(sample, image);
            Call("ReloadThemes");
            window.UpdateLayout();
            Check(Visuals<Image>(panel).Single().Source is BitmapSource { PixelWidth: 32 } &&
                screen.RenderSize == bounds, "Custom local PNG updates in place");
            File.WriteAllText(image, "bad");
            Check(ThemeArtwork.Load(ThemeManager.Current) == null, "Malformed image leaves theme usable");
            File.WriteAllText(path, definition.Replace("\"Image\"", "\"Rain\""));
            Call("ReloadThemes");
            window.UpdateLayout();
            Check(Find<MatrixRain>("BinaryRain").IsVisible && ThemeManager.Current.Appearance.TreeIcons == "Target",
                "Rain works independently of the CLI tree and preset");
        }
        finally
        {
            File.Delete(image);
            File.Delete(path);
            ChooseTheme("Enterprise");
            Call("ReloadThemes");
        }
    }

    private static async Task CheckCustomTheme(string sessions)
    {
        var folder = ((ThemeCatalog)Field(window, "themeCatalog")).UserFolder;
        string path = Path.Combine(folder, "Starlight.json");
        var panes = Panes;
        var layout = panes.Select(p => p.IsVisible).ToArray();
        var sessionsBefore = File.ReadAllBytes(sessions);
        void Reload()
        {
            Find<MenuItem>("ThemeMenu").Items.OfType<MenuItem>().Single(i => Equals(i.Header, "테마 새로 고침"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.UpdateLayout();
        }
        Check(!File.Exists(path), "Isolated custom theme fixture");
        try
        {
            File.WriteAllText(path, CustomTheme);
            Reload();
            ChooseTheme("Starlight");
            Check(ThemeItem("Starlight").IsChecked && !ThemeItem("Matrix").IsChecked &&
                  new ThemeCatalog(folder, folder).Find(ThemeManager.Load(sessions)).Id == "Starlight" &&
                  ((SolidColorBrush)window.FindResource("Teal")).Color == Color.FromRgb(131, 213, 255) &&
                  panes.All(p => ((SolidColorBrush)p.Background).Color == Color.FromRgb(18, 19, 23)),
                  "Custom selection persists separately from its style and colors all panes");
            File.WriteAllText(path, CustomTheme.Replace("#121317", "#191A1B"));
            Reload();
            await CheckRunning(4);
            Check(ThemeItem("Starlight").IsChecked && Panes.SequenceEqual(panes) &&
                  layout.SequenceEqual(panes.Select(p => p.IsVisible)) &&
                  panes.All(p => ((SolidColorBrush)p.Background).Color == Color.FromRgb(25, 26, 27) &&
                                 !(bool)Field(p, "themePending")) &&
                  File.ReadAllBytes(sessions).SequenceEqual(sessionsBefore),
                  "Same-ID reload updates live and hidden panes without changing layout or profiles");
            File.Delete(path);
            Reload();
            Check(ThemeItem("Enterprise").IsChecked, "Removing selected theme restores the default");
        }
        finally
        {
            File.Delete(path);
            ChooseTheme("Enterprise");
        }
    }
}
