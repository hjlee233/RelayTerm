using System.Globalization;

namespace RelayTerm;

// Each pane sees its own output stream. Track DEC private modes only, never
// infer a foreground program from command text, window titles or prompts.
internal sealed class TerminalWheel
{
    private enum State { Text, Escape, Csi, Private, String, StringEscape }
    private readonly object gate = new();
    private readonly char[] parameters = new char[96];
    private State state;
    private int length, tracking, encoding, remainder;
    private bool alternate, bracketedPaste;

    internal bool TracksMouse
    {
        get { lock (gate) return tracking != 0; }
    }

    internal bool Alternate
    {
        get { lock (gate) return alternate; }
    }

    // Both VT connections and ConPTY advertise bracketed paste via DECSET 2004.
    // Keep large clipboard operations outside the terminal reader's lock.
    internal string FormatPaste(string text)
    {
        bool bracketed;
        lock (gate) bracketed = bracketedPaste;
        // Clipboard data must never terminate its own paste or supply a second
        // set of brackets. Strip stray introducers too, including 8-bit CSI.
        if (text.AsSpan().IndexOfAny('\x1b', '\u009b') >= 0)
        {
            text = text.Replace("\x1b[200~", "").Replace("\x1b[201~", "")
                       .Replace("\u009b200~", "").Replace("\u009b201~", "")
                       .Replace("\x1b", "").Replace("\u009b", "");
        }
        if (text.Length == 0) return "";
        return bracketed
            ? "\x1b[200~" + text.ReplaceLineEndings("\n") + "\x1b[201~"
            : text.ReplaceLineEndings("\r");
    }

    internal void Observe(string output)
    {
        lock (gate)
        {
            if (state == State.Text && !output.Contains('\x1b')) return;
            foreach (char c in output)
            {
                if (c is '\x18' or '\x1a') { state = State.Text; continue; }
                if (state is State.String or State.StringEscape)
                {
                    // OSC, DCS, APC, PM and SOS content is not screen control.
                    if (c == '\a' || state == State.StringEscape && c == '\\') state = State.Text;
                    else state = c == '\x1b' ? State.StringEscape : State.String;
                    continue;
                }
                if (c == '\x1b') { state = State.Escape; continue; }
                switch (state)
                {
                    case State.Escape:
                        if (c == 'c')
                        {
                            ResetScreen();
                            bracketedPaste = false;
                        }
                        state = c switch
                        {
                            '[' => State.Csi,
                            ']' or 'P' or '_' or '^' or 'X' => State.String,
                            _ => State.Text
                        };
                        break;
                    case State.Csi:
                        length = 0;
                        state = c == '?' ? State.Private : State.Text;
                        break;
                    case State.Private:
                        if ((char.IsAsciiDigit(c) || c == ';') && length < parameters.Length)
                        {
                            parameters[length++] = c;
                            break;
                        }
                        if (c is 'h' or 'l') SetModes(c == 'h');
                        state = State.Text;
                        break;
                }
            }
        }
    }

    private void ResetScreen()
    {
        alternate = false;
        tracking = encoding = remainder = 0;
    }

    private void SetModes(bool enabled)
    {
        ReadOnlySpan<char> list = parameters.AsSpan(0, length);
        foreach (var range in list.Split(';'))
        {
            if (!int.TryParse(list[range], NumberStyles.None, CultureInfo.InvariantCulture, out int mode)) continue;
            switch (mode)
            {
                case 47 or 1047 or 1049:
                    if (enabled) alternate = true;
                    else ResetScreen();
                    break;
                case 2004:
                    // Paste mode is independent of the screen and wheel state.
                    bracketedPaste = enabled;
                    continue;
                case 1000 or 1002 or 1003:
                    tracking = enabled ? mode : 0;
                    break;
                case 1005 or 1006 or 1015 or 1016:
                    encoding = enabled ? mode : 0;
                    break;
                default:
                    continue;
            }
            remainder = 0;
        }
    }

    // null lets the terminal scroll its history. An empty string consumes
    // the partial delta of a precision wheel without sending a keystroke.
    internal string? Scroll(int delta, int column, int row, bool win32 = false, int pixelX = 1, int pixelY = 1)
    {
        lock (gate)
        {
            if ((!alternate && tracking == 0) || delta == 0) return null;
            int total = remainder + Math.Clamp(delta, -120 * 24, 120 * 24);
            int steps = total / 120;
            remainder = total % 120;
            if (steps == 0) return "";

            string input;
            if (tracking != 0)
            {
                int button = steps > 0 ? 64 : 65;
                input = MouseReport(button, false, column, row, pixelX, pixelY);
            }
            else if (win32)
            {
                // ConPTY uses Win32 input records: VK, scan code, Unicode,
                // down/up, ENHANCED_KEY, repeat. Send a complete key pair.
                input = steps > 0
                    ? "\x1b[33;73;0;1;256;1_\x1b[33;73;0;0;256;1_"
                    : "\x1b[34;81;0;1;256;1_\x1b[34;81;0;0;256;1_";
            }
            else input = steps > 0 ? "\x1b[5~" : "\x1b[6~";

            return Math.Abs(steps) == 1 ? input : string.Concat(Enumerable.Repeat(input, Math.Abs(steps)));
        }
    }

    // Never delegate a right press to the renderer. Its fallback if focus or
    // tracking changes between messages is to paste straight from the clipboard.
    internal string? RightButton(bool release, bool ctrl, bool alt, int column, int row, int pixelX, int pixelY)
    {
        lock (gate)
        {
            if (tracking == 0) return null;
            int button = release && encoding is not (1006 or 1016) ? 3 : 2;
            return MouseReport(button | (ctrl ? 16 : 0) | (alt ? 8 : 0), release, column, row, pixelX, pixelY);
        }
    }

    private string MouseReport(int button, bool release, int column, int row, int pixelX, int pixelY)
    {
        char suffix = release ? 'm' : 'M';
        return encoding switch
        {
            1006 => FormattableString.Invariant($"\x1b[<{button};{column};{row}{suffix}"),
            1016 => FormattableString.Invariant($"\x1b[<{button};{pixelX};{pixelY}{suffix}"),
            1015 => FormattableString.Invariant($"\x1b[{button + 32};{column};{row}M"),
            _ => LegacyMouse(button, column, row, encoding == 1005)
        };
    }

    private static string LegacyMouse(int button, int column, int row, bool utf8)
    {
        // The connection encodes strings as UTF-8. Keep classic X10 fields
        // single-byte so a wide terminal cannot leak extra bytes as text.
        int limit = utf8 ? 2015 : 95;
        return $"\x1b[M{(char)(button + 32)}{(char)(Math.Clamp(column, 1, limit) + 32)}{(char)(Math.Clamp(row, 1, limit) + 32)}";
    }
}
