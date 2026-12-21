using System.Windows;
using Microsoft.Win32;

namespace RelayTerm;

public partial class MainWindow
{
    private readonly Dictionary<(string Host, int Port, string User), string> uploadPaths = [];
    private readonly Dictionary<Tab, UploadDialog> uploads = [];
    private Tab? hoverTarget;
    private bool waitingForUploads;

    private bool CanUpload(Tab t) => !closingTabs && tabs.Contains(t) && t.Profile.Kind == ShellKind.Ssh
        && t.Terminal.IsRunning && !uploads.ContainsKey(t);

    private void EnableUploads(Tab t)
    {
        if (t.Profile.Kind != ShellKind.Ssh) return;
        var directory = new RemoteDirectory();
        t.Terminal.OutputObserved += directory.Observe;
        t.Terminal.CanDropFiles = () => CanUpload(t) && visible.Contains(t);
        t.Terminal.FileDragChanged += over =>
        {
            if (!over && hoverTarget != t) return;
            hoverTarget = over ? t : null;
            Status.Text = over ? $"{t.Name}   ·   여기에 놓으면 SFTP 업로드 경로를 확인합니다." : "준비";
            UpdateUi();
        };
        t.Terminal.FilesDropped += paths =>
        {
            if (CanUpload(t) && visible.Contains(t)) StartUpload(t, paths, directory.Current);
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

    private void StartUpload(Tab tab, string[] paths, string? directory)
    {
        var profile = tab.Profile;
        var endpoint = (profile.Host, profile.Port, profile.User);
        var dialog = new UploadDialog(profile, paths, directory, uploadPaths.GetValueOrDefault(endpoint),
            (algorithm, fingerprint) => VerifyServer(tab, profile, algorithm, fingerprint),
            path => uploadPaths[endpoint] = path) { Owner = this };
        uploads.Add(tab, dialog);
        dialog.Closed += (_, _) =>
        {
            uploads.Remove(tab);
            if (waitingForUploads && uploads.Count == 0) Dispatcher.InvokeAsync(Close);
            if (!closingTabs) UpdateUi();
        };
        UpdateUi();
        dialog.Show();
    }
}
