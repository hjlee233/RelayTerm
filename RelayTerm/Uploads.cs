using System.Windows;
using Microsoft.Win32;

namespace RelayTerm;

public partial class MainWindow
{
    private readonly Dictionary<UploadDialog, (string Label, double? Fraction)> transfers = [];
    private UploadDialog? displayedTransfer;
    private readonly Dictionary<Tab, UploadDialog> uploads = [];
    private Tab? hoverTarget;
    private bool waitingForTransfers;

    private bool CanUpload(Tab t) => !closingTabs && tabs.Contains(t) && t.Profile.Kind == ShellKind.Ssh
        && t.Terminal.IsRunning && t.PendingDrop == null && t.Browser is not { Uploading: true } and not { Editing: true }
        && !uploads.ContainsKey(t);

    private static UploadLookup Lookup(Tab t) =>
        new(t.Profile, t.Directory.CurrentFor(t.Profile.Host), t.Terminal.DirectoryProbe);

    private void EnableUploads(Tab t)
    {
        if (t.Profile.Kind != ShellKind.Ssh) return;
        t.Terminal.OutputObserved += t.Directory.Observe;
        t.Terminal.CanDropFiles = () => CanUpload(t) && visible.Contains(t);
        t.Terminal.FileDragChanged += over => PreviewUpload(t, over);
        t.Terminal.FilesDropped += paths =>
        {
            if (CanUpload(t) && visible.Contains(t)) ResolveUpload(t, paths, dropped: true);
        };
    }

    private async void PreviewUpload(Tab t, bool over)
    {
        if (!over)
        {
            // OLE queues FilesDropped at Background priority before raising
            // leave. Discard an unclaimed preview only after that callback.
            var previous = t.Preview;
            if (previous != null) _ = Dispatcher.InvokeAsync(() =>
            {
                if (t.Preview != previous) return;
                t.Preview = null;
                previous.Dispose();
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (hoverTarget != t) return;
            hoverTarget = null;
            Status.Text = "준비";
            Status.ClearValue(ToolTipProperty);
            UpdateUi();
            return;
        }

        hoverTarget = t;
        t.Preview?.Dispose();
        var preview = t.Preview = Lookup(t);
        Status.Text = $"{t.Name}   ·   SFTP 경로 확인 중…";
        Status.ToolTip = Status.Text;
        UpdateUi();
        var location = await preview.Result;
        if (hoverTarget != t || t.Preview != preview || !CanUpload(t)) return;
        string note = location.Confirm ? "  ·  경로 확인 필요" : "";
        Status.Text = $"{t.Name}   ·   SFTP → {location.Path}{note}";
        Status.ToolTip = Status.Text;
    }

    private async void ResolveUpload(Tab tab, string[] files, bool dropped)
    {
        // Claim the preview immediately, including an in-flight result. Never
        // re-resolve against whichever tab happens to be active on completion.
        var lookup = dropped && tab.Preview != null ? tab.Preview : Lookup(tab);
        if (dropped) tab.Preview = null;
        tab.PendingDrop = lookup;
        if (!lookup.Result.IsCompleted)
        {
            Status.Text = $"{tab.Name}   ·   SFTP 경로 확인 중…";
            UpdateUi();
        }

        var location = await lookup.Result;
        if (tab.PendingDrop != lookup) return; // EndUpload already cancelled it.
        tab.PendingDrop = null;
        lookup.Dispose();
        if (!CanUpload(tab)) return;
        if (tab.Profile != lookup.Profile)
        {
            Status.Text = "세션 설정이 변경되었습니다. 업로드할 파일을 다시 선택하세요.";
            UpdateUi();
            return;
        }
        if (hoverTarget == null) Status.Text = "준비";
        StartUpload(tab, files, location, dropped && tab.Profile.Sftp.HideDialog && !location.Confirm);
    }

    private void PickUpload(object sender, RoutedEventArgs e)
    {
        if (active != null) PickUpload(active);
    }

    private void PickUpload(Tab tab)
    {
        if (!CanUpload(tab)) return;
        var picker = new OpenFileDialog { AddToRecent = false, Title = "업로드할 파일 선택", Multiselect = true };
        if (picker.ShowDialog(this) == true && CanUpload(tab))
            ResolveUpload(tab, picker.FileNames, dropped: false);
    }

    // Follow SFTP-only edits on an open tab without changing its SSH login.
    // Never bind a live tab to a different server or account with the same name.
    private void RefreshSavedTransfers()
    {
        foreach (var tab in tabs)
        {
            if (uploads.ContainsKey(tab) || tab.StoredProfile is not { } original) continue;
            var latest = store.Profiles.FirstOrDefault(p => p.SameTarget(original)
                && p.Folder.Equals(original.Folder, StringComparison.OrdinalIgnoreCase)
                && p.Name.Equals(original.Name, StringComparison.OrdinalIgnoreCase));
            if (latest == original) continue;
            if (latest == null)
            {
                tab.Transfer.Reset();
                tab.DetachedSession = original;
                tab.StoredProfile = null;
                tab.Profile = tab.Profile with { Sftp = tab.Profile.Sftp with { HideDialog = false } };
                continue;
            }
            if (latest.CredentialId != original.CredentialId || latest.Identity != original.Identity || latest.Auth != original.Auth)
            {
                tab.Transfer.Reset();
                if (tab.Profile.SameTarget(original))
                    tab.Profile = tab.Profile with { Auth = latest.Auth, Identity = latest.Identity, CredentialId = latest.CredentialId };
            }
            tab.StoredProfile = latest;
            tab.Profile = tab.Profile with { Sftp = latest.Sftp.ForEdit(latest, tab.Profile) };
            tab.Transfer.Bind(tab.Profile);
        }
        UpdateBrowser();
    }

    private void EndUpload(Tab tab)
    {
        CloseBrowser(tab);
        var pending = tab.PendingDrop;
        var preview = tab.Preview;
        tab.PendingDrop = tab.Preview = null;
        pending?.Dispose();
        preview?.Dispose();
        if (hoverTarget == tab) hoverTarget = null;
        if (uploads.TryGetValue(tab, out var dialog)) dialog.EndSession();
        else tab.Transfer.Dispose();
    }

    private void StartUpload(Tab tab, string[] paths, UploadLocation directory, bool automatic)
    {
        var profile = tab.Profile;
        var original = tab.StoredProfile;
        bool saved = original != null && profile.SameTarget(original);
        void Remember(SftpSettings settings)
        {
            if (!tabs.Contains(tab) || !tab.Terminal.IsRunning) return;
            if (saved)
            {
                tab.StoredProfile = store.SaveSftp(original!, settings);
                SyncSessionRow(original!, tab.StoredProfile);
                RefreshSavedTransfers();
            }
            tab.Profile = tab.Profile with { Sftp = settings };
        }

        async Task<bool> VerifyPath(CancellationToken token)
        {
            if (!tabs.Contains(tab) || !tab.Terminal.IsRunning || tab.Profile != profile) return false;
            if (directory.Source == PathSource.Default) return true;
            // A nested SSH session can report a path from a different host.
            var latest = tab.Directory.CurrentFor(profile.Host);
            return await UploadLookup.VerifyAsync(profile, directory, latest, tab.Terminal.DirectoryProbe, token);
        }

        var dialog = new UploadDialog(profile, paths, directory, tab.Transfer,
            (algorithm, fingerprint) => VerifyServer(tab, profile, algorithm, fingerprint), Remember, saved, VerifyPath)
            { Owner = this, Icon = Icon };
        uploads.Add(tab, dialog);
        dialog.Uploaded += path => tab.Browser?.UploadedTo(path);
        dialog.ProgressChanged += (label, fraction) =>
        {
            string text = $"↑  {tab.Name}   ·   {label}";
            transfers[dialog] = (text, fraction);
            RefreshTransferStatus();
        };
        dialog.FinishedStep += () =>
        {
            if (transfers.Remove(dialog, out var last) && !closingTabs && hoverTarget == null)
                Status.Text = last.Label;
            RefreshTransferStatus();
        };
        dialog.Closed += (_, _) =>
        {
            uploads.Remove(tab);
            transfers.Remove(dialog);
            if (!tabs.Contains(tab) || !tab.Terminal.IsRunning) tab.Transfer.Dispose();
            if (waitingForTransfers && uploads.Count == 0 && browserTransfers.Count == 0) Dispatcher.InvokeAsync(Close);
            if (!closingTabs)
            {
                RefreshSavedTransfers();
                UpdateUi();
            }
        };
        UpdateUi();
        // The file menu is an explicit way to review a destination even in automatic mode.
        dialog.Start(automatic);
    }

    private void RefreshTransferStatus()
    {
        if (displayedTransfer == null || !transfers.ContainsKey(displayedTransfer))
            displayedTransfer = transfers.Keys.FirstOrDefault();
        bool show = displayedTransfer != null && hoverTarget == null;
        TransferStatus.Visibility = Shown(show);
        Status.Visibility = Shown(!show);
        if (!show) return;
        var (text, fraction) = transfers[displayedTransfer!];
        TransferLabel.Text = text;
        TransferLabel.ToolTip = text;
        TransferBar.IsIndeterminate = fraction == null;
        TransferBar.Value = fraction ?? 0;
        CycleTransfer.Visibility = Shown(transfers.Count > 1);
        CycleTransfer.Content = $"{transfers.Keys.ToList().IndexOf(displayedTransfer!) + 1}/{transfers.Count} ›";
    }

    private void NextUpload(object sender, RoutedEventArgs e)
    {
        if (transfers.Count < 2) return;
        var jobs = transfers.Keys.ToList();
        displayedTransfer = jobs[(jobs.IndexOf(displayedTransfer!) + 1) % jobs.Count];
        RefreshTransferStatus();
    }

    private void CancelUpload(object sender, RoutedEventArgs e) => displayedTransfer?.Cancel();
}
