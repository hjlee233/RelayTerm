using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace RelayTerm;

internal sealed record TerminalPalette(string Foreground, string Background, string Selection, string[] Ansi)
{
    internal static Color Parse(string value)
    {
        if (value is not { Length: 7 } || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            throw new ArgumentException("색상은 #RRGGBB 형식으로 입력하세요.");
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    internal static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    internal static double Contrast(string foreground, string background)
    {
        static double Light(Color c) => .2126 * c.ScR + .7152 * c.ScG + .0722 * c.ScB + .05;
        double a = Light(Parse(foreground)), b = Light(Parse(background));
        return Math.Max(a, b) / Math.Min(a, b);
    }

    internal void Validate()
    {
        Parse(Foreground);
        Parse(Background);
        Parse(Selection);
        if (Ansi is not { Length: 16 }) throw new ArgumentException("ANSI 색상은 16개가 필요합니다.");
        foreach (var color in Ansi) Parse(color);
    }

    // Slots 0–2 are the default text, background and selection, followed by the ANSI table.
    internal string At(int slot) => slot switch
    {
        0 => Foreground, 1 => Background, 2 => Selection, _ => Ansi[slot - 3]
    };

    internal TerminalPalette Replace(int slot, string value)
    {
        if (slot == 0) return this with { Foreground = value };
        if (slot == 1) return this with { Background = value };
        if (slot == 2) return this with { Selection = value };
        string[] table = [.. Ansi];
        table[slot - 3] = value;
        return this with { Ansi = table };
    }

    internal string Against(int slot) => slot is 1 or 2 ? Foreground : Background;
    internal bool Readable(int slot) => Contrast(At(slot), Against(slot)) >= 4.5;

    internal (string Name, string Hex)[] Suggestions(int slot)
    {
        string other = Against(slot);
        bool dark = Contrast("#000000", other) >= Contrast("#FFFFFF", other);
        (string Name, string Hex)[] options = dark
            ? [("짙은 남색", "#152664"), ("짙은 녹색", "#08402B"), ("먹색", "#151A20")]
            : [("하늘색", "#B3D7FF"), ("연한 민트", "#C1F5E2"), ("흰색", "#FFFFFF")];
        if (slot >= 3)
        {
            string[] names = ["검정", "빨강", "초록", "노랑", "파랑", "자홍", "청록", "흰색"];
            options[0] = (names[(slot - 3) % 8] + " 계열", BuiltIns["RelayTerm Classic"].At(slot));
        }
        // Move each candidate towards the higher-contrast endpoint until it is readable.
        for (int i = 0; i < options.Length; i++)
        {
            var start = Parse(options[i].Hex);
            for (int step = 1; step <= 50 && Contrast(options[i].Hex, other) < 4.5; step++)
            {
                byte Mix(byte channel) => (byte)Math.Round(channel + ((dark ? 0 : 255) - channel) * step / 50d);
                options[i].Hex = Hex(Color.FromRgb(Mix(start.R), Mix(start.G), Mix(start.B)));
            }
        }
        return options;
    }

    internal TerminalPalette CorrectPreview(IEnumerable<int> slots)
    {
        // Keep the background fixed. Selection must be checked against the corrected foreground.
        var result = this;
        foreach (int slot in slots.Append(0).Distinct().Order())
            if (slot != 1 && !result.Readable(slot))
                result = result.Replace(slot, result.Suggestions(slot)[0].Hex);
        return result;
    }

    internal static TerminalPalette Import(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 32768) throw new InvalidDataException("색상표 파일은 32KB 이하만 지원합니다.");
        var palette = JsonSerializer.Deserialize<TerminalPalette>(stream,
            new JsonSerializerOptions { AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
            ?? throw new InvalidDataException("색상표가 비어 있습니다.");
        palette.Validate();
        return palette;
    }

    internal const string Theme = "현재 테마 따르기";
    private static TerminalPalette Make(string colors)
    {
        string[] values = colors.Split(' ').Select(c => "#" + c).ToArray();
        return new(values[0], values[1], values[2], values[3..]);
    }

    internal static readonly IReadOnlyDictionary<string, TerminalPalette> BuiltIns =
        new Dictionary<string, TerminalPalette>(StringComparer.OrdinalIgnoreCase)
        {
            ["RelayTerm Classic"] = Make("D7E0EC 111923 345978 354252 F06F7D 79CD9C F0C578 74A7EB C19AE9 69CFD0 DCE2E8 889CAF FF9584 88E8B8 FFE294 95CAFF DEB1FF 90EBF3 FFFFFF"),
            ["Pure Black"] = Make("FFFFFF 000000 334F79 282828 CD3131 0DBC79 E5E510 2472C8 BC3FBC 11A8CD E5E5E5 808080 F14C4C 23D18B F5F543 3B8EEA D670D6 29B8DB FFFFFF"),
            ["Matrix Green"] = Make("00FF41 001008 164D28 124424 FF706A 25CC53 CADC50 52B8A0 AD99DD 39C9AD AEDDBB 609B74 FF9A85 00FF41 EDFF89 7BFFD9 E2C2FF 8DFFF3 E2FFEF"),
            ["Amber"] = Make("FFB000 160F00 573407 4B381B F56739 C4BD57 E6A944 AE9276 D3896B CBAB7D EAC08A 9E8051 FF9262 EAE993 FFC04B E7C3A0 FFA176 FBD399 FFF0C2"),
            ["Ocean Blue"] = Make("B8E5FF 071A2B 174A6B 284963 FA7A90 4FD6AD FFD179 489BF4 AD9AF9 29D4E5 C4E0F8 6589AB FF9BB6 90FFCD FFE4A1 86CAFF D6B8FF 92FAFF F3FDFF"),
            ["Solarized Dark"] = Make("839496 002B36 074754 073642 DC322F 859900 B58900 268BD2 D33682 2AA198 EEE8D5 586E75 CB4B16 93A1A1 657B83 839496 6C71C4 93A1A1 FDF6E3"),
            ["Dracula"] = Make("F8F8F2 282A36 44475A 21222C FF5555 50FA7B F1FA8C BD93F9 FF79C6 8BE9FD F8F8F2 6272A4 FF6E6E 69FF94 FFFFA5 D6ACFF FF92DF A4FFFF FFFFFF"),
            ["Nord"] = Make("D8DEE9 2E3440 4C566A 3B4252 BF616A A3BE8C EBCB8B 81A1C1 B48EAD 88C0D0 E5E9F0 4C566A D57780 B6D9A3 F9D8A0 94BCE5 D1A3CB 8FBCBB ECEFF4"),
            ["Light"] = Make("202124 FFFFFF B3D7FF 24292F B4232E 116D35 806000 0550AE 7942A6 096A75 687480 57606A CF222E 1A7F37 9A6700 0969DA 8250DF 1B7C83 8C959F")
        };
}

// Keep the unrounded components during a drag, including the hue at zero saturation.
internal readonly record struct Hsv(double Hue, double Saturation, double Brightness)
{
    internal static Hsv From(Color color)
    {
        double r = color.R, g = color.G, b = color.B;
        double max = Math.Max(r, Math.Max(g, b)), delta = max - Math.Min(r, Math.Min(g, b));
        double h = delta == 0 ? 0 : max == r ? (g - b) / delta :
            max == g ? 2 + (b - r) / delta : 4 + (r - g) / delta;
        return new((h * 60 + 360) % 360, max == 0 ? 0 : delta / max, max / 255);
    }

    internal Color Rgb()
    {
        var (h, s, v) = this;
        byte Channel(int n)
        {
            double k = (n + h / 60) % 6;
            double intensity = v * (1 - s * Math.Clamp(Math.Min(k, 4 - k), 0, 1));
            return (byte)Math.Round(255 * Math.Clamp(intensity, 0, 1));
        }
        return Color.FromRgb(Channel(5), Channel(3), Channel(1));
    }
}

// Null fields inherit independently. An explicit theme or "none" overrides a parent choice.
internal sealed record TerminalStyle(string? Font = null, int? Size = null, string? Scheme = null,
    TerminalPalette? Custom = null, string? Cursor = null, bool? Blink = null, string? Accent = null)
{
    internal const string NoAccent = "none";
    internal static readonly TerminalStyle Default = new("Cascadia Mono", 12, TerminalPalette.Theme, null, "Bar", false, NoAccent);

    internal TerminalStyle Over(TerminalStyle parent) => new(Font ?? parent.Font, Size ?? parent.Size,
        Custom != null ? null : Scheme ?? parent.Scheme,
        Scheme != null ? null : Custom ?? parent.Custom, Cursor ?? parent.Cursor, Blink ?? parent.Blink, Accent ?? parent.Accent);

    internal void Validate()
    {
        if (Font != null && (string.IsNullOrWhiteSpace(Font) || Font.Length > 100 || Font.Any(char.IsControl) ||
            Font.IndexOfAny([':', '/', '\\', '#', ',']) >= 0)) throw new ArgumentException("글꼴 이름을 확인하세요.");
        if (Size is < 8 or > 36 || Cursor is not (null or "Bar" or "Block" or "Underline"))
            throw new ArgumentException("글꼴 크기 또는 커서 설정을 확인하세요.");
        if (Accent is not (null or NoAccent)) TerminalPalette.Parse(Accent);
        if (Scheme != null && Custom != null) throw new ArgumentException("색상표가 중복됩니다.");
        Custom?.Validate();
    }
}

internal sealed class AppearanceBook
{
    internal const string Draft = "\u0001";
    public Dictionary<string, TerminalStyle> Styles { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, TerminalPalette> Presets { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    internal TerminalStyle Get(string key) => Styles.GetValueOrDefault(key) ?? new();
    internal void Set(string key, TerminalStyle style)
    {
        if (style == new TerminalStyle()) Styles.Remove(key);
        else Styles[key] = style;
    }

    internal TerminalStyle Inherited(string folder)
    {
        var result = Get("").Over(TerminalStyle.Default);
        string path = "";
        foreach (var part in folder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            path += part + @"\";
            if (Styles.TryGetValue(path, out var style)) result = style.Over(result);
        }
        return result;
    }

    internal TerminalStyle Resolve(Profile? p) => p == null ? Inherited("") :
        Get(Path.Combine(p.Folder, p.Name)).Over(Inherited(p.Folder));

    internal TerminalPalette? Palette(TerminalStyle style) => style.Custom ??
        (style.Scheme == null ? null : TerminalPalette.BuiltIns.GetValueOrDefault(style.Scheme) ?? Presets.GetValueOrDefault(style.Scheme));

    internal static string CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 48 || name.Any(char.IsControl) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || TerminalPalette.BuiltIns.ContainsKey(name) ||
            name is TerminalPalette.Theme or "상위 설정 따르기" or "직접 지정" or "변경 안 함")
            throw new ArgumentException("기본 색상표와 다른 이름을 1~48자로 입력하세요.");
        return name;
    }

    internal AppearanceBook Copy(Func<string,string>? rename = null, HashSet<string>? keys = null)
    {
        var copy = new AppearanceBook();
        if (Presets == null || Styles == null || Presets.Count > 100) throw new ArgumentException("사용자 색상표는 최대 100개까지 저장할 수 있습니다.");
        foreach (var (name, value) in Presets)
        {
            if (value == null) throw new ArgumentException("색상표가 비어 있습니다.");
            value.Validate();
            copy.Presets.Add(CheckName(name), value);
        }
        foreach (var (key, style) in Styles)
        {
            string to = rename?.Invoke(key) ?? key;
            if (to != "" && keys != null && !keys.Contains(to)) continue;
            if (style == null) throw new ArgumentException("외형 설정이 비어 있습니다.");
            style.Validate();
            if (style.Scheme is not (null or TerminalPalette.Theme) && copy.Palette(style) == null)
                throw new ArgumentException("저장된 색상표를 찾을 수 없습니다.");
            copy.Set(to, style);
        }
        return copy;
    }
}
