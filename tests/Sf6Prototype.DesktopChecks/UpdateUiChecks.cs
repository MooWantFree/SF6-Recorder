using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using Sf6Prototype;

internal static class UpdateUiChecks
{
    public static int Run()
    {
        var count = 0;
        void Check(bool ok, string message) { if (!ok) throw new Exception(message); count++; }
        var available = typeof(SettingsWindow).GetProperty("AvailableUpdate", BindingFlags.NonPublic | BindingFlags.Static)!;
        var original = available.GetValue(null);
        var method = typeof(SettingsWindow).GetMethod("CheckForUpdatesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var refreshButton = typeof(SettingsWindow).GetMethod("UpdateReleaseButton", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var window = new SettingsWindow(null!, new());
        var button = (Button)window.FindName("CheckUpdatesButton");
        var toast = (StatusToast)window.FindName("UpdateToast");
        var message = (TextBlock)toast.FindName("MessageText");
        var notice = (UpdateNotice)window.FindName("AvailableUpdateNotice");
        var installButton = (Button)window.FindName("InstallUpdateButton");
        Task Start(Func<Task<UpdateCheckResult>> request) => (Task)method.Invoke(window, [request, new ConnectionSettings()])!;
        try
        {
            available.SetValue(null, null); refreshButton.Invoke(window, null);
            var startupSwitch = (CheckBox)window.FindName("StartupUpdateEnabled");
            var sources = (ComboBox)window.FindName("UpdateSourceBox");
            Check(sources.Items.Count == 3 && sources.SelectedValue is UpdateSource.Automatic, "Settings offer three modes with automatic selection by default");
            var mirrors = (TextBox)window.FindName("UpdateMirrorsBox");
            var editor = (Expander)window.FindName("UpdateMirrorEditor");
            Check(!editor.IsExpanded, "The mirror editor starts collapsed");
            Check(mirrors.Text.ReplaceLineEndings("\n") == ConnectionSettings.DefaultUpdateMirrors, "The three default mirror addresses are editable");
            sources.SelectedValue = UpdateSource.Mirrors;
            Check(!editor.IsExpanded, "Switching to mirrors only does not open the editor");
            editor.IsExpanded = true;
            window.ShowCategory((FrameworkElement)window.FindName("AboutPage"));
            var settingsSurface = (FrameworkElement)window.Content;
            settingsSurface.Measure(new Size(window.Width-16, double.PositiveInfinity));
            settingsSurface.Arrange(new Rect(settingsSurface.DesiredSize));
            settingsSurface.UpdateLayout();
            Check(mirrors.ActualHeight > 0, "Expanding the mirror editor reveals the address field");
            mirrors.Text = "a.test\r\nb.test";
            editor.IsExpanded = false;
            Check(startupSwitch.IsChecked == true, "The startup update switch defaults to on");
            startupSwitch.IsChecked = false;
            var draft = (ConnectionSettings)typeof(SettingsWindow).GetMethod("Draft", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [true])!;
            var optedOut = new SettingsWindow(null!, draft);
            Check(!((Expander)optedOut.FindName("UpdateMirrorEditor")).IsExpanded, "The mirror editor stays closed when settings reopen");
            Check(draft.UpdateMirrors == "a.test\nb.test" && draft.UpdateSource == UpdateSource.Mirrors && ((ComboBox)optedOut.FindName("UpdateSourceBox")).SelectedValue is UpdateSource.Mirrors,
                "The current choice applies to manual checks and survives reopening settings");
            Check(!draft.CheckForUpdatesOnStartup && ((CheckBox)optedOut.FindName("StartupUpdateEnabled")).IsChecked == false &&
                ((Button)optedOut.FindName("CheckUpdatesButton")).IsEnabled, "Saving the switch disables automatic checks and leaves manual checks available");
            optedOut.Close();
            Check(((TextBlock)window.FindName("VersionText")).Text == GitHubUpdates.VersionLabel &&
                GitHubUpdates.CurrentVersion.Build >= 0, "Settings show the version embedded in the application assembly");
            var response = new TaskCompletionSource<UpdateCheckResult>();
            editor.IsExpanded = true;
            settingsSurface.UpdateLayout();
            var pending = Start(() => response.Task);
            window.Dispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
            Check(!sources.IsEnabled && !editor.IsEnabled && !mirrors.IsEnabled, "The update source cannot change during a check");
            editor.IsExpanded = false;
            Check(!button.IsEnabled && !pending.IsCompleted && button.Content?.ToString() == Strings.CheckingUpdates,
                "An in-flight check disables repeat clicks and shows its busy state");
            var release = new UpdateRelease(new Version(99, 0, 0), new Uri(GitHubUpdates.RepositoryUrl + "/releases/tag/v99.0.0"),
                "v99.0.0",new Velopack.UpdateInfo(new Velopack.VelopackAsset(),false));
            response.SetResult(new(UpdateStatus.Available, release));
            window.Dispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
            pending.GetAwaiter().GetResult();
            Check(sources.IsEnabled && button.IsEnabled && button.Content?.ToString() == Strings.CheckUpdates &&
                button.Style != window.FindResource("AccentButton"), "Manual rechecks remain available as a secondary action");
            Check(notice.Visibility == Visibility.Visible && ((TextBlock)notice.FindName("MessageText")).Text == release.AvailableMessage &&
                toast.Visibility == Visibility.Collapsed, "Manual checks display the available version in the inline notice");
            var reopened = new SettingsWindow(null!, new());
            Check(((Button)reopened.FindName("CheckUpdatesButton")).Content?.ToString() == Strings.CheckUpdates &&
                ((Button)reopened.FindName("InstallUpdateButton")).Visibility==Visibility.Visible,
                "Reopening settings preserves the update and still permits checking again");
            reopened.Close();
            window.ShowCategory((FrameworkElement)window.FindName("AboutPage"));
            var captureDirectory=Path.Combine(Environment.CurrentDirectory,".local","checks","update-captures");
            Directory.CreateDirectory(captureDirectory);
            foreach(var language in new[]{"en","zh-Hans","zh-Hant","ja"})
            {
                LocalizationWpf.Apply(language); notice.RefreshLanguage();
                var surface=(FrameworkElement)window.Content;
                surface.Measure(new Size(window.Width-16,double.PositiveInfinity));surface.Arrange(new Rect(surface.DesiredSize));surface.UpdateLayout();
                var github=(Button)window.FindName("GitHubButton");
                var actions=(FrameworkElement)((Button)window.FindName("SaveButton")).Parent;
                Check(github.TranslatePoint(new Point(github.ActualWidth,0),surface).X+8 <= actions.TranslatePoint(new Point(),surface).X,
                    $"Available-update controls fit beside Save/Cancel in {language}: right={github.TranslatePoint(new Point(github.ActualWidth,0),surface).X}, actions={actions.TranslatePoint(new Point(),surface).X}");
                var pages = (FrameworkElement)window.FindName("Pages");
                Check(notice.TranslatePoint(new Point(0,notice.ActualHeight),pages).Y <= 0 &&
                    ((FrameworkElement)installButton.Parent).Visibility == Visibility.Collapsed,
                    $"The notice has its own space in settings and exposes one install action in {language}");
                CheckNoticeLayout(notice, language, Check);
                Capture(surface, Path.Combine(captureDirectory,language+"-available.png"));
            }
            notice.Dismiss();
            ((FrameworkElement)window.Content).UpdateLayout();
            Check(installButton.Visibility == Visibility.Visible && ((FrameworkElement)installButton.Parent).Visibility == Visibility.Visible,
                "The install action remains available in About after the notice closes");
            LocalizationWpf.Apply("zh-Hans");
            Start(() => Task.FromResult(new UpdateCheckResult(UpdateStatus.UpToDate))).GetAwaiter().GetResult();
            Check(message.Text == Strings.NoUpdates && button.IsEnabled && button.Content?.ToString() == Strings.CheckUpdates,
                "No-update checks show a toast and allow another manual check");
            Check(available.GetValue(null)==null && ((Button)window.FindName("InstallUpdateButton")).Visibility==Visibility.Collapsed,
                "A recheck clears a retracted update instead of offering a stale package");
            Start(() => Task.FromException<UpdateCheckResult>(new HttpRequestException("limited", null, HttpStatusCode.TooManyRequests))).GetAwaiter().GetResult();
            Check(message.Text == Strings.UpdateCheckRateLimited && button.IsEnabled,
                "A GitHub limit shows an error and restores the manual check button");
            Start(() => Task.FromException<UpdateCheckResult>(new TaskCanceledException("timeout"))).GetAwaiter().GetResult();
            Check(message.Text == Strings.UpdateCheckFailed && button.IsEnabled, "A timeout is not confused with a successful no-update check");
            toast.Dismiss();
            var closingResponse = new TaskCompletionSource<UpdateCheckResult>();
            var closingTask = Start(() => closingResponse.Task);
            window.Close();
            closingResponse.SetResult(new(UpdateStatus.Available, release));
            window.Dispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
            closingTask.GetAwaiter().GetResult();
            Check(available.GetValue(null) == null && notice.Visibility == Visibility.Collapsed && toast.Visibility == Visibility.Collapsed,
                "A late response after closing settings leaves both notifications and update state alone");
            var dataDirectory = typeof(App).GetProperty(nameof(App.DataDirectory))!;
            var originalDirectory = dataDirectory.GetValue(null);
            var testDirectory = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, ".local", "checks", Guid.NewGuid().ToString("N")));
            dataDirectory.SetValue(null, testDirectory.FullName);
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            try { CheckStartupUpdates(release, captureDirectory, Check); }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
                dataDirectory.SetValue(null, originalDirectory);
            }
        }
        finally { available.SetValue(null, original); toast.Dismiss(); window.Close(); LocalizationWpf.Apply("zh-Hans"); }
        return count;
    }

    private static void Capture(FrameworkElement surface, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    private static void CheckNoticeLayout(UpdateNotice notice, string language, Action<bool,string> check)
    {
        Rect Bounds(string name)
        {
            var element = (FrameworkElement)notice.FindName(name);
            return new Rect(element.TranslatePoint(new Point(), notice), element.RenderSize);
        }
        var title = Bounds("MessageText");
        var hint = Bounds("HintText");
        var ignore = Bounds("IgnoreUpdateButton");
        var later = Bounds("LaterButton");
        var install = Bounds("InstallPromptButton");
        var close = Bounds("ClosePromptButton");
        var frame = new Rect(notice.RenderSize);
        check(new[] { title, hint, ignore, later, install, close }.All(r => r.Width > 0 && r.Height > 0 && frame.Contains(r)) &&
            title.Bottom <= hint.Top && Math.Max(title.Right,hint.Right) <= ignore.Left &&
            ignore.Right < later.Left && later.Right < install.Left && install.Right < close.Left && close.Top <= install.Top,
            $"Update text and four distinct controls fit inside the {notice.ActualWidth}-wide {language} notice");
    }

    private static void CheckStartupUpdates(UpdateRelease release, string captureDirectory, Action<bool, string> check)
    {
        var main = new MainWindow();
        var notice = (UpdateNotice)main.FindName("StartupUpdateNotice");
        var message = (TextBlock)notice.FindName("MessageText");
        var update = (Button)notice.FindName("InstallPromptButton");
        var later = (Button)notice.FindName("LaterButton");
        var ignore = (Button)notice.FindName("IgnoreUpdateButton");
        var close = (Button)notice.FindName("ClosePromptButton");
        const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
        var method = typeof(MainWindow).GetMethod("CheckForAutomaticUpdateAsync", instance)!;
        var settingsField = typeof(MainWindow).GetField("_settings", instance)!;
        Task Start(Func<ConnectionSettings, CancellationToken, Task<UpdateCheckResult>> request) =>
            (Task)method.Invoke(main, [request])!;

        var settings = new ConnectionSettings { UseProxy = true };
        var session = typeof(MainWindow).GetField("_appUpdate", instance)!.GetValue(main)!;
        var download = new TaskCompletionSource();
        CancellationToken downloadToken = default;
        IProgress<int>? progress = null;
        var downloads = 0;
        Task Download(UpdateRelease target, ConnectionSettings actual, IProgress<int> reporter, CancellationToken token)
        {
            downloads++;
            downloadToken = token;
            progress = reporter;
            return download.Task.WaitAsync(token);
        }
        session.GetType().GetProperty("Download", instance)!.SetValue(session,
            (Func<UpdateRelease,ConnectionSettings,IProgress<int>,CancellationToken,Task>)Download);
        void Pump() => main.Dispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
        void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
        settingsField.SetValue(main, settings with { CheckForUpdatesOnStartup = false });
        var requests = 0;
        Task<UpdateCheckResult> Available(ConnectionSettings actual, CancellationToken token)
        {
            requests++;
            check(actual.RouteKey == settings.RouteKey, "Startup checks use the saved connection settings");
            return Task.FromResult(new UpdateCheckResult(UpdateStatus.Available, release));
        }
        Start(Available).GetAwaiter().GetResult();
        check(requests == 0 && notice.Visibility == Visibility.Collapsed, "Opting out skips the update request entirely");
        settingsField.SetValue(main, settings);
        foreach (var status in new[] { UpdateStatus.UpToDate, UpdateStatus.NoRelease, UpdateStatus.NotInstalled })
        {
            Start((_, _) => Task.FromResult(new UpdateCheckResult(status))).GetAwaiter().GetResult();
            check(notice.Visibility == Visibility.Collapsed, $"Startup stays quiet for {status}");
        }
        Start((_, _) => Task.FromException<UpdateCheckResult>(new HttpRequestException("offline"))).GetAwaiter().GetResult();
        check(notice.Visibility == Visibility.Collapsed, "An offline update check leaves startup usable and quiet");
        Start(Available).GetAwaiter().GetResult();
        check(downloads == 1 && progress != null, "An offered release starts one silent download before clicking Update");
        progress!.Report(37);
        Pump();
        check(requests == 1 && notice.Visibility == Visibility.Visible && message.Text == release.AvailableMessage &&
            update.Content?.ToString() == Strings.InstallUpdate && later.Visibility == Visibility.Visible &&
            later.Content?.ToString() == Strings.UpdateLater && ignore.Content?.ToString() == Strings.IgnoreUpdate &&
            close.Visibility == Visibility.Visible, "A new version offers install, skip, snooze and close");
        var surface = (FrameworkElement)main.Content;
        var history = (FrameworkElement)main.FindName("History");
        foreach (var language in new[] { "en", "zh-Hant", "ja", "zh-Hans" })
        foreach (var size in new[] { new Size(1380, 880), new Size(1120, 720) })
        {
            LocalizationWpf.Apply(language); notice.RefreshLanguage();
            surface.Measure(size); surface.Arrange(new Rect(size)); surface.UpdateLayout();
            CheckNoticeLayout(notice, language, check);
            check(notice.TranslatePoint(new Point(0,notice.ActualHeight),history).Y <= 0,
                $"The update notice sits above the match list in {language} at {size}");
            Capture(surface, Path.Combine(captureDirectory, $"startup-{language}-{size.Width}x{size.Height}.png"));
        }
        var historyTop = history.TranslatePoint(new Point(),surface).Y;
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        surface.UpdateLayout();
        check(history.TranslatePoint(new Point(),surface).Y < historyTop,"Closing the notice returns its space to the match list");
        var reopened = new SettingsWindow(null!, settings);
        check(notice.Visibility == Visibility.Collapsed && !File.Exists(Path.Combine(App.DataDirectory,"settings.json")) &&
            ((Button)reopened.FindName("InstallUpdateButton")).Visibility == Visibility.Visible,
            "Closing the prompt keeps the update available and does not write a reminder preference");
        reopened.Close();
        Start(Available).GetAwaiter().GetResult();
        ignore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        check(downloadToken.IsCancellationRequested, "Skipping a version cancels its silent download");
        var saved = ConnectionSettings.Load(App.DataDirectory);
        check(notice.Visibility == Visibility.Collapsed && saved.UpdateReminder.IgnoredVersion == release.Version.ToString(3),
            "Clicking Skip persists the offered version immediately");
        settingsField.SetValue(main,saved);
        Start(Available).GetAwaiter().GetResult();
        check(notice.Visibility == Visibility.Collapsed && downloads == 1, "Automatic checks do not prefetch a skipped version");
        var newer = release with { Version = new Version(100,0,0) };
        Start((_,_)=>Task.FromResult(new UpdateCheckResult(UpdateStatus.Available,newer))).GetAwaiter().GetResult();
        check(notice.Visibility == Visibility.Visible && message.Text == newer.AvailableMessage,"A newer release is still offered");
        var before = DateTimeOffset.UtcNow;
        later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        check(downloadToken.IsCancellationRequested, "Snoozing stops prefetching");
        saved = ConnectionSettings.Load(App.DataDirectory);
        var timer = (DispatcherTimer)typeof(MainWindow).GetField("_updateReminderTimer",instance)!.GetValue(main)!;
        check(notice.Visibility == Visibility.Collapsed && saved.UpdateReminder.RemindAfterUtc >= before.AddDays(5) &&
            saved.UpdateReminder.RemindAfterUtc <= DateTimeOffset.UtcNow.AddDays(5) && timer.IsEnabled,
            "Snooze saves the exact deadline and schedules a check while the app stays open");
        settingsField.SetValue(main,saved);
        Start(Available).GetAwaiter().GetResult();
        check(notice.Visibility==Visibility.Collapsed,"Startup respects a saved five-day snooze");
        var dueCheck=typeof(MainWindow).GetMethod("CheckDueUpdateAsync",instance)!;
        var callsBeforeDue=requests;
        void Tick() => ((Task)dueCheck.Invoke(main,[(Func<ConnectionSettings,CancellationToken,Task<UpdateCheckResult>>)Available])!).GetAwaiter().GetResult();
        Tick();
        check(requests==callsBeforeDue && timer.IsEnabled,"An early timer tick waits for the saved UTC deadline");
        settingsField.SetValue(main,saved with {UpdateReminder=new(RemindAfterUtc:DateTimeOffset.UtcNow.AddSeconds(-1))});
        Tick();
        check(requests==callsBeforeDue+1 && !timer.IsEnabled && notice.Visibility==Visibility.Visible,
            "An open app rechecks the current release when the five-day reminder is due");
        Pump();
        var countBeforeClick = downloads;
        progress!.Report(42);
        Pump();
        Click(update);
        var tabs = (ListBox)main.FindName("PageTabs");
        check(main.OwnedWindows.Count == 0 && main.IsEnabled && downloads == countBeforeClick &&
            message.Text == Sf6Prototype.Localization.Format(Strings.DownloadingUpdate,42) && update.Content?.ToString() == Strings.Cancel,
            "Clicking Update reveals the existing download in place without a modal settings window or a duplicate request");
        tabs.SelectedIndex = 1;
        check(((FrameworkElement)main.FindName("Scores")).Visibility == Visibility.Visible && !downloadToken.IsCancellationRequested,
            "Players can change tabs while downloading");
        tabs.SelectedIndex = 0;
        Click(update);
        check(downloadToken.IsCancellationRequested && notice.Visibility == Visibility.Collapsed, "Cancelling a visible download clears progress");
        var dialog = new SettingsWindow(null!, saved);
        typeof(SettingsWindow).GetMethod("ConnectUpdates",instance)!.Invoke(dialog,[session]);
        var manual=typeof(SettingsWindow).GetMethod("CheckForUpdatesAsync",instance)!;
        Func<Task<UpdateCheckResult>> available=()=>Task.FromResult(new UpdateCheckResult(UpdateStatus.Available,release));
        ((Task)manual.Invoke(dialog,[available,saved])!).GetAwaiter().GetResult();
        var dialogNotice = (UpdateNotice)dialog.FindName("AvailableUpdateNotice");
        check(dialogNotice.Visibility==Visibility.Visible,"A manual check still offers a snoozed update");
        settingsField.SetValue(main,settings);
        typeof(MainWindow).GetMethod("ConfigureUpdateReminder",instance)!.Invoke(main,null);
        check(!timer.IsEnabled,"Removing a reminder stops its timer");
        dialog.ShowCategory((FrameworkElement)dialog.FindName("GeneralPage"));
        var applied = 0;
        session.GetType().GetProperty("Apply", instance)!.SetValue(session,
            (Func<UpdateRelease,Task>)(_ => { applied++; return Task.CompletedTask; }));
        typeof(SettingsWindow).GetMethod("OfferStartupUpdate", instance)!.Invoke(dialog, [release]);
        check(dialogNotice.Visibility == Visibility.Visible && ((FrameworkElement)dialog.FindName("GeneralPage")).Visibility == Visibility.Visible,
            "A startup response received in settings offers the update without navigating away");
        Click((Button)dialogNotice.FindName("InstallPromptButton"));
        check(((FrameworkElement)dialog.FindName("GeneralPage")).Visibility == Visibility.Visible &&
            ((Button)dialog.FindName("SaveButton")).IsEnabled && notice.Visibility == Visibility.Visible,
            "Showing progress does not navigate settings or prevent saving");
        dialog.Close();
        check(!downloadToken.IsCancellationRequested && dialog.PendingTransfer.IsCompleted, "Closing settings leaves the download running");
        download.SetResult();
        Pump();
        check(applied == 0 && message.Text == Strings.UpdateReady && update.Content?.ToString() == Strings.RestartUpdate,
            "Finishing a download waits for an explicit restart");
        Click(close);
        var readySettings = new SettingsWindow(null!, saved);
        typeof(SettingsWindow).GetMethod("ConnectUpdates", instance)!.Invoke(readySettings, [session]);
        var restart = (Button)readySettings.FindName("InstallUpdateButton");
        check(notice.Visibility == Visibility.Collapsed && restart.Content?.ToString() == Strings.RestartUpdate,
            "Dismissing a ready download keeps Restart and update available in settings");
        Click(restart);
        readySettings.Close();
        check(applied == 1, "Restart and update applies the verified download once");
        ((Task)session.GetType().GetMethod("Stop",instance)!.Invoke(session,[false])!).GetAwaiter().GetResult();
        Start(Available).GetAwaiter().GetResult();
        check(applied == 1 && message.Text == release.AvailableMessage && update.Content?.ToString() == Strings.RestartUpdate,
            "A completed silent download changes the offer to an explicit restart without interrupting play");
        Click(update);
        check(applied == 2, "An already downloaded release needs only the explicit restart click");
        ((Task)session.GetType().GetMethod("Stop",instance)!.Invoke(session,[false])!).GetAwaiter().GetResult();
        download = new TaskCompletionSource();
        download.SetException(new InvalidDataException("invalid test package"));
        Start(Available).GetAwaiter().GetResult();
        check(notice.Visibility == Visibility.Visible && update.Content?.ToString() == Strings.InstallUpdate,
            "Failed prefetch keeps the offer available for a retry");
        var failedCount = downloads;
        Click(update);
        check(downloads == failedCount + 1 && applied == 2 &&
            ((TextBlock)((StatusToast)main.FindName("Toast")).FindName("MessageText")).Text == Strings.UpdateInstallFailed,
            "An explicit retry reports a failed package without applying it");

        // Use the production event wiring without giving an unshown WPF window an owner.
        SettingsWindow OpenSettings()
        {
            var window = new SettingsWindow(null!, settings);
            typeof(MainWindow).GetMethod("ConnectSettingsUpdates", instance)!.Invoke(main, [window]);
            return window;
        }
        var recheck = OpenSettings();
        Task Recheck(Task<UpdateCheckResult> result) =>
            (Task)manual.Invoke(recheck, [(Func<Task<UpdateCheckResult>>)(() => result), settings])!;
        UpdateRelease Package(char hash) => release with
        {
            Package = new Velopack.UpdateInfo(new Velopack.VelopackAsset
            {
                FileName = "SF6Recorder-99.0.0-full.nupkg", Size = 1000, SHA256 = new string(hash, 64)
            }, false)
        };
        download = new TaskCompletionSource();
        Start((_, _) => Task.FromResult(new UpdateCheckResult(UpdateStatus.Available, Package('a')))).GetAwaiter().GetResult();
        Pump();
        var originalToken = downloadToken;
        var originalCount = downloads;
        var result = new TaskCompletionSource<UpdateCheckResult>();
        var checking = Recheck(result.Task);
        check(!checking.IsCompleted && !originalToken.IsCancellationRequested, "Checking manually keeps the silent download running");
        progress!.Report(57);
        Pump();
        result.SetResult(new(UpdateStatus.Available, Package('A')));
        Pump();
        checking.GetAwaiter().GetResult();
        Recheck(Task.FromException<UpdateCheckResult>(new HttpRequestException("offline"))).GetAwaiter().GetResult();
        Pump();
        check(!originalToken.IsCancellationRequested && downloads == originalCount &&
            (int)session.GetType().GetProperty("Percent", instance)!.GetValue(session)! == 57,
            "Equivalent metadata and a failed recheck preserve the same transfer and progress");
        var lateResult = new TaskCompletionSource<UpdateCheckResult>();
        var closingCheck = Recheck(lateResult.Task);
        recheck.Close();
        lateResult.SetResult(new(UpdateStatus.UpToDate));
        Pump();
        closingCheck.GetAwaiter().GetResult();
        check(!originalToken.IsCancellationRequested && downloads == originalCount,
            "Closing settings during a recheck leaves the original prefetch running despite a late response");
        recheck = OpenSettings();
        Recheck(Task.FromResult(new UpdateCheckResult(UpdateStatus.Available, Package('b')))).GetAwaiter().GetResult();
        Pump();
        check(originalToken.IsCancellationRequested && downloads == originalCount + 1,
            "A different checksum replaces the download even at the same version");
        Recheck(Task.FromResult(new UpdateCheckResult(UpdateStatus.UpToDate))).GetAwaiter().GetResult();
        Pump();
        check(downloadToken.IsCancellationRequested, "A retracted package stops downloading after the check succeeds");
        download.SetResult();
        Recheck(Task.FromResult(new UpdateCheckResult(UpdateStatus.Available, Package('a')))).GetAwaiter().GetResult();
        var readyCount = downloads;
        Recheck(Task.FromResult(new UpdateCheckResult(UpdateStatus.Available, Package('a')))).GetAwaiter().GetResult();
        var offer = (UpdateNotice)recheck.FindName("AvailableUpdateNotice");
        var restartOffer = (Button)offer.FindName("InstallPromptButton");
        check(downloads == readyCount && restartOffer.Content?.ToString() == Strings.RestartUpdate,
            "Rechecking a completed package retains the restart action without another download");
        Click(restartOffer);
        check(applied == 3, "Restart accepts fresh metadata for the same verified package");
        recheck.Close();
        ((Task)session.GetType().GetMethod("Stop",instance)!.Invoke(session,[false])!).GetAwaiter().GetResult();

        var response = new TaskCompletionSource<UpdateCheckResult>();
        CancellationToken checkToken = default;
        var pending = Start((_, token) => { checkToken = token; return response.Task; });
        check(!pending.IsCompleted, "Startup can continue while the version request is pending");
        typeof(MainWindow).GetMethod("CancelAutomaticUpdateCheck", instance)!.Invoke(main, null);
        response.SetResult(new(UpdateStatus.Available, release));
        main.Dispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
        pending.GetAwaiter().GetResult();
        check(checkToken.IsCancellationRequested && notice.Visibility == Visibility.Collapsed,
            "Cancelling a startup check suppresses its late response");
    }
}
