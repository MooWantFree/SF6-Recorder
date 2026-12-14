using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Sf6Prototype;
using Localization=Sf6Prototype.Localization;

internal static class AuxiliaryChromeChecks
{
    public static int Run()
    {
        var count=0;void Check(bool value,string message){if(!value)throw new Exception(message);count++;}
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        LoginWindow MakeLogin(ConnectionSettings settings)=>(LoginWindow)Activator.CreateInstance(typeof(LoginWindow),
            BindingFlags.Instance|BindingFlags.NonPublic,null,[null!,settings,new CookieVault(root),(Action<bool>)(_=>throw new Exception("Unexpected preference change"))],null)!;
        var login=MakeLogin(new());
        var confirmation=new MessageWindow(null,"确认退出当前账号？",Strings.SignOutAccount,Strings.SignOut);
        var notice=new MessageWindow(null,Strings.DataDirectoryInUse,Strings.AppTitle);
        var choice=new CloseChoiceWindow(null!);
        var popup=new ChromeContentWindow(true) {Title=Strings.OfficialCapcomSignIn,Width=640,Height=480};
        var retries=new List<LoginPage>();
        var child=new LoginPage(popup,retries.Add);
        popup.Body=child;
        popup.Closed+=(_,_)=>child.Children.OfType<IDisposable>().Single().Dispose();
        var windows=new Window[]{login,confirmation,notice,choice,popup};
        try
        {
            foreach(var window in windows)
            {
                window.ApplyTemplate();var content=(FrameworkElement)window.Content;
                var height=window.SizeToContent==SizeToContent.Height ? double.PositiveInfinity : window.Height;
                content.Measure(new Size(window.Width,height));content.Arrange(new Rect(new Size(window.Width,double.IsFinite(height) ? height : content.DesiredSize.Height)));content.UpdateLayout();
                window.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);content.UpdateLayout();
                Check(WindowChrome.GetWindowChrome(window) is {CaptionHeight:56,UseAeroCaptionButtons:false},"Auxiliary windows use the common custom title bar");
                Check(new WindowInteropHelper(window).Handle==IntPtr.Zero && !window.IsLoaded,"Auxiliary checks never open native windows or start login navigation");
                Save(content,window==popup ? "login-popup.png" : window==notice ? "notice.png" : window.GetType().Name+".png");
            }
            static Button Refresh(LoginPage page)=>(Button)page.FindName("RefreshLoginPage");
            var mainButton=Refresh((LoginPage)login.Body!);
            var childButton=Refresh(child);
            static CheckBox Saving(LoginPage page)=>(CheckBox)page.FindName("PasswordSaving");
            Check(Saving((LoginPage)login.Body!) is {IsChecked:false,IsEnabled:false} && Saving(child).ActualWidth>0 &&
                AutomationProperties.GetName(Saving(child))==Strings.AllowPasswordSaving,"Login and popup expose opt-in saving after initialization");
            foreach (var (enabled,buttonName) in new[]{(true,"FinishButton"),(false,"SkipSavingButton"),(false,"EnableNextTimeButton")})
            {
                var dialog=MakeLogin(new() { AllowPasswordSaving=enabled });
                try
                {
                    var page=(LoginPage)dialog.Body!;
                    Check(Saving(page).IsChecked==enabled,"The login page restores the saved password preference");
                    var finished=false;
                    var optedIn=false;
                    typeof(LoginPage).GetMethod("ShowSignedIn",BindingFlags.NonPublic|BindingFlags.Instance)!
                        .Invoke(page,[(Action)(()=>finished=true),(Action)(()=>optedIn=true)]);
                    dialog.ApplyTemplate();
                    var content=(FrameworkElement)dialog.Content;
                    var size=new Size(dialog.MinWidth,dialog.MinHeight);
                    content.Measure(size);content.Arrange(new Rect(size));content.UpdateLayout();
                    var banner=(Border)page.FindName("SavedSessionBanner");
                    var card=(Border)page.FindName("NextSignInCard");
                    var button=(Button)page.FindName(buttonName);
                    Check(!finished && !optedIn && !page.CanRefresh && ((DockPanel)page.FindName("Toolbar")).Visibility==Visibility.Collapsed &&
                        button.ActualHeight>=30 && (banner.ActualHeight>0)==enabled && (card.ActualHeight>0)==!enabled,
                        "Both sign-in outcomes wait for an explicit choice and replace the toolbar at minimum size");
                    Check((page.Children.OfType<Microsoft.Web.WebView2.Wpf.WebView2>().Single().Visibility==Visibility.Visible)==enabled &&
                        AutomationProperties.GetHelpText(enabled ? banner : card)==(enabled ? Strings.SignInPasswordPrompt : Strings.PasswordSavingOffHint),
                        "Native password prompts stay visible when enabled and the next-login explanation appears otherwise");
                    if(buttonName!="SkipSavingButton") Save(content,enabled ? "login-signed-in.png" : "login-next-time.png");
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(optedIn==(buttonName=="EnableNextTimeButton") && finished!=optedIn,"Only an explicit opt-in enables future saving");
                }
                finally { dialog.Close(); }
            }
            var sessionData=(CoreWebView2BrowsingDataKinds)typeof(LoginWindow).Assembly.GetType("Sf6Prototype.LoginBrowserData")!
                .GetField("SessionData",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            Check(sessionData.HasFlag(CoreWebView2BrowsingDataKinds.AllSite) &&
                (sessionData & (CoreWebView2BrowsingDataKinds.PasswordAutosave | CoreWebView2BrowsingDataKinds.AllProfile))==0,
                "Browser session cleanup clears site data and preserves the password store");
            Check(!mainButton.IsEnabled && AutomationProperties.GetName(mainButton)==Strings.Refresh &&
                Equals(mainButton.ToolTip,Strings.LoginRefreshShortcut),"Refresh is labeled and waits for login browser initialization");
            var originalLanguage=Localization.Culture.Name;
            var originalRegion=CultureInfo.CurrentCulture;
            var startUrl=typeof(LoginWindow).GetProperty("StartUrl",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var instant=new DateTimeOffset(2026,12,15,20,47,18,TimeSpan.Zero);
            var account=new AccountChoice("1234567890","Fixture",null,true,false,instant);
            try
            {
                foreach (var (language,prefix,region) in new[]{("en","","de-DE"),("zh-Hans","zh-hans/","en-US"),
                    ("zh-Hant","zh-hant/","zh-TW"),("ja","ja-jp/","ja-JP")})
                {
                    CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo(region);
                    LocalizationWpf.Apply(language);
                    Check(Equals(startUrl.GetValue(login),$"{BucklerClient.Origin}/6/buckler/{prefix}profile/{new ConnectionSettings().PlayerId}/battlelog"),
                        $"The CFN sign-in page follows the active UI language {language}");
                    Check(Equals(mainButton.ToolTip,Strings.LoginRefreshShortcut) && Equals(childButton.ToolTip,mainButton.ToolTip) &&
                        Strings.LoginRefreshShortcut.Contains("F5") && Strings.LoginRefreshShortcut.Contains("Ctrl+R") &&
                        !Strings.RefreshShortcut.Contains("F5"),$"Both sign-in windows show both shortcuts in {language}");
                    Check(Strings.PasswordSavingOffHint.Split('\n').Length==2,$"The next-login explanation is split into two lines in {language}");
                    Check(account.LastSignIn==Localization.Format(Strings.LastSignIn,instant.ToLocalTime().ToString("G",CultureInfo.GetCultureInfo(region))) &&
                        (account with {LastSignInUtc=null}).LastSignIn==Localization.Format(Strings.LastSignIn,"—"),
                        $"Account time uses the local zone and {region} format independently of {language}");
                }
            }
            finally { CultureInfo.CurrentCulture=originalRegion;LocalizationWpf.Apply(originalLanguage); }
            Check(childButton.ActualWidth>0 && childButton.ActualHeight>=30 && AutomationProperties.GetName(childButton)==Strings.Refresh,
                "The smallest popup has its own accessible refresh action");
            child.CanRefresh=false;
            childButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            child.CanRefresh=true;
            childButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(retries.SequenceEqual([child]) && !mainButton.IsEnabled,"Only the ready child page receives a retry");
            var buttons=((StackPanel)((StackPanel)confirmation.Body!).Children[1]).Children.OfType<Button>().ToArray();
            Check(buttons.Length==2 && buttons[0].IsCancel && buttons[0].IsDefault && !buttons[1].IsDefault && confirmation.DialogResult!=true,"Account confirmation defaults to cancel instead of approving on Enter");
            Check(choice.Choice==CloseAction.Ask && !choice.Remember,"Restyling the close choice does not change the exit preference");
            Check(login.Body is Grid && ((Button)login.FindName("MaximizeButton")).Visibility==Visibility.Visible && ((Button)confirmation.FindName("MaximizeButton")).Visibility==Visibility.Collapsed,"Login hosts remain resizable while confirmation dialogs retain their compact close-only chrome");
            Check(App.DataDirectory=="" && !Directory.EnumerateFileSystemEntries(root).Any(),"Login layout checks never initialize WebView2 or write session data");
        }
        finally {foreach(var window in windows)window.Close();}
        return count;
    }
    private static void Save(FrameworkElement element,string name)
    {
        if(Environment.GetEnvironmentVariable("SF6_LAYOUT_CAPTURES") is not {Length:>0} directory)return;
        Directory.CreateDirectory(directory);
        var bitmap=new RenderTargetBitmap((int)element.ActualWidth,(int)element.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(element);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(directory,name));encoder.Save(file);
    }
}
