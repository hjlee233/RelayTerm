using System.Windows;
using Microsoft.Win32;

namespace RelayTerm;

public partial class MainWindow
{
    private readonly Dictionary<UploadDialog, (string Label, double? Fraction)> transfers = [];
    private UploadDialog? displayedTransfer;
    private readonly Dictionary<Tab, UploadDialog> uploads = [];
    private Tab? hoverTarget;
    private bool waitingForUploads;

    private bool CanUpload(Tab t) => !closingTabs && tabs.Contains(t) && t.Profile.Kind == ShellKind.Ssh
        && t.Terminal.IsRunning && !uploads.ContainsKey(t);

    private void EnableUploads(Tab t)
    {
        if (t.Profile.Kind != ShellKind.Ssh) return;
        var directory = new RemoteDirectory();
        string? dragPath = null;
        bool dragging = false;
        t.Terminal.OutputObserved += directory.Observe;
        t.Terminal.CanDropFiles = () => CanUpload(t) && visible.Contains(t);
        t.Terminal.FileDragChanged += over =>
        {
            if (!over && hoverTarget != t) return;
            hoverTarget = over ? t : null;
            if (over)
            {
                dragPath = directory.Current;
                dragging = true;
                var destination = RemoteDirectory.Resolve(t.Profile.Sftp, dragPath);
                Status.Text = $"{t.Name}   ·   SFTP → {destination}";
                Status.ToolTip = Status.Text;
            }
            else { Status.Text = "준비"; Status.ClearValue(ToolTipProperty); }
            UpdateUi();
        };
        t.Terminal.FilesDropped += paths =>
        {
            // Pin the path displayed on drag entry, even if new shell output arrives during the drop.
            string? reported = dragging ? dragPath : directory.Current;
            dragging = false;
            if (CanUpload(t) && visible.Contains(t)) StartUpload(t, paths, reported, t.Profile.Sftp.HideDialog);
        };
        t.CurrentPath = () => directory.Current;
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
            StartUpload(tab, picker.FileNames, tab.CurrentPath?.Invoke());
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
    }

    private void EndUpload(Tab tab)
    {
        if (uploads.TryGetValue(tab, out var dialog)) dialog.EndSession();
        else tab.Transfer.Dispose();
    }

    private void StartUpload(Tab tab, string[] paths, string? directory, bool automatic = false)
    {
        var profile = tab.Profile;
        var original = tab.StoredProfile;
        void Remember(SftpSettings settings)
        {
            if (!tabs.Contains(tab) || !tab.Terminal.IsRunning) return;
            if (original != null)
            {
                tab.StoredProfile = store.SaveSftp(original, settings);
                RefreshSavedTransfers();
            }
            tab.Profile = tab.Profile with { Sftp = settings };
        }

        var dialog = new UploadDialog(profile, paths, directory, tab.Transfer,
            (algorithm, fingerprint) => VerifyServer(tab, profile, algorithm, fingerprint), Remember)
            { Owner = this, Icon = Icon };
        uploads.Add(tab, dialog);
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
            if (waitingForUploads && uploads.Count == 0) Dispatcher.InvokeAsync(Close);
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
