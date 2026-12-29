using System.Windows;
using System.Windows.Controls;
using RelayTerm;

internal static partial class TabTests
{
    private sealed class TestBrowserFiles : IBrowserFiles
    {
        internal bool Ended, Block;
        internal string Denied;
        internal readonly List<string> Requests = [];
        internal string[] Downloads;
        internal readonly List<(string Directory, string[] Names)> Uploaded = [];
        internal readonly List<string> Rendered = [];
        internal readonly List<(string Path, string Name)> Edits = [];
        internal List<RemoteEntry> Editable;
        internal readonly List<(string Source, string[] Items, string Destination)> Moves = [];
        public Task<(int Moved, int Skipped)> MoveAsync(string directory, IReadOnlyList<RemoteEntry> selection,
            string destination, Func<string, OverwriteChoice> conflict, IProgress<int> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Moves.Add((directory, selection.Select(e => e.Name).ToArray(), destination));
            foreach (var entry in selection) Editable.Remove(entry);
            progress.Report(selection.Count);
            return Task.FromResult((selection.Count, 0));
        }
        public Task CreateAsync(string directory, string name, CancellationToken token)
        {
            Edits.Add((directory, name));
            Editable.Add(new(name, directory + "/" + name, true, 0, default));
            return Task.CompletedTask;
        }
        public Task RenameAsync(string directory, RemoteEntry item, string name, CancellationToken token)
        {
            Edits.Add((item.Path, name));
            Editable[Editable.IndexOf(item)] = item with { Name = name, Path = directory + "/" + name };
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string directory, IReadOnlyList<RemoteEntry> selection, IProgress<int> progress, CancellationToken token)
        {
            foreach (var item in selection)
            {
                Edits.Add((item.Path, ""));
                Editable.Remove(item);
            }
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<RemoteEntry>> ChildrenAsync(string path, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<RemoteEntry>>(path.EndsWith("/empty") ? [] : [
                new("empty", path + "/empty", true, 0, default),
                new("한글.txt", path + "/한글.txt", false, 3, default)
            ]);

        public Task WriteAsync(RemoteEntry entry, System.IO.Stream output, Action<int> report, CancellationToken token)
        {
            Rendered.Add(entry.Path);
            output.Write(new byte[] { 1, 3, 5 });
            report(3);
            return Task.CompletedTask;
        }

        public Task UploadAsync(UploadPlan plan, string directory, IProgress<UploadProgress> progress,
            Func<string, OverwriteChoice> conflict, CancellationToken token)
        {
            lock (Uploaded) Uploaded.Add((directory, plan.Items.Select(i => i.RelativePath).ToArray()));
            return Task.CompletedTask;
        }
        internal TaskCompletionSource Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<RemoteListing> ReadAsync(string path, bool prompt, CancellationToken token)
        {
            Requests.Add(path);
            if (path == "/slow") await Wait.Task; // Deliberately finish after a later change.
            if (path == Denied) throw new Renci.SshNet.Common.SftpPermissionDeniedException("Permission denied");
            if (path == "/missing") throw new InvalidOperationException("폴더가 없습니다.");
            if (path == "~") path = "/home/lab";
            if (Editable != null) return new(path, "lab", Editable.ToArray());
            var time = new DateTime(2026, 1, 1);
            return new(path, "lab", [
                new("Documents", path + "/Documents", true, 0, time),
                new("Downloads", path + "/Downloads", true, 0, time),
                new("프로젝트 자료", path + "/프로젝트 자료", true, 0, time),
                new(".profile", path + "/.profile", false, 2146, time),
                new("deployment.log", path + "/deployment.log", false, 15600000, time),
                new("실행 환경 설정 예시 파일 이름이 긴 파일.txt", path + "/example.txt", false, 1320, time),
                new("link", path + "/link", false, 0, time, true)]);
        }

        public async Task<DownloadResult> DownloadAsync(IReadOnlyList<RemoteEntry> selection, string destination,
            IProgress<DownloadProgress> progress, CancellationToken token)
        {
            Downloads = selection.Select(e => e.Path).ToArray();
            if (Block) await Task.Delay(Timeout.Infinite, token);
            return new(2, 0, 648);
        }
        public void Dispose() => Ended = true;
    }

    private static async Task CheckFileBrowser(Profile first, Profile second)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static async Task Until(Func<bool> ready, string message)
        {
            for (int i = 0; i < 80 && !ready(); i++) await Task.Delay(40);
            Check(ready(), "File browser " + message);
        }

        Find<RadioButton>("FileView").RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        Check(Find<StackPanel>("BrowserEmpty").IsVisible && !Find<Grid>("SessionPanel").IsVisible,
            "File browser opens without a connection and shows the SSH hint");
        Call("OpenGroup", (object)new[] { first, second });
        await CheckRunning(2);
        var host = Find<ContentControl>("BrowserHost");
        Check(host.Content == null, "File browser does not connect to local shells");
        var tabs = TabOrder();
        var ssh = new Profile("개발 서버", "", ShellKind.Ssh, "lab.example", 22, "lab");
        var test = new TestBrowserFiles[] { new(), new() };
        var browsers = new SftpBrowserPane[2];
        var terminals = new TerminalPane[2];
        void Report(int index, string path)
        {
            var terminal = terminals[index];
            terminal.Directory.ObserveInput("\r");
            ((Action<string>)Field(terminal, "OutputObserved"))($"\x1b]7;file://lab.example{path}\a");
        }
        for (int i = 0; i < 2; i++)
        {
            var tab = tabs[i];
            var prop = tab.GetType();
            var terminal = terminals[i] = (TerminalPane)prop.GetProperty("Terminal", Flags).GetValue(tab);
            prop.GetProperty("Profile", Flags).SetValue(tab, ssh);
            terminal.OutputObserved += terminal.Directory.Observe;
            browsers[i] = new SftpBrowserPane($"{i + 1}  개발 서버", terminal, ssh, test[i]);
            prop.GetProperty("Browser", Flags).SetValue(tab, browsers[i]);
            Report(i, i == 0 ? "/home/lab" : "/srv/api");
        }
        Call("Select", tabs[0], false);
        var page = browsers[0];
        await Until(() => host.Content == page && page.Files.Items.Count == 7 && page.PathBox.Text == "/home/lab",
            "shows current folder, hidden files and links");
        var draft = Find<TextBox>("Input");
        draft.Clear();
        page.InsertCommand = command => (bool)Call("InsertCommand", tabs[0], command);
        page.Files.SelectedIndex = 3;
        page.EditItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(draft.Text == "vi '/home/lab/.profile'" && !Find<RadioButton>("AllTabs").IsEnabled &&
            Find<Button>("SendButton").IsEnabled, "SFTP command is staged for the original tab only");
        draft.AppendText(" ");
        Call("Select", tabs[1], false);
        Call("SendClick", window, new RoutedEventArgs());
        Check(!Find<Button>("SendButton").IsEnabled && draft.Text.Length > 0 &&
            Find<TextBlock>("Status").Text.Contains("SFTP"), "SFTP draft cannot be sent from a second same-host tab");
        Call("Select", tabs[0], false);
        await Until(() => host.Content == page && page.Files.IsEnabled, "original tab restored");
        Check(Find<Button>("SendButton").IsEnabled, "original tab can send SFTP draft");
        draft.Clear();
        Check(Find<RadioButton>("AllTabs").IsEnabled, "clearing the draft restores normal group commands");
        page.Files.SelectedIndex = 4;
        page.ViewItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(test[0].Rendered.Count == 0 && page.Info.Text.Contains("10 MiB"), "view size checked before download");
        page.Files.SelectedIndex = 3;
        page.ViewItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => !page.Downloading && page.Info.Text.Contains("UTF-8"), "binary rejected before launching Notepad");
        test[0].Rendered.Clear();
        page.Files.SelectedIndex = 6;
        Check(!page.Download.IsEnabled, "File browser cannot download a standalone link");
        page.Files.SelectedIndex = 0;
        page.Files.SelectedItems.Add(page.Files.Items[4]);
        Check(page.Download.IsEnabled && page.Count.Text.Contains("2개"), "File browser multi-selection enables download");
        var side = Find<Grid>("SidePanel");
        var theme = ThemeManager.Current;
        foreach (var choice in new[] { "Enterprise", "Matrix", "Cyberpunk", "Jarvis" })
        {
            ThemeManager.Apply((UiTheme)ThemeItem(choice).Tag);
            await Task.Delay(70);
            foreach (var key in new[] { "BookmarkEmpty", "BookmarkFilled" })
            {
                var brush = (System.Windows.Media.SolidColorBrush)page.FindResource(key);
                Check(TerminalPalette.Contrast(TerminalPalette.Hex(brush.Color),
                    TerminalPalette.Hex(ThemeManager.Current.Colors["FieldBackground"])) >= 3, choice + " " + key);
            }
            CaptureSettings(side, "Browser" + choice);
        }
        ThemeManager.Apply(theme);
        await CheckBrowserEdits(page, test[0]);
        await CheckBrowserMoves(page, test[0]);
        await CheckExplorerDrops(page, test[0]);
        Click(page.HomeButton);
        Report(0, "/home/lab/Downloads");
        await Until(() => page.PathBox.Text == "/home/lab/Downloads", "follows the active shell automatically");
        Click(page.UpButton);
        Check(page.PathBox.Text == "/home/lab", "File browser parent navigation");
        page.ApplyNavigation(ssh with { Sftp = ssh.Sftp with { PathSync = PathSyncMode.Off } });
        Report(0, "/srv/a");
        await Task.Delay(450);
        Check(page.PathBox.Text == "/home/lab", "File browser follow switch pauses navigation");
        page.ApplyNavigation(ssh);
        await Until(() => page.PathBox.Text == "/srv/a", "resumes after follow is enabled");
        Report(0, "/slow");
        await Until(() => test[0].Requests.Last() == "/slow", "starts delayed listing");
        Report(0, "/new");
        await Task.Delay(500);
        test[0].Wait.SetResult();
        await Until(() => page.PathBox.Text == "/new" && page.Files.IsEnabled, "drops stale listing and follows latest path");
        Call("Select", tabs[1], false);
        await Until(() => host.Content == browsers[1] && browsers[1].PathBox.Text == "/srv/api", "isolates same-server tabs");
        Report(0, "/new2");
        await Task.Delay(400);
        Check(!test[0].Requests.Contains("/new2") && browsers[1].PathBox.Text == "/srv/api",
            "File browser ignores output in inactive tabs");
        Call("Select", tabs[0], false);
        await Until(() => page.PathBox.Text == "/new2" && page.Files.IsEnabled, "resolves folder on reactivation");
        var selection = new[] { new RemoteEntry("test", "/new2/test", true, 0, default) };
        await page.SaveAsync(selection, "unused");
        Check(test[0].Downloads.Single() == "/new2/test" && page.Info.Text.Contains("완료"), "File browser download result feedback");
        test[0].Block = true;
        var task = page.SaveAsync(selection, "unused");
        Report(0, "/later");
        await Until(() => Field(page, "pending") != null, "queues a shell path change while downloading");
        Check(page.Downloading && !test[0].Requests.Contains("/later"), "File browser serializes downloads and listings");
        Click(page.Cancel);
        await task;
        await Until(() => page.PathBox.Text == "/later" && !page.Downloading, "processes queued path after cancel");
        page.PathBox.Text = "/missing";
        Click(page.GoButton);
        Check(page.Files.Items.Count == 0 && !page.Download.IsEnabled && page.Info.Text.Contains("폴더가 없습니다"),
            "File browser clears stale selection on folder error");
        Click(page.HomeButton);
        Check(page.Files.Items.Count == 7, "File browser recovers via Home");
        int before = test[0].Requests.Count;
        page.UploadedTo("/unrelated");
        page.UploadedTo("/home/lab");
        Check(test[0].Requests.Count == before + 1, "File browser refreshes after an upload in the displayed directory only");
        var running = page.SaveAsync(selection, "unused");
        Call("Select", tabs[1], false);
        Check(page.Downloading && !running.IsCompleted, "File browser keeps download attached to its original tab");
        Call("CloseBrowser", tabs[0]);
        await running;
        Check(test[0].Ended && !page.Downloading, "File browser cancels a pending download and releases the client");
        Call("Select", tabs[0], false);
        await Until(() => host.Content is SftpBrowserPane { Login.IsVisible: true }, "prompts for SFTP on tabs without stored authentication");
        var manual = (SftpBrowserPane)host.Content;
        Check(manual.PathBox.Text == "/later", "File browser retains current path before SFTP sign-in");
        Find<Button>("TreeToggleButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(host.Content == null && !side.IsVisible, "File browser suspends when the panel is hidden");
        Find<Button>("TreeToggleButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(host.Content == manual && side.IsVisible, "File browser restores its tab when reopened");
        Find<RadioButton>("SessionView").RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        Check(Find<Grid>("SessionPanel").IsVisible && host.Content == null, "File browser returns to session list");
        CloseByMenu(0, "모든 탭");
        Check(test.All(f => f.Ended), "File browser closes both transports on tab close");
    }
}
