using RelayTerm;

internal static partial class Program
{
    private static void TabCycle()
    {
        var response = new TerminalSearchBuffer();
        response.Observe("\r\n\x1b[34mDesktop/\x1b[0m  Documents/");
        response.Observe(" Downloads/\r\n❯ cd D");
        var prefix = TabCandidates.Word("❯ cd D");
        var cycle = TabCandidates.Parse(prefix!, response.Snapshot())!;
        Check(cycle.Step(false) == "esktop/" && cycle.Step(false) == new string('\x7f', 7) + "ocuments/" &&
            cycle.Step(false) == new string('\x7f', 9) + "ownloads/" &&
            cycle.Step(false) == new string('\x7f', 9) + "esktop/" &&
            cycle.Step(true) == new string('\x7f', 7) + "ownloads/", "Tab forward/backward wrap");
        Check(TabCandidates.Parse("~/바", "바다/  바람/\n$ cd ~/바")!.Step(true) == "람/", "Nested paths and Korean");
        var zle = new TerminalSearchBuffer();
        zle.Observe("\a\r\r\n\x1b[JDesktop/    Documents/  Downloads/\x1b[A\x1b[0m\x1b[27m\x1b[24m\r\x1b[2Ccd D\x1b[K".Replace('\r', '\n'));
        Check(TabCandidates.Parse("D", zle.Snapshot())?.Step(false) == "esktop/", "ZLE cursor-up redraw");
        Check(TabCandidates.Parse("D", "cd D\nDesktop/ Documents/ Downloads/\n\n")?.Step(false)
            == "esktop/", "ConPTY redraws the prompt above the list");
    }

    private static void TabReject()
    {
        foreach (string line in new[] { "Desktop/ Documents/\n$ cd Desktop/", "D1 D2\nPassword: ",
            "D1 D2;echo\n$ cd D", "D1 D2$()\n$ cd D", "D1 D2\n$ cd X", "D1 D1\n$ cd D", "D1\n$ cd D",
            "D1 D2\ntest\n$ cd D", "D1 D2\n$ cd D\n" })
            Check(TabCandidates.Parse("D", line) == null, "Ignore unsafe or unrelated lists");
    }
}
