using System.IO;
using System.Windows;

namespace RelayTerm;

public partial class MainWindow
{
    // Never retry by tab number or host. Enter can replace a connection in place.
    private sealed record FailedTab(WeakReference<Tab> Original, string Label, bool Unverified);
    private sealed record FailedCommand(string Source, string Payload, Scope Scope, FailedTab[] Failures);
    private FailedCommand? failedSend;

    private bool TryDeliver(Tab tab, string command)
    {
        if (!tabs.Contains(tab) || !tab.Terminal.IsRunning) return false;
        try { tab.Terminal.Send(command); return true; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException
            or System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    private void SetFailure(FailedCommand? failure)
    {
        failedSend = failure;
        FailedSend.Visibility = Shown(failure != null);
        CommandHint.Visibility = Shown(failure == null);
        FailedSend.Content = failure == null ? null : $"전송 실패 {failure.Failures.Length}개…";
    }

    private void ReviewFailure(object sender, RoutedEventArgs e) => ShowFailedCommand();

    private void ShowFailedCommand()
    {
        if (failedSend is not { } batch) return;
        Tab? RetryTarget(FailedTab item) =>
            item.Original.TryGetTarget(out var tab) && tabs.Contains(tab) && tab.Terminal.IsRunning &&
            (batch.Scope == Scope.Current || !tab.ExcludeFromGroupSend) ? tab : null;

        var dialog = new CommandTargetsDialog(this, batch.Scope, batch.Source, writeClipboard);
        foreach (var item in batch.Failures)
            dialog.AddTarget(item.Label, false, RetryTarget(item) != null, item.Unverified);
        bool retry = dialog.ShowDialog() == true;
        if (failedSend != batch) return;
        if (dialog.Discard) SetFailure(null);
        else if (retry)
        {
            var remaining = new List<FailedTab>();
            for (int i = 0; i < batch.Failures.Length; i++)
            {
                var item = batch.Failures[i];
                if (!dialog.Selected(i) || RetryTarget(item) is not { } tab || !TryDeliver(tab, batch.Payload))
                    remaining.Add(item);
            }
            int sent = batch.Failures.Length - remaining.Count;
            if (sent > 0 && Input.Text == batch.Source) Input.Clear();
            SetFailure(remaining.Count == 0 ? null : batch with { Failures = remaining.ToArray() });
            Status.Text = $"다시 전달 {sent}개  ·  남은 실패 {remaining.Count}개";
        }
        Input.Focus();
    }
}
