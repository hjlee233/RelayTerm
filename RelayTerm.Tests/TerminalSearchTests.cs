using RelayTerm;

internal static partial class Program
{
    private static void SearchOutput()
    {
        var buffer = new TerminalSearchBuffer();
        const string raw = "\x1b[1;32m한글\x1b[0m\t🔎\r\n\x1b]7;file://server/path\x1b\\" +
            "\x1bPprivate\x1b\\\x1b]0;title\a\x1b(Bdone!\b.\r\n10%\r100%\x1b[K";
        foreach (char c in raw) buffer.Observe(c.ToString());
        Check(buffer.Snapshot() == "한글\t🔎\ndone.\n100%", "Search should strip VT metadata, styling and progress redraws.");
        buffer.Observe("\r\x1b[2Kfinal");
        Check(buffer.Snapshot().EndsWith("\nfinal"), "Erased progress leaked into search.");
        buffer.Observe("\x1b[3Jafter");
        Check(buffer.Snapshot() == "after", "Erase scrollback must remove old text.");
        buffer.Observe("\x1b]0;hid");
        buffer.Clear();
        buffer.Observe("den\asafe");
        Check(buffer.Snapshot() == "safe", "Clear exposed a partial control string.");
    }

    private static void SearchLimits()
    {
        var buffer = new TerminalSearchBuffer();
        buffer.Observe("evict\n" + new string('\n', TerminalSearchBuffer.MaxLines));
        Check(buffer.Snapshot() == new string('\n', TerminalSearchBuffer.MaxLines), "Line retention limit failed.");
        buffer.Observe(new string('x', TerminalSearchBuffer.MaxChars * 2) + "end");
        var output = buffer.Snapshot();
        Check(output.Length <= TerminalSearchBuffer.MaxChars && output.EndsWith("end"), "Unbroken output exceeded search limit.");
        buffer.Clear(close: true);
        buffer.Observe("late reader");
        Check(buffer.Snapshot().Length == 0, "Closing a tab must discard its search buffer.");
    }

    private static void SearchMatches()
    {
        const string text = "한글 Foo\nfoo\n한글";
        Check(TerminalSearchBuffer.Matches(text, "foo", false).SequenceEqual([3, 7]), "Case-insensitive search failed.");
        Check(TerminalSearchBuffer.Matches(text, "foo", true).SequenceEqual([7]), "Case-sensitive search failed.");
        Check(TerminalSearchBuffer.Matches(text, "한글", false).SequenceEqual([0, 11]), "Hangul search failed.");
        Check(TerminalSearchBuffer.Matches(text, "", false).Count == 0, "Blank query returned matches.");
        Check(TerminalSearchBuffer.Matches("a.*.*", ".*", false).SequenceEqual([1, 3]), "Search must be literal.");
    }
}
