using System.IO;
using System.Windows;
using System.Windows.Media;

namespace RelayTerm;

internal static class TerminalFonts
{
    private static readonly Lazy<Dictionary<string, FontFamily>> Installed = new(() =>
        Fonts.SystemFontFamilies.Where(f => f.Source.Length is > 0 and <= 100 &&
            f.Source.IndexOfAny([':', '/', '\\', '#', ',']) < 0 && !f.Source.Any(char.IsControl))
            .DistinctBy(f => f.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(f => f.Source, StringComparer.OrdinalIgnoreCase));
    private static readonly Lazy<HashSet<string>> Mono = new(() => Installed.Value
        .Where(pair => FixedWidth(pair.Value)).Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static bool FixedWidth(FontFamily family)
    {
        try
        {
            if (!new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
                .TryGetGlyphTypeface(out var face)) return false;
            double? width = null;
            foreach (char c in "iW0m .1")
            {
                if (!face.CharacterToGlyphMap.TryGetValue(c, out var index) || index == 0) return false;
                var advance = face.AdvanceWidths[index];
                width ??= advance;
                if (Math.Abs(advance - width.Value) > 0.001) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        { return false; }
    }

    internal static IEnumerable<string> Names(bool mono) =>
        Installed.Value.Keys.Where(n => !mono || Mono.Value.Contains(n)).Order(StringComparer.CurrentCultureIgnoreCase);

    internal static bool IsProportional(string? name) =>
        name != null && Installed.Value.ContainsKey(name) && !Mono.Value.Contains(name);

    internal static string Resolve(string name) => Installed.Value.TryGetValue(name, out var font) ? font.Source :
        Installed.Value.ContainsKey("Cascadia Mono") ? "Cascadia Mono" : "Consolas";
}

public partial class MainWindow
{
    private void ApplyAppearance(Tab tab)
    {
        var style = store.Appearance.Resolve(tab.StoredProfile);
        tab.Terminal.Configure(style, store.Appearance.Palette(style));
        tab.Marker.Background = style.Accent is null or TerminalStyle.NoAccent
            ? null : new SolidColorBrush(TerminalPalette.Parse(style.Accent));
        tab.Marker.Visibility = Shown(tab.Marker.Background != null);
        tab.PaneMarker.Background = tab.Marker.Background;
    }

    private void RefreshAppearance()
    {
        foreach (var tab in tabs) ApplyAppearance(tab);
        UpdateUi();
    }

    private void Customize(object sender, RoutedEventArgs e) => CustomizeTargets([]);

    private void CustomizeTargets(object[] targets)
    {
        string[] keys = targets.Length == 0 ? [""] : targets.Select(SessionStore.TreeKeyOf).ToArray();
        string folder = targets.Length == 0 ? "" : SessionDrop.ParentOf(targets[0]);
        string scope = targets.Length switch
        {
            0 => "전체 터미널",
            > 1 => $"선택한 세션 {targets.Length}개",
            _ => (targets[0] is string ? "폴더  ·  " : "세션  ·  ") + keys[0].TrimEnd('\\')
        };
        new AppearanceDialog(this, store.Appearance, keys, folder, scope, book =>
        {
            store.SaveAppearance(book, batch: keys.Length > 1);
            RefreshAppearance();
            Status.Text = $"{scope} 꾸미기 설정을 저장했습니다.";
        }).ShowDialog();
    }
}
