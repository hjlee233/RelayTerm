using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RelayTerm;

internal enum UiTheme { Enterprise, Cyberpunk, Matrix }

internal static class ThemeManager
{
    public static UiTheme Current { get; private set; }
    private static ResourceDictionary? palette;

    // Preferences are independent of imported profiles and their backup/concurrency checks.
    private static string FileName(string sessions) => Path.Combine(Path.GetDirectoryName(sessions)!, "Theme.txt");
    public static UiTheme Load(string sessions)
    {
        try
        {
            var file = new FileInfo(FileName(sessions));
            if (file.Exists && file.Length <= 64 &&
                Enum.TryParse<UiTheme>(File.ReadAllText(file.FullName).Trim(), out var theme) && Enum.IsDefined(theme))
                return theme;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return UiTheme.Enterprise;
    }

    public static void Save(string sessions, UiTheme theme)
    {
        var path = FileName(sessions);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, theme.ToString());
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Apply(UiTheme theme)
    {
        var next = new ResourceDictionary();
        string Pick(string business, string neon, string green) => theme switch
        {
            UiTheme.Cyberpunk => neon, UiTheme.Matrix => green, _ => business
        };
        void Paint(string key, string business, string neon, string green)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + Pick(business, neon, green)));
            brush.Freeze();
            next[key] = brush;
        }
        //                      Enterprise Cyberpunk Matrix
        Paint("Ink",             "202936", "E2E6FC", "8AF4A6");
        Paint("Mute",            "53647A", "AAAAC8", "61BF7C");
        Paint("Line",            "C2CCD6", "47445F", "266C3D");
        Paint("ScrollGrip",      "8597AD", "7974A5", "359C5C");
        Paint("ScrollHover",     "4979A9", "49F8FB", "63E68B");
        Paint("ScrollDrag",      "145DA9", "F5F337", "A3FFB3");
        Paint("Teal",            "145DA9", "F5F337", "A3FFB3");
        Paint("OnAccent",        "FFFFFF", "111122", "041909");
        Paint("Surface",         "FFFFFF", "121123", "03110B");
        Paint("Panel",           "F1F4F8", "19182A", "031008");
        Paint("FieldBackground", "FFFFFF", "0A0A18", "020B05");
        Paint("Hover",           "E0EDFA", "343257", "0D3822");
        Paint("Selection",       "CFE5FF", "F5F337", "A3FFB3");
        Paint("SelectedInk",     "0E4587", "13101C", "001108");
        Paint("Danger",          "B32925", "FF8399", "FFAB89");
        Paint("Notice",          "FFF2DB", "3B2738", "103723");
        Paint("NoticeInk",       "874311", "FFDB9A", "C6FFAC");
        Paint("TitleBar",        "1D395D", "100E1D", "020D08");
        Paint("TitleInk",        "F0F5FB", "E2E6FC", "86F9A1");
        Paint("Brand",           "1D395D", "F5F337", "020D08");
        Paint("BrandInk",        "FFFFFF", "111122", "A3FFB3");
        Paint("PaneHead",        "E2E8F0", "211F35", "072815");
        Paint("Signal",          "55DBB1", "49F8FB", "73FB97");
        Paint("Folder",          "AB6B05", "F5F337", "A3FFB3");
        Paint("Link",            "1766AE", "49F8FB", "6AF78E");
        Paint("Footer",          "1D4777", "1C1933", "062513");
        Paint("FooterInk",       "F4F8FE", "67F6FD", "91F6AB");
        Paint("TerminalBackground","111923","0C0B19","010804");
        Paint("TabStrip",        "243143", "19172D", "04190D");
        Paint("TabIdle",         "2C3B4D", "1E1D35", "04190D");
        Paint("TabVisible",      "344961", "363056", "0F4225");
        Paint("TabActive",       "111923", "F5F337", "A3FFB3");
        Paint("TabInk",          "CFDCEB", "CDCBE7", "79EB90");
        Paint("TabSelectedInk",  "FFFFFF", "111122", "001108");
        Paint("TerminalAccent",  "69B9FF", "F5F337", "A3FFB3");
        Paint("TerminalInk",     "F5F7FB", "E6E1F8", "BCFFB1");
        Paint("TerminalLine",    "455875", "554B75", "226438");
        Paint("TerminalError",   "FF828A", "FF497F", "FFAB89");
        next["UiFont"] = new FontFamily(Pick("Segoe UI", "Bahnschrift", "Consolas") + ", Malgun Gothic");
        next["TreeFont"] = new FontFamily(Pick("Segoe UI", "Consolas", "Consolas") + ", Malgun Gothic");
        next["Round"] = new CornerRadius(theme == UiTheme.Enterprise ? 2 : 0);
        next["ScrollRadius"] = new CornerRadius(theme == UiTheme.Enterprise ? 5 : 0);
        next["ScrollCut"] = theme == UiTheme.Cyberpunk ? 2.0 : 0.0;
        next["Bevel"] = theme == UiTheme.Cyberpunk ? 6.0 : 0.0;
        next["BrandName"] = Pick("RelayTerm", "RELAYTERM  //", "RELAYTERM");
        next["BrandStyle"] = theme == UiTheme.Cyberpunk ? FontStyles.Italic : FontStyles.Normal;
        next["CliVisible"] = theme == UiTheme.Matrix ? Visibility.Visible : Visibility.Collapsed;
        next["GuiVisible"] = theme == UiTheme.Matrix ? Visibility.Collapsed : Visibility.Visible;
        next["FolderGlyph"] = Pick("\uE8B7", "\uE8B7", "");
        next["LeafGlyph"] = Pick("\uE7F4", "\uE756", "├─");
        next["NodeFont"] = new FontFamily(theme == UiTheme.Matrix ? "Consolas" : "Segoe Fluent Icons, Segoe MDL2 Assets");
        next["WelcomeInsets"] = new Thickness(0,0,theme == UiTheme.Enterprise ? 0 : 110,0);
        next["ThemeArt"] = theme == UiTheme.Cyberpunk
            ? new BitmapImage(new Uri("pack://application:,,,/RelayTerm;component/Artwork/Cyberpunk.png"))
            : null;

        Current = theme;
        var layers = Application.Current.Resources.MergedDictionaries;
        if (palette == null || !layers.Contains(palette)) layers.Add(next);
        else layers[layers.IndexOf(palette)] = next;
        palette = next;
    }
}

// Keep normal WPF content layout and hit testing while cutting two corners in the neon theme.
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
    }
}

public partial class MainWindow
{
    private DrawingImage ThemeIcon()
    {
        // Assign a fresh image so WPF also replaces both native window icons.
        var icon = ((DrawingImage)FindResource("BaseIcon")).Clone();
        var layers = ((DrawingGroup)icon.Drawing).Children;
        ((GeometryDrawing)layers[0]).Brush = ThemeBrush("Teal");
        ((GeometryDrawing)layers[1]).Brush = ThemeBrush("OnAccent");
        icon.Freeze();
        return icon;
    }

    private void MarkTheme()
    {
        Icon = ThemeIcon();
        ThemeEnterprise.IsChecked = ThemeManager.Current == UiTheme.Enterprise;
        ThemeCyberpunk.IsChecked = ThemeManager.Current == UiTheme.Cyberpunk;
        ThemeMatrix.IsChecked = ThemeManager.Current == UiTheme.Matrix;
        MatrixReset.IsEnabled = File.Exists(MatrixText.FileName(store.FilePath));
        if (ThemeMatrix.IsChecked) BinaryRain.SetText(MatrixText.Load(store.FilePath));
    }

    private void ChooseTheme(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string id } || !Enum.TryParse<UiTheme>(id, out var theme)) return;
        SetTheme(theme);
    }

    private void SetTheme(UiTheme theme)
    {
        CancelTabDrag();
        ThemeManager.Apply(theme);
        MarkTheme();
        foreach (var tab in tabs) tab.Terminal.ApplyTheme(theme);
        UpdateUi();
        try { ThemeManager.Save(store.FilePath, theme); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Alert($"테마를 적용했지만 다음 실행을 위해 저장하지 못했습니다.\n{ex.Message}");
        }
    }

    private void ImportMatrixText(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "매트릭스 배경 문구 선택 (UTF-8 TXT, 최대 1 MB)",
            Filter = "텍스트 파일 (*.txt)|*.txt",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) == true) ChangeMatrixText(picker.FileName);
    }

    private void ResetMatrixText(object sender, RoutedEventArgs e) => ChangeMatrixText(null);

    private void ChangeMatrixText(string? source)
    {
        try
        {
            if (source == null) MatrixText.Reset(store.FilePath);
            else MatrixText.Import(store.FilePath, source);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Alert($"배경 문구를 변경하지 못했습니다.\n{ex.Message}");
            return;
        }
        SetTheme(UiTheme.Matrix);
        Status.Text = source == null ? "매트릭스 기본 문구를 복원했습니다." :
            "매트릭스 배경 문구를 저장했습니다. 열린 탭이 없을 때 시작 화면에 표시됩니다.";
    }

    private Brush ThemeBrush(string key) => (Brush)FindResource(key);
}
