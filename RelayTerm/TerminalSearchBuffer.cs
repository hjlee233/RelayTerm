using System.Text;

namespace RelayTerm;

// A plain-text transcript of output, not a screen emulator or a keyboard log.
// The connection can split a control sequence at any character.
internal sealed class TerminalSearchBuffer
{
    internal const int MaxLines = 5000;
    internal const int MaxChars = 512 * 1024;
    private enum State { Text, Escape, Intermediate, Csi, ControlString, StringEscape }
    private State state;
    private readonly Queue<string> lines = new();
    private readonly StringBuilder line = new();
    private int storedChars, parameter;
    private bool carriageReturn, closed;

    internal void Observe(string text)
    {
        lock (lines)
        {
            if (closed) return;
            foreach (char c in text)
            {
                if (c is '\x18' or '\x1a') { state = State.Text; continue; }
                if (state is State.ControlString or State.StringEscape)
                {
                    // OSC titles, directory reports, hyperlinks and DCS payloads
                    // must never become part of searchable output.
                    if (c is '\a' or '\u009c' || (state == State.StringEscape && c == '\\')) state = State.Text;
                    else state = c == '\x1b' ? State.StringEscape : State.ControlString;
                    continue;
                }
                if (c == '\x1b') { state = State.Escape; continue; }
                if (c == '\u009b') { state = State.Csi; parameter = 0; continue; }
                if (c is '\u0090' or '\u0098' or '\u009d' or '\u009e' or '\u009f')
                {
                    state = State.ControlString;
                    continue;
                }
                switch (state)
                {
                    case State.Escape:
                        if (c == 'c') ResetText();
                        parameter = 0;
                        state = c switch
                        {
                            '[' => State.Csi,
                            ']' or 'P' or '_' or '^' or 'X' => State.ControlString,
                            >= ' ' and <= '/' => State.Intermediate,
                            _ => State.Text
                        };
                        break;
                    case State.Intermediate:
                        if (c is < ' ' or > '/') state = State.Text;
                        break;
                    case State.Csi:
                        if (c is >= '@' and <= '~')
                        {
                            if (c == 'J' && parameter == 3) ResetText();
                            if (c == 'K' && (parameter == 2 || carriageReturn)) line.Clear();
                            state = State.Text;
                        }
                        else parameter = char.IsAsciiDigit(c) && parameter == 0 ? c - '0' : -1;
                        break;
                    case State.Text:
                        Append(c);
                        break;
                }
            }
            Trim();
        }
    }

    private void Append(char c)
    {
        if (c == '\r') { carriageReturn = true; return; }
        if (c == '\n')
        {
            carriageReturn = false;
            line.Append('\n');
            Commit();
            return;
        }
        if (c == '\b')
        {
            if (line.Length > 0 && char.IsLowSurrogate(line[^1])) line.Length--;
            if (line.Length > 0) line.Length--;
            return;
        }
        if (c != '\t' && char.IsControl(c)) return;
        // CR+LF ends a line. A bare CR followed by text redraws it instead.
        if (carriageReturn) { line.Clear(); carriageReturn = false; }
        // Chunk unbroken output without adding a synthetic line break.
        if (line.Length >= 8192 && !(char.IsHighSurrogate(line[^1]) && char.IsLowSurrogate(c))) Commit();
        line.Append(c);
    }

    private void Commit()
    {
        storedChars += line.Length;
        lines.Enqueue(line.ToString());
        line.Clear();
        Trim();
    }

    private void Trim()
    {
        while (lines.Count + (line.Length == 0 ? 0 : 1) > MaxLines || storedChars + line.Length > MaxChars)
            storedChars -= lines.Dequeue().Length;
    }

    private void ResetText()
    {
        lines.Clear();
        storedChars = 0;
        line.Clear();
        carriageReturn = false;
    }

    internal void Clear(bool close = false)
    {
        lock (lines)
        {
            closed |= close;
            // Preserve parser state across a local clear inside an OSC string.
            ResetText();
        }
    }

    internal string CurrentLine()
    {
        lock (lines) return line.ToString();
    }

    internal string Snapshot()
    {
        lock (lines)
        {
            var text = new StringBuilder(storedChars + line.Length);
            foreach (string entry in lines) text.Append(entry);
            return text.Append(line).ToString();
        }
    }

    internal static List<int> Matches(string text, string query, bool matchCase)
    {
        List<int> results = [];
        if (query.Length == 0) return results;
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int start = 0; start <= text.Length - query.Length;)
        {
            int at = text.IndexOf(query, start, comparison);
            if (at < 0) break;
            results.Add(at);
            start = at + query.Length;
        }
        return results;
    }
}
