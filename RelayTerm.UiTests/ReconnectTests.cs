using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static void CheckChangedTarget(object tab)
    {
        var store = Field(window, "store");
        var profiles = store.GetType().GetProperty("Profiles");
        var originalList = profiles.GetValue(store);
        var profile = tab.GetType().GetProperty("Profile", Flags);
        var originalTab = profile.GetValue(tab);
        var stored = tab.GetType().GetProperty("StoredProfile", Flags);
        var detached = tab.GetType().GetProperty("DetachedSession", Flags);
        var previous = new Profile("lab", "team", ShellKind.Ssh, "old.invalid", 22, "olduser")
            { Sftp = new("~/old", HideDialog: true) };
        var saved = previous with { Host = "new.invalid", User = "newuser", Port = 2222 };
        try
        {
            profiles.SetValue(store, new[] { saved });
            profile.SetValue(tab, previous);
            stored.SetValue(tab, previous);
            Call("RefreshSavedTransfers");
            Check(stored.GetValue(tab) == null && Equals(detached.GetValue(tab), previous),
                "live tab is detached when its saved target changes");
            void Respond(string button, bool removed = false)
            {
                window.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = window.OwnedWindows.OfType<Window>().Single();
                    if (button == "Saved") CaptureSettings((FrameworkElement)dialog.Content, "ReconnectTarget");
                    Check(dialog.Title == "접속 대상 확인" &&
                        ((TextBlock)dialog.FindName("OldAddress")).Text.Contains("olduser@old.invalid:22") &&
                        ((Button)dialog.FindName("Saved")).IsVisible == !removed &&
                        (removed || ((TextBlock)dialog.FindName("NewAddress")).Text.Contains("newuser@new.invalid:2222")),
                        "target picker shows available addresses before login");
                    if (button == "Cancel") dialog.DialogResult = false;
                    else ((Button)dialog.FindName(button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }, DispatcherPriority.ApplicationIdle);
            }
            Respond("Saved");
            Check(Equals(Call("ResolveTarget", tab, null), saved), "reconnect can use the saved endpoint");
            Respond("Previous");
            Check(Call("ResolveTarget", tab, null) is Profile { Host: "old.invalid", Sftp.HideDialog: false },
                "explicit previous endpoint keeps upload confirmation");
            profiles.SetValue(store, Array.Empty<Profile>());
            Respond("Cancel", true);
            Call("DuplicateTab", tab);
            Respond("Cancel", true);
            Call("Restart", tab, null, null);
            Check(TabOrder().Length == 2 && TabOrder()[0] == tab,
                "cancel duplicate and reconnect for a deleted session leaves tabs intact");
        }
        finally
        {
            profiles.SetValue(store, originalList);
            profile.SetValue(tab, originalTab);
            detached.SetValue(tab, null);
            stored.SetValue(tab, null);
        }
    }

    private static async Task CheckReconnect(Profile first, Profile second)
    {
        // Local CMD supplies the real native terminal lifetime. Change only the
        // disconnected pane's SSH flag to exercise retry without a network login.
        Call("OpenGroup", (object)new[] { first, second });
        await CheckRunning(2);
        Find<RadioButton>("TwoMode").RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        var before = TabOrder();
        var tab = before[0];
        var pane = (TerminalPane)tab.GetType().GetProperty("Terminal", Flags).GetValue(tab);
        var peer = Panes.Single(item => item != pane);
        var id = tab.GetType().GetProperty("Id", Flags);
        var profile = tab.GetType().GetProperty("Profile", Flags);
        var ssh = typeof(TerminalPane).GetProperty("IsSsh", Flags);
        var host = (HwndHost)Field(pane, "container");
        pane.FocusTerminal();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool Enter(bool repeat = false)
        {
            var msg = new MSG { hwnd = host.Handle, message = 0x100, wParam = 13,
                lParam = repeat ? 0x401C0001 : 0x001C0001 };
            return ComponentDispatcher.RaiseThreadMessage(ref msg);
        }
        ssh.SetValue(pane, true);
        Check(!Enter(), "live terminal Enter is not intercepted for reconnect");
        ssh.SetValue(pane, false);
        pane.Send("exit\r");
        for (int i = 0; i < 100 && pane.State != "종료"; i++) await Task.Delay(50);
        Check(pane.State == "종료" && !Enter(), "ended local shell does not intercept Enter");
        CheckChangedTarget(tab);

        ssh.SetValue(pane, true);
        // Simulate the other disconnect path: the transport is already down
        // but its UI still shows "running" when the reader reports a timeout.
        typeof(TerminalPane).GetMethod("SetState", Flags).Invoke(pane, ["실행 중"]);
        typeof(TerminalPane).GetMethod("ShowError", Flags).Invoke(pane, [new TimeoutException("test timeout")]);
        var caption = (TextBlock)tab.GetType().GetProperty("Caption", Flags).GetValue(tab);
        Check(pane.State == "종료" && caption.Text.Contains("Enter") && caption.IsVisible &&
            host.Handle != 0 && Field(pane, "container") == host, "SSH timeout retains output and shows Enter hint");
        Check(Enter(true), "held Enter does not pass into a disconnected terminal");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(TabOrder()[0] == tab, "auto-repeat cannot start another connection");
        profile.SetValue(tab, new Profile("cancel test", "", ShellKind.Ssh, "demo.invalid") { Auth = AuthMode.Ask });
        int prompts = 0;
        Check(Enter(), "native Enter requests SSH reconnect");
        _ = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single();
            prompts++;
            dialog.DialogResult = false;
        }, DispatcherPriority.Loaded);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(prompts == 1 && TabOrder().SequenceEqual(before) && pane.IsVisible && peer.IsRunning,
            "cancelling authentication keeps original disconnected tab and split");

        profile.SetValue(tab, first);
        Find<RadioButton>("OnlyVisible").IsChecked = true;
        Check(Enter(), "Enter retries after cancelling");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await CheckRunning(2);
        var after = TabOrder();
        var next = (TerminalPane)after[0].GetType().GetProperty("Terminal", Flags).GetValue(after[0]);
        Check(after[0] != tab && after[1] == before[1] && Equals(id.GetValue(tab), id.GetValue(after[0])) &&
              next.IsVisible && peer.IsVisible && Field(window, "active") == after[0] &&
              Find<RadioButton>("OnlyVisible").IsChecked == true,
            "reconnect preserves tab ID, order, split and target scope");

        next.Send("exit\r");
        for (int i = 0; i < 100 && next.State != "종료"; i++) await Task.Delay(50);
        ssh.SetValue(next, true);
        typeof(TerminalPane).GetMethod("ShowError", Flags).Invoke(next, [new TimeoutException("test timeout")]);
        next.FocusTerminal();
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(next),
            Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        next.RaiseEvent(key);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(key.Handled && TabOrder()[0] != after[0], "WPF error panel Enter also requests reconnection");
        await CheckRunning(2);
        CloseByMenu(0, "모든 탭");
    }
}
