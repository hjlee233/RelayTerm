using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RelayTerm;

internal static class ThemeManager
{
    public static UiTheme Current { get; private set; } = null!;
    private static ResourceDictionary? palette;

    // Preferences are independent of imported profiles and their backup/concurrency checks.
    private static string FileName(string sessions) => Path.Combine(Path.GetDirectoryName(sessions)!, "Theme.txt");
    public static string Load(string sessions)
    {
        try
        {
            var file = new FileInfo(FileName(sessions));
            if (file.Exists && file.Length <= 160) return File.ReadAllText(file.FullName).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return nameof(ThemeStyle.Enterprise);
    }

    public static void Save(string sessions, UiTheme theme)
    {
        var path = FileName(sessions);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, theme.Id);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Apply(UiTheme theme)
    {
        var next = new ResourceDictionary();
        foreach (var (key, color) in theme.Colors)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            next[key] = brush;
        }
        var field = TerminalPalette.Hex(theme.Colors["FieldBackground"]);
        SolidColorBrush StarBrush(params string[] candidates)
        {
            var color = candidates.First(value => TerminalPalette.Contrast(value, field) >= 3);
            var brush = new SolidColorBrush(TerminalPalette.Parse(color));
            brush.Freeze();
            return brush;
        }
        next["BookmarkFilled"] = StarBrush("#FFD700", "#805500", "#392800");
        next["BookmarkEmpty"] = StarBrush("#C4C4C4", "#505050", "#1D1D1D");
        var look = theme.Appearance;
        next["UiFont"] = new FontFamily(look.UiFont + ", Malgun Gothic");
        next["TreeFont"] = new FontFamily(look.TreeFont + ", Malgun Gothic");
        next["Round"] = new CornerRadius(look.Round);
        next["ScrollRadius"] = new CornerRadius(look.ScrollRadius);
        next["ScrollCut"] = (double)look.ScrollCut;
        next["Bevel"] = (double)look.Cut;
        next["TitleStripe"] = (double)look.TitleStripe;
        next["BrandName"] = look.Brand;
        next["BrandStyle"] = look.Italic ? FontStyles.Italic : FontStyles.Normal;
        bool branch = look.TreeIcons == "Branch";
        next["CliVisible"] = branch ? Visibility.Visible : Visibility.Collapsed;
        next["GuiVisible"] = branch ? Visibility.Collapsed : Visibility.Visible;
        next["FolderGlyph"] = branch ? "" : "\uE8B7";
        next["LeafGlyph"] = look.TreeIcons switch
        {
            "Branch" => "├─", "Console" => "\uE756", "Target" => "\uE707", _ => "\uE7F4"
        };
        next["NodeFont"] = new FontFamily(branch ? "Consolas" : "Segoe Fluent Icons, Segoe MDL2 Assets");
        var artwork = ThemeArtwork.Load(theme);
        bool rain = look.Welcome == "Rain";
        next["RainVisible"] = rain ? Visibility.Visible : Visibility.Collapsed;
        next["ReactorEnabled"] = look.Welcome == "Reactor" && artwork != null && artwork.Width == artwork.Height;
        next["WelcomeInsets"] = new Thickness(0, 0, rain || artwork != null ? 110 : 0, 0);
        next["ThemeArt"] = artwork;

        Current = theme;
        var layers = Application.Current.Resources.MergedDictionaries;
        if (palette == null || !layers.Contains(palette)) layers.Add(next);
        else layers[layers.IndexOf(palette)] = next;
        palette = next;
    }
}

// Cut two corners without changing WPF layout or hit testing.
public sealed class ThemeBorder : Border
{
    public static readonly DependencyProperty CutProperty = DependencyProperty.Register(nameof(Cut), typeof(double),
        typeof(ThemeBorder), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (Cut <= 0) { base.OnRender(dc); return; }
        double w = ActualWidth, h = ActualHeight, d = Math.Min(Cut, Math.Min(w, h) / 2);
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(new Point(0, 0), true, true);
            g.PolyLineTo([new(w - d, 0), new(w, d), new(w, h), new(d, h), new(0, h - d)], true, false);
        }
        var pen = BorderBrush == null || BorderThickness.Left == 0 ? null : new Pen(BorderBrush, BorderThickness.Left);
        dc.DrawGeometry(Background, pen, path);
        // Tabs use only a top border to indicate focus.
        if (BorderBrush != null && BorderThickness.Left == 0 && BorderThickness.Top > 0)
        {
            dc.PushClip(path);
            dc.DrawRectangle(BorderBrush, null, new Rect(0, 0, w, BorderThickness.Top));
            dc.Pop();
        }
    }
}

public partial class MainWindow
{
    private DrawingImage ThemeIcon()
    {
        // Assign a fresh image so WPF also replaces both native window icons.
        var icon = ((DrawingImage)FindResource("BaseIcon")).Clone();
        var layers = ((DrawingGroup)icon.Drawing).Children;
        ((GeometryDrawing)layers[0]).Brush = ThemeBrush("AccentFill");
        ((GeometryDrawing)layers[1]).Brush = ThemeBrush("OnAccent");
        var path = ThemeManager.Current.Appearance.Mark switch
        {
            "Aim" => "M 4,5 H 13 V 8 H 7 V 13 H 4 Z M 19,5 H 28 V 13 H 25 V 8 H 19 Z M 4,19 H 7 V 24 H 13 V 27 H 4 Z M 25,19 H 28 V 27 H 19 V 24 H 25 Z M 13,13 H 19 V 19 H 13 Z",
            "Bolt" => "M 17,3 H 25 L 18,13 H 25 L 9,29 13,18 H 6 Z",
            "Code" => "M 11,7 L 14,10 8,16 14,22 11,25 2,16 Z M 21,7 L 30,16 21,25 18,22 24,16 18,10 Z",
            _ => null
        };
        if (path != null) ((GeometryDrawing)layers[1]).Geometry = Geometry.Parse(path);
        icon.Freeze();
        return icon;
    }

    private ThemeCatalog themeCatalog;

    private ThemeCatalog ReadThemes()
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "Themes");
        string user = store.Portable ? bundled : Path.Combine(Path.GetDirectoryName(store.FilePath)!, "Themes");
        return new ThemeCatalog(bundled, user);
    }

    private void BuildThemeMenu()
    {
        ThemeMenu.Items.Clear();
        foreach (var theme in themeCatalog.Themes)
        {
            var item = new MenuItem
            {
                Header = theme.Name.Replace("_", "__"),
                IsCheckable = true,
                Tag = theme,
                ToolTip = theme.Id + ".json"
            };
            item.Click += (_, _) => SetTheme(theme);
            ThemeMenu.Items.Add(item);
        }
        ThemeMenu.Items.Add(new Separator());
        var folder = new MenuItem { Header = "테마 폴더 열기", ToolTip = themeCatalog.UserFolder };
        folder.Click += (_, _) => OpenThemeFolder();
        ThemeMenu.Items.Add(folder);
        var reload = new MenuItem { Header = "테마 새로 고침" };
        reload.Click += (_, _) => ReloadThemes();
        ThemeMenu.Items.Add(reload);
    }

    private void OpenThemeFolder()
    {
        try
        {
            Directory.CreateDirectory(themeCatalog.UserFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(themeCatalog.UserFolder)
                { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Alert($"테마 폴더를 열 수 없습니다.\n{ex.Message}");
        }
    }

    private void ReloadThemes()
    {
        themeCatalog = ReadThemes();
        BuildThemeMenu();
        ApplyTheme(themeCatalog.Find(ThemeManager.Current.Id));
        var errors = themeCatalog.Errors.ToList();
        if (ImageError() is { } error) errors.Insert(0, error);
        if (errors.Count > 0)
            Alert($"테마 오류 {errors.Count}건 (최대 5건 표시)\n" + string.Join("\n", errors.Take(5)));
    }

    private void MarkTheme()
    {
        Icon = ThemeIcon();
        foreach (var item in ThemeMenu.Items.OfType<MenuItem>())
            if (item.Tag is UiTheme theme) item.IsChecked = theme.Id == ThemeManager.Current.Id;
        var current = ThemeManager.Current;
        if (current.Appearance.Welcome == "Rain") BinaryRain.SetText(MatrixText.Load(store.FilePath), current.Colors);
    }

    private string? ImageError() =>
        ThemeManager.Current.ImagePath is { } path && TryFindResource("ThemeArt") == null
            ? $"{Path.GetFileName(path)} 그림을 읽지 못했습니다. 4 MB 이하, 가로·세로 각각 2048 px 이하의 PNG를 확인하세요."
            : null;

    private void SetTheme(UiTheme theme)
    {
        ApplyTheme(theme);
        if (ImageError() is { } error) Alert(error);
        try { ThemeManager.Save(store.FilePath, theme); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Alert($"테마를 적용했지만 다음 실행을 위해 저장하지 못했습니다.\n{ex.Message}");
        }
    }

    private void ApplyTheme(UiTheme theme)
    {
        CancelTabDrag();
        ThemeManager.Apply(theme);
        MarkTheme();
        foreach (var tab in tabs) tab.Terminal.ApplyTheme(theme);
        UpdateUi();
    }

    private Brush ThemeBrush(string key) => (Brush)FindResource(key);
}
