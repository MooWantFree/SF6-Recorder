using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Sf6Prototype;

public partial class MainWindow
{
    private readonly RefreshProgressState _refreshProgress=new();
    private readonly DispatcherTimer _progressTimer=new() {Interval=TimeSpan.FromMilliseconds(200)};
    private readonly Stopwatch _progressElapsed=new(),_requestElapsed=new();
    private readonly TextBlock _progressTip=new();
    private bool _progressVisible,_progressFinished;
    private long _progressFinishedAt;
    private readonly DispatcherTimer _refreshResultTimer=new() {Interval=TimeSpan.FromSeconds(5)};
    private string _viewedUpdateText="",_headerViewOwner="",_refreshOwner="",_refreshResultOwner="";
    private int _refreshInserted,_refreshResultCount;

    private void InitializeRefreshProgress()
    {
        _refreshResultTimer.Tick+=(_,_)=>ClearRefreshResult();
        _progressTimer.Tick+=(_,_)=>
        {
            if(_progressFinished && Stopwatch.GetElapsedTime(_progressFinishedAt).TotalMilliseconds>=900) HideButtonProgress();
            else UpdateProgressTooltip();
        };
    }
    private void BeginButtonProgress()
    {
        _progressFinished=false;_progressVisible=true;
        _progressElapsed.Restart();_requestElapsed.Reset();SyncRing.Reset();
        SyncIcon.Visibility=Visibility.Collapsed;SyncRing.Visibility=Visibility.Visible;
        if(SystemParameters.ClientAreaAnimation)
            SyncRing.BeginAnimation(OpacityProperty,Transition(0,1));
        SyncButton.ToolTip=_progressTip;
        ToolTipService.SetShowDuration(SyncButton,int.MaxValue);
        UpdateButtonProgress();_progressTimer.Start();
    }
    private void HideButtonProgress()
    {
        _progressVisible=_progressFinished=false;_progressTimer.Stop();_progressElapsed.Stop();_requestElapsed.Stop();
        SyncRing.BeginAnimation(OpacityProperty,null);SyncIcon.BeginAnimation(OpacityProperty,null);
        SyncIcon.ClearValue(OpacityProperty);
        HeaderRefreshProgress.BeginAnimation(OpacityProperty,null);
        SyncRing.Reset();SyncRing.Visibility=Visibility.Collapsed;SyncIcon.Visibility=Visibility.Visible;
        CancelButton.Visibility=Visibility.Hidden;
        UpdateRefreshAction();AutomationProperties.SetHelpText(SyncButton,"");
        UpdateRefreshReminder();
        UpdateHeaderRefreshStatus();
    }
    private void UpdateRefreshAction()
    {
        AutomationProperties.SetName(SyncButton,_busy ? Strings.StopDownload : Strings.Refresh);
        if(!_progressVisible) SyncButton.ToolTip=_busy ? Strings.StopDownloadShortcut : Strings.RefreshShortcut;
    }
    private void ProgressStage(string stage)
    {_refreshProgress.SetStage(stage);UpdateButtonProgress();}
    private void RequestProgress(RequestActivity activity)
    {
        if(!_busy)return;
        var starting=!_progressVisible && activity.Phase==RequestPhase.Sending;
        // Local paging and request-gate waits must not impersonate a network refresh.
        if(!_progressVisible && activity.Phase==RequestPhase.Sending)
        {
            ClearRefreshResult();
            BeginButtonProgress();
            CancelButton.Visibility=Visibility.Visible;
            UpdateRefreshReminder();
        }
        _refreshProgress.Observe(activity);
        if(!_progressVisible)return;
        if(activity.Phase==RequestPhase.Sending)_requestElapsed.Restart();
        UpdateButtonProgress();
        if(starting) AnnounceRefreshStatus();
    }
    private void UpdateButtonProgress()
    {
        if(!_progressVisible)return;
        SyncRing.Update(_refreshProgress.Fraction);UpdateProgressTooltip();
    }
    private void UpdateProgressTooltip()
    {
        if(!_progressVisible)return;
        var elapsed=_progressElapsed.Elapsed;
        _progressTip.Text=_refreshProgress.Tooltip(elapsed,RequestGate.Shared.Interval,RequestGate.Shared.RemainingDelay,_requestElapsed.Elapsed);
        if(_busy && !_progressFinished) _progressTip.Text+=Strings.ClickAgainToStop;
        AutomationProperties.SetHelpText(SyncButton,_progressTip.Text);
        PaintHeaderRefreshStatus(elapsed);
    }
    private void ClearRefreshResult()
    {
        _refreshResultTimer.Stop();_refreshResultCount=0;_refreshResultOwner="";
        UpdateHeaderRefreshStatus();
    }
    private void RecordRefreshResult(string owner,int inserted)
    {_refreshOwner=owner;_refreshInserted=Math.Max(0,inserted);}
    private void UpdateHeaderRefreshStatus() => PaintHeaderRefreshStatus(_progressElapsed.Elapsed);
    private void PaintHeaderRefreshStatus(TimeSpan elapsed)
    {
        var running=_progressVisible && !_progressFinished;
        var result=_refreshResultCount>0 && _refreshResultOwner==_headerViewOwner;
        UpdatedLabel.SetResourceReference(TextBlock.ForegroundProperty,running || result ? "AccentText" : "Ink3");
        var text=running ? RefreshProgressState.HeaderText(elapsed)
            : result ? Localization.Format(Strings.NewMatchesCount,_refreshResultCount) : _viewedUpdateText;
        if(UpdatedLabel.Text!=text) ChangeHeaderText(text,running);
        HeaderRefreshProgress.Visibility=_progressVisible ? Visibility.Visible : Visibility.Hidden;
        HeaderRefreshProgress.IsIndeterminate=running && _refreshProgress.Fraction==null;
        HeaderRefreshProgress.ToolTip=_progressVisible ? _progressTip : null;
        AutomationProperties.SetName(HeaderRefreshProgress,UpdatedLabel.Text);
    }
    private static DoubleAnimation Transition(double from,double to) => new(from,to,TimeSpan.FromMilliseconds(180))
        {EasingFunction=new SineEase {EasingMode=EasingMode.EaseInOut}};

    private void ChangeHeaderText(string text,bool running)
    {
        var previous=UpdatedLabel.Text;
        UpdatedLabel.Text=text;
        UpdatedLabel.TextEffects=null;
        PreviousElapsed.TextEffects=null;
        PreviousElapsed.Text="";
        UpdatedLabel.BeginAnimation(OpacityProperty,null);
        if(!SystemParameters.ClientAreaAnimation || (!running && !_progressFinished)) return;

        // Keep the localized prefix and units stationary. Fade the full label only on format changes.
        if(running && previous.Length==text.Length)
        {
            var first=previous.AsSpan().CommonPrefixLength(text);
            var last=text.Length-1;
            while(last>first && previous[last]==text[last]) last--;
            var count=last-first+1;
            if(!text.AsSpan(first,count).ContainsAnyExceptInRange('0','9') &&
                !previous.AsSpan(first,count).ContainsAnyExceptInRange('0','9'))
            {
                PreviousElapsed.Text=previous;
                PreviousElapsed.TextEffects=DigitEffects(first,count,false);
                UpdatedLabel.TextEffects=DigitEffects(first,count,true);
                return;
            }
        }
        UpdatedLabel.BeginAnimation(OpacityProperty,Transition(0,1));
    }
    private TextEffectCollection DigitEffects(int start,int count,bool incoming)
    {
        var brush=UpdatedLabel.Foreground.Clone();
        var offset=new TranslateTransform();
        brush.BeginAnimation(Brush.OpacityProperty,incoming ? Transition(0,1) : Transition(1,0));
        offset.BeginAnimation(TranslateTransform.YProperty,incoming ? Transition(5,0) : Transition(0,-5));
        return [new TextEffect(offset,brush,null,start,count)];
    }
    private void AnnounceRefreshStatus()=>UIElementAutomationPeer.FromElement(UpdatedLabel)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    private void FinishButtonProgress(bool success,bool cancelled)
    {
        if(!_progressVisible)return;
        _refreshProgress.Finish(success,cancelled);_progressElapsed.Stop();
        if(!success) {HideButtonProgress();return;}
        if(_refreshInserted>0)
        {
            _refreshResultCount=_refreshInserted;_refreshResultOwner=_refreshOwner;
            _refreshResultTimer.Start();
        }
        _progressFinished=true;_progressFinishedAt=Stopwatch.GetTimestamp();UpdateButtonProgress();
        if(SystemParameters.ClientAreaAnimation)
        {
            // A fast response can arrive before the initial fade has finished.
            SyncRing.BeginAnimation(OpacityProperty,null);
            var fadeOut=Transition(1,0);fadeOut.BeginTime=TimeSpan.FromMilliseconds(720);
            SyncRing.BeginAnimation(OpacityProperty,fadeOut);
            HeaderRefreshProgress.BeginAnimation(OpacityProperty,fadeOut);
            SyncIcon.Visibility=Visibility.Visible;
            var fadeIn=Transition(0,1);fadeIn.BeginTime=fadeOut.BeginTime;
            SyncIcon.Opacity=0;
            SyncIcon.BeginAnimation(OpacityProperty,fadeIn);
        }
        AnnounceRefreshStatus();
    }
}
