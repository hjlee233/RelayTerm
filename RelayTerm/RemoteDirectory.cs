using System.Text;

namespace RelayTerm;

// OSC 7 is an untrusted suggestion for the confirmation window. Never use it
// to change hosts, run commands or initiate a transfer.
internal sealed class RemoteDirectory
{
    private const string Prefix = "\x1b]7;file://";
    private readonly StringBuilder value = new();
    private int matched;
    private bool escape;
    private volatile string? current;
    public string? Current => current;

    public void Observe(string chunk)
    {
        lock (value)
        {
            if (matched == 0 && !chunk.Contains('\x1b')) return;
            foreach (char c in chunk)
            {
                if (matched < Prefix.Length)
                {
                    matched = c == Prefix[matched] ? matched + 1 : c == Prefix[0] ? 1 : 0;
                    continue;
                }
                if (escape || c == '\a' || char.IsControl(c) && c != '\x1b' || value.Length >= 4096)
                {
                    if (escape ? c == '\\' : c == '\a') current = Decode(value.ToString());
                    value.Clear();
                    matched = 0;
                    escape = false;
                }
                else if (c == '\x1b') escape = true;
                else value.Append(c);
            }
        }
    }

    private static string? Decode(string text)
    {
        int start = text.IndexOf('/');
        if (start < 0 || text[..start].Any(c => !char.IsAsciiLetterOrDigit(c) && !"._-:[]".Contains(c)))
            return null;
        string path = Uri.UnescapeDataString(text[start..]);
        if (path.StartsWith("//") || path.Contains('\\') || path.Any(c => char.IsControl(c)
            || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
            || path.Split('/').Any(p => p == ".." || p != p.Trim())) return null;
        return path;
    }
}
