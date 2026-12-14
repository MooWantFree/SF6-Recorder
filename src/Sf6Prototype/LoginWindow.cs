using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Sf6Prototype;

public sealed class LoginWindow : ChromeContentWindow
{
    private readonly LoginPage _page;
    private WebView2 Browser => _page.Browser;
    private string StartUrl => BucklerClient.Origin + BucklerClient.ProfilePath(_settings.PlayerId, Localization.Culture.Name) + "/battlelog";
    private readonly TaskCompletionSource<SavedSession?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConnectionSettings _settings;
    private readonly CookieVault _vault;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly string _nonce = Guid.NewGuid().ToString("N");
    private readonly List<Window> _popups = [];
    private CoreWebView2Environment? _environment;
    private bool _checking, _finishing, _closed;
    private readonly Action<bool> _changePasswordSaving;
    private bool _allowPasswordSaving, _clearing;
    private SavedSession? _signedIn;

    private LoginWindow(Window owner, ConnectionSettings settings, CookieVault vault, Action<bool> changePasswordSaving):base(true)
    {
        Owner = owner; _settings = settings; _vault = vault; _changePasswordSaving = changePasswordSaving;
        Icon = (System.Windows.Media.ImageSource)FindResource("AppIcon");
        Title = Strings.SignInCapcom; Width = 1100; Height = 820; MinWidth = 800; MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;ShowInTaskbar=true;
        _page = new LoginPage(this, page => RefreshPage(page, StartUrl)) { CanRefresh = false };
        _allowPasswordSaving = settings.AllowPasswordSaving;
        _page.PasswordSaving.IsChecked = _allowPasswordSaving;
        Body = _page;
        Loaded += async (_, _) => await InitializeAsync();
        _timer.Tick += async (_, _) => await CheckAsync();
    }
    public static async Task<SavedSession?> SignInAsync(Window owner, ConnectionSettings settings, CookieVault vault,
        Action<bool> changePasswordSaving)
    {
        var dialog = new LoginWindow(owner, settings, vault, changePasswordSaving);
        dialog.Show();
        return await dialog._completion.Task;
    }
    private async Task InitializeAsync()
    {
        _page.CanRefresh = false;
        _page.PasswordSaving.IsEnabled = false;
        _page.SetMessage(Strings.OpeningCapcom);
        try
        {
            _environment = await LoginBrowserData.CreateAsync(_settings);
            if (_closed) return;
            await Browser.EnsureCoreWebView2Async(_environment);
            if (_closed) return;
            // Explicit login always starts with a clean browser identity. Account sessions are
            // independently persisted in the DPAPI vault, never shared through browser SSO.
            var core = Browser.CoreWebView2;
            await core.Profile.ClearBrowsingDataAsync(LoginBrowserData.SessionData);
            if (_closed) return;
            Configure(_page);
            core.WebMessageReceived += Receive;
            core.NavigationCompleted += async (_, e) => { if (e.IsSuccess && e.HttpStatusCode < 400) await CheckAsync(); };
            core.Navigate(StartUrl);
            _timer.Start();
        }
        catch (Exception ex)
        {
            if (_closed) return;
            _page.ResetBrowser();
            _page.SetMessage(Localization.Format(Strings.LoginWindowFailed, ex.GetType().Name));
        }
        finally { if (!_closed) _page.CanRefresh = true; }
    }
    private void RefreshPage(LoginPage page, string initialUrl)
    {
        if (_closed || _finishing || !page.CanRefresh) return;
        try
        {
            var core = page.Browser.CoreWebView2;
            if (core == null)
            {
                if (page == _page) _ = InitializeAsync();
                return;
            }
            // Keep cookies and the current sign-in flow intact on a normal retry.
            if (!core.Source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                core.Navigate(initialUrl);
            else core.Reload();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            page.SetMessage(Strings.OpenWebPageFailed);
            if (page == _page)
            {
                _timer.Stop();
                _page.ResetBrowser();
            }
        }
    }
    private void PasswordSaving_Click(object sender, RoutedEventArgs e)
    {
        var enabled = ((System.Windows.Controls.CheckBox)sender).IsChecked == true;
        try
        {
            // WebView2 shares this switch between all windows using this profile.
            var profile = Browser.CoreWebView2.Profile;
            profile.IsPasswordAutosaveEnabled = enabled;
            try { _changePasswordSaving(enabled); }
            catch { profile.IsPasswordAutosaveEnabled = _allowPasswordSaving; throw; }
            _allowPasswordSaving = enabled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.Write("login", "password_preference_failed", ex);
            MessageWindow.Notice(this, Strings.PasswordPreferenceFailed, Strings.AllowPasswordSaving);
        }
        _page.PasswordSaving.IsChecked = _allowPasswordSaving;
        foreach (var popup in _popups.OfType<ChromeContentWindow>())
            if (popup.Body is LoginPage page) page.PasswordSaving.IsChecked = _allowPasswordSaving;
    }
    private void Configure(LoginPage page)
    {
        var core = page.Browser.CoreWebView2;
        core.Profile.IsPasswordAutosaveEnabled = _allowPasswordSaving;
        page.PasswordSaving.IsChecked = _allowPasswordSaving;
        page.PasswordSaving.Click -= PasswordSaving_Click;
        page.PasswordSaving.Click += PasswordSaving_Click;
        page.PasswordSaving.IsEnabled = true;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        page.TrackNavigation(core);
        core.NewWindowRequested += async (_, e) =>
        {
            using var deferral = e.GetDeferral(); e.Handled = true;
            if (_closed || _finishing || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https") return;
            var popup = new ChromeContentWindow(true) { Owner = this, Icon = this.Icon, Title = Strings.OfficialCapcomSignIn, Width = 1000, Height = 800, MinWidth=640,MinHeight=480, ShowInTaskbar=true };
            var child = new LoginPage(popup, p => RefreshPage(p, uri.AbsoluteUri)) { CanRefresh = false };
            popup.Body = child;
            var view = child.Browser;
            _popups.Add(popup);
            popup.Closed += (_, _) => { view.Dispose(); _popups.Remove(popup); if (child.CanRefresh) RefreshPage(_page, StartUrl); };
            popup.Show();
            try
            {
                await view.EnsureCoreWebView2Async(_environment);
                if (_closed || !_popups.Contains(popup)) return;
                Configure(child);
                view.CoreWebView2.WindowCloseRequested += (_, _) => popup.Close(); e.NewWindow = view.CoreWebView2;
                child.CanRefresh = true;
            }
            catch { if (_popups.Contains(popup)) { popup.Close(); page.SetMessage(Strings.LoginPopupFailed); } }
        };
        core.DownloadStarting += (_, e) => e.Cancel = true;
    }
    private async Task CheckAsync()
    {
        if (_closed || _checking || _finishing || Browser.CoreWebView2 == null ||
            !Uri.TryCreate(Browser.CoreWebView2.Source, UriKind.Absolute, out var uri) || uri.Host != "www.streetfighter.com" || !uri.AbsolutePath.StartsWith("/6/buckler/")) return;
        _checking = true;
        try
        {
            await Browser.CoreWebView2.ExecuteScriptAsync($$$$"""
            (() => {
              const node=document.getElementById('__NEXT_DATA__'); if(!node) return;
              const data=JSON.parse(node.textContent); if(!data.buildId) return;
              fetch('/6/buckler/api/auth/getlogindata',{credentials:'same-origin',cache:'no-store',signal:AbortSignal.timeout(12000)})
              .then(r=>r.ok?r.json():null).then(d=>{
                const user=d?.loginUser;
                if(user?.shortId) window.chrome.webview.postMessage({nonce:{{{{JsonSerializer.Serialize(_nonce)}}}},id:String(user.shortId),name:user.fighterId||'',buildId:data.buildId});
                else {
                  const link=[...document.querySelectorAll('a[href]')].find(a=>a.href.includes('/auth/loginep'));
                  if(link) location.href=link.href;
                }
              }).catch(()=>{});
            })();
            """);
        }
        catch { }
        finally { _checking = false; }
    }
    private async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed || _finishing || !Uri.TryCreate(e.Source, UriKind.Absolute, out var uri) || uri.Host != "www.streetfighter.com" || uri.Scheme != "https") return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson); var data = doc.RootElement;
            if (!data.TryGetProperty("nonce", out var nonce) || nonce.GetString() != _nonce) return;
            var id = data.GetProperty("id").GetString()!;
            if (id.Length != 10) return;
            _finishing = true;
            var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync(BucklerClient.Origin);
            if (_closed) return;
            var list = cookies.Where(c => CookieVault.IsSiteDomain(c.Domain)).Select(c =>
                new SavedCookie(c.Name, c.Value, c.Domain, c.Path, c.IsSession ? DateTime.MinValue : c.Expires, c.IsSecure, c.IsHttpOnly)).ToList();
            var session = new SavedSession(id, data.GetProperty("name").GetString()!, Browser.CoreWebView2.Settings.UserAgent,
                data.GetProperty("buildId").GetString()!, _settings.RouteKey, list);
            _signedIn = _vault.Save(session);
            _timer.Stop();
            _page.ShowSignedIn(Close, EnableSavingNextTime);
        }
        catch { _finishing = false; _page.SetMessage(Strings.LoginSaveFailed); }
    }
    private void EnableSavingNextTime()
    {
        if (_closed || _clearing) return;
        // The form was already submitted. Only change the preference for future logins.
        try { _changePasswordSaving(true); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.Write("login", "password_preference_failed", ex);
            MessageWindow.Notice(this, Strings.PasswordPreferenceFailed, Strings.AllowPasswordSaving);
            return;
        }
        Close();
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _signedIn == null || _completion.Task.IsCompleted) return;
        e.Cancel = true;
        if (_clearing) return;
        _clearing = true;
        Dispatcher.InvokeAsync(FinishSignInAsync);
    }
    private async Task FinishSignInAsync()
    {
        try { await Browser.CoreWebView2.Profile.ClearBrowsingDataAsync(LoginBrowserData.SessionData); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Diagnostics.Write("login", "clear_site_data_failed", ex); }
        _completion.TrySetResult(_signedIn);
        if (!_closed) Close();
    }
    protected override void OnClosed(EventArgs e)
    {
        _closed = true; _timer.Stop(); foreach (var p in _popups.ToArray()) p.Close();
        Browser.Dispose(); _completion.TrySetResult(_signedIn); base.OnClosed(e);
    }
}
