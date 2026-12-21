using System.Text.RegularExpressions;

namespace RelayTerm;

// Only assist a fresh completion list printed in response to Tab. Do not read
// keystrokes, query a filesystem, send Enter or paste shell command text.
internal sealed class TabCandidates
{
    private static readonly Regex PathEnd = new(
        @"(?:^|\s)(?<word>(?:~?/)?(?:[\p{L}\p{Nd}_.-]+/)*(?<leaf>[\p{L}\p{Nd}_.-]+))\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly string[] suffixes;
    private int index = -1;

    private TabCandidates(string[] suffixes) => this.suffixes = suffixes;

    internal static string? Word(string line)
    {
        if (line.Length is 0 or > 2048) return null;
        var match = PathEnd.Match(line);
        if (!match.Success || match.Index == 0) return null;
        string word = match.Groups["word"].Value;
        return word.Length <= 256 ? word : null;
    }

    internal static TabCandidates? Parse(string prefix, string response)
    {
        // A shell must have redrawn the same incomplete word beside a list.
        // If it completed the word itself or is asking a question, leave it alone.
        if (response.Length is 0 or > 16384 || prefix.Length == 0) return null;
        string[] lines = response.Split('\n');
        if (lines.Length < 2) return null;
        // ZLE repeats the prompt after its list. Windows ConPTY may instead
        // repaint the original prompt first, then the list and blank rows.
        int first = Array.FindIndex(lines, s => !string.IsNullOrWhiteSpace(s));
        int end = lines.Length;
        if (Word(lines[^1]) == prefix) end--;
        else if (first >= 0 && Word(lines[first]) == prefix) first++;
        else return null;
        string leaf = prefix[(prefix.LastIndexOf('/') + 1)..];
        if (leaf.Length == 0) return null;
        var options = new List<string>();
        for (int i = first; i < end; ++i)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            foreach (var candidate in lines[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = candidate.EndsWith('/') ? candidate[..^1] : candidate;
                if (options.Count >= 128 || name.Length > 255 || name.Length <= leaf.Length ||
                    !name.StartsWith(leaf, StringComparison.Ordinal) ||
                    name.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.'))) return null;
                options.Add(candidate[leaf.Length..]);
            }
        }
        if (options.Count < 2 || options.Count != options.Distinct(StringComparer.Ordinal).Count()) return null;
        return new(options.ToArray());
    }

    // Only remove the suffix we supplied. Never erase the user's prefix.
    internal string Step(bool reverse)
    {
        int erase = index < 0 ? 0 : suffixes[index].Length;
        int start = index < 0 ? (reverse ? 0 : -1) : index;
        index = (start + (reverse ? -1 : 1) + suffixes.Length) % suffixes.Length;
        return new string('\x7f', erase) + suffixes[index];
    }
}
