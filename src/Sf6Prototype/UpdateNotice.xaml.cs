using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Sf6Prototype;

public partial class UpdateNotice : UserControl
{
    private (UpdateRelease Release, Action Install, Action<UpdateReminder> Save)? _offer;
    private AppUpdateSession? _progress;
    private bool _ready;

    public UpdateNotice() => InitializeComponent();

    public void Show(UpdateRelease release, Action install, Action<UpdateReminder> saveReminder)
    {
        _progress = null;
        _ready = false;
        _offer = (release, install, saveReminder);
        IgnoreUpdateButton.Visibility = LaterButton.Visibility = ClosePromptButton.Visibility = HintText.Visibility = Visibility.Visible;
        InstallPromptButton.IsEnabled = true;
        HintText.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        Visibility = Visibility.Visible;
        RefreshLanguage();
    }

    internal void UpdateStatus(AppUpdateSession session)
    {
        if (session.Requested)
        {
            _offer = null;
            _progress = session;
            IgnoreUpdateButton.Visibility = LaterButton.Visibility = HintText.Visibility = Visibility.Collapsed;
            ClosePromptButton.Visibility = session.Ready && !session.Applying ? Visibility.Visible : Visibility.Collapsed;
            InstallPromptButton.IsEnabled = !session.Applying;
            Visibility = Visibility.Visible;
        }
        else if (_progress != null) { Dismiss(); return; }
        _ready = session.Ready;
        RefreshLanguage();
    }

    public void RefreshLanguage()
    {
        if (_progress is { } session)
        {
            MessageText.Text = session.Applying ? Strings.ApplyingUpdate : session.Ready ? Strings.UpdateReady :
                Localization.Format(Strings.DownloadingUpdate, session.Percent);
            InstallPromptButton.Content = session.Ready ? Strings.RestartUpdate : Strings.Cancel;
            return;
        }
        if (_offer is not { } offer) return;
        MessageText.Text = offer.Release.AvailableMessage;
        InstallPromptButton.Content = _ready ? Strings.RestartUpdate : Strings.InstallUpdate;
        HintText.Text = _ready ? Strings.UpdateReady : Strings.InstallUpdateHelp;
        UIElementAutomationPeer.FromElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void Dismiss()
    {
        Visibility = Visibility.Collapsed;
        _offer = null;
        _progress = null;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_progress != null) _progress.HideReadyNotice();
        else Dismiss();
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_progress is { Release: { } release } session)
        {
            if (session.Ready) _ = session.RestartAsync(release);
            else _ = session.Stop(notify: true);
            return;
        }
        if (_offer is not { } offer) return;
        Dismiss();
        offer.Install();
    }

    private void Defer_Click(object sender, RoutedEventArgs e)
    {
        if (_offer is not { } offer) return;
        var reminder = sender == IgnoreUpdateButton ? new UpdateReminder(IgnoredVersion: offer.Release.Version.ToString(3)) :
            UpdateReminder.InFiveDays(DateTimeOffset.UtcNow);
        try
        {
            offer.Save(reminder);
            Dismiss();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Diagnostics.Write("updates", "reminder_save_failed", error);
            HintText.SetResourceReference(TextBlock.TextProperty, "I18n.UpdateReminderSaveFailed");
            HintText.SetResourceReference(TextBlock.ForegroundProperty, "Loss");
            UIElementAutomationPeer.FromElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}
