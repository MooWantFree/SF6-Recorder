using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Sf6Prototype;

internal static class LoginBrowserData
{
    // Keep the browser's own password store independent of the CFN session vault.
    // AllProfile also removes saved passwords, even when the user chose to keep them.
    internal const CoreWebView2BrowsingDataKinds SessionData =
        CoreWebView2BrowsingDataKinds.AllSite | CoreWebView2BrowsingDataKinds.DiskCache |
        CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory |
        CoreWebView2BrowsingDataKinds.GeneralAutofill;

    internal static Task<CoreWebView2Environment> CreateAsync(ConnectionSettings settings) =>
        CoreWebView2Environment.CreateAsync(null, Path.Combine(App.DataDirectory, "WebView2"),
            new CoreWebView2EnvironmentOptions(settings.BrowserArguments));

    internal static async Task ClearPasswordsAsync(ConnectionSettings settings, IntPtr parent)
    {
        if (!Directory.Exists(Path.Combine(App.DataDirectory, "WebView2"))) return;
        var environment = await CreateAsync(settings);
        var controller = await environment.CreateCoreWebView2ControllerAsync(parent);
        try
        {
            controller.IsVisible = false;
            await controller.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.PasswordAutosave);
        }
        finally { controller.Close(); }
    }
}
