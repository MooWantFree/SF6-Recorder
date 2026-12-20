using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sf6Prototype;
using Localization=Sf6Prototype.Localization;

internal static class ScoreOverviewChecks
{
    public static int Run()
    {
        var count=0;
        void Check(bool ok,string message) { if(!ok) throw new Exception(message); count++; }
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        void Call(object target,string method,params object[] args) =>
            target.GetType().GetMethod(method,flags)!.Invoke(target,args);
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
        const string owner="1234567890";
        var first=new DateTime(2026,11,1);
        long At(int day)=>DateRanges.Epoch(first.AddDays(day))!.Value;
        Battle Match(int i)=>new() { OwnerId=owner,ReplayId=$"R{i:000}",Category="rank",CharacterId=1,Character="RYU",
            PlayedAt=At(i/100)+i%100*60,Lp=10000+i*50,Mr=i<150 ? null : 1500+i,Season=1,
            MyRounds=2,OpponentRounds=0 };
        var store=new BattleStore(Path.Combine(root,"range.sqlite"));
        store.SavePage(Enumerable.Range(0,200).Select(Match));
        store.SaveRankLinks(owner,store.Query(new(owner)),new());
        var archive=new Archive(store,new ProfileCache(root));archive.Load(owner);
        var scores=new ScoresView();
        scores.Bind(archive);scores.Reload(new(1,false,20));
        var chart=(ScoreChart)scores.FindName("Chart");
        var overview=(ScoreOverview)scores.FindName("Overview");
        var hint=(ContentControl)scores.FindName("OverviewHint");
        var lift=(TextBlock)scores.FindName("LiftHint");
        var bar=(Panel)scores.FindName("PrecisionBar");
        var range=(TextBlock)scores.FindName("DragRange");
        var layer=(Canvas)scores.FindName("HintLayer");
        var offset=(TranslateTransform)hint.RenderTransform;
        int Filled()=>bar.Children.Cast<UIElement>().Count(child=>child.Opacity==1);
        Check(!layer.IsHitTestVisible && scores.FindName("SpeedHint")==null,"Feedback does not intercept mouse input or resize the footer");
        Check(overview.Focusable && overview.FocusVisualStyle==null,"The overview keeps keyboard navigation without the dotted default focus rectangle");
        var requests=0;scores.DataRequested+=()=>requests++;
        Check(scores.FindName("ScoreCount")==null && scores.FindName("CustomCount")==null && scores.FindName("ScoreDates")==null,
            "The trend header has no date or match count selectors");
        void Drag(double from,double to,bool fine=false)
        {
            overview.Measure(new Size(622,46));
            overview.Arrange(new Rect(0,0,622,46));
            Call(overview,"BeginDrag",new Point(from,23));
            Call(overview,"EndDrag",new Point(to,23),fine);
        }
        Check(chart.Points.Count==20 && chart.Points[0].ReplayId=="R180" && scores.Range.From==null,
            "The initial window contains the most recent 20 matches");
        Drag(12,309);
        Check(chart.Points.Count==100 && chart.Points[^1].ReplayId=="R099" && !chart.Points[0].Connect && requests==0,
            "Selecting the first 100 matches on the overview updates the plot locally");
        var calls=requests;
        // At 3 pixels per match the first 100 occupy x=[11,311).
        Drag(5,35);
        Check(chart.Points.Count==90 && chart.Points[0].ReplayId=="R010","The left grip resizes the start");
        Drag(316,286);
        Check(chart.Points.Count==80 && chart.Points[^1].ReplayId=="R089","The right grip resizes the end");
        Drag(150,270);
        Check(scores.Range.Count==80 &&
            chart.Points[0].ReplayId=="R050" && chart.Points[^1].ReplayId=="R129" && calls==requests,
            "Dragging the middle pans across dates with no remote requests");
        Check(((TextBlock)scores.FindName("ScoreChange")).Text=="+4000",
            "The change follows exactly the selected settlements");
        Drag(11+50*3-5,11+123*3-5);
        var state=scores.CaptureState();
        Check(state is {EndReplay:"R129",Count:7} && chart.Points[0].ReplayId=="R123",
            "Changing the count inside a historical window keeps its end replay");
        store.SavePage([Match(200)]);archive.Load(owner);scores.Reload();
        Check(chart.Points.Count==7 && chart.Points[^1].ReplayId=="R129","A new match leaves the historical window in place");
        scores.Reload(new(1,false,100));
        Check(chart.Points.Count==100 && chart.Points[^1].ReplayId=="R200" && scores.Range.Until==null,
            "A rolling window follows the latest matches");
        scores.Reload(state);
        Check(chart.Points.Count==7 && chart.Points[^1].ReplayId=="R129","Navigation restores windows within a day");
        Drag(550,400);
        Check(chart.Points.Count>1 && chart.Points[0].ReplayId=="R130","A backwards drag outside the window selects a new interval");
        scores.Reload(new(1,false,0));
        ((ListBox)scores.FindName("ScoreMetric")).SelectedIndex=1;
        Check(scores.Range.Count==0 && chart.Points.Count==51 && chart.Points[0].ReplayId=="R150",
            "Missing MR values leave match positions intact");
        Drag(5,305);
        Check(scores.Range.Count==101 && chart.Points.Count==51,"MR gaps keep their width in the overview");

        // Main plot spans [74,674]. Exercise the same handlers without native input.
        scores.Reload(new(1,false,100));
        var requestsBeforeZoom=requests;
        void Plot()
        {
            chart.Measure(new Size(700,300));chart.Arrange(new Rect(0,0,700,300));chart.UpdateLayout();
        }
        Plot();
        Call(chart,"Zoom",674d,60);
        Check(chart.Points.Count==100,"Small wheel deltas accumulate before zooming");
        Call(chart,"Zoom",674d,60);
        Check(chart.Points.Count==75 && chart.Points[^1].ReplayId=="R200","Right-edge zoom keeps the newest match anchored");
        Call(chart,"Zoom",674d,-120);
        Call(chart,"Zoom",74d,120);
        Check(chart.Points.Count==75 && chart.Points[0].ReplayId=="R101","Left-edge zoom keeps the first visible match");
        Call(chart,"Zoom",374d,120);
        Check(chart.Points.Count==56 && chart.Points[27].ReplayId=="R138","Center zoom preserves the match beneath the pointer");
        Plot();
        var hits=0;chart.PointInvoked+=(_,_)=>hits++;
        var at=((List<Point>)typeof(ScoreChart).GetField("_locations",flags)!.GetValue(chart)!)[10];
        Call(chart,"BeginPan",at);
        Call(chart,"EndPan",at+new Vector(1,0));
        Check(hits==1 && scores.Selected?.Battle.ReplayId=="R121","A click with slight jitter still opens the exact match");
        Call(chart,"BeginPan",at);
        Call(chart,"TrackPan",at+new Vector(120,0));
        Call(chart,"EndPan",at+new Vector(120,0));
        Check(chart.Points.Count==56 && chart.Points[0].ReplayId=="R100" && hits==1,
            "Dragging from a point moves the window by the total displacement without clicking it");
        Call(chart,"BeginPan",at);
        Call(chart,"EndPan",at+new Vector(-3000,0));
        Check(chart.Points[^1].ReplayId=="R200" && chart.Points.Count==56,"Panning clamps to the most recent match");
        Call(chart,"Zoom",674d,4800);
        Check(chart.Points.Count==1 && scores.Range.Count==1,"Repeated zoom stops at one match");
        Call(chart,"Zoom",374d,-4800);
        Check(chart.Points.Count==201 && scores.Range.Count==0 && requests==requestsBeforeZoom,
            "Zooming out to the full local history does not fetch more pages");
        scores.Reload(new(1,false,20));
        var oldest=(TextBlock)scores.FindName("OldestDate");
        var newest=(TextBlock)scores.FindName("NewestDate");
        var endpoints=(oldest.Text,newest.Text);
        var scale=600d/201;
        calls=requests;
        Drag(11+100*scale,11+100*scale+1);
        Check(chart.Points.Count==20 && chart.Points[0].ReplayId=="R090",
            "Clicking the track recenters the existing interval without collapsing it");
        Drag(11+90*scale-5,11+90*scale+1,true);
        Check(chart.Points.Count==19 && chart.Points[0].ReplayId=="R091","Shift adjusts an edge by one match");
        Drag(0,0);
        Check(chart.Points.Count==19 && chart.Points[0].ReplayId=="R000","Clicking near the edge preserves the match count");
        Check(calls==requests,"Overview navigation only uses local matches");
        Drag(5,5+12*scale);
        Check(overview.IsMerged && Equals(overview.ToolTip,Strings.MergedOverviewHelp) &&
            ToolTipService.GetShowsToolTipOnKeyboardFocus(overview)==true,
            "A single thumb explains precision dragging and main chart zoom on hover or keyboard focus");
        Drag(11+15.5*scale+9,11+25.5*scale+9);
        Check(chart.Points.Count==7 && chart.Points[0].ReplayId=="R022","Dragging the edge of a merged thumb pans without resizing");
        var center=11+25.5*scale;
        Call(overview,"BeginDrag",new Point(center,23));
        Call(overview,"Track",new Point(center+10*scale,23),false);
        Call(overview,"Track",new Point(center+10*scale+6,23),true);
        Check(chart.Points[0].ReplayId=="R033","Switching to Shift during a drag preserves the previous displacement");
        Call(overview,"EndDrag",new Point(center+11*scale+6,23),false);
        Check(chart.Points[0].ReplayId=="R034" && scores.Range.Count==7,"Releasing Shift resumes normal movement without jumping");
        center=11+37.5*scale;
        Call(overview,"BeginDrag",new Point(center,23));
        Check(hint.Opacity==1 && range.Visibility==Visibility.Visible && range.Text==Localization.Format(Strings.OverviewRange,"35–41"),
            "Pressing immediately shows the current match interval");
        Call(overview,"Track",new Point(center,20),false);
        Check(lift.Visibility==Visibility.Visible && lift.Text==Strings.OverviewLiftHint,"The lift gesture is advertised before slowing down");
        Call(overview,"Track",new Point(center+54,20),false);
        Check(chart.Points[0].ReplayId=="R052","Slight vertical jitter retains full speed");
        Call(overview,"Track",new Point(center+54,-63),false);
        var initialBars=Filled();
        Check(chart.Points[0].ReplayId=="R052" && lift.Visibility==Visibility.Hidden && initialBars>0 && initialBars<bar.Children.Count,
            "Lifting shows partial precision without moving the selected matches");
        Call(overview,"Track",new Point(center+108,-63),false);
        Check(chart.Points[0].ReplayId=="R058","Raising the pointer reduces displacement for the same horizontal motion");
        Call(overview,"Track",new Point(center+162,-143),false);
        Check(chart.Points[0].ReplayId=="R060" && Filled()>initialBars && range.Text==Localization.Format(Strings.OverviewRange,"61–67"),
            "Lifting higher increases the bar and shows the updated range");
        Call(overview,"Track",new Point(center+162,23),false);
        Check(chart.Points[0].ReplayId=="R060" && lift.Visibility==Visibility.Visible,"Returning to the track preserves the current interval");
        Call(overview,"EndDrag",new Point(center+162+scale,23),false);
        Check(chart.Points[0].ReplayId=="R061" && scores.Range.Count==7 && hint.Opacity==0,
            "Normal speed resumes and precision feedback clears after release outside the overview");
        overview.Measure(new Size(1100,46));
        overview.Arrange(new Rect(0,0,1100,46));
        Check(!overview.IsMerged && chart.Points.Count==7 && Equals(overview.ToolTip,Strings.ScoreOverviewHelp),"Widening the view restores both grips without changing the interval");
        Check((oldest.Text,newest.Text)==endpoints,"Full history dates stay fixed while the selection moves");
        var grip=11+61*scale-5;
        overview.Arrange(new Rect(0,0,622,46));
        scores.Reload(new(1,false,20){EndReplay="R080"});
        var delay=(System.Windows.Threading.DispatcherTimer)typeof(ScoresView).GetField("_hintDelay",flags)!.GetValue(scores)!;
        var middle=new Point(11+71*scale,23);
        var rightGrip=new Point(11+81*scale+5,23);
        Call(scores,"UpdateOverviewHover",middle);
        Check(delay.IsEnabled,"Hovering over the movable selection schedules a hint");
        Call(scores,"UpdateOverviewHover",rightGrip);
        Check(!delay.IsEnabled,"Moving onto the right grip cancels pending hover help");
        Call(scores,"ShowOverviewHint",middle,null!);
        Call(scores,"UpdateOverviewHover",new Point(grip,12));
        Check(hint.Opacity==0 && !delay.IsEnabled,"The left grip clears any visible pan hint");
        Call(overview,"BeginDrag",new Point(grip,12));
        Call(overview,"Track",new Point(grip+30,12-166),true);
        Check(hint.Opacity==0,"Precision resizing does not display the pan hint");
        Call(overview,"EndDrag",new Point(grip+30,12-166),true);
        Check(chart.Points[0].ReplayId=="R062" && chart.Points[^1].ReplayId=="R080",
            "Shift and upward dragging combine for precise resizing of one edge");
        Call(overview,"BeginDrag",rightGrip);
        Call(overview,"Track",rightGrip-new Vector(14*scale,0),false);
        Check(overview.IsMerged && hint.Opacity==0,"Resizing remains free of pan hints when the grips merge");
        Call(overview,"EndDrag",rightGrip,false);
        Call(overview,"BeginDrag",new Point(11+70*scale,23));
        Check(hint.Opacity==1,"Dragging the middle still shows the pan hint");
        Call(overview,"Track",new Point(650,23),false);
        Check(chart.Points[^1].ReplayId=="R200","Normal movement stops at the latest match");
        Call(overview,"EndDrag",new Point(620,23-166),true);
        Check(chart.Points[^1].ReplayId=="R199","Fine movement reverses by one match immediately after passing the right edge");

        scores.Measure(new Size(716,620));scores.Arrange(new Rect(0,0,716,620));scores.UpdateLayout();
        var footer=(TextBlock)scores.FindName("MatchPosition");
        var origin=footer.TranslatePoint(new Point(),scores);
        Call(scores,"ShowOverviewHint",new Point(0,23),null!);
        Check(offset.X==0 && offset.Y+hint.DesiredSize.Height<=overview.TranslatePoint(new Point(),layer).Y+1 &&
            hint.Opacity==1 && range.Visibility==Visibility.Hidden && lift.Visibility==Visibility.Visible,
            "Hovering at the left edge shows gesture help without going outside the chart");
        var cursor=overview.TranslatePoint(new Point(overview.ActualWidth,23),layer);
        Call(scores,"ShowOverviewHint",new Point(overview.ActualWidth,23),1d);
        Check(Filled()==5 && offset.X>0 && offset.X+hint.DesiredSize.Width<=layer.ActualWidth+1 &&
            offset.Y+hint.DesiredSize.Height<cursor.Y,"Precision feedback follows the pointer and stays inside the right edge");
        Call(scores,"PositionOverviewHint",new Point(120,23-cursor.Y+5));
        scores.UpdateLayout();
        Check(offset.Y>5 && footer.TranslatePoint(new Point(),scores)==origin,"The hint flips below near the top without shifting the footer");
        Call(scores,"HideOverviewHint");

        var build=typeof(ScoreChart).Assembly.GetType("Sf6Prototype.ScoreTrace")!.GetMethod("Build",BindingFlags.NonPublic|BindingFlags.Static)!;
        var samples=Enumerable.Range(0,8000).Select(i=>new ChartPoint(i.ToString(),"",0,i!=0 && i!=4000,true,"","")).ToArray();
        var locations=samples.Select((_,i)=>new Point(i/10d,i==2001 ? 2 : i==2004 ? 98 : 50)).ToArray();
        var trace=(StreamGeometry)build.Invoke(null,[samples,locations,null])!;
        var figures=PathGeometry.CreateFromGeometry(trace).Figures;
        Check(figures.Count==2 && figures[1].StartPoint.X==400,"Screen-column reduction never connects two unverified runs");
        Check(trace.Bounds.Top==2 && trace.Bounds.Bottom==98,"Both extrema inside one pixel survive the reduction");
        return count;
    }
}
