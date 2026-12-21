using RelayTerm;

internal static partial class Program
{
    private static void WheelScreenModes()
    {
        foreach (int mode in new[] { 47, 1047, 1049 })
        {
            var wheel = new TerminalWheel();
            Check(wheel.Scroll(-120, 1, 1) == null, "Never send a key to the prompt.");
            foreach (char c in $"abc\x1b[?{mode}h") wheel.Observe(c.ToString());
            Check(wheel.Scroll(-120, 1, 1) == "\x1b[6~" && wheel.Scroll(120, 1, 1) == "\x1b[5~",
                "Alternate screen must page down and up.");
            wheel.Observe($"\x1b[?{mode}l");
            Check(wheel.Scroll(120, 1, 1) == null, "History not restored after pager exit.");
        }
    }

    private static void WheelMouseReports()
    {
        var wheel = new TerminalWheel();
        wheel.Observe("\x1b[?1006h");
        Check(wheel.Scroll(120, 2, 5) == null, "Mouse encoding alone must not enable reports.");
        wheel.Observe("\x1b[?1049h\x1b[?1006;10");
        wheel.Observe("00h\x1b[?1002h");
        Check(wheel.Scroll(120, 123, 12) == "\x1b[<64;123;12M" &&
            wheel.Scroll(-120, 123, 12) == "\x1b[<65;123;12M", "Vim wheel report or position incorrect.");
        wheel.Observe("\x1b[?1006;1000l\x1b[?1002l");
        Check(wheel.Scroll(-120, 2, 5) == "\x1b[6~", "Disabling mouse must restore paging.");
        wheel.Observe("\x1b[?1003h");
        Check(wheel.Scroll(120, 1, 2) == "\x1b[M\u0060!\"", "Invalid classic wheel encoding.");
        wheel.Observe("\x1b[?1015h");
        Check(wheel.Scroll(-120, 4, 7) == "\x1b[97;4;7M", "Invalid urxvt wheel encoding.");
        wheel.Observe("\x1b[?1016h");
        Check(wheel.Scroll(120, 4, 7, false, 35, 112) == "\x1b[<64;35;112M", "Wrong pixel report.");
        wheel.Observe("\x1b[?1049l");
        Check(wheel.Scroll(120, 1, 2) == null, "Mouse reports escaped to normal screen.");
    }

    private static void WheelPrecision()
    {
        var wheel = new TerminalWheel();
        wheel.Observe("\x1b[?1049h");
        Check(wheel.Scroll(45, 1, 1) == "" && wheel.Scroll(45, 1, 1) == "" &&
            wheel.Scroll(30, 1, 1) == "\x1b[5~", "Partial wheel deltas lost.");
        Check(wheel.Scroll(-240, 1, 1) == "\x1b[6~\x1b[6~", "Multiple ticks must not collapse.");
        wheel.Scroll(-80, 1, 1);
        wheel.Observe("\x1b[?1049l\x1b[?1049h");
        Check(wheel.Scroll(-40, 1, 1) == "", "A previous program leaked a partial tick.");
    }

    private static void WheelControlStrings()
    {
        var wheel = new TerminalWheel();
        wheel.Observe("vim less \x1b]0;title\x1b[?1049h\a\x1bP\x1b[?1000h\x1b\\");
        wheel.Observe("\x1b[?1048h\x1b[?1049$p\x1b[?10\x18" + "49h");
        wheel.Observe("\x1b[?" + new string('0', 2048) + "1049h");
        Check(wheel.Scroll(-120, 1, 1) == null, "Unrelated output must not affect the prompt.");
        wheel.Observe("\x1b[?1049h\x1b[?1006;1000h\u001bc");
        Check(wheel.Scroll(120, 1, 1) == null, "Terminal reset left wheel mode enabled.");
    }

    private static void WheelConPty()
    {
        var wheel = new TerminalWheel();
        wheel.Observe("\x1b[?1049h");
        Check(wheel.Scroll(120, 3, 4, true) == "\x1b[33;73;0;1;256;1_\x1b[33;73;0;0;256;1_" &&
            wheel.Scroll(-120, 3, 4, true) == "\x1b[34;81;0;1;256;1_\x1b[34;81;0;0;256;1_",
            "ConPTY paging must send enhanced key down and up.");
    }
}
