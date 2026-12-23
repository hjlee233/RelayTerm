using System.Globalization;
using System.Text;

namespace RelayTerm;

// A shell may report its directory. Never use terminal output to select a host,
// issue a command or initiate a transfer. Ordinary screen text is ignored.
internal sealed class RemoteDirectory
{
    private const string Osc7 = "\x1b]7;";
    private const string CurrentDir = "\x1b]1337;CurrentDir=";
    private const int MaxLength = 4096;
    private readonly StringBuilder value = new();
    private int fileMatch, dirMatch;
    private string? report;
    private bool escape;
    private volatile string? current;
    private string? reportedHost;
    private int commandRevision;
    private int inputRevision;
    private bool draft, prompt, started, executing;
    private int promptMatch, vscodeMatch;
    private const string Prompt = "\x1b]133;", VsPrompt = "\x1b]633;";
    internal (int Revision, bool Draft, bool Ready, bool Executing, bool PromptPending) ShellState
    {
        get { lock (value) return (inputRevision, draft, prompt, executing, started || report is Prompt or VsPrompt); }
    }
    internal int CommandRevision => Volatile.Read(ref commandRevision);

    // Read the host and path under one lock so a new report cannot change one
    // between the host check and the path lookup.
    internal string? CurrentFor(string host)
    {
        lock (value)
            return string.IsNullOrEmpty(reportedHost) || reportedHost.Trim('[', ']').Equals(host, StringComparison.OrdinalIgnoreCase)
                ? current : null;
    }
    public string? Current => current;

    internal static string Resolve(SftpSettings settings, string? reported)
    {
        if (settings.PreferCurrent && reported != null && SafePath(reported)) return reported;
        return string.IsNullOrWhiteSpace(settings.Folder) ? "~" : settings.Folder;
    }

    // Invalidate old prompt reports on Enter, including ConPTY's Win32 input
    // form. Do not retain keystrokes, parse commands or infer a path from text.
    public void ObserveInput(string input)
    {
        if (input.Length == 0) return;
        lock (value)
        {
            inputRevision++;
            prompt = started = false;
            if (report is Prompt or VsPrompt)
            {
                report = null;
                escape = false;
                value.Clear();
            }
            promptMatch = vscodeMatch = 0;
            bool enter = input.Contains('\r') || input.Contains('\n') || input.Contains("\x1b[13;", StringComparison.Ordinal);
            draft = !input.EndsWith('\r') && !input.EndsWith('\n') && !input.StartsWith("\x1b[13;", StringComparison.Ordinal);
            if (enter)
            {
                current = report = reportedHost = null;
                Interlocked.Increment(ref commandRevision);
                fileMatch = dirMatch = 0;
                escape = false;
                value.Clear();
            }
        }
    }

    // Shell integration markers are readiness hints, never a source of commands or paths.
    private void ObservePrompt()
    {
        if (value.Length == 0 || (value.Length > 1 && value[1] != ';')) return;
        switch (value[0])
        {
            case 'A': started = true; prompt = false; executing = false; break;
            case 'B': prompt = started && !draft; started = false; break;
            case 'C': executing = true; prompt = started = false; break;
            case 'D': executing = prompt = started = false; break;
        }
    }

    public void Observe(string chunk)
    {
        lock (value)
        {
            if (report == null && fileMatch == 0 && dirMatch == 0 &&
                promptMatch == 0 && vscodeMatch == 0 && !chunk.Contains('\x1b')) return;
            foreach (char c in chunk)
            {
                if (report == null)
                {
                    fileMatch = Match(Osc7, fileMatch, c);
                    dirMatch = Match(CurrentDir, dirMatch, c);
                    promptMatch = Match(Prompt, promptMatch, c);
                    vscodeMatch = Match(VsPrompt, vscodeMatch, c);
                    if (promptMatch == Prompt.Length || vscodeMatch == VsPrompt.Length)
                    {
                        report = promptMatch == Prompt.Length ? Prompt : VsPrompt;
                        promptMatch = vscodeMatch = 0;
                        prompt = false;
                        continue;
                    }
                    if (fileMatch != Osc7.Length && dirMatch != CurrentDir.Length) continue;
                    report = fileMatch == Osc7.Length ? Osc7 : CurrentDir;
                    fileMatch = dirMatch = 0;
                    // A truncated or malformed update must not reuse the previous directory.
                    current = reportedHost = null;
                    continue;
                }
                if (!escape && c == '\x1b') escape = true;
                else if (escape || char.IsControl(c) || value.Length >= MaxLength)
                {
                    if (escape ? c == '\\' : c == '\a')
                    {
                        if (report is Prompt or VsPrompt) ObservePrompt();
                        else
                        {
                            // iTerm's CurrentDir is a literal path, not a URL.
                            var path = report == Osc7 ? DecodeFileUri(value.ToString(), out reportedHost) : value.ToString();
                            if (path != null && SafePath(path)) current = path;
                        }
                    }
                    else if (escape && c == ']') fileMatch = dirMatch = 2; // new ESC ] sequence
                    value.Clear();
                    report = null;
                    escape = false;
                }
                else value.Append(c);
            }
        }
    }

    private static int Match(string prefix, int index, char c) =>
        c == prefix[index] ? index + 1 : c == '\x1b' ? 1 : 0;

    private static string? DecodeFileUri(string text, out string? host)
    {
        host = null;
        const string scheme = "file://";
        if (!text.StartsWith(scheme, StringComparison.Ordinal)) return null;
        int start = text.IndexOf('/', scheme.Length);
        if (start < 0 || text[scheme.Length..start].Any(c => !char.IsAsciiLetterOrDigit(c) && !"._-:[]".Contains(c)))
            return null;
        host = text[scheme.Length..start];
        var raw = text[start..];
        if (raw.Contains('?') || raw.Contains('#') || raw.Contains("%2f", StringComparison.OrdinalIgnoreCase)) return null;
        for (int i = 0; i < raw.Length; i++)
            if (raw[i] == '%' && !HasEscape(raw, i)) return null;
        return Uri.UnescapeDataString(raw);
    }

    private static bool HasEscape(string path, int index) => index + 2 < path.Length &&
        char.IsAsciiHexDigit(path[index + 1]) && char.IsAsciiHexDigit(path[index + 2]);

    internal static bool SafePath(string path)
    {
        if (!path.StartsWith('/') || path.Length > MaxLength || path.Contains("//") || path.Contains('\\'))
            return false;
        foreach (var rune in path.EnumerateRunes())
            if (rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
                or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
        // Reject remaining encoded bytes (invalid UTF-8 or ambiguous double encoding).
        for (int i = 0; i < path.Length; i++)
            if (path[i] == '%' && HasEscape(path, i)) return false;
        return !path.Split('/').Any(part => part is "." or ".." || part != part.Trim());
    }

    // Only absolute, successfully listed SFTP paths can be sent. The quoted argument
    // is one literal shell word, even for apostrophes, spaces and command punctuation.
    internal static string CdCommand(string path)
    {
        if (!SafePath(path))
            throw new ArgumentException("SSH에 전달할 수 없는 경로입니다.");
        string command = "cd '" + path.Replace("'", "'\\''") + "'\r";
        if (Encoding.UTF8.GetByteCount(command) > 3500)
            throw new ArgumentException("SSH에 전달할 경로가 너무 깁니다.");
        return command;
    }
}
