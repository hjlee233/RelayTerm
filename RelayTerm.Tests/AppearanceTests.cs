using System.Text.Json;
using RelayTerm;

internal static partial class Program
{
    private static void AppearancePersistence()
    {
        using var install = new Fixture();
        var store = new SessionStore(install.Root, true);
        store.Load();
        store.SaveFolder(null, "", "A");
        store.SaveFolder(null, "A", "Sub");
        store.SaveFolder(null, "", "B");
        var p = Saved with { Folder = @"A\Sub" };
        var book = store.Appearance.Copy();
        book.Presets["개인"] = TerminalPalette.BuiltIns["Nord"];
        book.Set("", new(Font: "Consolas", Size: 15, Scheme: "개인"));
        book.Set(@"A\", new(Size: 21, Accent: "#11CC22", Blink: true));
        book.Set(@"A\Sub\", new(Cursor: "Block"));
        book.Set(AppearanceBook.Draft, new(Blink: false, Scheme: TerminalPalette.Theme));
        store.SaveSession(null, p, book);
        store.Load();
        Check(store.Appearance.Resolve(p) is { Font: "Consolas", Size: 21, Scheme: TerminalPalette.Theme,
            Accent: "#11CC22", Cursor: "Block", Blink: false }, "inherited by field");
        Check(store.Appearance.Palette(store.Appearance.Resolve(null))?.Foreground == TerminalPalette.BuiltIns["Nord"].Foreground,
            "preset survives reload");
        store.MoveItems(["A"], new SessionDrop("B"));
        store.SaveFolder(@"B\A", "B", "Renamed");
        var moved = store.Profiles.Single();
        Check(store.Appearance.Resolve(moved) is { Size: 21, Blink: false, Cursor: "Block" }, "folder rename");
        var renamed = moved with { Name = "Y", Folder = "B" };
        store.SaveSession(moved, renamed);
        store.Load();
        Check(store.Appearance.Resolve(renamed) is { Size: 15, Scheme: TerminalPalette.Theme, Cursor: "Bar" }, "move updates inheritance");
        store.DeleteSession(renamed);
        store.DeleteFolder("B");
        Check(store.Appearance.Styles.Keys.SequenceEqual([""]), "delete prunes obsolete settings");
    }

    private static void AppearanceValidation()
    {
        using var install = new Fixture();
        foreach (var scheme in TerminalPalette.BuiltIns.Values) scheme.Validate();
        var colors = TerminalPalette.BuiltIns["Dracula"];
        string file = Path.Combine(install.Root, "colors.json");
        File.WriteAllText(file, JsonSerializer.Serialize(colors));
        Check(TerminalPalette.Import(file).Ansi.SequenceEqual(colors.Ansi), "palette round trip");
        (colors with { Foreground = colors.Background }).Validate();
        Reject(() => (colors with { Foreground = "#xyzzzz" }).Validate(), "invalid foreground");
        Reject(() => (colors with { Background = "blue" }).Validate(), "invalid background");
        Reject(() => (colors with { Ansi = ["#123456"] }).Validate(), "short ANSI");
        Reject(() => new TerminalStyle(Size: 37).Validate(), "oversize");
        Reject(() => new TerminalStyle(Font: "file:///unknown").Validate(), "external font path");
        Reject(() => new TerminalStyle(Accent: "#zzzzzz").Validate(), "invalid accent");
        Reject(() => AppearanceBook.CheckName("nord"), "built-in name collision");
        var parent = new TerminalStyle(Custom: colors);
        Check(new TerminalStyle(Scheme: "Light").Over(parent).Custom == null, "override custom scheme");
        Check(parent.Over(TerminalStyle.Default).Scheme == null, "override theme with custom scheme");
    }

    private static void AppearanceSuggestions()
    {
        var classic = TerminalPalette.BuiltIns["RelayTerm Classic"];
        var sample = classic.Replace(1, "#4CCC83");
        Check(!sample.Readable(0) && sample.Readable(2), "green background reproduces low contrast");
        foreach (var p in TerminalPalette.BuiltIns.Values.Append(sample).Append(sample.Replace(1, "#757575")))
            for (int i = 0; i < 19; i++)
                foreach (var choice in p.Suggestions(i))
                    Check(p.Replace(i, choice.Hex).Readable(i), "recommended contrast " + i);
        var fixedColors = sample.CorrectPreview(Enumerable.Range(0, 19));
        Check(fixedColors.Background == sample.Background && Enumerable.Range(0,19).All(fixedColors.Readable),
            "correct foreground before selection without changing background");
        Check(classic.Background == "#111923" && sample.Ansi.SequenceEqual(classic.Ansi), "no changes to original arrays");
    }

    private static void AppearanceHsv()
    {
        foreach (var p in TerminalPalette.BuiltIns.Values)
            for (int i = 0; i < 19; i++)
            {
                var color = TerminalPalette.Parse(p.At(i));
                var tone = Hsv.From(color);
                Check(TerminalPalette.Hex(tone.Rgb()) == p.At(i), "HSV round trip");
            }
        Check(TerminalPalette.Hex(new Hsv(360, 1, 1).Rgb()) == "#FF0000", "hue wrap");
        Check(TerminalPalette.Hex(new Hsv(120, 0, .5).Rgb()) == "#808080", "neutral gray");
    }

    private static void AppearanceRecovery()
    {
        using var install = new Fixture();
        var store = new SessionStore(install.Root, true);
        store.Load();
        store.SaveSession(null, Saved with { Folder = "" });
        var book = new AppearanceBook();
        book.Set("", new(Size: 17));
        store.SaveAppearance(book);
        File.WriteAllText(store.FilePath, File.ReadAllText(store.FilePath).Replace("\"Size\": 17", "\"Size\": 77"));
        store.Load();
        Check(store.Warnings.Count > 0 && store.Profiles.Count == 1 && store.Appearance.Resolve(null) == TerminalStyle.Default,
            "invalid appearance must not hide sessions");
    }
}
