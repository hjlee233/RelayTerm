using System.Windows;
using System.Windows.Controls;
using RelayTerm;

internal static partial class TabTests
{
    private sealed class NavigationTerminal : IBrowserTerminal
    {
        public bool IsSsh => true;
        public bool IsRunning => true;
        public bool LoginUnverified { get; set; }
        public bool IsFullScreen { get; set; }
        public RemoteDirectory Directory { get; } = new();
        public event Action<string> OutputObserved;
        public Func<CancellationToken, Task<string>> DirectoryProbe => null;
        public Func<CancellationToken, Task<string>> ShellProbe { get; set; } = _ => Task.FromResult("/initial");
        internal Action<string> OnSend;
        internal readonly List<string> Commands = [];
        public void Send(string input)
        {
            Commands.Add(input);
            Directory.ObserveInput(input);
            if (OnSend == null) Report("/srv/it's here");
            else OnSend(input);
        }
        internal void Report(string path)
        {
            string output = $"\x1b]133;A\a\x1b]1337;CurrentDir={path}\a$ \x1b]133;B\a";
            Directory.Observe(output);
            OutputObserved?.Invoke(output);
        }
    }

    private static async Task CheckBrowserNavigation()
    {
        var terminal = new NavigationTerminal();
        var profile = new Profile("demo", "", ShellKind.Ssh, "test.invalid", 22, "lab")
        {
            Sftp = new SftpSettings { PathSync = PathSyncMode.SftpToSsh, Bookmarks = [new("작업", "/srv/it's here")] }
        };
        var files = new TestBrowserFiles();
        bool current = true;
        using var page = new SftpBrowserPane("test", terminal, profile, files) { CurrentTab = () => current };
        int confirmations = 0;
        page.ConfirmOpenSshLogin = (_, _) => { confirmations++; return false; };
        var host = new Window { Owner = window, Content = page, Width = 264, Height = 540, Left = -4000,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Choose(Button button, int index)
        {
            Click(button);
            var menu = button.ContextMenu;
            var item = (MenuItem)menu.Items[index];
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        async Task Idle()
        {
            for (int i = 0; i < 120 && !page.GoButton.IsEnabled; i++) await Task.Delay(25);
            Check(page.GoButton.IsEnabled, "navigation reached idle");
        }
        try
        {
            host.Show();
            page.Resume();
            await Idle();
            terminal.Report("/initial");
            Check(terminal.Commands.Count == 0, "Opening the browser never sends a command");
            var edit = host.Dispatcher.InvokeAsync(() =>
            {
                var dialog = Application.Current.Windows.OfType<BookmarkDialog>().Single();
                dialog.Label.Text = "홈";
                Click(dialog.SaveButton);
                if (dialog.IsVisible) dialog.Close();
            });
            Click(page.Star);
            await edit;
            Check(page.Profile.Sftp.Bookmarks.Last() == new SftpBookmark("홈", "/home/lab") &&
                Equals(page.Star.Content, "★"), "star saves current directory and refreshes state");
            Check(page.Star.Foreground == page.FindResource("BookmarkFilled"), "bookmarked star uses the theme");
            Click(page.Star);
            Check(page.Profile.Sftp.Bookmarks.Length == 1 && Equals(page.Star.Content, "☆") &&
                page.Star.Foreground == page.FindResource("BookmarkEmpty"), "star removes bookmark immediately");
            Choose(page.BookmarkButton, 0);
            await Idle();
            Check(terminal.Commands.SequenceEqual(new[] { "cd '/srv/it'\\''s here'\r" }) &&
                page.PathBox.Text == "/srv/it's here" && Equals(page.Star.Content, "★"),
                "bookmark opens first, then sends one quoted cd to the bound shell");
            var listing = page.Files.ItemsSource;
            page.Files.SelectedIndex = 0;
            files.Denied = "/srv/it's here/Documents";
            page.OpenFolderItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Idle();
            Check(page.PathBox.Text == "/srv/it's here" && Equals(page.Star.Content, "★") &&
                page.Files.ItemsSource == listing && page.Files.SelectedIndex == 0 && page.Files.IsEnabled &&
                page.UpButton.IsEnabled && page.Login.Visibility == Visibility.Collapsed &&
                page.Info.Text.Contains("권한") && terminal.Commands.Count == 1,
                "denied child preserves the address, selection, parent navigation and SSH directory");
            page.PathBox.Text = files.Denied;
            Click(page.GoButton);
            await Idle();
            Check(page.PathBox.Text == "/srv/it's here" && page.Files.ItemsSource == listing &&
                terminal.Commands.Count == 1, "denied typed path restores the last successful listing");
            files.Denied = null;
            Click(page.RefreshButton);
            await Idle();
            page.PathBox.Text = "/missing";
            Check(!page.Star.IsEnabled, "cannot bookmark unconfirmed path");
            Click(page.GoButton);
            await Idle();
            Check(terminal.Commands.Count == 1, "refresh and failed listing do not send cd");
            terminal.IsFullScreen = true;
            Click(page.HomeButton);
            await Idle();
            terminal.IsFullScreen = false;
            terminal.Directory.ObserveInput("draft");
            Click(page.UpButton);
            await Idle();
            Check(terminal.Commands.Count == 1, "no writes during full-screen applications or partial input");
            terminal.Directory.ObserveInput("\r");
            terminal.Report("/initial");
            var probe = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            terminal.ShellProbe = _ => probe.Task;
            Click(page.HomeButton);
            current = false;
            probe.SetResult("/initial");
            await Idle();
            current = true;
            Check(terminal.Commands.Count == 1, "switching active tab during the probe cancels the send");
            terminal.ShellProbe = _ => Task.FromResult("/initial");
            Choose(page.Follow, 3);
            Choose(page.BookmarkButton, 0);
            await Idle();
            Check(terminal.Commands.Count == 1 && page.Profile.Sftp.PathSync == PathSyncMode.Off,
                "independent mode opens bookmarks without touching the shell");
            Choose(page.SyncNow, 1);
            await Idle();
            Check(terminal.Commands.Count == 2 && page.Profile.Sftp.PathSync == PathSyncMode.Off,
                "one-shot send leaves independent mode unchanged");
            Choose(page.Follow, 0);
            terminal.Report("/follow");
            await Task.Delay(550);
            Check(page.PathBox.Text == "/follow" && terminal.Commands.Count == 2, "bidirectional shell changes do not loop");
            files.Denied = "/srv/it's here";
            Choose(page.BookmarkButton, 0);
            await Idle();
            Check(page.PathBox.Text == "/follow" && terminal.Commands.Count == 2 && page.Files.IsEnabled,
                "denied bookmark leaves both panes in place");
            terminal.Report(files.Denied);
            await Task.Delay(550);
            Check(files.Requests.Last() == files.Denied && page.PathBox.Text == "/follow" &&
                page.UpButton.IsEnabled && terminal.Commands.Count == 2, "denied shell follow keeps the current folder");
            files.Denied = null;
            Choose(page.BookmarkButton, 0);
            await Idle();
            await Task.Delay(500);
            Check(terminal.Commands.Count == 3 && page.PathBox.Text == "/srv/it's here", "bidirectional bookmark sends once");
            Choose(page.Follow, 2);
            terminal.LoginUnverified = true;
            Click(page.HomeButton);
            await Idle();
            Check(terminal.Commands.Count == 3, "OpenSSH login state never triggers automatic input");
            Choose(page.Follow, 3);
            files.Denied = "/app/docker";
            page.PathBox.Text = "/app";
            Click(page.GoButton);
            await Idle();
            page.PathBox.Text = files.Denied;
            Click(page.GoButton);
            await Idle();
            Click(page.UpButton);
            await Idle();
            Check(page.PathBox.Text == "/" && page.Files.IsEnabled && !page.UpButton.IsEnabled,
                "going up after /app/docker is denied goes from /app to root");
            files.Denied = "/home/lab";
            Click(page.HomeButton);
            await Idle();
            Click(page.RefreshButton);
            await Idle();
            Check(page.Files.Items.Count == 0 && page.UpButton.IsEnabled && !page.Star.IsEnabled &&
                page.Login.Visibility == Visibility.Collapsed, "revoked access clears stale rows but allows going up");
            Click(page.UpButton);
            await Idle();
            Check(page.PathBox.Text == "/home" && page.Files.IsEnabled, "parent recovers from revoked access");
            files.Denied = null;
            terminal.LoginUnverified = false;
            terminal.Directory.ObserveInput("\r");
            string cwd = "/home";
            terminal.Directory.Observe($"\x1b]1337;CurrentDir={cwd}\a");
            terminal.ShellProbe = _ => Task.FromResult(cwd);
            terminal.OnSend = input => cwd = input[4..^2];
            Choose(page.Follow, 0);
            await Task.Delay(350);
            async Task Navigate(string path)
            {
                page.PathBox.Text = path;
                Click(page.GoButton);
                await Idle();
            }
            const string parent = "/home/lab/Downloads";
            const string child = parent + "/test";
            await Navigate(parent);
            await Navigate(child);
            Click(page.UpButton);
            await Idle();
            Check(confirmations == 0 && terminal.Commands.Count == 6 && cwd == parent,
                "no prompt on first or consecutive bidirectional moves without OSC markers");
            terminal.Directory.ObserveInput("ls\r");
            await Navigate("/app");
            Check(confirmations == 0 && cwd == "/app", "verified shell after manual command needs no dialog");
            Choose(page.Follow, 2);
            await Navigate(parent);
            terminal.ShellProbe = _ => Task.FromResult(cwd == child ? null : cwd);
            await Navigate(child);
            Check(cwd == child && page.Info.Text.Contains("미확인"), "late shell result stays unconfirmed");
            int checks = 0;
            terminal.ShellProbe = _ => Task.FromResult(++checks <= 2 ? null : cwd);
            int sentBeforeUp = terminal.Commands.Count;
            Click(page.UpButton);
            await Idle();
            Check(confirmations == 0 && terminal.Commands.Count == sentBeforeUp + 1 &&
                cwd == parent && page.PathBox.Text == cwd && checks >= 3,
                "SFTP to SSH Up waits for a busy foreground shell then sends once without a dialog");
            page.Pause();
            page.Resume();
            await Idle();
            await Navigate("/app");
            Check(confirmations == 0 && cwd == "/app", "returning to the pane does not require a dialog");
            terminal.ShellProbe = _ => Task.FromResult<string>(null);
            await Navigate("/blocked");
            Check(confirmations == 0 && cwd == "/app" && page.Info.Text.Contains("확인") && page.PathBox.Text == "/blocked",
                "failed foreground shell check warns inline and keeps SFTP navigation");
            terminal.ShellProbe = _ => Task.FromResult(cwd);
            Choose(page.SyncNow, 1);
            await Idle();
            Check(confirmations == 0 && cwd == "/blocked", "one-shot movement on verified SSH needs no confirmation");
            int sent = terminal.Commands.Count;
            await Navigate("/blocked");
            Check(terminal.Commands.Count == sent, "same folder needs no cd");
            terminal.ShellProbe = _ => cwd == child
                ? Task.FromException<string>(new TimeoutException()) : Task.FromResult(cwd);
            await Navigate(child);
            terminal.ShellProbe = _ => Task.FromResult(cwd);
            Click(page.UpButton);
            await Idle();
            Check(confirmations == 0 && cwd == parent && terminal.Commands.Count == sent + 2,
                "Up after a probe timeout does not repeat cd or prompt");
            sent = terminal.Commands.Count;
            terminal.ShellProbe = _ => Task.FromResult<string>(null);
            page.PathBox.Text = "/interrupt";
            Click(page.GoButton);
            terminal.Directory.ObserveInput("draft");
            terminal.ShellProbe = _ => Task.FromResult(cwd);
            await Idle();
            Check(terminal.Commands.Count == sent && confirmations == 0 && page.Info.Text.Contains("입력"),
                "typing while waiting cancels the pending cd");
            terminal.Directory.ObserveInput("\r");
            terminal.Directory.Observe("\x1b]133;C\a");
            await Navigate("/executing");
            Check(terminal.Commands.Count == sent && confirmations == 0, "running command blocks automatic input");
            terminal.Directory.Observe("\x1b]133;D;0\a\x1b]133;A\a");
            page.PathBox.Text = "/ready";
            Click(page.GoButton);
            Check(terminal.Commands.Count == sent, "wait for the end of an incomplete prompt");
            terminal.Directory.Observe("\x1b]133;B\a");
            await Idle();
            Check(terminal.Commands.Count == sent + 1 && cwd == "/ready" && confirmations == 0,
                "ready prompt resumes the same move without a confirmation");
            var theme = ThemeManager.Current;
            try
            {
                foreach (var name in new[] { "Enterprise", "Matrix", "Cyberpunk", "Jarvis" })
                {
                    ThemeManager.Apply((UiTheme)ThemeItem(name).Tag);
                    host.UpdateLayout();
                    Check(page.Follow.ActualWidth > 0 && page.PathBox.ActualWidth > 90 &&
                        page.Follow.TranslatePoint(new Point(page.Follow.ActualWidth, 0), page).X <=
                        page.SyncNow.TranslatePoint(new Point(), page).X + 1, name + " compact browser layout");
                }
            }
            finally { ThemeManager.Apply(theme); }
        }
        finally { host.Close(); }
    }
}
