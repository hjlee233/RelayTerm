using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace RelayTerm;

internal enum InputAction
{
    None, QuickConnect, ToggleTree, PowerShell, CloseTab, Copy, Paste, NextTab,
    PreviousTab, FocusCommands, Search, ZoomIn, ZoomOut, ZoomReset
}

internal readonly record struct InputChord(Key Key, ModifierKeys Modifiers)
{
    // The keypad and main keyboard share a zoom shortcut. US '+' also
    // needs Shift, while other layouts produce it without Shift.
    internal static InputChord From(Key key, ModifierKeys modifiers)
    {
        key = key switch
        {
            Key.Add => Key.OemPlus,
            Key.Subtract => Key.OemMinus,
            Key.NumPad0 => Key.D0,
            _ => key
        };
        if (key == Key.OemPlus && modifiers.HasFlag(ModifierKeys.Control))
            modifiers &= ~ModifierKeys.Shift;
        return new(key, modifiers);
    }

    // Configurable terminal shortcuts must leave native field editing intact.
    internal bool IsTextEditing() =>
        Modifiers == ModifierKeys.Control && Key is Key.A or Key.C or Key.X or Key.V or Key.Z or Key.Y or Key.Insert ||
        (Modifiers == ModifierKeys.Control || Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            && Key is Key.Home or Key.End;

    internal bool Allowed()
    {
        const ModifierKeys alt = ModifierKeys.Alt, ctrl = ModifierKeys.Control;
        if ((Modifiers & (ctrl | alt)) == 0 || (Modifiers & ~(ctrl | alt | ModifierKeys.Shift)) != 0)
            return false;
        if (Key == Key.F10 || (Modifiers.HasFlag(alt) && Key is Key.Tab or Key.F4))
            return false;
        if (Modifiers == alt && Key is Key.F or Key.E or Key.V or Key.S or Key.W or Key.H)
            return false; // Access keys for the main menu
        return Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F12
            or Key.OemPlus or Key.OemMinus or Key.Tab or Key.Insert or Key.Home or Key.End
            or Key.PageUp or Key.PageDown;
    }

    public override string ToString()
    {
        if (Key == Key.None) return "";
        string name = Key switch
        {
            Key.OemPlus => "+",
            Key.OemMinus => "-",
            >= Key.D0 and <= Key.D9 => Key.ToString()[1..],
            Key.PageUp => "Page Up",
            Key.PageDown => "Page Down",
            _ => Key.ToString()
        };
        return (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
               (Modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") +
               (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + name;
    }
}

internal sealed record InputSettings
{
    public bool CopyOnSelect { get; init; }
    public bool MiddlePaste { get; init; }
    public bool RightPaste { get; init; } = true;
    public bool CycleTab { get; init; } = true;

    private const ModifierKeys Ctrl = ModifierKeys.Control, Both = Ctrl | ModifierKeys.Shift;
    public Dictionary<InputAction, InputChord> Shortcuts { get; init; } = new()
    {
        [InputAction.QuickConnect] = new(Key.R, ModifierKeys.Alt),
        [InputAction.ToggleTree] = new(Key.B, Both),
        [InputAction.PowerShell] = new(Key.T, Both),
        [InputAction.CloseTab] = new(Key.W, Both),
        [InputAction.Copy] = new(Key.C, Both),
        [InputAction.Paste] = new(Key.V, Both),
        [InputAction.NextTab] = new(Key.Tab, Ctrl),
        [InputAction.PreviousTab] = new(Key.Tab, Both),
        [InputAction.FocusCommands] = new(Key.F6, Ctrl),
        [InputAction.Search] = new(Key.F, Both),
        [InputAction.ZoomIn] = new(Key.OemPlus, Ctrl),
        [InputAction.ZoomOut] = new(Key.OemMinus, Ctrl),
        [InputAction.ZoomReset] = new(Key.D0, Ctrl)
    };

    internal string Label(InputAction action) => Shortcuts.GetValueOrDefault(action).ToString();

    internal InputAction Match(Key key, ModifierKeys modifiers)
    {
        if (key == Key.None || modifiers == ModifierKeys.None) return InputAction.None;
        var chord = InputChord.From(key, modifiers);
        foreach (var (action, binding) in Shortcuts)
            if (binding == chord) return action;
        return InputAction.None;
    }

    private bool Valid()
    {
        if (Shortcuts == null || Shortcuts.Count != Enum.GetValues<InputAction>().Length - 1) return false;
        var used = new HashSet<InputChord>();
        foreach (var (action, chord) in Shortcuts)
        {
            if (action == InputAction.None || !Enum.IsDefined(action)) return false;
            if (chord == default) continue;
            if (!chord.Allowed() || chord != InputChord.From(chord.Key, chord.Modifiers) || !used.Add(chord))
                return false;
        }
        return true;
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private static string FileName(string sessions) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sessions))!, "InputSettings.json");

    internal static InputSettings Load(string sessions)
    {
        try
        {
            var file = new FileInfo(FileName(sessions));
            if (file.Exists && file.Length <= 64 * 1024)
            {
                var settings = JsonSerializer.Deserialize<InputSettings>(File.ReadAllText(file.FullName), Options);
                if (settings != null && settings.Valid()) return settings;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal void Save(string sessions)
    {
        if (!Valid()) throw new ArgumentException("중복되거나 사용할 수 없는 단축키가 있습니다.");
        string path = FileName(sessions);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
