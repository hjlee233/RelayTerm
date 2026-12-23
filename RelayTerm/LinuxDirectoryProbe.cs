namespace RelayTerm;

// Run only on a new exec channel of the *same* authenticated SSH transport as
// the tab's PTY. A separate ssh login would have a different parent process.
internal static class LinuxDirectoryProbe
{
    // The two direct children must be this exec channel and a single idle
    // foreground PTY session leader. Never search the host by user or recency.
    internal static readonly string Command = BuildCommand(false);
    internal static readonly string ShellCommand = BuildCommand(true);

    private static string BuildCommand(bool requireShell) => $$"""
        exec /bin/sh -c '
        set -efu
        export LC_ALL=C
        case "$(cat /proc/$PPID/comm)" in sshd|sshd-session) ;; *) exit 1 ;; esac
        set -- $(cat /proc/$PPID/task/$PPID/children)
        [ "$#" = 2 ] || exit 1
        if [ "$1" = "$$" ]; then pid=$2
        elif [ "$2" = "$$" ]; then pid=$1
        else exit 1
        fi
        check_shell() {
            {{(requireShell ? ShellChecks : "")}}
            stat=$(cat "/proc/$pid/stat") || exit 1
            set -- ${stat##*) }
            [ "$2" = "$PPID" ] && [ "$3" = "$pid" ] && [ "$4" = "$pid" ] &&
            [ "$5" != 0 ] && [ "$6" = "$pid" ] || exit 1
            case "$(readlink /proc/$pid/fd/0)" in /dev/pts/[0-9]*) ;; *) exit 1 ;; esac
        }
        check_shell
        printf "RelayTerm-CWD\n"
        readlink "/proc/$pid/cwd"
        check_shell
        '
        """;

    // For a PTY write require a known POSIX shell, not just any foreground process.
    private const string ShellChecks = """
        case "$(readlink /proc/$pid/exe)" in */bash|*/zsh|*/dash|*/sh|*/ksh) ;; *) exit 1 ;; esac
        children=$(cat /proc/$pid/task/$pid/children) || exit 1
        [ -z "$children" ] || exit 1
        """;

    internal static string? Parse(string output)
    {
        const string marker = "RelayTerm-CWD\n";
        if (!output.StartsWith(marker, StringComparison.Ordinal) ||
            !output.EndsWith('\n') || output.Length <= marker.Length + 1) return null;
        var path = output[marker.Length..^1];
        return RemoteDirectory.SafePath(path) && !path.EndsWith(" (deleted)", StringComparison.Ordinal)
            ? path : null;
    }
}
