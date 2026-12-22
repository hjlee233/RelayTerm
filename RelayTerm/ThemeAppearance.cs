using System.IO;
using System.Text.Json;

namespace RelayTerm;

// A small vocabulary of visual choices. No WPF objects, paths, sizes of controls or actions from disk.
internal sealed record ThemeAppearance(
    string UiFont, string TreeFont, string Brand, bool Italic,
    int Round, int Cut, int ScrollRadius, int ScrollCut, int TitleStripe,
    string TreeIcons, bool NumberedTabs, string Mark, string Welcome)
{
    public static ThemeAppearance Parse(Dictionary<string, JsonElement> values, ThemeAppearance? basis)
    {
        string Choice(string key, string? fallback, params string[] allowed)
        {
            if (!values.Remove(key, out var value) && fallback != null) return fallback;
            if (value.ValueKind == JsonValueKind.String && allowed.Contains(value.GetString()))
                return value.GetString()!;
            throw new InvalidDataException($"{key}에 사용할 수 있는 값은 {string.Join(", ", allowed)}입니다.");
        }

        int Size(string key, int? fallback, int max)
        {
            if (!values.Remove(key, out var value) && fallback.HasValue) return fallback.Value;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int size) && size >= 0 && size <= max)
                return size;
            throw new InvalidDataException($"{key}는 0~{max} 사이의 정수여야 합니다.");
        }

        bool Flag(string key, bool? fallback)
        {
            if (!values.Remove(key, out var value) && fallback.HasValue) return fallback.Value;
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
            throw new InvalidDataException($"{key}는 true 또는 false여야 합니다.");
        }

        string[] fonts = ["Segoe UI", "Bahnschrift", "Consolas", "Cascadia Mono", "Malgun Gothic"];
        var appearance = new ThemeAppearance(
            Choice("uiFont", basis?.UiFont, fonts),
            Choice("treeFont", basis?.TreeFont, fonts),
            Choice("brand", basis?.Brand, "RelayTerm", "RELAYTERM", "RELAYTERM  //", "RELAYTERM  »", "[RelayTerm]"),
            Flag("italic", basis?.Italic),
            Size("round", basis?.Round, 8), Size("cut", basis?.Cut, 8),
            Size("scrollRadius", basis?.ScrollRadius, 5), Size("scrollCut", basis?.ScrollCut, 3),
            Size("titleStripe", basis?.TitleStripe, 3),
            Choice("treeIcons", basis?.TreeIcons, "Classic", "Console", "Branch", "Target"),
            Flag("numberedTabs", basis?.NumberedTabs),
            Choice("mark", basis?.Mark, "Prompt", "Bolt", "Aim", "Code"),
            Choice("welcome", basis?.Welcome, "None", "City", "Rain", "Radar", "Image", "Reactor"));
        if (values.Count != 0) throw new InvalidDataException($"지원하지 않는 모양 키입니다. {values.Keys.First()}");
        return appearance;
    }
}
