using System.Windows;
using System.Windows.Controls;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckMenuAvailability(Profile first, Profile second)
    {
        bool Enabled(string id) => Find<MenuItem>(id).IsEnabled;
        bool OutputActions() => Enabled("KeyCopy") && Enabled("KeySearch") && Enabled("ClearScreenMenu");
        var tabActions = new[] { "KeyCloseTab", "DuplicateMenu", "ReconnectMenu", "KeyCopy", "KeyPaste",
            "KeySearch", "ClearScreenMenu", "KeyZoomIn", "KeyZoomOut", "KeyZoomReset", "CycleShellMenu",
            "KeyNextTab", "KeyPreviousTab", "UploadMenu" };
        Check(!tabActions.Any(Enabled) && Enabled("KeyQuickConnect") && Enabled("KeyPowerShell"),
            "empty window disables tab actions but keeps new connections available");

        Call("OpenGroup", (object)new[] { first });
        await CheckRunning(1);
        Check(Enabled("KeyCloseTab") && Enabled("DuplicateMenu") && OutputActions() && Enabled("KeyPaste") &&
            !Enabled("KeyNextTab") && !Enabled("KeyPreviousTab") && !Enabled("ReconnectMenu") &&
            !Menu(Headers[0].ContextMenu, "다시 연결").IsEnabled,
            "single live shell permits editing and closing but no cycling or restart");

        var view = (MenuItem)Find<MenuItem>("KeyZoomIn").Parent;
        void RefreshView() => view.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        typeof(TerminalPane).GetMethod("Zoom", Flags).Invoke(Panes.Single(), new object[] { 100 });
        RefreshView();
        Check(!Enabled("KeyZoomIn") && Enabled("KeyZoomOut") && Enabled("KeyZoomReset"),
            "view menu reflects font changes made outside the menu");
        Find<MenuItem>("KeyZoomReset").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        RefreshView();
        Check(Enabled("KeyZoomIn") && !Enabled("KeyZoomReset"), "font reset re-enables zoom in");

        Call("OpenGroup", (object)new[] { second });
        await CheckRunning(2);
        var tab = TabOrder()[1];
        var pane = (TerminalPane)tab.GetType().GetProperty("Terminal", Flags).GetValue(tab);
        pane.Send("exit\r");
        for (int i = 0; i < 100 && pane.State != "종료"; i++) await Task.Delay(50);
        Check(Enabled("KeyNextTab") && Enabled("KeyPreviousTab") && Enabled("ReconnectMenu") &&
            OutputActions() && !Enabled("KeyPaste") && Enabled("KeyZoomIn") &&
            !Menu(Headers[0].ContextMenu, "다시 연결").IsEnabled &&
            Menu(Headers[1].ContextMenu, "다시 연결").IsEnabled,
            "ended shell keeps output actions and only its own context menu allows restart");

        typeof(TerminalPane).GetMethod("ShowError", Flags).Invoke(pane, new object[] { new Exception("test startup failure") });
        Check(Enabled("ReconnectMenu") && !Enabled("KeyCopy") && !Enabled("KeyPaste") &&
            !Enabled("KeySearch") && !Enabled("ClearScreenMenu") && !Enabled("KeyZoomIn"),
            "startup failure permits restart but disables absent terminal controls");
        var exclude = tab.GetType().GetProperty("ExcludeFromGroupSend", Flags);
        exclude.SetValue(tab, true);
        Find<MenuItem>("ReconnectMenu").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await CheckRunning(2);
        Check(!Enabled("ReconnectMenu") && Enabled("KeyPaste") && OutputActions() &&
            (bool)exclude.GetValue(TabOrder()[1]), "restart restores live actions and retains group send exclusion");
        CloseByMenu(0, "모든 탭");
        Check(!tabActions.Any(Enabled), "closing all tabs resets menu state");
    }
}
