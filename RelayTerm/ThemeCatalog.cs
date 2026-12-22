using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace RelayTerm;

// A style supplies defaults for all omitted options.
internal enum ThemeStyle { Enterprise, Cyberpunk, Matrix }

internal sealed record UiTheme(string Id, string Name, ThemeStyle Style,
    IReadOnlyDictionary<string, Color> Colors, Color[] Ansi, ThemeAppearance Appearance, string? ImagePath = null);

internal sealed class ThemeCatalog
{
    private const int MaxBytes = 32 * 1024;
    private const int MaxFiles = 64;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        MaxDepth = 4
    };

    private sealed class Definition
    {
        public required int Version { get; init; }
        public required string Name { get; init; }
        public required string Style { get; init; }
        public Dictionary<string, JsonElement> Appearance { get; init; } = [];
        public Dictionary<string, string> Colors { get; init; } = [];
        [System.Diagnostics.CodeAnalysis.DisallowNull]
        public string[]? Ansi { get; init; }
    }

    // Same JSON files as the release folder. Keep an independent known-good copy for
    // single-exe upgrades, missing files and inheritance (never chain user files).
    private static readonly UiTheme[] Defaults = Enum.GetValues<ThemeStyle>().Select(style =>
    {
        using var stream = typeof(ThemeCatalog).Assembly.GetManifestResourceStream($"RelayTerm.Themes.{style}.json")!;
        return Parse(style.ToString(), stream, style, null);
    }).ToArray();

    private readonly List<UiTheme> themes = [];
    private readonly List<string> errors = [];
    public IReadOnlyList<UiTheme> Themes => themes;
    public IReadOnlyList<string> Errors => errors;
    public string UserFolder { get; }

    public ThemeCatalog(string applicationFolder, string userFolder)
    {
        UserFolder = userFolder;
        foreach (var original in Defaults)
        {
            string path = Path.Combine(applicationFolder, original.Id + ".json");
            var theme = File.Exists(path) ? Read(path, original.Id, original.Style) : null;
            themes.Add(theme ?? original);
        }
        bool separate = !IgnoreCase.Equals(applicationFolder, userFolder);
        if (separate)
        {
            foreach (var original in Defaults)
                if (File.Exists(Path.Combine(userFolder, original.Id + ".json")))
                    errors.Add($"{original.Id}.json — 기본 테마와 다른 파일 이름을 사용하세요.");
            AddFiles(userFolder);
        }
        AddFiles(applicationFolder);
    }

    public UiTheme Find(string id) => themes.FirstOrDefault(t => IgnoreCase.Equals(t.Id, id)) ?? themes[0];

    private void AddFiles(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            var files = new DirectoryInfo(folder).EnumerateFiles("*.json")
                .Where(file => !Defaults.Any(t => IgnoreCase.Equals(file.Name, t.Id + ".json")))
                .Take(MaxFiles + 1).ToArray();
            if (files.Length > MaxFiles) errors.Add($"폴더당 테마 파일은 {MaxFiles}개까지 읽습니다.");
            foreach (var file in files.Take(MaxFiles).OrderBy(f => f.Name, IgnoreCase))
            {
                string id = Path.GetFileNameWithoutExtension(file.Name);
                if (id.Length is < 1 or > 48 || id.Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_'))
                {
                    errors.Add($"{file.Name} — 파일 이름은 1~48자의 문자, 숫자, -, _만 사용하세요.");
                    continue;
                }
                if (Read(file.FullName, id, null) is { } theme) themes.Add(theme);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"테마 폴더를 읽을 수 없습니다. {folder}");
        }
    }

    private UiTheme? Read(string path, string id, ThemeStyle? expected)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("연결 파일은 지원하지 않습니다.");
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxBytes) throw new InvalidDataException("32 KB를 초과합니다.");
            var theme = Parse(id, stream, expected, Defaults);
            if (theme.Name is "테마 새로 고침" or "테마 폴더 열기" ||
                themes.Any(t => IgnoreCase.Equals(t.Id, id) || IgnoreCase.Equals(t.Name, theme.Name)) ||
                Defaults.Any(t => t.Style != expected && IgnoreCase.Equals(t.Name, theme.Name)))
                throw new InvalidDataException("파일 이름 또는 표시 이름이 중복됩니다.");
            return theme.Appearance.Welcome is "Image" or "Reactor"
                ? theme with { ImagePath = Path.ChangeExtension(path, ".png") } : theme;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException)
        {
            string reason = ex switch
            {
                InvalidDataException => ex.Message,
                JsonException json => $"JSON 형식과 항목을 확인하세요. {json.Path}",
                _ => "파일을 읽을 수 없습니다."
            };
            if (reason.Length > 160) reason = reason[..160] + "…";
            errors.Add($"{Path.GetFileName(path)} — {reason}");
            return null;
        }
    }

    private static UiTheme Parse(string id, Stream stream, ThemeStyle? expected, UiTheme[]? defaults)
    {
        var data = JsonSerializer.Deserialize<Definition>(stream, Options);
        if (data is not { Version: 1 }) throw new InvalidDataException("version은 1이어야 합니다.");
        if (data.Name.Length is < 1 or > 28 || data.Name.Trim() != data.Name ||
            data.Name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new InvalidDataException("표시 이름은 한 줄에 1~28자로 입력하세요.");
        if (!Enum.TryParse<ThemeStyle>(data.Style, out var style) || Enum.GetName(style) != data.Style ||
            (expected != null && style != expected))
            throw new InvalidDataException("style을 확인하세요.");

        var basis = defaults?.Single(t => t.Style == style);
        var colors = basis == null ? new Dictionary<string, Color>() : new(basis.Colors);
        foreach (var (key, value) in data.Colors)
        {
            if (basis != null && !colors.ContainsKey(key))
                throw new InvalidDataException($"지원하지 않는 색상 키입니다. {key}");
            colors[key] = ParseColor(value, key);
        }
        if (data.Ansi is { Length: not 16 }) throw new InvalidDataException("ansi는 16색이어야 합니다.");
        var ansi = data.Ansi?.Select(value => ParseColor(value, "ansi")).ToArray()
            ?? basis?.Ansi ?? throw new InvalidDataException("기본 테마에 ansi가 없습니다.");
        // The menu must stay usable even when a user makes a mistake.
        CheckContrast("Ink", "Surface");
        CheckContrast("TitleInk", "TitleBar");
        CheckContrast("SelectedInk", "Selection");
        CheckContrast("OnAccent", "AccentFill");
        CheckContrast("TerminalForeground", "TerminalBackground");
        return new UiTheme(id, data.Name, style, colors, ansi, ThemeAppearance.Parse(data.Appearance, basis?.Appearance));

        void CheckContrast(string text, string background)
        {
            double a = Luminance(colors[text]), b = Luminance(colors[background]);
            if ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) < 4.5)
                throw new InvalidDataException($"{text} / {background} 명암비가 4.5:1 미만입니다.");
        }
    }

    private static double Luminance(Color color) => .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;

    private static Color ParseColor(string? value, string key)
    {
        if (value is not { Length: 7 } || value[0] != '#' || !value.Skip(1).All(char.IsAsciiHexDigit))
            throw new InvalidDataException($"{key} 값은 #RRGGBB 형식이어야 합니다.");
        uint rgb = uint.Parse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}
