using System.Windows.Input;
using RelayTerm;

internal static partial class Program
{
    private static void InputSettingsBindings()
    {
        var settings = new InputSettings();
        const ModifierKeys ctrl = ModifierKeys.Control, both = ModifierKeys.Control | ModifierKeys.Shift;
        Check(new[] { Key.A, Key.C, Key.X, Key.V, Key.Z, Key.Y, Key.Insert, Key.Home, Key.End }
                  .All(key => InputChord.From(key, ctrl).IsTextEditing()) &&
              InputChord.From(Key.Home, both).IsTextEditing() &&
              !InputChord.From(Key.C, both).IsTextEditing() && !InputChord.From(Key.F, both).IsTextEditing(),
              "Focus-specific editing shortcuts must coexist with application shortcuts.");
        Check(settings.Match(Key.Tab, ModifierKeys.None) == InputAction.None &&
              settings.Match(Key.Tab, ModifierKeys.Shift) == InputAction.None &&
              settings.Match(Key.Tab, ctrl) == InputAction.NextTab &&
              settings.Match(Key.Tab, both) == InputAction.PreviousTab, "Tab shortcut collision.");
        Check(settings.Match(Key.Add, ctrl) == InputAction.ZoomIn &&
              settings.Match(Key.OemPlus, both) == InputAction.ZoomIn &&
              settings.Match(Key.OemMinus, ctrl) == InputAction.ZoomOut &&
              settings.Match(Key.NumPad0, ctrl) == InputAction.ZoomReset, "Zoom key aliases.");
        Check(settings.Match(Key.F, both) == InputAction.Search &&
              settings.Match(Key.V, both) == InputAction.Paste &&
              settings.Match(Key.F6, ctrl) == InputAction.FocusCommands, "Default shortcuts.");
        Check(!InputChord.From(Key.Tab, ModifierKeys.Alt).Allowed() &&
              !InputChord.From(Key.F10, ctrl).Allowed() && !InputChord.From(Key.X, ModifierKeys.None).Allowed(),
            "System or unmodified key remap allowed.");
        settings.Shortcuts[InputAction.Search] = new(Key.K, both);
        settings.Shortcuts[InputAction.Copy] = default;
        Check(settings.Match(Key.F, both) == InputAction.None &&
              settings.Match(Key.K, both) == InputAction.Search &&
              settings.Match(Key.C, both) == InputAction.None && settings.Label(InputAction.Copy) == "",
              "Rebinding left stale mappings.");
    }

    private static void InputSettingsPersistence()
    {
        using var folder = new Fixture();
        var sessions = Path.Combine(folder.Root, "RelayTerm.json");
        var settings = new InputSettings { CopyOnSelect = true, RightPaste = false, MiddlePaste = true, CycleTab = false };
        settings.Shortcuts[InputAction.PowerShell] = default;
        settings.Shortcuts[InputAction.Search] = new(Key.K, ModifierKeys.Alt);
        settings.Save(sessions);
        var restored = InputSettings.Load(sessions);
        Check(!File.Exists(sessions) && restored.CopyOnSelect && restored.MiddlePaste && !restored.RightPaste &&
              !restored.CycleTab && restored.Match(Key.K, ModifierKeys.Alt) == InputAction.Search &&
              restored.Label(InputAction.PowerShell) == "", "Input preferences round trip.");
        settings.Shortcuts[InputAction.Search] = settings.Shortcuts[InputAction.ZoomIn];
        Reject(() => settings.Save(sessions), "Duplicate shortcut accepted.");
        Check(InputSettings.Load(sessions).Label(InputAction.Search) == "Alt+K", "Invalid save lost prior settings.");
        var path = Path.Combine(folder.Root, "InputSettings.json");
        File.WriteAllText(path, """{"Shortcuts":null, "MiddlePaste":true}""");
        Check(!InputSettings.Load(sessions).MiddlePaste, "Corrupt shortcuts must fall back to defaults.");
        File.WriteAllText(path, "{");
        Check(InputSettings.Load(sessions).Match(Key.F, ModifierKeys.Control | ModifierKeys.Shift) == InputAction.Search,
            "Malformed JSON did not recover.");
    }
}
