using System.Windows;
using Renci.SshNet;

namespace RelayTerm;

internal sealed record RemoteListing(string Directory, string User, IReadOnlyList<RemoteEntry> Entries);

internal interface IBrowserFiles : IDisposable
{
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

    public Task<DownloadResult> DownloadAsync(IReadOnlyList<RemoteEntry> selection, string destination,
        IProgress<DownloadProgress> progress, CancellationToken token)
    {
        if (listedBy is not { IsConnected: true } client)
            throw new InvalidOperationException("연결이 끊어졌습니다. 목록을 새로 고친 뒤 다시 선택하세요.");
        return Task.Run(() => RemoteFiles.DownloadAsync(client, selection, destination, progress, token), token);
    }

    public void Dispose() => session.Dispose();
}

public partial class MainWindow
{
    private readonly HashSet<SftpBrowserPane> pendingDownloads = [];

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

    private void CloseBrowser(Tab tab)
    {
        if (tab.Browser is not { } browser) return;
        tab.Browser = null;
        if (BrowserHost.Content == browser) BrowserHost.Content = null;
        browser.Dispose();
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
            if (!browser.Downloading && (browser.Profile != tab.Profile ||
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
            selected.Browser = new SftpBrowserPane(selected.Name, selected.Terminal, profile, remote);
            selected.Browser.DownloadStateChanged += (pane, message) =>
            {
                if (pane.Downloading) pendingDownloads.Add(pane);
                else pendingDownloads.Remove(pane);
                if (waitingForUploads && uploads.Count == 0 && pendingDownloads.Count == 0)
                    Dispatcher.InvokeAsync(Close);
                if (!closingTabs)
                {
                    Status.Text = $"{selected.Name}   ·   {message}";
                    UpdateBrowser();
                }
            };
        }
        BrowserHost.Content = selected.Browser;
        selected.Browser.Resume();
    }
}
