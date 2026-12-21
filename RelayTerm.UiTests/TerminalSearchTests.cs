using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static async Task CheckTerminalSearch(TerminalPane pane)
    {
        var history = Field(pane, "history");
        Window SearchWindow() => window.OwnedWindows.OfType<Window>().Single(w => w.GetType().Name == "SearchDialog");
        Call("FindOutput", window, new RoutedEventArgs());
        var dialog = SearchWindow();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var query = (TextBox)dialog.FindName("Query");
        var output = (TextBox)dialog.FindName("Output");
        var count = (TextBlock)dialog.FindName("Count");
        void Click(string name) => ((Button)dialog.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            Check(output.IsReadOnly && !output.Text.Contains("RT_FIND_CASE"), "modeless search opens on a read-only snapshot");
            // CMD strips the caret. The actual result can only come from output.
            pane.Send("echo rt^_find_case\recho RT^_FIND_CASE\r");
            for (int i = 0; i < 60 && !output.Text.Contains("RT_FIND_CASE"); i++)
            {
                await Task.Delay(50);
                Click("Refresh");
            }
            query.Text = "RT_FIND_CASE";
            Check(output.SelectedText == "RT_FIND_CASE" && count.Text == "2 / 2",
                "search uses the newest match from this terminal's refreshed output");
            Click("Previous");
            Check(output.SelectedText == "rt_find_case" && count.Text == "1 / 2", "previous search result highlights the earlier match");
            Click("Previous");
            Check(output.SelectedText == "RT_FIND_CASE", "previous search result wraps");
            Click("Next");
            Check(output.SelectedText == "rt_find_case", "next search result wraps");
            ((CheckBox)dialog.FindName("CaseSensitive")).IsChecked = true;
            Check(output.SelectedText == "RT_FIND_CASE" && count.Text == "1 / 1", "case-sensitive search updates the count");
            Call("FindOutput", window, new RoutedEventArgs());
            Check(SearchWindow() == dialog && query.Text == "RT_FIND_CASE", "the same tab reuses its search window");
            history.GetType().GetMethod("Clear", Flags).Invoke(history, null);
            Check(output.Text.Length == 0 && !((Button)dialog.FindName("Next")).IsEnabled,
                "clearing output also clears the search preview");
            query.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(query),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(!dialog.IsVisible && pane.IsRunning, "Escape closes search without closing its terminal");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            pane.FocusTerminal();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }
}
