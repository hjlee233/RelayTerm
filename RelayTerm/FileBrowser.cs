using System.Windows;
using System.IO;
using Renci.SshNet;

namespace RelayTerm;

internal sealed record RemoteListing(string Directory, string User, IReadOnlyList<RemoteEntry> Entries);

internal interface IBrowserFiles : IDisposable
{
    Task CreateAsync(string directory, string name, CancellationToken token);
    Task RenameAsync(string directory, RemoteEntry item, string name, CancellationToken token);
    Task<(int Moved, int Skipped)> MoveAsync(string directory, IReadOnlyList<RemoteEntry> selection,
        string destination, Func<string, OverwriteChoice> conflict, IProgress<int> progress, CancellationToken token);
    Task DeleteAsync(string directory, IReadOnlyList<RemoteEntry> selection, IProgress<int> progress, CancellationToken token);
    Task<IReadOnlyList<RemoteEntry>> ChildrenAsync(string path, CancellationToken token);
    Task WriteAsync(RemoteEntry entry, Stream output, Action<int> report, CancellationToken token);
    Task UploadAsync(UploadPlan plan, string directory, IProgress<UploadProgress> progress,
        Func<string, OverwriteChoice> conflict, CancellationToken token);
    Task<RemoteListing?> ReadAsync(string path, bool prompt, CancellationToken token);
    Task<DownloadResult> DownloadAsync(IReadOnlyList<RemoteEntry> selection, string destination,
        IProgress<DownloadProgress> progress, CancellationToken token);
}

// The browser never changes the working directory of an upload connection.
// Operations on this transport are serialized by the pane that owns it.
internal sealed class BrowserFiles : IBrowserFiles
{
    private readonly SftpSession session = new();
    private readonly Window owner;
    private readonly Profile profile;
    private readonly Func<string, string, bool> verify;
    private SftpClient? listedBy;

    internal BrowserFiles(Window owner, Profile profile, SftpSession transfer, Func<string, string, bool> verify)
    {
        this.owner = owner;
        this.profile = profile;
        this.verify = verify;
        transfer.CopyLoginTo(session);
    }

    public async Task<RemoteListing?> ReadAsync(string path, bool prompt, CancellationToken token)
    {
        var client = await BrowserLogin.ConnectAsync(owner, session, profile, verify, prompt, token);
        if (client == null) return null;
        token.ThrowIfCancellationRequested();
        var directory = UploadTransfer.Destination(client.WorkingDirectory, path);
        var entries = await Task.Run(() => RemoteFiles.ListAsync(client, directory, token), token);
        listedBy = client;
        return new(directory, client.ConnectionInfo.Username, entries);
    }

    private SftpClient ListedClient => listedBy is { IsConnected: true } client ? client :
        throw new InvalidOperationException("연결이 끊어졌습니다. 목록을 새로 고친 뒤 다시 선택하세요.");

    public Task CreateAsync(string directory, string name, CancellationToken token) =>
        RemoteEdits.CreateAsync(ListedClient, directory, name, token);

    public Task RenameAsync(string directory, RemoteEntry item, string name, CancellationToken token) =>
        RemoteEdits.RenameAsync(ListedClient, directory, item, name, token);

    public Task<(int Moved, int Skipped)> MoveAsync(string directory, IReadOnlyList<RemoteEntry> selection,
        string destination, Func<string, OverwriteChoice> conflict, IProgress<int> progress, CancellationToken token) =>
        RemoteEdits.MoveAsync(ListedClient, directory, selection, destination, conflict, progress, token);

    public Task DeleteAsync(string directory, IReadOnlyList<RemoteEntry> selection, IProgress<int> progress, CancellationToken token) =>
        RemoteEdits.DeleteAsync(ListedClient, directory, selection, progress, token);

    public Task<IReadOnlyList<RemoteEntry>> ChildrenAsync(string path, CancellationToken token) =>
        RemoteFiles.ListAsync(ListedClient, path, token);

    public Task WriteAsync(RemoteEntry entry, Stream output, Action<int> report, CancellationToken token) =>
        RemoteFiles.WriteContentAsync(ListedClient, entry, output, new byte[65536], report, token);

    public Task UploadAsync(UploadPlan plan, string directory, IProgress<UploadProgress> progress,
        Func<string, OverwriteChoice> conflict, CancellationToken token) =>
        UploadTransfer.RunAsync(ListedClient, plan, directory, progress, conflict, token, requireExistingRoot: true);

    public Task<DownloadResult> DownloadAsync(IReadOnlyList<RemoteEntry> selection, string destination,
        IProgress<DownloadProgress> progress, CancellationToken token)
    {
        var client = ListedClient;
        return Task.Run(() => RemoteFiles.DownloadAsync(client, selection, destination, progress, token), token);
    }

    public void Dispose() => session.Dispose();
}

public partial class MainWindow
{
    private readonly HashSet<SftpBrowserPane> browserTransfers = [];

    private void ShowBrowser(object sender, RoutedEventArgs e)
    {
        FileView.IsChecked = true;
        if (!ShowTree.IsChecked) ToggleTree(sender, e);
        UpdateBrowser();
    }

    private void ShowSessions(object sender, RoutedEventArgs e)
    {
        SessionView.IsChecked = true;
        UpdateBrowser();
    }

    // Fills the command box for the current tab only; the user still presses Enter.
    private bool InsertCommand(Tab source, string command)
    {
        if (!string.IsNullOrWhiteSpace(Input.Text) && Input.Text != command &&
            !Confirm("명령 입력란의 내용을 바꿀까요?\n\n" + command)) return false;
        if (source != active || !source.Terminal.IsRunning || closingTabs) return false;
        OnlyCurrent.IsChecked = true;
        sftpCommandTab = new(source);
        Input.Text = command;
        UpdateTargets();
        Input.CaretIndex = command.Length;
        FocusCommands(this, new RoutedEventArgs());
        return true;
    }

    private void CloseBrowser(Tab tab)
    {
        if (tab.Browser is not { } browser) return;
        tab.Browser = null;
        if (BrowserHost.Content == browser) BrowserHost.Content = null;
        browser.Dispose();
    }

    private void SaveBrowserPreferences(Tab tab, SftpBrowserPane pane, SftpSettings settings)
    {
        if (tab != active || tab.Browser != pane || tab.Profile != pane.Profile || !tab.Terminal.IsRunning) return;
        if (tab.StoredProfile is { } stored && stored.SameTarget(tab.Profile))
        {
            if (tabs.Any(t => t.StoredProfile == stored && uploads.ContainsKey(t)))
                throw new InvalidOperationException("업로드를 마친 뒤 설정을 변경하세요.");
            var updated = store.SaveSftp(stored, stored.Sftp.WithNavigation(settings));
            SyncSessionRow(stored, updated);
            foreach (var other in tabs.Where(t => t.StoredProfile == stored))
            {
                other.StoredProfile = updated;
                if (other.Profile.SameTarget(updated))
                    other.Profile = other.Profile with { Sftp = other.Profile.Sftp.WithNavigation(settings) };
            }
        }
        else tab.Profile = tab.Profile with { Sftp = settings };
        UpdateBrowser();
    }

    private void UpdateBrowser()
    {
        bool files = FileView.IsChecked == true;
        TreeTools.Visibility = SessionPanel.Visibility = Shown(!files);
        BrowserPanel.Visibility = Shown(files);
        var selected = files && SidePanel.Visibility == Visibility.Visible &&
            active is { Profile.Kind: ShellKind.Ssh, Terminal.IsRunning: true } ? active : null;
        foreach (var tab in tabs)
        {
            if (tab.Browser is not { } browser) continue;
            // Changing a bookmark or sync mode must not reconnect or lose the current directory.
            if (browser.Profile != tab.Profile && browser.Profile with
                { Sftp = browser.Profile.Sftp.WithNavigation(tab.Profile.Sftp) } == tab.Profile)
                browser.ApplyNavigation(tab.Profile);
            if (!browser.Transferring && (browser.Profile != tab.Profile ||
                (tab != selected && !tab.Profile.Sftp.KeepAlive))) CloseBrowser(tab);
        }
        if (BrowserHost.Content is SftpBrowserPane previous && previous != selected?.Browser)
        {
            previous.Pause();
            BrowserHost.Content = null;
        }
        BrowserEmpty.Visibility = Shown(selected == null);
        if (selected == null || BrowserHost.Content != null) return;
        if (selected.Browser == null)
        {
            var profile = selected.Profile;
            var remote = new BrowserFiles(this, profile, selected.Transfer,
                (algorithm, fingerprint) => VerifyServer(selected, profile, algorithm, fingerprint));
            var pane = selected.Browser = new SftpBrowserPane(selected.Name, selected.Terminal, profile, remote);
            pane.CurrentTab = () => selected == active && selected.Browser == pane && BrowserHost.Content == pane &&
                selected.Profile == pane.Profile && selected.Terminal.IsRunning && !closingTabs;
            pane.MayWrite = () => pane.CurrentTab() && CanUpload(selected);
            pane.InsertCommand = command => pane.CurrentTab() && InsertCommand(selected, command);
            pane.SaveNavigation = settings => SaveBrowserPreferences(selected, pane, settings);
            if (selected.StoredProfile?.SameTarget(profile) == true)
                pane.ManageBookmarks = () =>
                {
                    if (pane.CurrentTab() && selected.StoredProfile is { } saved)
                        EditProfile(saved, saved.Folder, showBookmarks: true);
                };
            selected.Browser.TransferStateChanged += (pane, message) =>
            {
                if (pane.Transferring) browserTransfers.Add(pane);
                else browserTransfers.Remove(pane);
                if (waitingForTransfers && uploads.Count == 0 && browserTransfers.Count == 0)
                    Dispatcher.InvokeAsync(Close);
                if (!closingTabs)
                {
                    Status.Text = $"{selected.Name}   ·   {message}";
                    UploadMenu.IsEnabled = active != null && CanUpload(active);
                    UpdateBrowser();
                }
            };
        }
        BrowserHost.Content = selected.Browser;
        selected.Browser.Resume();
    }
}
