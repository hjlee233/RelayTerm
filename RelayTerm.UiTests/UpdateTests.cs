using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    private static readonly TaskCompletionSource<ReleaseUpdate> StartupRelease =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static int startupRequests;

    private static Task<ReleaseUpdate> FetchStartupRelease(string version, CancellationToken token)
    {
        Interlocked.Increment(ref startupRequests);
        return StartupRelease.Task.WaitAsync(token);
    }

    private static async Task CheckStartupUpdates()
    {
        var badge = Find<Button>("UpdateBadge");
        var menu = Find<MenuItem>("UpdateMenu");
        var header = Find<Border>("AppHeader");
        var current = ReleaseUpdate.Parse(AboutDialog.AppVersion, $$"""
            {"tag_name":"{{AboutDialog.AppVersion}}","draft":false,"prerelease":false,"assets":[]}
            """);
        var available = ReleaseUpdate.Parse(AboutDialog.AppVersion, """
            {"tag_name":"99.0.1","draft":false,"prerelease":false,"assets":[
              {"name":"RelayTerm-Portable-99.0.1-win-x64.zip","state":"uploaded",
               "browser_download_url":"https://github.com/hjlee233/RelayTerm/releases/download/99.0.1/RelayTerm-Portable-99.0.1-win-x64.zip"}]}
            """);
        for (int i = 0; i < 100 && Volatile.Read(ref startupRequests) == 0; i++) await Task.Delay(20);
        Check(startupRequests == 1 && window.IsEnabled && window.OwnedWindows.Count == 0 &&
              badge.Visibility == Visibility.Collapsed, "startup uses one silent background check");
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.OwnedWindows.OfType<UpdateDialog>().Single().Close();
        StartupRelease.SetResult(available);
        for (int i = 0; i < 100 && !badge.IsVisible; i++) await Task.Delay(20);
        Check(badge.IsVisible && badge.ToolTip.ToString().Contains("99.0.1") && startupRequests == 1 &&
              window.OwnedWindows.Count == 0, "closing Help does not cancel or duplicate the silent check");

        double width = window.Width;
        try
        {
            window.Width = window.MinWidth;
            foreach (var (theme, _) in Themes)
            {
                ChooseTheme(theme);
                var help = (MenuItem)menu.Parent;
                Check(help.TranslatePoint(new Point(help.ActualWidth, 0), header).X <=
                      badge.TranslatePoint(new Point(), header).X &&
                      Find<TextBlock>("Summary").IsVisible && badge.ActualHeight <= header.ActualHeight,
                    $"{theme} update badge leaves room for Help and session counts at minimum width");
                CaptureSettings(header, "UpdateBadge-" + theme);
            }
        }
        finally { window.Width = width; }

        badge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var dialog = window.OwnedWindows.OfType<UpdateDialog>().Single();
        Check(startupRequests == 1 && dialog.Download.IsVisible && dialog.Versions.Text.Contains("99.0.1"),
            "badge opens cached update with no second request or automatic download");
        dialog.Close();
        window.FetchRelease = (_, _) => Task.FromResult(current);
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        dialog = window.OwnedWindows.OfType<UpdateDialog>().Single();
        Check(!dialog.Download.IsVisible && badge.Visibility == Visibility.Collapsed,
            "fresh manual check removes a stale badge");
        dialog.Close();

        foreach (var response in new Func<string, CancellationToken, Task<ReleaseUpdate>>[]
        {
            (_, _) => Task.FromResult(current),
            (_, _) => Task.FromResult(available with { DownloadUrl = null }),
            (_, _) => Task.FromException<ReleaseUpdate>(new HttpRequestException("offline")),
            (_, _) => Task.FromException<ReleaseUpdate>(new TaskCanceledException("timeout"))
        })
        {
            window.FetchRelease = response;
            await (Task)Call("RunStartupCheckAsync");
            Check(badge.Visibility == Visibility.Collapsed && window.OwnedWindows.Count == 0 && window.IsEnabled,
                "startup remains silent without a downloadable update");
        }
        window.FetchRelease = (_, _) => Task.FromResult(current);
    }

    private static async Task CheckUpdateMenu()
    {
        var menu = Find<MenuItem>("UpdateMenu");
        Check(menu.Parent == Find<MenuItem>("AboutMenu").Parent && menu.IsEnabled, "update check is available under Help");
        var opened = new List<string>();
        const string file = "RelayTerm-Portable-99.0.1-win-x64.zip";
        const string url = "https://github.com/hjlee233/RelayTerm/releases/download/99.0.1/" + file;
        var newer = ReleaseUpdate.Parse(AboutDialog.AppVersion, $$"""
            {"tag_name":"99.0.1","draft":false,"prerelease":false,
             "assets":[{"name":"{{file}}","state":"uploaded","browser_download_url":"{{url}}"}]}
            """);
        int calls = 0;
        Task<ReleaseUpdate> Fetch(string version, CancellationToken token)
        {
            Check(version == AboutDialog.AppVersion && !token.IsCancellationRequested, "check uses the running version");
            return ++calls == 1
                ? Task.FromException<ReleaseUpdate>(new HttpRequestException("limited", null, HttpStatusCode.TooManyRequests))
                : Task.FromResult(newer);
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var dialog = new UpdateDialog(window, Fetch, opened.Add);
        try
        {
            dialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(dialog.Status.Text.Contains("못했습니다") && dialog.Details.Text.Contains("제한") &&
                dialog.Retry.IsVisible && !dialog.Download.IsVisible, "rate limit offers retry instead of a download");
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(window.OwnedWindows.OfType<UpdateDialog>().Count() == 1 && calls == 1, "reopening Help reuses the update window");
            Click(dialog.Retry);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(dialog.Download.IsVisible && !dialog.Retry.IsVisible && dialog.Versions.Text.Contains("99.0.1") &&
                dialog.Versions.Text.Contains(AboutDialog.AppVersion) && opened.Count == 0, "new release waits for user download");
            CaptureSettings((FrameworkElement)dialog.Content, "AvailableUpdate");
            Click(dialog.Download);
            Click(dialog.Notes);
            Check(opened.SequenceEqual([url, newer.ReleaseUrl]), "download and notes open the expected GitHub URLs");
        }
        finally { dialog.Close(); }

        foreach (int comparison in new[] { 0, -1, 1 })
        {
            var result = newer with { Comparison = comparison, DownloadUrl = null,
                LatestVersion = comparison == 0 ? AboutDialog.AppVersion : comparison < 0 ? "0.1" : newer.LatestVersion };
            var status = new UpdateDialog(window, (_, _) => Task.FromResult(result), opened.Add);
            try
            {
                status.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(!status.Download.IsVisible && status.Notes.IsVisible && status.Retry.IsVisible == (comparison > 0),
                    $"no ZIP action for comparison {comparison} without matching asset");
                if (comparison == 0) CaptureSettings((FrameworkElement)status.Content, "CurrentVersion");
            }
            finally { status.Close(); }
        }
        CancellationToken token = default;
        var pending = new TaskCompletionSource<ReleaseUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new UpdateDialog(window, (_, cancellation) => { token = cancellation; return pending.Task; }, opened.Add);
        waiting.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(waiting.Status.Text.Contains("확인 중") && window.IsEnabled, "checking does not block terminal interaction");
        waiting.Close();
        pending.SetResult(newer);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(token.IsCancellationRequested && waiting.Download.Visibility == Visibility.Collapsed,
            "close cancels check and ignores late responses");
    }
}
