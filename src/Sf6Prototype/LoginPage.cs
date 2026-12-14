using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Sf6Prototype;

// Each login window owns its toolbar. Redirects and retries in a child window
// must not change the parent address or reload the parent page.
public sealed partial class LoginPage : Grid
{
    private ulong _navigation;
    internal WebView2 Browser { get; private set; } = new();
    public bool CanRefresh { get => RefreshLoginPage.IsEnabled; set => RefreshLoginPage.IsEnabled = value; }

    public LoginPage(Window window, Action<LoginPage> refresh)
    {
        InitializeComponent();
        RefreshLoginPage.Click += (_, _) => { if (CanRefresh) refresh(this); };
        window.PreviewKeyDown += (_, e) =>
        {
            if (!(e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None ||
                  e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control)) return;
            e.Handled = true;
            if (CanRefresh && !e.IsRepeat) refresh(this);
        };
        SetRow(Browser, 1);
        Children.Add(Browser);
    }

    internal void SetMessage(string message)
    {
        Address.Text = message;
        Failure.Visibility = Visibility.Collapsed;
    }

    internal void ShowSignedIn(Action finish, Action enableNextTime)
    {
        CanRefresh = false;
        Toolbar.Visibility = Visibility.Collapsed;
        if (PasswordSaving.IsChecked == true)
        {
            // Leave the native password prompt visible and avoid moving keyboard focus.
            SavedSessionBanner.Visibility = Visibility.Visible;
            FinishButton.Click += (_, _) => finish();
        }
        else
        {
            Browser.Visibility = Visibility.Collapsed;
            NextSignInCard.Visibility = Visibility.Visible;
            SkipSavingButton.Click += (_, _) => finish();
            EnableNextTimeButton.Click += (_, _) => enableNextTime();
        }
    }

    internal void ResetBrowser()
    {
        Children.Remove(Browser);
        Browser.Dispose();
        Browser = new WebView2();
        SetRow(Browser, 1);
        Children.Add(Browser);
    }

    internal void TrackNavigation(CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            { e.Cancel = true; return; }
            _navigation = e.NavigationId;
            SetMessage(uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath);
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId != _navigation || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            Failure.Visibility = e.IsSuccess && e.HttpStatusCode < 400 ? Visibility.Collapsed : Visibility.Visible;
        };
    }
}
