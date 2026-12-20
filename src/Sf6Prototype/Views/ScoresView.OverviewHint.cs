using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Sf6Prototype;

public partial class ScoresView
{
    private readonly DispatcherTimer _hintDelay=new() { Interval=TimeSpan.FromMilliseconds(400) };
    private bool _hintShown;

    private void InitializeOverviewHint()
    {
        _hintDelay.Tick+=(_,_)=>
        {
            _hintDelay.Stop();
            var at=Mouse.GetPosition(Overview);
            if(Overview.IsMouseOver && !Overview.IsMouseCaptured && Overview.CanPanAt(at))
                ShowOverviewHint(at,null);
        };
        Overview.MouseEnter+=(_,e)=>UpdateOverviewHover(e.GetPosition(Overview));
        Overview.MouseMove+=(_,e)=>UpdateOverviewHover(e.GetPosition(Overview));
        Overview.MouseLeave+=(_,_)=> { if(!Overview.IsMouseCaptured) HideOverviewHint(); };
        Overview.IsVisibleChanged+=(_,_)=> { if(!Overview.IsVisible) HideOverviewHint(); };
        Overview.DragFeedback+=(at,precision)=>
        {
            if(at.HasValue) ShowOverviewHint(at.Value,precision);
            else HideOverviewHint();
        };
    }

    private void UpdateOverviewHover(Point at)
    {
        if(Overview.IsMouseCaptured) return;
        if(!Overview.CanPanAt(at)) HideOverviewHint();
        else if(_hintShown) PositionOverviewHint(at);
        else if(!_hintDelay.IsEnabled) _hintDelay.Start();
    }

    private void ShowOverviewHint(Point at,double? precision)
    {
        _hintDelay.Stop();
        var fine=precision>0;
        LiftHint.Visibility=fine ? Visibility.Hidden : Visibility.Visible;
        PrecisionHint.Visibility=fine ? Visibility.Visible : Visibility.Hidden;
        OverviewShortcuts.Visibility=precision.HasValue ? Visibility.Hidden : Visibility.Visible;
        DragRange.Visibility=precision.HasValue ? Visibility.Visible : Visibility.Hidden;
        if(fine)
        {
            var bars=PrecisionBar.Children;
            var filled=Math.Ceiling(precision.GetValueOrDefault()*bars.Count);
            for(var i=0;i<bars.Count;i++) bars[i].Opacity=i<filled ? 1 : .18;
        }
        PositionOverviewHint(at);
        FadeOverviewHint(true);
    }

    private void PositionOverviewHint(Point at)
    {
        // The overlay shares the chart's coordinate space; it never captures input.
        var cursor=Overview.TranslatePoint(at,HintLayer);
        if(!OverviewHint.IsMeasureValid)
            OverviewHint.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var size=OverviewHint.DesiredSize;
        // Keep the entire thumb visible even when the pointer is on its bottom edge.
        var above=cursor.Y-size.Height-Math.Max(12,at.Y);
        HintOffset.X=Math.Clamp(cursor.X-size.Width/2,0,Math.Max(0,HintLayer.ActualWidth-size.Width));
        HintOffset.Y=Math.Clamp(above>=0 ? above : cursor.Y+18,0,Math.Max(0,HintLayer.ActualHeight-size.Height));
    }

    private void HideOverviewHint()
    {
        _hintDelay.Stop();
        FadeOverviewHint(false);
    }

    private void FadeOverviewHint(bool show)
    {
        if(_hintShown==show) return;
        _hintShown=show;
        var from=OverviewHint.Opacity;
        OverviewHint.Opacity=show ? 1 : 0;
        OverviewHint.BeginAnimation(OpacityProperty,IsVisible && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(from,show ? 1 : 0,TimeSpan.FromMilliseconds(120)) { FillBehavior=FillBehavior.Stop }
            : null);
    }
}
