using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Sf6Prototype;
using Localization=Sf6Prototype.Localization;

internal static class HeaderRefreshChecks
{
    public static int Run()
    {
        var count=0;
        void Check(bool value,string message) {if(!value)throw new Exception(message);count++;}
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var main=new MainWindow();main.ApplyTemplate();
        void Set(string name,object value)=>typeof(MainWindow).GetField(name,flags)!.SetValue(main,value);
        void Call(string name,params object[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(main,args);
        var model=(RefreshProgressState)typeof(MainWindow).GetField("_refreshProgress",flags)!.GetValue(main)!;
        var label=(TextBlock)main.FindName("UpdatedLabel");var bar=(ProgressBar)main.FindName("HeaderRefreshProgress");
        var ring=(RefreshProgressGlyph)main.FindName("SyncRing");
        var icon=(TextBlock)main.FindName("SyncIcon");
        var previous=(TextBlock)main.FindName("PreviousElapsed");
        var toast=(StatusToast)main.FindName("Toast");
        const string owner="1234567890",other="2222222222",timestamp="更新于 11-15 12:34";
        Set("_headerViewOwner",owner);Set("_viewedUpdateText",timestamp);Call("UpdateHeaderRefreshStatus");
        var previousDirectory=App.DataDirectory;
        var dataDirectory=typeof(App).GetProperty(nameof(App.DataDirectory))!;
        try
        {
            Check(label.Text==timestamp && bar.Visibility==Visibility.Hidden,"Idle headers retain their viewed player's update time");
            void Start()
            {Call("SetBusy",true,false,false);Call("RequestProgress",new RequestActivity(RequestPhase.Sending));}
            Call("SetBusy",true,true,false);
            Check(label.Text==timestamp && bar.Visibility==Visibility.Hidden,"Local work does not expose header progress");
            Call("RequestProgress",new RequestActivity(RequestPhase.Sending));
            Check(label.Text=="已用 0秒" && bar.Visibility==Visibility.Visible && bar.IsIndeterminate,
                "Sending the first request exposes progress and elapsed time without hover");
            bar.ApplyTemplate();
            main.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
            var sweep=(Border)bar.Template.FindName("Unknown",bar);
            Check(sweep.OpacityMask.RelativeTransform is TranslateTransform slide &&
                System.Windows.Data.BindingOperations.GetBindingExpression(slide,TranslateTransform.XProperty)?.ResolvedSource==ring &&
                Math.Abs(slide.X-ring.SweepOffset)<.001,"The waiting bar and rotating arc share one animation clock");
            Call("PaintHeaderRefreshStatus",TimeSpan.FromSeconds(1));
            Check(label.Text=="已用 1秒" && (!SystemParameters.ClientAreaAnimation ||
                previous.Text=="已用 0秒" && label.TextEffects is {Count:1} && label.TextEffects[0].PositionStart==3 &&
                label.TextEffects[0].PositionCount==1),"Only the changing digit rolls when motion is enabled");
            Call("PaintHeaderRefreshStatus",TimeSpan.FromSeconds(10));
            Check(label.Text=="已用 10秒" && previous.Text=="","Changing digit widths clears the outgoing digit");
            model.Load(new("读取排位",.5,3,4,""),1);Call("UpdateButtonProgress");
            main.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
            Check(label.Text.StartsWith("已用 ") && !label.Text.Contains("页") && bar.ToolTip is TextBlock tip &&
                tip.Text.Contains("已读 3 页") && tip.Text.Contains("预计还需约"),"Only hover text includes pages and estimates");
            Check(!bar.IsIndeterminate && bar.GetBindingExpression(ProgressBar.ValueProperty)?.ResolvedSource==ring &&
                Math.Abs(bar.Value-ring.Value)<.001 && (double)ring.GetAnimationBaseValue(RefreshProgressGlyph.ValueProperty)==model.Fraction,
                "The thin bar follows the animated ring value towards the reported fraction");
            Call("RequestProgress",new RequestActivity(RequestPhase.Retrying));
            Check(label.Text.StartsWith("已用 ") && ((TextBlock)bar.ToolTip).Text.Contains(Strings.ResponseRetrying),
                "Retries leave the elapsed clock in the header and explain the delay on hover");
            Call("RecordRefreshResult",owner,4);Call("FinishButtonProgress",true,false);Call("SetBusy",false,false,false);
            Check(label.Text==Localization.Format(Strings.NewMatchesCount,4) && toast.Visibility==Visibility.Collapsed,
                "Successful refreshes show their inserted count in the header without a completion toast");
            Call("HideButtonProgress");
            Check(label.Text.Contains("4") && bar.Visibility==Visibility.Hidden && icon.Opacity==1 && ring.Value==0,
                "Completion restores the refresh icon and preserves inserted-count feedback");
            Call("SetBusy",true,true,false);
            Check(label.Text==Localization.Format(Strings.NewMatchesCount,4) && bar.Visibility==Visibility.Hidden,
                "Following local pagination preserves the preceding network refresh's inserted-count feedback");
            Call("SetBusy",false,false,false);
            Call("ClearRefreshResult");Check(label.Text==timestamp,"Expiring inserted-count feedback restores the current viewed timestamp");
            Start();Call("RecordRefreshResult",owner,0);Call("FinishButtonProgress",true,false);Call("SetBusy",false,false,false);
            Check(label.Text==timestamp && toast.Visibility==Visibility.Collapsed,"A refresh with no insertions finishes quietly");
            Start();Call("RecordRefreshResult",other,9);Call("FinishButtonProgress",true,false);Call("SetBusy",false,false,false);
            Check(label.Text==timestamp,"A background account's inserted count cannot be attributed to a different viewed player");
            Set("_headerViewOwner",other);Call("UpdateHeaderRefreshStatus");
            Check(label.Text==Localization.Format(Strings.NewMatchesCount,9),"The completion count follows its own account when it is viewed");
            Start();Call("RecordRefreshResult",other,7);Call("FinishButtonProgress",false,true);Call("SetBusy",false,false,false);
            Check(label.Text==timestamp && bar.Visibility==Visibility.Hidden,"Cancellation cannot present a successful inserted-count result");
            foreach(var stage in new[]{"error","login_required","sync_complete_scores_pending"})
            {
                // Each status write uses a synthetic directory and cannot touch live sessions.
                var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);dataDirectory.SetValue(null,root);
                Call("SetStatus",stage,"Synthetic refresh failure");
                Check(toast.Visibility==Visibility.Visible,$"Refresh failure feedback remains visible for {stage}");
                if(stage=="login_required") Check(((Button)toast.FindName("ActionButton")).Visibility==Visibility.Visible,
                    "Expired sign-in retains an actionable sign-in button");
                toast.Dismiss();
            }
            Check(new WindowInteropHelper(main).Handle==IntPtr.Zero,"Header status checks do not create a native window or issue requests");
        }
        finally
        {
            Call("ClearRefreshResult");Call("HideButtonProgress");
            dataDirectory.SetValue(null,previousDirectory);
        }
        return count;
    }
}
