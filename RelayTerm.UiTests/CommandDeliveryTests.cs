using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static void CheckCommandTargets()
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static CheckBox[] Rows(Window dialog) => ((StackPanel)dialog.FindName("Rows")).Children.Cast<CheckBox>().ToArray();
        static void Inspect(Action open, Action<Window> inspect)
        {
            var task = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
                try { inspect(dialog); }
                finally { if (dialog.IsVisible) dialog.DialogResult = false; }
            }, DispatcherPriority.Background);
            try
            {
                open();
                if (!task.Task.IsCompleted) throw new InvalidOperationException("Expected command dialog");
                task.Task.GetAwaiter().GetResult();
            }
            finally { task.Abort(); }
        }

        var input = Find<TextBox>("Input");
        var targets = Find<Button>("TargetButton");
        var pane = Panes.Single(p => p.IsVisible);
        var ssh = typeof(TerminalPane).GetProperty("IsSsh", Flags);
        var copy = typeof(MainWindow).GetField("writeClipboard", Flags);
        var original = copy.GetValue(window);
        var retry = Find<Button>("FailedSend");
        string copied = null;
        try
        {
            // Only change the status flag on a local CMD. No SSH client is started.
            ssh.SetValue(pane, true);
            Call("UpdateTargets");
            Check(Find<TextBlock>("LoginNotice").Text.Contains("로그인 미확인 1"), "external login status is explicitly unknown");
            Inspect(() => Click(targets), dialog =>
            {
                CaptureSettings((FrameworkElement)dialog.Content, "CommandTargets");
                Click((Button)dialog.FindName("OmitUnknown"));
                Check(Rows(dialog).Count(b => b.IsChecked == true) == 3, "exclude just the unverified tab");
                Click((Button)dialog.FindName("Apply"));
            });
            Check(((Array)Call("Targets")).Length == 3 && Find<TextBlock>("LoginNotice").Text == "", "excluded tab is omitted from all");
            Find<RadioButton>("OnlyVisible").IsChecked = true;
            input.Text = "echo RETRY^_ONCE";
            Check(((Array)Call("Targets")).Length == 0 && !Find<Button>("SendButton").IsEnabled && targets.IsEnabled,
                "visible group with all tabs excluded can still edit targets");
            Find<RadioButton>("OnlyCurrent").IsChecked = true;
            Check(((Array)Call("Targets")).Length == 1, "direct current send ignores group exclusion");
            Find<RadioButton>("AllTabs").IsChecked = true;
            Inspect(() => Click(targets), dialog =>
            {
                Click((Button)dialog.FindName("CheckAll"));
                Click((Button)dialog.FindName("Apply"));
            });
            ssh.SetValue(pane, false);
            copy.SetValue(window, (Action<string>)(s => copied = s));
            var snapshot = (Array)Call("Targets");
            var tabs = (IList)Field(window, "tabs");
            var first = snapshot.GetValue(0);
            string source = input.Text;
            // Simulate a tab disappearing after the target snapshot, without stopping the test shell.
            tabs.Remove(first);
            try
            {
                Inspect(() => Call("DeliverCommand", snapshot, source, Dispatch.Format(source), Scope.All), dialog =>
                {
                    Check(!Rows(dialog).Single().IsEnabled && !((Button)dialog.FindName("Apply")).IsEnabled,
                        "missing original tab cannot be retried or redirected");
                    Click((Button)dialog.FindName("CopyList"));
                    Check(copied.Contains((string)first.GetType().GetProperty("Name", Flags).GetValue(first)),
                        "failure list copies only the missing target");
                    Click((Button)dialog.FindName("CopySource"));
                    Check(copied == source, "copy exact failed command before formatting");
                });
            }
            finally { tabs.Insert(0, first); }
            Check(input.Text == "" && retry.IsVisible, "partial failure retains a separate review button");
            input.Text = "echo NEW_DRAFT";
            Inspect(() => Click(retry), dialog =>
            {
                var row = Rows(dialog).Single();
                Check(row.IsEnabled && row.IsChecked == false && ((TextBox)dialog.FindName("SourceText")).Text == source,
                    "manual retry requires opt-in and retains original input");
                row.IsChecked = true;
                CaptureSettings((FrameworkElement)dialog.Content, "CommandRetry");
                Click((Button)dialog.FindName("Apply"));
            });
            Check(!retry.IsVisible && input.Text == "echo NEW_DRAFT", "successful retry clears failure without deleting new draft");
        }
        finally
        {
            ssh.SetValue(pane, false);
            copy.SetValue(window, original);
            Call("UpdateTargets");
        }
    }
}
