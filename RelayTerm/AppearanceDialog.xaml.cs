using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace RelayTerm;

internal partial class AppearanceDialog : Window
{
    private const string Keep = "변경 안 함", ParentValue = "상위 설정 따르기", Direct = "직접 지정";
    private readonly string[] keys;
    private readonly string folder;
    private readonly Action<AppearanceBook>? save;
    private readonly AppearanceBook draft;
    private readonly TerminalPalette theme;
    private readonly List<Border> chips = [];
    private TerminalPalette? custom;
    private bool loading = true;
    private bool Global => keys[0] == "";
    private bool Batch => keys.Length > 1;
    internal AppearanceBook Result { get; private set; }
    private static readonly string[] shapes = ["세로 막대", "블록", "밑줄"];
    private static readonly string[] cursors = ["Bar", "Block", "Underline"];

    internal static string Describe(TerminalStyle s) => s == new TerminalStyle() ? "상위 폴더의 설정을 따릅니다." :
        string.Join("   ·   ", new[] { s.Font, s.Size?.ToString(), s.Custom != null ? Direct : s.Scheme,
            s.Cursor == null ? null : shapes[Array.IndexOf(cursors, s.Cursor)],
            s.Blink == null ? null : s.Blink.Value ? "깜빡임 켜기" : "깜빡임 끄기",
            s.Accent == TerminalStyle.NoAccent ? "강조색 없음" : s.Accent }.Where(x => x != null));

    internal AppearanceDialog(Window owner, AppearanceBook source, string[] keys, string folder,
        string scope, Action<AppearanceBook>? save)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        this.keys = keys;
        this.folder = folder;
        this.save = save;
        draft = source.Copy();
        Result = source;
        var current = ThemeManager.Current;
        string Hex(string token) => TerminalPalette.Hex(current.Colors[token]);
        theme = new(Hex("TerminalForeground"), Hex("TerminalBackground"), Hex("TerminalSelection"),
            current.Ansi.Select(TerminalPalette.Hex).ToArray());
        Scope.Text = scope;
        Scope.ToolTip = scope;
        Hint.Text = Global ? "별도 설정이 없는 SSH 세션과 PowerShell, CMD에 적용합니다." :
            Batch ? "지정한 항목만 바꿉니다. 미리보기는 첫 번째 세션 기준입니다." :
            keys[0].EndsWith('\\') ? "이 폴더와 하위 폴더의 세션에 적용합니다. 개별 설정은 유지됩니다." :
            "따로 지정하지 않은 항목은 상위 폴더 또는 전체 터미널 설정을 따릅니다.";
        if (save == null) Apply.Visibility = Visibility.Collapsed;
        Reset.Content = Global ? "기본값 복원" : "상위 설정 따르기";

        foreach (var label in new[] { "글자", "배경", "선택 영역" }) AddSwatch(label, true);
        foreach (string prefix in new[] { "일반", "밝은" })
            foreach (string label in new[] { "검정", "빨강", "초록", "노랑", "파랑", "자홍", "청록", "흰색" })
                AddSwatch(prefix + " " + label, false);

        InitializePalette();
        LoadValues(Batch ? null : draft.Get(keys[0]));
        foreach (var combo in new[] { Face, PointSize, Shape, Blink, AccentChoice, Schemes })
            combo.SelectionChanged += (_, e) =>
            {
                if (loading) return;
                if (combo == Schemes)
                {
                    if (Schemes.SelectedItem is not string name) return;
                    if (e.RemovedItems.Count > 0) Remember((string)e.RemovedItems[0]!);
                    PresetName.Text = draft.Presets.ContainsKey(name) ? name : "";
                    StartPalette();
                }
                Preview();
            };
        Mono.Click += (_, _) =>
        {
            loading = true;
            var selected = (string)Face.SelectedItem;
            if (Mono.IsChecked == true && TerminalFonts.IsProportional(selected))
                selected = Global ? TerminalStyle.Default.Font! : Batch ? Keep : ParentValue;
            FillFonts(selected);
            loading = false;
            Preview();
        };
    }

    private void Fill(ComboBox box, IEnumerable<string> values, string? value)
    {
        var choices = new List<string>();
        if (Batch) choices.Add(Keep);
        if (!Global) choices.Add(ParentValue);
        choices.AddRange(values);
        if (value != null && !choices.Contains(value)) choices.Add(value);
        box.ItemsSource = choices;
        box.SelectedItem = value ?? ParentValue;
    }

    private void FillFonts(string? value) => Fill(Face, TerminalFonts.Names(Mono.IsChecked == true), value);

    private void FillSchemes(string? selected)
    {
        var names = new List<string> { TerminalPalette.Theme };
        names.AddRange(TerminalPalette.BuiltIns.Keys);
        names.AddRange(draft.Presets.Keys.Order(StringComparer.CurrentCultureIgnoreCase));
        if (custom != null) names.Add(Direct);
        Fill(Schemes, names, selected);
    }

    private void LoadValues(TerminalStyle? style)
    {
        loading = true;
        bool keep = style == null;
        style ??= new();
        if (Global) style = style.Over(TerminalStyle.Default);
        custom = style.Custom;
        if (TerminalFonts.IsProportional(style.Font)) Mono.IsChecked = false;
        FillFonts(keep ? Keep : style.Font);
        Fill(PointSize, Enumerable.Range(8,29).Select(i => i.ToString()), keep ? Keep : style.Size?.ToString());
        Fill(Shape, shapes, keep ? Keep : style.Cursor == null ? null : shapes[Array.IndexOf(cursors, style.Cursor)]);
        Fill(Blink, ["끄기", "켜기"], keep ? Keep : style.Blink == null ? null : style.Blink.Value ? "켜기" : "끄기");
        Fill(AccentChoice, ["없음"], keep ? Keep : style.Accent == TerminalStyle.NoAccent ? "없음" : style.Accent);
        FillSchemes(keep ? Keep : custom != null ? Direct : style.Scheme);
        PresetName.Text = style.Scheme != null && draft.Presets.ContainsKey(style.Scheme) ? style.Scheme : "";
        loading = false;
        ClearHistory();
        StartPalette();
        Preview();
    }

    private TerminalStyle Read(string key)
    {
        var previous = draft.Get(key);
        static string? Choice(ComboBox box) => box.SelectedItem is string v && v != ParentValue ? v : null;
        string? font = Choice(Face), size = Choice(PointSize), shape = Choice(Shape), blink = Choice(Blink),
            scheme = Choice(Schemes), accent = Choice(AccentChoice);
        return new TerminalStyle(
            font == Keep ? previous.Font : font,
            size == Keep ? previous.Size : size == null ? null : int.Parse(size),
            scheme == Keep ? previous.Scheme : scheme == Direct ? null : scheme,
            scheme == Keep ? previous.Custom : scheme == Direct ? custom : null,
            shape == Keep ? previous.Cursor : shape == null ? null : cursors[Array.IndexOf(shapes, shape)],
            blink == Keep ? previous.Blink : blink == null ? null : blink == "켜기",
            accent == Keep ? previous.Accent : accent == "없음" ? TerminalStyle.NoAccent : accent);
    }

    private TerminalStyle Effective() => Read(keys[0]).Over(Global ? TerminalStyle.Default : draft.Inherited(folder));
    private TerminalPalette Colors() => draft.Palette(Effective()) ?? theme;
    private static SolidColorBrush BrushOf(string value) => new(TerminalPalette.Parse(value));

    private void Preview()
    {
        Error.Visibility = Visibility.Collapsed;
        var style = Effective();
        var p = draft.Palette(style) ?? theme;
        var accent = style.Accent == TerminalStyle.NoAccent ? null : BrushOf(style.Accent!);
        AccentChip.Background = accent;
        PreviewFrame.BorderThickness = accent != null && !PaletteTab.IsSelected ? new Thickness(4,0,0,0) : new Thickness(0);
        PreviewFrame.BorderBrush = accent;
        string font = TerminalFonts.Resolve(style.Font!);
        int size = style.Size!.Value;
        FontHint.Text = font != style.Font ? $"‘{style.Font}’ 글꼴이 없어 {font} 글꼴로 표시합니다." :
            TerminalFonts.IsProportional(font) ? "글자 폭이 다르면 표와 기호가 어긋날 수 있습니다. 고정폭 글꼴을 권장합니다." :
            "Ctrl + 0을 누르면 이 터미널의 기본 크기로 돌아갑니다.";
        PreviewInfo.Text = PaletteTab.IsSelected ? "글자나 배경을 눌러 편집" : $"{font}   ·   {size}   ·   {style.Scheme ?? Direct}";
        TextElement.SetFontFamily(Sample, new FontFamily(font + ", Malgun Gothic"));
        TextElement.SetFontSize(Sample, size * 96d / 72);
        PaintPalette(p);
        Caret.Height = style.Cursor == "Underline" ? 2 : size * 1.32;
        Caret.Width = style.Cursor == "Bar" ? 2 : size * .8;
        Caret.BeginAnimation(OpacityProperty, style.Blink == true && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(540)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);
    }

    private void PickAccent(object sender, RoutedEventArgs e)
    {
        var picker = new ColorPicker(this, "탭 및 분할 화면 강조색",
            AccentChip.Background is SolidColorBrush c ? TerminalPalette.Hex(c.Color) : "#4698FF");
        if (picker.ShowDialog() == true)
        {
            loading = true;
            Fill(AccentChoice, ["없음"], picker.Value);
            loading = false;
            Preview();
        }
    }

    private void SetCustom(TerminalPalette palette)
    {
        custom = palette;
        if (Schemes.SelectedItem as string != Direct)
        {
            loading = true;
            FillSchemes(Direct);
            loading = false;
        }
        Error.Visibility = Visibility.Collapsed;
        PaintPalette(palette);
    }

    private void ShowError(string text)
    {
        Error.Text = text;
        Error.Visibility = Visibility.Visible;
    }

    private void TryEdit(Action action)
    {
        try { action(); }
        catch (Exception ex) when (MainWindow.IsSettingsError(ex)) { ShowError(ex.Message); }
    }

    private bool Confirm(string message) => MessageBox.Show(this, message, "터미널 색상표",
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void StorePreset(object sender, RoutedEventArgs e) => TryEdit(() =>
    {
        var palette = Colors();
        palette.Validate();
        string name = AppearanceBook.CheckName(PresetName.Text.Trim());
        if (draft.Presets.ContainsKey(name))
        {
            name = draft.Presets.Keys.First(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            if (!Confirm($"‘{name}’ 색상표를 사용하는 다른 세션에도 변경 내용이 반영됩니다. 덮어쓸까요?")) return;
        }
        else if (draft.Presets.Count >= 100) throw new ArgumentException("사용자 색상표는 최대 100개까지 저장할 수 있습니다.");
        ClearHistory();
        draft.Presets[name] = palette;
        loading = true;
        custom = null;
        FillSchemes(name);
        PresetName.Text = name;
        loading = false;
        StartPalette();
        Preview();
    });

    private void DeletePreset(object sender, RoutedEventArgs e)
    {
        if (Schemes.SelectedItem is not string name || !draft.Presets.TryGetValue(name, out var p) ||
            !Confirm($"‘{name}’ 색상표를 삭제할까요? 사용 중인 색상은 직접 지정 값으로 유지됩니다.")) return;
        foreach (var (key, style) in draft.Styles.ToArray())
            if (string.Equals(style.Scheme, name, StringComparison.OrdinalIgnoreCase))
                draft.Set(key, style with { Scheme = null, Custom = p });
        ClearHistory();
        draft.Presets.Remove(name);
        PresetName.Clear();
        StartPalette(p);
        SetCustom(p);
    }

    private const string Filter = "RelayTerm 색상표 (*.json)|*.json";
    private void Import(object sender, RoutedEventArgs e) => TryEdit(() =>
    {
        var open = new OpenFileDialog { Filter = Filter, Title = "RelayTerm 색상표 가져오기" };
        if (open.ShowDialog(this) != true) return;
        var p = TerminalPalette.Import(open.FileName);
        Remember();
        StartPalette(p);
        SetCustom(p);
        ShowPresets(true);
        PresetName.Text = Path.GetFileNameWithoutExtension(open.FileName);
    });

    private void Export(object sender, RoutedEventArgs e) => TryEdit(() =>
    {
        var colors = Colors();
        colors.Validate();
        var file = new SaveFileDialog { Filter = Filter, FileName = "RelayTerm-colors.json", Title = "색상표 내보내기" };
        if (file.ShowDialog(this) == true)
            File.WriteAllText(file.FileName, JsonSerializer.Serialize(colors, new JsonSerializerOptions { WriteIndented = true }));
    });

    private void Restore(object sender, RoutedEventArgs e) => LoadValues(new TerminalStyle());

    private void Save(object sender, RoutedEventArgs e) => TryEdit(() =>
    {
        var book = draft.Copy();
        foreach (string key in keys)
        {
            var style = Read(key);
            style.Validate();
            book.Set(key, Global && style == TerminalStyle.Default ? new TerminalStyle() : style);
        }
        save?.Invoke(book);
        Result = book;
        if (sender == Accept) DialogResult = true;
        else
        {
            foreach (var key in keys) draft.Set(key, book.Get(key));
            Error.Visibility = Visibility.Collapsed;
        }
    });
}
