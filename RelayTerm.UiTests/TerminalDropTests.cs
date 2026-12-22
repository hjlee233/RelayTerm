using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using RelayTerm;

internal static partial class TabTests
{
    // Call the real CCW on this STA, never drive the desktop cursor or start a system drag.
    // IDropTarget's vtable follows the three IUnknown methods. POINTL is 8 bytes on Win64.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DragData(nint self, nint data, uint keys, long point, ref uint effects);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DragOver(nint self, uint keys, long point, ref uint effects);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DragLeave(nint self);

    private static async Task CheckSplitUpload()
    {
        // Exercise the real tab callbacks with a test CMD standing in for SSH.
        // Simulate results directly from the preview, without authentication or a network connection.
        var active = Field(window, "active");
        if (TabOrder().Where(t => t != active).ToArray() is not [var tab, var other])
            throw new Exception("Expected two inactive split tabs");
        var prop = tab.GetType().GetProperty("Profile", Flags);
        var original = prop.GetValue(tab);
        var secondOriginal = prop.GetValue(other);
        var terminal = tab.GetType().GetProperty("Terminal", Flags);
        var pane = (TerminalPane)terminal.GetValue(tab);
        var second = (TerminalPane)terminal.GetValue(other);
        var probe = typeof(TerminalPane).GetProperty("DirectoryProbe", Flags);
        Check(pane != second && pane.IsVisible && second.IsVisible && pane.IsRunning && second.IsRunning,
            "two distinct live split panes are visible");
        Check(!Find<MenuItem>("UploadMenu").IsEnabled, "local upload menu disabled");
        var profile = new Profile("drop-preview", "", ShellKind.Ssh, "example.invalid", 2222, "demo")
            { Sftp = new SftpSettings("~/configured") };
        var dialogs = (System.Collections.IDictionary)Field(window, "uploads");
        async Task<Window> Preview(object target, string path)
        {
            for (int i = 0; i < 100; i++)
            {
                if (dialogs[target] is Window d && !(bool)d.GetType().GetProperty("Busy").GetValue(d))
                {
                    Check(d.IsVisible && ((TextBox)d.FindName("Destination")).Text == path &&
                          ((Button)d.FindName("Send")).IsEnabled && Field(d, "connection") == null,
                          $"review {path} without connecting");
                    return d;
                }
                await Task.Delay(30);
            }
            throw new TimeoutException("Missing upload preview for " + path);
        }

        void SetProbe(TerminalPane target, Func<CancellationToken, Task<string>> query) => probe.SetValue(target, query);
        static void Drop(TerminalPane target, Func<bool> started)
        {
            var enter = (Action<bool>)Field(target, "FileDragChanged");
            enter(true);
            Check(started(), "directory lookup starts on drag entry");
            enter(false);
            ((Action<string[]>)Field(target, "FilesDropped"))([Log]);
        }
        static void FinishPreview(Window dialog, bool autoClose, bool background, bool skipped)
        {
            ((CheckBox)dialog.FindName("AutoClose")).IsChecked = autoClose;
            if (background)
            {
                dialog.Hide();
                dialog.GetType().GetField("background", Flags).SetValue(dialog, true);
            }
            void Invoke(string method, params object[] args) => dialog.GetType().GetMethod(method, Flags).Invoke(dialog, args);
            var settings = ((Profile)Field(dialog, "target")).Sftp;
            string[] paths = skipped ? ["/srv/target/test.txt"] : [];
            Invoke("Begin", "test");
            Invoke("CompleteUpload", settings, "/srv/target", paths.Length, paths);
            Invoke("End");
            if (skipped)
                Check(dialog.IsVisible && ((TextBlock)dialog.FindName("Summary")).Text.Contains("건너뛴 파일 1개") &&
                      ((TextBlock)dialog.FindName("Files")).Text.Contains(paths[0]),
                      "skipped files remain visible in foreground and background results");
        }
        try
        {
            foreach (var target in new[] { tab, other })
            {
                prop.SetValue(target, profile);
                Call("EnableUploads", target);
            }
            // Resolve two first drops in reverse order on the same saved endpoint.
            var firstPath = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondPath = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int firstCalls = 0, secondCalls = 0;
            SetProbe(pane, ct => { firstCalls++; return firstPath.Task.WaitAsync(ct); });
            SetProbe(second, ct => { secondCalls++; return secondPath.Task.WaitAsync(ct); });
            Drop(pane, () => firstCalls == 1);
            Drop(second, () => secondCalls == 1);
            Check(dialogs.Count == 0 && firstCalls == 1 && secondCalls == 1,
                "each split tab awaits its own first directory probe");
            secondPath.SetResult("/srv/second");
            var later = await Preview(other, "/srv/second");
            Check(!dialogs.Contains(tab), "second result cannot unblock the first tab");
            firstPath.SetResult("/srv/first");
            var earlier = await Preview(tab, "/srv/first");
            Check(dialogs.Count == 2 && dialogs[other] == later && firstCalls == 1 && secondCalls == 1,
                "out-of-order replies remain attached to their original tabs");
            FinishPreview(later, autoClose: true, background: false, skipped: false);
            Check(!later.IsVisible && !dialogs.Contains(other), "auto-close after complete success releases its tab");
            FinishPreview(earlier, autoClose: true, background: false, skipped: true);
            earlier.Close();

            prop.SetValue(other, profile with { Sftp = profile.Sftp with { HideDialog = true } });
            SetProbe(second, _ => { secondCalls++; return Task.FromResult<string>(null); });
            Drop(second, () => secondCalls == 2);
            var fallback = await Preview(other, "~/configured");
            Check(((TextBlock)fallback.FindName("SourceLabel")).Text.Contains("경로 미확인") &&
                  ((CheckBox)fallback.FindName("HideNext")).IsChecked == true,
                  "unknown current path requires manual review despite the saved automatic preference");
            FinishPreview(fallback, autoClose: false, background: false, skipped: false);
            Check(fallback.IsVisible && ((Button)fallback.FindName("Send")) is { IsEnabled: false, Visibility: Visibility.Collapsed } &&
                  ((TextBlock)fallback.FindName("Feedback")).Text.Contains("1개 전송"),
                  "hiding future previews neither dismisses this result nor enables duplicate sends");
            fallback.Close();
            SetProbe(second, null);
            var dropAgain = (Action<string[]>)Field(second, "FilesDropped");
            dropAgain([Log]);
            var skippedResult = await Preview(other, "~/configured");
            FinishPreview(skippedResult, autoClose: false, background: true, skipped: true);
            skippedResult.Close();
            dropAgain([Log]);
            var success = await Preview(other, "~/configured");
            FinishPreview(success, autoClose: false, background: true, skipped: false);
            static bool Eligible(TerminalPane target) =>
                ((Func<bool>)typeof(TerminalPane).GetProperty("CanDropFiles", Flags).GetValue(target))();
            Check(dialogs.Count == 0 && second.IsRunning && Eligible(second), "background success releases the pending drop");

            var hover = (Action<bool>)Field(pane, "FileDragChanged");
            var report = (Action<string>)Field(pane, "OutputObserved");
            SetProbe(pane, null);
            hover(true);
            Check(Find<TextBlock>("Status").Text.Contains("~/configured"),
                "drag previews the configured fallback when no probe or OSC is available");
            hover(false);
            SetProbe(pane, _ => { firstCalls++; return Task.FromResult("/srv/stale"); });
            report("\x1b]7;file:///tmp/incoming\a");
            hover(true);
            Check(Find<TextBlock>("Status").Text.Contains("/tmp/incoming"),
                "drag previews the target pane's reported path");
            // The queued drop must use what was displayed, even after more output.
            hover(false);
            report("\x1b]7;file:///tmp/changed\a");
            var drop = (Action<string[]>)Field(pane, "FilesDropped");
            drop([Log]);
            var dialog = await Preview(tab, "/tmp/incoming");
            Check(firstCalls == 1 && Field(window, "active") == active && dialogs.Count == 1 &&
                  ((TextBlock)dialog.FindName("Address")).Text.Contains("example.invalid:2222"),
                  "inactive pane's captured OSC path takes precedence without another probe");
            Check(((TextBox)dialog.FindName("DefaultFolder")).Text == "~/configured" &&
                  ((CheckBox)dialog.FindName("HideNext")).IsChecked != true,
                  "detected path does not change default or enable automatic transfers");
            drop([Log]);
            Check(dialogs.Count == 1 && dialogs[tab] == dialog, "one upload per tab");
            dialog.Close();
            Check(dialogs.Count == 0 && pane.IsRunning, "preview cancel keeps terminal alive");

            SetProbe(pane, null);
            report("\x1b]7;file://nested.invalid/tmp/other-host\a");
            drop([Log]);
            var mismatch = await Preview(tab, "~/configured");
            Check(((TextBlock)mismatch.FindName("SourceLabel")).Text.Contains("경로 미확인"),
                "manual upload ignores a folder reported by another host");
            mismatch.Close();

            // Run the tab-close cleanup without removing the CMD used by subsequent split tests.
            var late = new TaskCompletionSource<string>();
            CancellationToken pending = default;
            SetProbe(second, ct => { pending = ct; return late.Task; });
            Drop(second, () => pending.CanBeCanceled);
            Check(!Eligible(second) && Eligible(pane) && !pending.IsCancellationRequested,
                "pending probe reserves only its tab");
            Call("EndUpload", other);
            late.SetResult("/srv/too-late");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(pending.IsCancellationRequested && dialogs.Count == 0,
                "ending the session cancels the probe and discards its late response");
        }
        finally
        {
            probe.SetValue(pane, null);
            probe.SetValue(second, null);
            prop.SetValue(tab, original);
            prop.SetValue(other, secondOriginal);
        }
    }

    private static async Task CheckTerminalFileDrop(TerminalPane pane)
    {
        var target = Field(pane, "fileDrop");
        var host = (HwndHost)Field(pane, "container");
        Check(host.Handle != 0 && host.Handle != new WindowInteropHelper(window).Handle &&
              (nint)Field(target, "registered") == host.Handle,
              "OLE drop target registered on the live native terminal child");
        Check(pane.AllowDrop, "WPF terminal margin accepts drag events");

        var paths = new[] { "drop-test.txt", "한글 파일.txt" }
            .Select(name => Path.Combine(AppContext.BaseDirectory, name)).ToArray();
        var files = new DataObject(DataFormats.FileDrop, paths, false);
        var text = new DataObject(DataFormats.UnicodeText, "plain text", false);
        var permission = typeof(TerminalPane).GetProperty("CanDropFiles", Flags);
        var received = typeof(TerminalPane).GetField("FilesDropped", Flags);
        var changed = typeof(TerminalPane).GetField("FileDragChanged", Flags);
        var originalPermission = permission.GetValue(pane);
        var originalReceiver = received.GetValue(pane);
        var originalFeedback = changed.GetValue(pane);
        var deliveries = new List<string[]>();
        var hover = new List<bool>();
        nint unknown = 0, pointer = 0, fileData = 0, textData = 0;
        try
        {
            // Keep the real local-tab policy for the first test. Replace all upload
            // callbacks before simulating a permitted target on the same test CMD.
            received.SetValue(pane, (Action<string[]>)deliveries.Add);
            changed.SetValue(pane, (Action<bool>)hover.Add);
            unknown = Marshal.GetIUnknownForObject(target);
            var iid = new Guid("00000122-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out pointer));
            var dataType = typeof(System.Runtime.InteropServices.ComTypes.IDataObject);
            fileData = Marshal.GetComInterfaceForObject(files, dataType);
            textData = Marshal.GetComInterfaceForObject(text, dataType);
            T Method<T>(int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer), slot * IntPtr.Size));
            var enter = Method<DragData>(3);
            var over = Method<DragOver>(4);
            var leave = Method<DragLeave>(5);
            var drop = Method<DragData>(6);
            uint Invoke(DragData action, nint data, uint allowed = 3)
            {
                Marshal.ThrowExceptionForHR(action(pointer, data, 0, 0, ref allowed));
                return allowed;
            }

            Check(Invoke(enter, fileData) == 0 && Invoke(drop, fileData) == 0 && hover.Count == 0,
                "local CMD rejects Explorer files without drag feedback");
            bool permit = true;
            permission.SetValue(pane, (Func<bool>)(() => permit));
            Check(Invoke(enter, textData) == 0 && Invoke(drop, textData) == 0 &&
                  Invoke(enter, fileData, 2) == 0 && Invoke(drop, fileData, 2) == 0 && hover.Count == 0,
                  "native target rejects plain text and move-only transfers");
            uint effects = 3;
            Check(Invoke(enter, fileData) == 1 && over(pointer, 0, 0, ref effects) == 0 && effects == 1 &&
                  leave(pointer) == 0 && hover.SequenceEqual([true, false]),
                  "native hover is copy-only and leaving clears feedback");
            hover.Clear();
            Check(Invoke(enter, fileData) == 1 && Invoke(drop, fileData) == 1 &&
                  hover.SequenceEqual([true, false]) && deliveries.Count == 0,
                  "native drop ends hover and defers delivery until OLE returns");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(deliveries.Count == 1 && deliveries[0].SequenceEqual(paths),
                "native CF_HDROP preserves multiple full Unicode paths exactly once");
            Check(Invoke(enter, fileData) == 1 && Invoke(drop, fileData) == 1, "second native drop queued");
            permit = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(deliveries.Count == 1 && pane.IsRunning, "pending drop rechecks eligibility without ending CMD");

            // WPF does not expose a public DragEventArgs constructor. Route synthetic
            // events through the actual pane rather than calling its handlers directly.
            DragDropEffects Route(RoutedEvent type)
            {
                var args = (DragEventArgs)typeof(DragEventArgs).GetConstructors(Flags).Single().Invoke(
                    [files, DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy, pane, new Point(1, 1)]);
                args.RoutedEvent = type;
                pane.RaiseEvent(args);
                if (!args.Handled) throw new Exception("terminal margin did not consume drag");
                return args.Effects;
            }
            permit = true;
            hover.Clear();
            Check(Route(DragDrop.PreviewDragEnterEvent) == DragDropEffects.Copy &&
                  Route(DragDrop.PreviewDropEvent) == DragDropEffects.Copy &&
                  hover.SequenceEqual([true, false]) && deliveries.Count == 1,
                  "WPF margin drop uses the same feedback and deferred delivery");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(deliveries.Count == 2 && deliveries[1].SequenceEqual(paths),
                  "WPF margin preserves multiple full Unicode paths exactly once");
        }
        finally
        {
            if (textData != 0) Marshal.Release(textData);
            if (fileData != 0) Marshal.Release(fileData);
            if (pointer != 0) Marshal.Release(pointer);
            if (unknown != 0) Marshal.Release(unknown);
            permission.SetValue(pane, originalPermission);
            received.SetValue(pane, originalReceiver);
            changed.SetValue(pane, originalFeedback);
        }
    }
}
