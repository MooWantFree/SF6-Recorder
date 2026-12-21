using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Sf6Prototype;

public partial class MainWindow : ChromeWindow
{
    public static readonly DependencyProperty IsRefreshOverdueProperty=DependencyProperty.Register(nameof(IsRefreshOverdue),typeof(bool),typeof(MainWindow),new PropertyMetadata(false));
    public bool IsRefreshOverdue { get=>(bool)GetValue(IsRefreshOverdueProperty); private set=>SetValue(IsRefreshOverdueProperty,value); }
    public static readonly DependencyProperty IsRefreshReminderAnimatedProperty=DependencyProperty.Register(nameof(IsRefreshReminderAnimated),typeof(bool),typeof(MainWindow),new PropertyMetadata(false));
    public bool IsRefreshReminderAnimated { get=>(bool)GetValue(IsRefreshReminderAnimatedProperty); private set=>SetValue(IsRefreshReminderAnimatedProperty,value); }
    public static readonly DependencyProperty IsPlayerSearchActiveProperty=DependencyProperty.Register(nameof(IsPlayerSearchActive),typeof(bool),typeof(MainWindow),new PropertyMetadata(false));
    public bool IsPlayerSearchActive { get=>(bool)GetValue(IsPlayerSearchActiveProperty); private set=>SetValue(IsPlayerSearchActiveProperty,value); }
    private BattleStore _store = null!;
    private CookieVault _vault = null!;
    private ProfileCache _profiles = null!;
    private CharacterNameUpdater? _characterNames;
    private Archive _archive = null!;
    private ConnectionSettings _settings = new();
    private bool _ready, _busy, _closeRequested, _reloadingLocal, _restoringView;
    private readonly SyncCoordinator _sync = new();
    private ImageDownloads? _imageDownloads;
    private readonly DispatcherTimer _imageRefreshTimer=new() {Interval=TimeSpan.FromMilliseconds(100)};
    private int _navigationVersion;
    private int _preparingViews;
    private int _pendingPlayerVersion;
    private int _viewLoadVersion;
    private bool _stoppingRefresh,_loadingInBackground;
    private readonly Dictionary<string,BattlePager> _pagers=[];
    private BattlePager Pager => _pagers.TryGetValue(_navigation.Current.Id,out var pager) ? pager : _pagers[_navigation.Current.Id]=new(_store,_navigation.Current.Id);
    private SyncResult? _lastSync;
    private bool _savingSettings;
    private CancellationTokenSource? _automaticUpdateCheck;
    private readonly AppUpdateSession _appUpdate;
    private readonly DispatcherTimer _updateReminderTimer = new();
    private readonly DispatcherTimer _refreshReminderTimer = new() {Interval=TimeSpan.FromSeconds(30)};
    private readonly DispatcherTimer _autoRefreshTimer = new();
    private readonly AutoRefreshSchedule _autoRefresh = new();
    private DateTimeOffset? _lastViewedUpdate;
    private bool _viewingActiveAccount;
    private readonly Dictionary<string, OpponentWindow> _opponents = [];
    private readonly PlayerNavigation _navigation = new();
    private PlayerSearchHistory _playerSearch=null!;
    private TrayIcon? _tray;
    private bool _searchingPlayer,_exitRequested,_exitReady,_showingCloseChoice;
    private string? _lookupUid;
    private WindowState _restoreState=WindowState.Normal;
    private readonly List<Window> _hiddenOwnedWindows=[];

    public MainWindow()
    {
        InitializeComponent();
        _appUpdate = new() { Apply = ApplyAppUpdateAsync };
        _appUpdate.Changed += () => StartupUpdateNotice.UpdateStatus(_appUpdate);
        _appUpdate.Stopped += (release, failed) =>
        {
            var toast = OwnedWindows.OfType<SettingsWindow>().FirstOrDefault()?.UpdateToast ?? Toast;
            if (failed) toast.Show(Strings.UpdateInstallFailed, true, Strings.ViewUpdate, () => App.OpenWebPage(release.Page, toast));
            else toast.Show(Strings.UpdateCancelled);
        };
        TitleBar.SizeChanged += (_, _) => UpdateAccountLayout();
        InitializeWindowChrome(WindowSurface,TitleBar,MaximizeButton);
        InitializeRefreshProgress();
        _sync.RequestChanged += RequestProgress;
        _sync.Started += request => SetBusy(true, request.Quiet, request.Background);
        _sync.Finished += result =>
        {
            if(result.Request.ShowsCompletion)
                FinishButtonProgress(result.Outcome==SyncOutcome.Completed,result.Outcome==SyncOutcome.Cancelled);
            SetBusy(false);
            if(_closeRequested) Close();
        };
        _sync.ProgressChanged += update =>
        {
            _refreshProgress.Load(update.Progress,update.MetadataRequests);UpdateButtonProgress();
        };
        _imageRefreshTimer.Tick+=(_,_)=>
        {
            _imageRefreshTimer.Stop();
            if(_ready && !_closeRequested && !_exitRequested && _preparingViews==0) {ReloadLocal(preserveViewport:true);RefreshAccountUi();}
        };
        InitializeMatchEndStatus();
        SourceInitialized+=(_,_)=> { if(!App.Capture) _tray=new TrayIcon(this,ShowMainPanel,OpenSettingsFromTray,()=>_=ExitApplicationAsync()); };
        StateChanged+=(_,_)=> { if(WindowState!=WindowState.Minimized) _restoreState=WindowState; };
        if (App.StartSize is { } size) { Width = size.Width; Height = size.Height; }
        AccountPopup.Opened += (_, _) => UiCapture.SaveLater((FrameworkElement)AccountPopup.Child, "ui-account-menu.png");
        Deactivated+=(_,_)=>ClosePlayerSearch();
        Loaded += MainWindow_Loaded;
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key==Key.BrowserBack || Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.Left || e.SystemKey == Key.Left))
            { e.Handled = true; await GoBackAsync(); return; }
            if (e.Key==Key.BrowserForward || Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.Right || e.SystemKey == Key.Right))
            { e.Handled=true;await GoForwardAsync();return; }
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.F) { PageTabs.SelectedIndex = 0; _ = Dispatcher.BeginInvoke(new Action(History.FocusSearch), DispatcherPriority.Input); e.Handled = true; }
            else if (e.Key == Key.R) { e.Handled = true; await ToggleRefreshAsync(); }
            else if (e.Key == Key.OemComma) { e.Handled = true; OpenSettings(); }
            else if (e.Key == Key.K) { e.Handled=true; OpenPlayerSearch(); }
        };
        _refreshReminderTimer.Tick += (_,_)=>UpdateRefreshReminder();
        _autoRefreshTimer.Tick += AutoRefresh_Tick;
        _updateReminderTimer.Tick += UpdateReminderDue;
        History.SelectionChanged += row => { if (!_reloadingLocal && PageTabs.SelectedIndex == 0) {if(History.ActiveArchive is { } archive) Detail.Bind(archive);Detail.Show(row);if(_ready) RefreshViewedPlayerUi();RecentMatches.SelectReplay(row?.Battle.ReplayId);} };
        RecentMatches.SelectionChanged+=row=>{Detail.Bind(_archive);Detail.Show(row);};
        RecentMatches.CollapsedChanged+=RecentMatchesCollapsedChanged;
        RecentMatches.StreamRequested+=SetStreamWindowOpen;
        Scores.SelectionChanged += row => { if (!_reloadingLocal && PageTabs.SelectedIndex == 1) {Detail.Bind(_archive);Detail.Show(row);} };
        Detail.RanksRequested += OpenPlayerRanks;
        Detail.PlayerRequested += player => _ = ViewPlayerAsync(player);
        Detail.Notice += message => ShowNotice(message);
        History.MoreRequested += () => _ = BeginLoadAsync(PlayerLoadIntent.More);
        History.CategoryChanged += () => _ = CategoryChangedAsync();
        History.PlayerChanged += RequestCancellation;
        History.TagsChanged += ()=>ReloadLocal(preserveViewport:true,refreshImages:false);
        Scores.DataRequested += () => _ = EnsureScoreRangeAsync();
        Scores.Notice += message => ShowNotice(message);
        Stats.MatchupsRequested += LoadMatchupsAsync;
        Stats.CurrentStatsRequested += LoadCurrentStatsAsync;
        Stats.OfficialRequested += EnsureOfficialMatchups;
        Stats.OfficialPageRequested += page => App.OpenWebPage(page, Toast);
        Stats.RetryRequested += () => _ = EnsureCurrentViewAsync();
        Stats.ScopeChanged += () => { if (_ready && PageTabs.SelectedIndex == 2) RefreshViewedPlayerUi(); };
        PreviewMouseDown += async (_,e) =>
        {
            if(e.ChangedButton==MouseButton.XButton1)
            { e.Handled=true; await GoBackAsync(); return; }
            if(e.ChangedButton==MouseButton.XButton2)
            {e.Handled=true;await GoForwardAsync();return;}
            var origin=e.OriginalSource as DependencyObject;
            if(IsSearchElement(origin)) {ActivatePlayerSearch();return;}
            ClosePlayerSearch();
        };
    }
    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        await InitializeAsync();
    }
    private async Task InitializeAsync()
    {
        _settings = ConnectionSettings.Load(App.DataDirectory);
        UpdateQuickLaunchAsync();
        RequestGate.Shared.Interval=TimeSpan.FromSeconds(_settings.ApiIntervalSeconds);
        _vault = new CookieVault(App.DataDirectory);
        _playerSearch=new PlayerSearchHistory(App.DataDirectory);
        _profiles = new ProfileCache(App.DataDirectory);
        _characterNames=new(_profiles.Names,()=>
        {
            var active=_vault.Load();
            return active==null ? null : (new BucklerClient(_settings with {PlayerId=active.AccountId},active,_vault),active.AccountId);
        },async token=>
        {
            await Task.Delay(400,token);
            while(_busy || _savingSettings || _opponents.Values.Any(w=>w.QueryInProgress)) await Task.Delay(200,token);
        },RefreshCharacterNames);
        _vault.Accounts();
        _store = new BattleStore(Path.Combine(App.DataDirectory, "battles.sqlite"));
        _archive = new Archive(_store, _profiles); History.Bind(_archive); Scores.Bind(_archive); Detail.Bind(_archive);
        var session = _vault.LoadForStartup();
        _vault.SignInRequiredChanged += () => Dispatcher.InvokeAsync(() =>
        {
            if (_exitRequested || App.IsShuttingDown) return;
            RefreshAccountUi();
            if (_vault.Load()?.SignInRequired == true) _autoRefresh.Pause();
            else _autoRefresh.Resume(DateTimeOffset.UtcNow);
        });
        if (session != null) _settings = _settings with { PlayerId = session.AccountId };
        _navigation.SetHome(new(_settings.PlayerId, _profiles.Profile(_settings.PlayerId)?.Name ?? session?.AccountName ?? ""));
        RefreshAccountUi();
        await Task.WhenAll(_archive.PrepareAsync(_navigation.Current.Id,CancellationToken.None),
            Task.Run(new CfnArchive(App.DataDirectory).SeedExisting));
        if(_exitRequested || App.IsShuttingDown) return;
        _ready = true; ReloadLocal();
        if (_settings.OpenOverlayOnStartup) ShowStreamWindow(_archive.SignedInId, activate: false);
        ConfigureRefreshReminder();
        ConfigureAutoRefresh();
        await ConfigureMatchEndDetectionAsync();
        SetStatus("ready", Strings.ReadyLocalData);
        ConfigureUpdateReminder();
        _ = CheckForAutomaticUpdateAsync(GitHubUpdates.CheckAsync);
        if (App.Capture) await CaptureAllAsync();
        else if (App.AutoSync) await SynchronizeAsync();
        else if (session is { SignInRequired: false } && !_busy && !_exitRequested && AccountRefresh.IsDueOnStartup(_store, session.AccountId, App.StartedAt))
            await AutoRefreshAccountAsync(session);
    }
    private void SetBusy(bool busy,bool quiet=false,bool background=false)
    {
        _loadingInBackground=busy && background;
        _busy = busy; History.SetLoading(busy && !background); Scores.SetLoading(busy && !background && PageTabs.SelectedIndex==1);
        Stats.SetBusy(busy);
        SignInNoticeButton.IsEnabled = !busy;
        // Keep hover/keyboard tooltips available while the button displays progress.
        SyncButton.IsHitTestVisible = SyncButton.Focusable = true;
        if(busy)
        {
            _refreshInserted=0;_refreshOwner="";
            HideButtonProgress();
            _refreshProgress.Begin();
        }
        else if(!_progressFinished) HideButtonProgress();
        UpdateRefreshAction();
        CancelButton.Visibility = busy && _progressVisible ? Visibility.Visible : Visibility.Hidden;
        foreach (var window in _opponents.Values) window.Suspended = busy;
        UpdateRefreshReminder();
    }
    private BucklerClient CreateClient(SavedSession session,string? owner=null,bool observeCharacterNames=true)=>new(
        owner==null ? _settings : _settings with {PlayerId=owner},session,_vault) {CharacterObserver=observeCharacterNames ? ObserveCharacterNames : null};
    private void ObserveCharacterNames(CharacterObservation observation)
    {
        if(!App.Capture && !_closeRequested) _characterNames?.Observe(observation);
    }
    private void RefreshCharacterNames()
    {
        if(!_ready || _exitRequested) return;
        var restoring=_restoringView;var reloading=_reloadingLocal;var detail=Detail.Row;
        _restoringView=_reloadingLocal=true;
        try
        {
            History.RefreshLanguage();Scores.RefreshLanguage();Detail.RefreshLanguage(detail);
            if(PageTabs.SelectedIndex==2) Stats.Reload(_archive);
            foreach(var window in _opponents.Values) window.RefreshCharacterNames();
        }
        finally {_restoringView=restoring;_reloadingLocal=reloading;}
    }
    private void ConfigureRefreshReminder()
    {
        _refreshReminderTimer.Stop();
        _refreshReminderTimer.Interval=TimeSpan.FromSeconds(Math.Clamp(_settings.RefreshReminderSeconds/10d,1,30));
        UpdateRefreshReminder();
        if(_settings.RefreshReminderSeconds>0) _refreshReminderTimer.Start();
    }
    private void UpdateRefreshReminder()
    {
        IsRefreshOverdue=_ready && _viewingActiveAccount && !_busy && !_progressVisible && DateRanges.IsRefreshOverdue(_lastViewedUpdate,DateTimeOffset.UtcNow,_settings.RefreshReminderSeconds);
        IsRefreshReminderAnimated=IsRefreshOverdue && SystemParameters.ClientAreaAnimation;
    }

    private void ConfigureAutoRefresh()
    {
        _autoRefreshTimer.Stop();
        _autoRefresh.Configure(_settings.AutoRefreshSeconds,DateTimeOffset.UtcNow);
        if (_vault.Load()?.SignInRequired == true) _autoRefresh.Pause();
        if(_settings.AutoRefreshSeconds==0 || App.Capture) return;
        _autoRefreshTimer.Interval=TimeSpan.FromSeconds(Math.Clamp(_settings.AutoRefreshSeconds/10d,1,30));
        _autoRefreshTimer.Start();
    }
    private async void AutoRefresh_Tick(object? sender,EventArgs e)
    {
        var now=DateTimeOffset.UtcNow;
        if(!_autoRefresh.IsDue(now) || !_ready || _busy || _preparingViews>0 || _closeRequested || _restoringView || _matchEndRefresh.Owner!=null ||
            !IsEnabled || OwnedWindows.Count>0 || AccountPopup.IsOpen || IsPlayerSearchActive || App.Capture) return;
        try
        {
            // Snapshot the signed-in account, never the player currently being browsed.
            var session=_vault.Load();
            if(!_autoRefresh.TryBegin(now,session!=null)) return;
            await AutoRefreshAccountAsync(session!);
        }
        catch(Exception ex) { _autoRefresh.Pause(); ReportError(ex); }
    }
    private async void Login_Click(object sender, RoutedEventArgs e) { await CancelDownloadsAsync(); await LoginAsync(); }
    private Task LoginAsync()
    {
        if(_busy || _exitRequested) return Task.CompletedTask;
        return _sync.RunAsync(new(SyncOperation.Login), LoginCoreAsync);
    }
    private async Task LoginCoreAsync(SyncContext context)
    {
        AccountPopup.IsOpen = false;
        var token=context.Token;
        try
        {
            await StopBackgroundDownloadsAsync();
            var session = await LoginWindow.SignInAsync(this, _settings, _vault, ChangePasswordSaving);
            token.ThrowIfCancellationRequested();
            if (session == null) { SetStatus("login_cancelled", Strings.SignInCancelledLocal); return; }
            SetActiveAccount(session, preserveView: session.AccountId == _settings.PlayerId); ReloadLocal();
            var daily=new DailyProfileRefresh(_profiles,session.AccountId,DateTimeOffset.UtcNow);
            using var client = CreateClient(session,observeCharacterNames:daily.Required);
            try
            {
                if(daily.Required)
                {
                    await PrepareImageDownloadsAsync(token);
                    var avatar=await daily.RefreshAvatarAsync(client,token);
                    StartImageDownloads(avatar);RefreshAccountUi();
                    var images = await daily.RefreshPlayAsync(client,token);
                    token.ThrowIfCancellationRequested();
                    StartImageDownloads(images);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException
                && ex is not System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests })
            { Diagnostics.Write("login", "refresh_profile", ex); SetStatus("profile_pending", Strings.SessionSavedImagesPending); RefreshAccountUi(); return; }
            RefreshAccountUi(); ReloadLocal(); SetStatus("logged_in", Strings.SessionSaved);context.Complete();
        }
        catch (OperationCanceledException) when(token.IsCancellationRequested) { }
        catch (Exception ex) { context.Fail(ex);ReportError(ex); }
    }
    private void UpdateAccountLayout()
    {
        var compact = TitleBar.ActualWidth < 1240;
        var expired = AccountExpired.Visibility == Visibility.Visible;
        AccountLabel.Visibility = compact && !expired ? Visibility.Collapsed : Visibility.Visible;
        PlayerSearchField.Width = compact && expired ? 186 : 200;
    }
    private void UpdateAccountHeader(string name, SavedSession? session)
    {
        var expired = session?.SignInRequired == true;
        SignInNotice.Visibility = session == null || expired ? Visibility.Visible : Visibility.Collapsed;
        SignInNotice.SetResourceReference(Border.BackgroundProperty, expired ? "DangerSoft" : "SurfaceSelected");
        SignInNotice.SetResourceReference(TextElement.ForegroundProperty, expired ? "Loss" : "AccentText");
        SignInNoticeIcon.Text = expired ? "\uE7BA" : "\uE77B";
        SignInNoticeTitle.SetResourceReference(TextBlock.TextProperty, expired ? "I18n.AccountSessionExpired" : "I18n.NotSignedIn");
        SignInNoticeButton.SetResourceReference(ContentControl.ContentProperty, expired ? "I18n.SignInAgain" : "I18n.SignIn");
        AccountName.Text = name;
        AccountExpired.Visibility = SignInAgainButton.Visibility = expired ? Visibility.Visible : Visibility.Collapsed;
        AddAccountButton.Visibility = expired ? Visibility.Collapsed : Visibility.Visible;
        var hint = expired ? $"{name}\n{Strings.SessionExpired}" : name;
        AccountButton.ToolTip = hint;
        System.Windows.Automation.AutomationProperties.SetHelpText(AccountButton, hint);
        UpdateAccountLayout();
    }
    private void RefreshAccountUi()
    {
        var session = _vault.Load();
        var info = session == null ? null : _profiles.Profile(session.AccountId);
        UpdateAccountHeader(info?.Name ?? session?.AccountName ?? Strings.SignIn, session);
        var picture = Pictures.Load(info?.AvatarPath, 96);
        AccountAvatar.Fill = picture == null ? Brushes.Transparent : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        AccountsList.ItemsSource = _vault.Accounts().Select(s =>
        {
            var profile = _profiles.Profile(s.AccountId);
            return new AccountChoice(s.AccountId, profile?.Name ?? s.AccountName, Pictures.Load(profile?.AvatarPath, 96),
                s.AccountId == session?.AccountId, s.SignInRequired, s.LastSignInUtc);
        }).ToList();
    }
    private void SetActiveAccount(SavedSession session, bool preserveView = false)
    {
        _matchEndRefresh.Clear();
        if (session.SignInRequired) _autoRefresh.Pause();
        else _autoRefresh.Resume(DateTimeOffset.UtcNow);
        var preserveContext=preserveView && session.AccountId==_settings.PlayerId;
        _settings = _settings with { PlayerId = session.AccountId }; _settings.Save(App.DataDirectory);
        _navigation.SetHome(new(session.AccountId, _profiles.Profile(session.AccountId)?.Name ?? session.AccountName), preserveView);
        if(!preserveContext) { History.ResetFilters(); Scores.ResetSelection(); }
        CloseOpponents();
        RefreshAccountUi();
    }
    private void Account_Click(object sender, RoutedEventArgs e)
    {
        if (_vault.Load() == null && _vault.Accounts().Count == 0) { Login_Click(sender, e); return; }
        RefreshAccountUi();
        ToggleAccountMenu();
    }
    private void ToggleAccountMenu()
    {
        var surface=(FrameworkElement)AccountPopup.Child;
        AccountPopup.HorizontalOffset = AccountButton.ActualWidth - surface.Width - surface.Margin.Left;
        AccountPopup.IsOpen = !AccountPopup.IsOpen;
    }
    private async void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string id) return;
        if(_vault.Load()?.AccountId==id) {AccountPopup.IsOpen=false;return;}
        var version=++_navigationVersion; await CancelDownloadsAsync(); if(version!=_navigationVersion) return;
        try { if(!await PrepareArchiveAsync(id,version)) return;SetActiveAccount(_vault.Activate(id)); AccountPopup.IsOpen = false; ReloadLocal(); SetStatus("account_switched", Strings.AccountSwitched); }
        catch (Exception ex) { ReportError(ex); }
    }
    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string id) return;
        var session = _vault.Accounts().FirstOrDefault(s => s.AccountId == id); if (session == null) return;
        AccountPopup.IsOpen = false;
        if (!MessageWindow.Confirm(this, Localization.Format(Strings.SignOutConfirmation, session.AccountName), Strings.SignOutAccount, Strings.SignOut)) return;
        var version=++_navigationVersion; await CancelDownloadsAsync(); if(version!=_navigationVersion) return;
        var active = _vault.Load()?.AccountId == id; _vault.Remove(id); CloseOpponents();
        if (active && _vault.Accounts().FirstOrDefault() is { } next) SetActiveAccount(_vault.Activate(next.AccountId));
        else if (active) { _navigation.SetHome(_navigation.Home); History.ResetFilters(); Scores.ResetSelection(); }
        RefreshAccountUi(); ReloadLocal(); SetStatus("logged_out", Strings.SignedOutLocalKept);
    }
    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    private void OpenSettingsFromTray()
    {
        if(_exitRequested) return;
        ShowMainPanel();
        if(OwnedWindows.OfType<SettingsWindow>().FirstOrDefault() is { } existing)
        { existing.Show(); existing.Activate(); return; }
        if(IsEnabled) OpenSettings();
    }
    private void ConfigureUpdateReminder()
    {
        _updateReminderTimer.Stop();
        if (App.Capture || _exitRequested || !_settings.CheckForUpdatesOnStartup || _settings.UpdateReminder.RemindAfterUtc is not { } due) return;
        var remaining = due - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return;
        _updateReminderTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 1, TimeSpan.FromDays(5).TotalMilliseconds));
        _updateReminderTimer.Start();
    }
    private async void UpdateReminderDue(object? sender, EventArgs e) =>
        await CheckDueUpdateAsync(GitHubUpdates.CheckAsync);
    private Task CheckDueUpdateAsync(Func<ConnectionSettings, CancellationToken, Task<UpdateCheckResult>> check)
    {
        ConfigureUpdateReminder();
        return !_updateReminderTimer.IsEnabled && _settings.UpdateReminder.RemindAfterUtc != null
            ? CheckForAutomaticUpdateAsync(check) : Task.CompletedTask;
    }
    private void SaveUpdateReminder(UpdateReminder reminder)
    {
        var settings = _settings with { UpdateReminder = reminder };
        settings.Save(App.DataDirectory);
        _settings = settings;
        _ = _appUpdate.Stop();
        StartupUpdateNotice.Dismiss();
        ConfigureUpdateReminder();
    }
    private async Task CheckForAutomaticUpdateAsync(Func<ConnectionSettings, CancellationToken, Task<UpdateCheckResult>> check)
    {
        if (App.Capture || !_settings.CheckForUpdatesOnStartup || _exitRequested || App.IsShuttingDown || _automaticUpdateCheck != null) return;
        if (_appUpdate.Requested || OwnedWindows.OfType<SettingsWindow>().Any(w => w.UpdateInProgress)) return;
        using var cancellation = new CancellationTokenSource();
        _automaticUpdateCheck = cancellation;
        var token = cancellation.Token;
        try
        {
            var result = await check(_settings, token);
            if (token.IsCancellationRequested || App.IsShuttingDown || _appUpdate.Requested) return;
            var dialog = OwnedWindows.OfType<SettingsWindow>().FirstOrDefault();
            if (result is not { Status: UpdateStatus.Available, Release: { } release })
            {
                _ = _appUpdate.Stop();
                SettingsWindow.AvailableUpdate = null;
                dialog?.UpdateReleaseButton();
                StartupUpdateNotice.Dismiss();
                return;
            }
            SettingsWindow.AvailableUpdate = release;
            if (!_settings.UpdateReminder.ShouldPrompt(release.Version, DateTimeOffset.UtcNow))
            {
                _ = _appUpdate.Stop();
                dialog?.UpdateReleaseButton();
                return;
            }
            if (dialog?.OfferStartupUpdate(release) != true)
                StartupUpdateNotice.Show(release, () => _appUpdate.Start(release, _settings, requested: true), SaveUpdateReminder);
            _appUpdate.Start(release, _settings, requested: false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Diagnostics.Write("updates", "automatic_check_failed", error); }
        finally { _automaticUpdateCheck = null; }
    }
    private void CancelAutomaticUpdateCheck()
    {
        _automaticUpdateCheck?.Cancel();
        if (!_appUpdate.Requested) StartupUpdateNotice.Dismiss();
    }
    private async void OpenSettings(bool overlayPage = false)
    {
        if (!_ready || _exitRequested || _savingSettings) return;
        if(OwnedWindows.OfType<SettingsWindow>().FirstOrDefault() is { } existing)
        {
            if (overlayPage) existing.ShowCategory(existing.OverlayPage);
            if (overlayPage && !existing.IsVisible) existing.Show();
            existing.Activate();
            if (overlayPage) _streamWindow?.PlaceBehindSettings(existing);
            return;
        }
        var dialog = CreateSettingsWindow();
        dialog.OverlayPreviewChanged += () => ApplyOverlaySettings(dialog.OverlayAppearance(_settings));
        var openedForSample = false;
        dialog.StreamSampleChanged += bringToFront =>
        {
            if (dialog.StreamSample != null && _streamWindow == null)
            {
                openedForSample = true;
                ShowStreamWindow(_archive.SignedInId, activate: false);
            }
            else if (dialog.StreamSample == null && openedForSample)
            {
                openedForSample = false;
                _streamWindow?.Close();
            }
            else if (_streamWindow != null) UpdateRecentMatches();
            if (bringToFront) _streamWindow?.BringToFront();
        };
        dialog.Loaded += (_,_) => _streamWindow?.AllowInputDuringSettings();
        if (overlayPage)
        {
            dialog.ShowCategory(dialog.OverlayPage);
            if (!IsVisible || WindowState == WindowState.Minimized)
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ContentRendered += (_,_) => _streamWindow?.PlaceBehindSettings(dialog);
        }
        bool? saved;
        _overlayEditor = dialog;
        try { saved = dialog.ShowDialog(); }
        finally
        {
            _overlayEditor = null;
            dialog.SetStreamPreview(false);
        }
        if (saved != true || dialog.Result == null)
        {
            ApplyOverlaySettings(_settings);
            return;
        }
        _savingSettings=true;
        try
        {
            var settings=dialog.Result with {PlayerId=_settings.PlayerId, UpdateReminder=_settings.UpdateReminder,
                AllowPasswordSaving=_settings.AllowPasswordSaving};
            var sourceChanged = settings.UpdateSource != _settings.UpdateSource || settings.UpdateMirrors != _settings.UpdateMirrors;
            settings.Save(App.DataDirectory); _settings=settings;
            UpdateQuickLaunchAsync();
            ApplyOverlaySettings(_settings);
            if (sourceChanged || !_settings.CheckForUpdatesOnStartup)
            {
                CancelAutomaticUpdateCheck();
                if (!_appUpdate.Requested) _ = _appUpdate.Stop();
            }
            ConfigureUpdateReminder();
            RequestGate.Shared.Interval=TimeSpan.FromSeconds(_settings.ApiIntervalSeconds);
            ConfigureRefreshReminder();
            ConfigureAutoRefresh();
            await ConfigureMatchEndDetectionAsync();
            SetStatus("settings_saved", _settings.UseProxy ? Strings.SettingsSavedProxy : Strings.SettingsSavedDirect);
        }
        catch (Exception ex) { ApplyOverlaySettings(_settings); ReportError(ex); }
        finally {_savingSettings=false;}
    }

    private void ChangePasswordSaving(bool enabled)
    {
        var settings = _settings with { AllowPasswordSaving = enabled };
        settings.Save(App.DataDirectory);
        _settings = settings;
    }

    private void ChangeLanguage(string language)
    {
        var settings=_settings with {Language=language};
        settings.Save(App.DataDirectory);
        _settings=settings;
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        var detail=Detail.Row;
        // Rebuild only presentation state. Do not navigate, refresh, or reopen any remote page.
        _restoringView=true; _reloadingLocal=true;
        try
        {
            LocalizationWpf.Apply(_settings.Language);
            StartupUpdateNotice.RefreshLanguage();
            History.RefreshLanguage(); Scores.RefreshLanguage();
            if(PageTabs.SelectedIndex==2) Stats.Reload(_archive);
            Detail.RefreshLanguage(detail);
            RefreshAccountUi(); RefreshViewedPlayerUi(); UpdateSearchPopup();
            PaintMatchEndStatus();
            UpdateRecentMatches();
            UpdateRefreshAction();
            if(_progressVisible) UpdateProgressTooltip();
            foreach(var window in _opponents.Values) window.RefreshLanguage();
            _tray?.RefreshLanguage();
        }
        finally { _restoringView=false; _reloadingLocal=false; }
    }

    private void ConnectSettingsUpdates(SettingsWindow dialog)
    {
        dialog.ConnectUpdates(_appUpdate);
        dialog.UpdateRequested += CancelAutomaticUpdateCheck;
        dialog.UpdateReminderChanged += SaveUpdateReminder;
    }
    private SettingsWindow CreateSettingsWindow()
    {
        var dialog=new SettingsWindow(this,_settings) {BeforeImport=()=>CancelDownloadsAsync(),ChangeLanguage=ChangeLanguage};
        ConnectSettingsUpdates(dialog);
        dialog.DatabaseImported+=()=>
        {
            _store.InvalidateReads(); _pagers.Clear(); History.AllowPageUpdates(); ReloadLocal(preserveViewport:true);
        };
        return dialog;
    }
    private void FindPlayer_Click(object sender,RoutedEventArgs e) => OpenPlayerSearch();
    private void OpenPlayerSearch()
    {
        if(!_ready || _exitRequested) return;
        ActivatePlayerSearch();
        Dispatcher.BeginInvoke(()=>{PlayerUidBox.Focus();PlayerUidBox.SelectAll();},DispatcherPriority.Input);
    }
    private void ActivatePlayerSearch()
    {
        if(!_ready || _exitRequested || IsPlayerSearchActive) return;
        AccountPopup.IsOpen=false;
        IsPlayerSearchActive=true;UpdateSearchHistory();
    }
    private void ClosePlayerSearch()
    {
        if(!IsPlayerSearchActive) return;
        IsPlayerSearchActive=false;PlayerSearchPopup.IsOpen=false;
        if(_searchingPlayer) RequestCancellation();
        if(IsActive && PlayerSearchField.IsKeyboardFocusWithin) Focus();
    }
    private bool IsSearchElement(DependencyObject? node)
    {
        for(;node!=null;node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if(node==PlayerSearchField || node==PlayerSearchPopup.Child) return true;
        return false;
    }
    private void PlayerUid_Focused(object sender,KeyboardFocusChangedEventArgs e) => ActivatePlayerSearch();
    private void PlayerSearch_LostKeyboardFocus(object sender,KeyboardFocusChangedEventArgs e) => Dispatcher.BeginInvoke(()=>
    {
        if(IsPlayerSearchActive && !PlayerSearchField.IsKeyboardFocusWithin && !(PlayerSearchPopup.Child?.IsKeyboardFocusWithin ?? false)) ClosePlayerSearch();
    },DispatcherPriority.Input);
    private void ClearPlayerUid_Click(object sender,RoutedEventArgs e)
    {PlayerUidBox.Clear();PlayerUidBox.Focus();ActivatePlayerSearch();}
    private async void PlayerSearchSubmit_Click(object sender,RoutedEventArgs e) => await SearchPlayerAsync(PlayerUidBox.Text);
    private void SetSearchError(string? text)
    {
        PlayerSearchError.Text=text ?? ""; PlayerSearchError.Visibility=text==null ? Visibility.Collapsed : Visibility.Visible;
        UpdateSearchPopup();
    }
    private void UpdateSearchPopup()
    {
        var hasHistory=PlayerSearchHistoryList.Items.Count>0;
        var hasFeedback=_searchingPlayer || PlayerSearchError.Visibility==Visibility.Visible;
        var showEmpty=!hasHistory && !hasFeedback && string.IsNullOrWhiteSpace(PlayerUidBox.Text);
        PlayerSearchEmpty.Visibility=showEmpty ? Visibility.Visible : Visibility.Collapsed;
        PlayerSearchHistoryLabel.Visibility=hasHistory ? Visibility.Visible : Visibility.Collapsed;
        // Filtering can hide every row while the field still has focus.
        PlayerSearchPopup.IsOpen=IsPlayerSearchActive && (hasHistory || hasFeedback || showEmpty);
    }
    private void UpdateSearchHistory()
    {
        if(_playerSearch==null || PlayerUidBox==null) return;
        var input=PlayerUidBox.Text.Trim();
        var entries=_playerSearch.Entries.Where(p=>p.Id.Contains(input,StringComparison.Ordinal) || p.Name.Contains(input,StringComparison.OrdinalIgnoreCase)).ToList();
        PlayerSearchHistoryList.ItemsSource=entries;
        SetSearchError(null);
    }
    private void PlayerUid_Changed(object sender,TextChangedEventArgs e)
    {
        if(_searchingPlayer) RequestCancellation();
        UpdateSearchHistory();
    }
    private async void PlayerUid_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter) {e.Handled=true;await SearchPlayerAsync(PlayerUidBox.Text);}
        else if(e.Key==Key.Escape) {e.Handled=true;ClosePlayerSearch();}
    }
    private async void PlayerHistory_Click(object sender,RoutedEventArgs e)
    {
        if((sender as Button)?.Tag is not PlayerIdentity player) return;
        PlayerUidBox.Text=player.Id; await SearchPlayerAsync(player.Id);
    }
    private async Task SearchPlayerAsync(string input)
    {
        if(!_ready || _exitRequested || App.Capture) return;
        string id;
        try { id=PlayerLookup.ParseUid(input); } catch(ArgumentException ex) {SetSearchError(ex.Message);return;}
        if(_busy && !_searchingPlayer && id==_navigation.Current.Id) {ClosePlayerSearch();return;}
        if(_searchingPlayer && _lookupUid==id && _sync.Active?.Token.IsCancellationRequested==false) return;
        var version=++_navigationVersion; await CancelDownloadsAsync(); if(version!=_navigationVersion || _exitRequested) return;
        var session=_vault.Load();
        if(session==null) {SetSearchError(Strings.SignInBeforeSearch);return;}
        var lookup=_sync.RunAsync(new(SyncOperation.PlayerLookup,Quiet:true,Background:true), context=>LookupPlayerCoreAsync(id,session,context));
        var player=await lookup;
        if(player==null || version!=_navigationVersion || _exitRequested) return;
        try
        {
            _playerSearch.Remember(player); _profiles.RememberIdentity(player);
            ClosePlayerSearch();
            if(_navigation.Current.Id==player.Id)
            {
                if(PageTabs.SelectedIndex==2) Stats.Reload(_archive);
                RefreshViewedPlayerUi();
                await BeginLoadAsync(PageTabs.SelectedIndex == 1 ? PlayerLoadIntent.ScoreRange : PlayerLoadIntent.Initial);
                return;
            }
            await ViewPlayerAsync(player);
        }
        catch(Exception ex) { SetSearchError(Strings.SearchSaveFailed); if(!PlayerSearchPopup.IsOpen) ReportError(ex); }
    }
    private async Task<PlayerIdentity?> LookupPlayerCoreAsync(string id,SavedSession session,SyncContext context)
    {
        _searchingPlayer=true; _lookupUid=id;
        PlayerSearchSubmit.IsEnabled=false;
        PlayerSearchStatus.Visibility=Visibility.Visible;
        SetSearchError(null);
        var token=context.Token;
        try
        {
            using var client=CreateClient(session);
            var player=await PlayerLookup.FindAsync(client,id,token,_profiles);context.Complete();return player;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) {return null;}
        catch(Exception ex)
        {
            context.Fail(ex);Diagnostics.Write("player_lookup", "failed", ex);
            SetSearchError(ex is InvalidDataException or ArgumentException ? ex.Message : ex is LoginRequiredException ? Strings.SessionExpired : Strings.SearchFailed);
            return null;
        }
        finally
        {
            _searchingPlayer=false;_lookupUid=null;
            PlayerSearchStatus.Visibility=Visibility.Collapsed;PlayerSearchSubmit.IsEnabled=true;UpdateSearchPopup();
        }
    }

    private async void Sync_Click(object sender, RoutedEventArgs e) => await ToggleRefreshAsync();
    private async void Cancel_Click(object sender, RoutedEventArgs e) => await StopRefreshAsync();
    private async Task ToggleRefreshAsync()
    {
        if(_stoppingRefresh) return;
        if(_busy) await StopRefreshAsync();
        else await SynchronizeAsync();
    }
    private async Task StopRefreshAsync()
    {
        if(_stoppingRefresh) return;
        _matchEndRefresh.Clear();
        _stoppingRefresh=true;
        try
        {
            ProgressStage(Strings.Stopping);
            await CancelDownloadsAsync(silent:false);
            if(!_closeRequested)
            {
                // A page may already be committed when its asynchronous view preparation
                // is cancelled. Reconcile the local view before reporting the stop.
                ReloadLocal(preserveViewport:true);
                ShowNotice(Strings.StoppedRecordsKept);
            }
        }
        finally {_stoppingRefresh=false;}
    }
    private void ReportError(Exception ex)
    {
        Diagnostics.Write("foreground", "failed", ex);
        var text = ex switch
        {
            LoginRequiredException => ex.Message,
            System.Net.Http.HttpRequestException => ex.Message,
            InvalidDataException => ex.Message,
            ArgumentException => ex.Message,
            TaskCanceledException => Strings.RequestTimedOut,
            _ => Localization.Format(Strings.OperationFailed, ex.GetType().Name)
        };
        SetStatus(ex is LoginRequiredException ? "login_required" : "error", text);
    }
    private void ReloadLocal(bool preserveViewport = false, bool refreshImages = true, PlayerViewState? restoredView=null,bool automaticRefresh=false)
    {
        var previousDetail=Detail.Row?.Battle;
        var previousSelection=(PageTabs.SelectedIndex==1 ? Scores.Selected : History.Selected)?.Battle;
        History.Pager=Pager;
        _archive.SignedInId=_vault.Load()?.AccountId;
        _archive.Load(_navigation.Current.Id, refreshImages);
        History.DefaultFavoritePlayer=_navigation.Home;
        _reloadingLocal=true;
        try { History.Reload(preserveViewport,restoredView?.History,automaticRefresh); Scores.Reload(restoredView?.Scores); }
        finally { _reloadingLocal=false; }
        if(PageTabs.SelectedIndex==2) Stats.Reload(_archive);
        var selected=PageTabs.SelectedIndex==1 ? Scores.Selected : History.Selected;
        var active=PageTabs.SelectedIndex==1 ? _archive : History.ActiveArchive ?? _archive;
        Detail.Bind(active);
        var retained=restoredView!=null ? active.All.FirstOrDefault(b=>b.ReplayId==restoredView.DetailReplay) :
            previousDetail?.OwnerId==active.Owner && previousSelection!=null &&
            selected?.Battle.OwnerId==previousSelection.OwnerId && selected?.Battle.ReplayId==previousSelection.ReplayId
            ? active.All.FirstOrDefault(b=>b.ReplayId==previousDetail!.ReplayId) : null;
        Detail.Show(retained!=null ? active.Row(retained) : selected);
        RefreshViewedPlayerUi();
    }

    private async Task PrepareImageDownloadsAsync(CancellationToken token)
    {
        // Metadata queries still yield to foreground work; static resources do not.
        if(_characterNames!=null) await _characterNames.CancelAsync();
        token.ThrowIfCancellationRequested();
        if(_imageDownloads!=null && (_imageDownloads.IsCancellationRequested || _imageDownloads.PendingWork.IsCompleted))
        {await _imageDownloads.DisposeAsync();_imageDownloads=null;}
        token.ThrowIfCancellationRequested();
        StartImageDownloads(_profiles.CharacterDownloads());
    }
    private void StartImageDownloads(IReadOnlyList<ImageDownload> images)
    {
        if(App.Capture || _closeRequested || _exitRequested || images.Count==0 || _vault.Load() is not { } session) return;
        _imageDownloads ??=new(new ImageClient(_settings,session,App.DataDirectory),_=>
        {
            if(_closeRequested || _exitRequested) return;
            _imageRefreshTimer.Stop();_imageRefreshTimer.Start();
        },ex=>
        {
            Diagnostics.Write("images", "download", ex);
            if(!_busy && !_closeRequested && !_exitRequested)
                SetStatus("images_pending",Localization.Format(Strings.ImageRetryPending,ex.GetType().Name));
        });
        _imageDownloads.Start(images);
    }
    private async Task StopBackgroundDownloadsAsync()
    {
        _imageRefreshTimer.Stop();
        _officialCancellation?.Cancel();
        await _officialDownload;
        if(_characterNames!=null) await _characterNames.CancelAsync();
        var downloads=_imageDownloads;
        if(downloads!=null) await downloads.DisposeAsync();
        if(ReferenceEquals(_imageDownloads,downloads)) _imageDownloads=null;
    }
    private void RequestCancellation() => RequestCancellation(true);
    private void RequestCancellation(bool silent)
    {
        // Invalidate any view change waiting behind this download before cancelling it.
        _viewLoadVersion++;
        History.StopAutoLoad();
        _sync.Cancel(silent); _imageDownloads?.Cancel();
        foreach(var login in OwnedWindows.OfType<LoginWindow>().ToArray()) login.Close();
    }
    private async Task CancelDownloadsAsync(bool silent=true)
    {
        RequestCancellation(silent);
        await _sync.CancelAndDrainAsync(StopBackgroundDownloadsAsync,silent);
    }
    private async Task CategoryChangedAsync()
    {
        if(!_ready) return;
        _navigation.SelectCategory(History.Category);
        await EnsureCurrentViewAsync();
    }
    private async Task EnsureScoreRangeAsync()
    {
        if(!_ready || _restoringView || App.Capture || PageTabs.SelectedIndex!=1) return;
        await EnsureCurrentViewAsync();
    }
    private async Task EnsureCurrentViewAsync()
    {
        if(!_ready || _restoringView || _exitRequested || _stoppingRefresh || App.Capture) return;
        var version=++_viewLoadVersion;var navigationVersion=_navigationVersion;
        // Filters update locally now; the newest view gets its turn after active work finishes.
        var waited=_busy;
        if(waited) await _sync.PendingWork;
        if(version!=_viewLoadVersion || navigationVersion!=_navigationVersion || _busy || _exitRequested) return;
        // The preceding history load may have saved the same player's play response.
        if(waited && PageTabs.SelectedIndex==2 && Stats.FetchedAt==null)
        {
            Stats.Reload(_archive);
            RefreshViewedPlayerUi();
        }
        await BeginLoadAsync(PageTabs.SelectedIndex == 1 ? PlayerLoadIntent.ScoreRange : PlayerLoadIntent.Initial);
    }

    private void RefreshViewedPlayerUi()
    {
        _navigation.UpdateName(_profiles.Profile(_navigation.Current.Id)?.Name ?? _archive.All.FirstOrDefault()?.PlayerName);
        var viewed=PageTabs.SelectedIndex==0 && History.FavoritesOnly ? History.FavoritePlayer ?? _navigation.Current : _navigation.Current;
        var signedInId=_vault.Load()?.AccountId;
        ViewedPlayerName.Text = viewed.Id==signedInId
            ? PageTabs.SelectedIndex==2 ? Strings.StatsOwn : Strings.MyRecords
            : viewed.DisplayName;
        ViewedPlayerName.ToolTip = $"{viewed.DisplayName}\nUID {viewed.Id}";
        Detail.CurrentPlayerId=_navigation.Current.Id;
        Detail.IsFavoritesView=History.FavoritesOnly;
        BackButton.IsEnabled=_navigation.CanGoBack;
        ForwardButton.IsEnabled=_navigation.CanGoForward;
        HomeButton.IsEnabled=_navigation.Home.IsValid;
        var lastUpdated = PageTabs.SelectedIndex==2 ? Stats.FetchedAt : _store.LastSuccessfulLoad(viewed.Id);
        _viewingActiveAccount=viewed.Id==signedInId;
        _lastViewedUpdate=lastUpdated; UpdateRefreshReminder();
        _headerViewOwner=viewed.Id;
        _viewedUpdateText=lastUpdated == null ? "" : Strings.UpdatedAtPrefix + BattleDateDisplay.Timestamp(lastUpdated.Value.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm"));
        UpdateHeaderRefreshStatus();
        UpdateRecentMatches();
    }
    private async Task<bool> PrepareArchiveAsync(string owner,int navigationVersion)
    {
        _preparingViews++;
        try
        {
            await _archive.PrepareAsync(owner,CancellationToken.None);
            return navigationVersion==_navigationVersion && !_exitRequested;
        }
        finally {_preparingViews--;}
    }
    private async Task ViewPlayerAsync(PlayerIdentity player)
    {
        if (!_ready || _exitRequested) return;
        if (!player.IsValid) { ShowNotice(Strings.NoPlayerUid); return; }
        if(player.Id==_navigation.Current.Id && !History.FavoritesOnly) return;
        if(Detail.PendingPlayerId==player.Id) return;
        var version=++_navigationVersion;
        _pendingPlayerVersion=version; Detail.PendingPlayerId=player.Id;
        try
        {
            // Paint click feedback before cancellation or local archive work can delay the UI.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if(version!=_navigationVersion || _exitRequested) return;
            if(player.Id!=ViewedHistoryOwner) await CancelDownloadsAsync();
            if(version!=_navigationVersion || _exitRequested) return;
            if(!await PrepareArchiveAsync(player.Id,version)) return;
            RememberCurrentView();
            if (!_navigation.Visit(player) && !History.FavoritesOnly) return;
            // The destination list owns further loading; never transfer feedback to its detail buttons.
            Detail.PendingPlayerId="";
            HideNotice();_restoringView=true;
            try {PageTabs.SelectedIndex=0;History.ResetFilters();Scores.ResetSelection();ReloadLocal();}
            finally {_restoringView=false;}
            // A successful empty history is cached too. A failed/partial first load is retried on the next visit.
            await EnsureCurrentViewAsync();
        }
        catch (Exception ex) { ReportError(ex); }
        finally
        {
            if(_pendingPlayerVersion==version) {Detail.PendingPlayerId="";_pendingPlayerVersion=0;}
        }
    }
    private Task GoBackAsync(int steps=1) => TraverseHistoryAsync(false,steps);
    private Task GoForwardAsync(int steps=1) => TraverseHistoryAsync(true,steps);
    private async Task TraverseHistoryAsync(bool forward,int steps)
    {
        if (!_ready || _exitRequested || !(forward ? _navigation.CanGoForward : _navigation.CanGoBack)) return;
        ClosePlayerSearch();
        var entries=forward ? _navigation.ForwardHistory : _navigation.BackHistory;
        var destination=entries[Math.Clamp(steps,1,entries.Count)-1];
        var target=destination.View.PageIndex==0 && destination.View.History.FavoritesOnly ?
            destination.View.History.FavoritePlayer?.Id ?? destination.Player.Id : destination.Player.Id;
        var version=++_navigationVersion;
        if(target!=ViewedHistoryOwner) await CancelDownloadsAsync();
        if(version!=_navigationVersion) return;
        if(!await PrepareArchiveAsync(destination.Player.Id,version)) return;
        RememberCurrentView();
        if(forward) _navigation.Forward(steps); else _navigation.Back(steps);
        RestoreCurrentView();
    }
    private async void Back_Click(object sender, RoutedEventArgs e) => await GoBackAsync();
    private async void Forward_Click(object sender,RoutedEventArgs e) => await GoForwardAsync();
    private void NavigationMenu_Opening(object sender,ContextMenuEventArgs e)
    {
        if(!_ready || sender is not Button button) {e.Handled=true;return;}
        var forward=button==ForwardButton;
        var entries=forward ? _navigation.ForwardHistory : _navigation.BackHistory;
        if(entries.Count==0) {e.Handled=true;return;}
        button.ContextMenu.Items.Clear();
        foreach(var entry in entries)
        {
            var item=new MenuItem {Header=entry.Title,ToolTip=entry.Title,Tag=entry.Steps};
            item.Click+=async (_,_)=>await TraverseHistoryAsync(forward,entry.Steps);
            button.ContextMenu.Items.Add(item);
        }
    }
    private async void Home_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _exitRequested) return;
        ClosePlayerSearch();
        var version=++_navigationVersion;_viewLoadVersion++;
        if(_navigation.Home.Id!=ViewedHistoryOwner) await CancelDownloadsAsync();
        if(version!=_navigationVersion) return;
        if(!await PrepareArchiveAsync(_navigation.Home.Id,version)) return;
        RememberCurrentView();
        if(_navigation.IsHome)
            _navigation.RememberView(_navigation.View with {PageIndex=0,History=new(),DetailReplay=null});
        else _navigation.ReturnHome();
        RestoreCurrentView();
        if(History.FavoritesOnly) {History.ResetFilters();ReloadLocal();}
        await EnsureCurrentViewAsync();
    }

    private string ViewedHistoryOwner => PageTabs.SelectedIndex==0 && History.FavoritesOnly ? History.FavoritePlayer?.Id ?? _navigation.Current.Id : _navigation.Current.Id;
    private string? PreferredHistoryCategory(string owner) => _navigation.Current.Id!=owner ? null :
        PageTabs.SelectedIndex==1 ? "rank" : History.FavoritesOnly ? null : History.Category;

    private void RememberCurrentView() => _navigation.RememberView(new()
    { History=History.CaptureState(), Scores=Scores.CaptureState(), PageIndex=PageTabs.SelectedIndex, DetailReplay=Detail.Row?.Battle.ReplayId });
    private void RestoreCurrentView()
    {
        _restoringView=true;
        try { HideNotice(); PageTabs.SelectedIndex=_navigation.View.PageIndex; ReloadLocal(restoredView:_navigation.View); }
        finally { _restoringView=false; }
        if(PageTabs.SelectedIndex is 1 or 2) _=EnsureCurrentViewAsync();
    }

    private void OpenPlayerRanks(PlayerIdentity player)
    {
        if(!player.IsValid) { ShowNotice(Strings.NoPlayerUid); return; }
        var session = _vault.Load();
        if (session == null) { ShowNotice(Strings.SignInFirst, true, Strings.SignIn, () => _ = LoginAsync()); return; }
        var id = player.Id;
        if (_opponents.TryGetValue(id, out var open)) { open.Activate(); return; }
        var window = new OpponentWindow(this, id, player.DisplayName, _settings, session, _vault, _profiles,ObserveCharacterNames,_store) {Suspended=_busy};
        _opponents[id] = window; window.Closed += (_, _) => _opponents.Remove(id);
        window.Show();
    }
    private void CloseOpponents() { foreach (var window in _opponents.Values.ToArray()) window.Close(); }

    private void PageTabs_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (History == null || Scores == null || Detail == null) return;
        var scores = PageTabs.SelectedIndex == 1;
        var stats = PageTabs.SelectedIndex == 2;
        if(_ready && !_restoringView && History.FavoritesOnly && History.FavoritePlayer?.Id!=_navigation.Current.Id) RequestCancellation();
        if(_ready) Scores.SetLoading(scores && _busy && !_loadingInBackground);
        History.Visibility = HistoryHost.Visibility = scores || stats ? Visibility.Collapsed : Visibility.Visible;
        Scores.Visibility = scores ? Visibility.Visible : Visibility.Collapsed;
        Stats.Visibility = stats ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = stats ? Visibility.Collapsed : Visibility.Visible;
        if(_ready && stats && !_restoringView) Stats.Reload(_archive);
        if(_ready) Detail.Bind(scores ? _archive : History.ActiveArchive ?? _archive);
        Detail.Show(scores ? Scores.Selected : History.Selected);
        if(_ready) RefreshViewedPlayerUi();
        if(_ready && !_restoringView) _=EnsureCurrentViewAsync();
        if (App.Capture && _ready) Dispatcher.BeginInvoke(new Action(Capture), DispatcherPriority.ContextIdle);
    }

    private void ShowNotice(string text, bool danger = false, string? actionText = null, Action? action = null)
        =>Toast.Show(text,danger,actionText,action);
    private void HideNotice()=>Toast.Dismiss();
    private void SetStatus(string stage, string message)
    {
        Diagnostics.Write("ui", stage);
        switch (stage)
        {
            case "error": ShowNotice(message, true); break;
            case "login_required": ShowNotice(Strings.SessionExpired, true, Strings.SignInAgain, () => _ = LoginAsync()); break;
            case "login_needed": ShowNotice(Strings.SignInFirst); break;
            case "settings_saved": ShowNotice(Strings.Saved); break;
            case "cancelled": ShowNotice(Strings.CancelledFetchedSaved); break;
            case "sync_complete_scores_pending":
                ShowNotice(Strings.RecordsUpdatedScoresPending,true);
                break;
        }
        var path = Path.Combine(App.DataDirectory, "status.json");
        var value = new { pid = Environment.ProcessId, stage, playerId = _navigation.Current.Id, accountId = _settings.PlayerId, transport = "HttpClient", storedMatches = _archive?.All.Count ?? 0,
            lastSync = _lastSync, updatedAt = DateTimeOffset.UtcNow, status = message };
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Write("ui", "status_write_failed", ex);
        }
    }

    private async Task CaptureAllAsync()
    {
        await Task.Delay(400); Capture();
        PageTabs.SelectedIndex = 1; await Task.Delay(400);
        PageTabs.SelectedIndex = 2; await Task.Delay(400);
        await Stats.CaptureSectionsAsync();
        PageTabs.SelectedIndex = 0; await Task.Delay(200);
        if (AccountsList.Items.Count > 0)
        {
            ToggleAccountMenu();
            await Task.Delay(300);
            AccountPopup.IsOpen = false;
        }
        var settings = CreateSettingsWindow(); settings.Show(); await Task.Delay(1600); settings.Close();
    }
    private void Capture()
    {
        if (Content is not FrameworkElement element || element.ActualWidth <= 0) return;
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(App.DataDirectory, $"ui-{PageTabs.SelectedIndex}.png")); png.Save(file);
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if(!_exitReady && !App.IsShuttingDown)
        { e.Cancel=true; if(!_exitRequested && !_showingCloseChoice) Dispatcher.BeginInvoke(()=>_=HandleCloseAsync()); }
        base.OnClosing(e);
    }
    private async Task HandleCloseAsync()
    {
        if(_exitRequested || _showingCloseChoice) return;
        var choice=App.Capture || _tray==null ? CloseAction.Exit : _settings.WindowCloseAction;
        if(choice==CloseAction.Ask)
        {
            _showingCloseChoice=true;
            try
            {
                var dialog=new CloseChoiceWindow(this);
                if(dialog.ShowDialog()!=true) return;
                choice=dialog.Choice;
                if(dialog.Remember)
                {
                    var settings=_settings with {WindowCloseAction=choice};
                    try {settings.Save(App.DataDirectory);_settings=settings;}
                    catch {ShowNotice(Strings.CloseActionSaveFailed,true);}
                }
            }
            finally {_showingCloseChoice=false;}
        }
        if(choice==CloseAction.MinimizeToTray) MinimizeToTray();
        else await ExitApplicationAsync();
    }
    private void MinimizeToTray()
    {
        AccountPopup.IsOpen=false;ClosePlayerSearch();
        _hiddenOwnedWindows.Clear();
        foreach(var window in OwnedWindows.OfType<Window>().Where(w=>w.IsVisible).ToArray()) {_hiddenOwnedWindows.Add(window);window.Hide();}
        Hide();
    }
    private void ShowMainPanel()
    {
        if(_exitRequested) return;
        Show(); WindowState=_restoreState; Activate();
        foreach(var window in _hiddenOwnedWindows.Where(w=>OwnedWindows.OfType<Window>().Contains(w)).ToArray()) window.Show();
        _hiddenOwnedWindows.Clear();
    }
    private async Task ApplyAppUpdateAsync(UpdateRelease release)
    {
        var schedule=await GitHubUpdates.PrepareRestartAsync(release,App.DataDirectory);
        await ExitApplicationAsync(schedule);
    }
    public async Task ExitApplicationAsync(Action? beforeExit=null)
    {
        if(_exitRequested) return;
        _exitRequested=true;_closeRequested=true;
        CancelAutomaticUpdateCheck();_updateReminderTimer.Stop();
        var pendingUpdate = beforeExit == null ? _appUpdate.Stop() : Task.CompletedTask;
        _autoRefreshTimer.Stop();_refreshReminderTimer.Stop();
        await StopMatchEndDetectionAsync();
        AccountPopup.IsOpen=false;ClosePlayerSearch();
        var settings=OwnedWindows.OfType<SettingsWindow>().ToArray();
        foreach(var dialog in settings)
            if(beforeExit==null || !dialog.PendingTransfer.IsCompleted) dialog.CancelTransfer();
        await CancelDownloadsAsync();
        await Task.WhenAll(settings.Select(w=>w.PendingTransfer).Append(pendingUpdate));
        CloseOpponents();
        try {beforeExit?.Invoke();}
        catch
        {
            _exitRequested=_closeRequested=false;
            ConfigureUpdateReminder();
            ConfigureAutoRefresh();ConfigureRefreshReminder();await ConfigureMatchEndDetectionAsync();
            throw;
        }
        _exitReady=true;Close();
    }
    protected override void OnClosed(EventArgs e)
    { _streamWindow?.Close();_automaticUpdateCheck?.Cancel();_updateReminderTimer.Stop();_tray?.Dispose();_imageRefreshTimer.Stop();_refreshReminderTimer.Stop();_autoRefreshTimer.Stop();_progressTimer.Stop();_refreshResultTimer.Stop();_matchEndStatusTimer.Stop();base.OnClosed(e); }
}
