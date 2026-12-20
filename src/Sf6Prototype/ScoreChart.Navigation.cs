using System.Windows;
using System.Windows.Input;

namespace Sf6Prototype;

public sealed partial class ScoreChart
{
    private readonly record struct WindowRange(int Start,int Count,int Total);
    private WindowRange _window;
    private (Point At,WindowRange Window,int Hit)? _press;
    private bool _panning;
    private int _wheelRemainder;
    internal bool IsPanning => _panning;
    internal event Action<int,int>? RangeChanged;
    internal event Action? PanEnded;

    // Only the history chart is given a window. Compact charts retain their
    // click behavior and leave the wheel to their containing scroll viewer.
    internal void SetWindow(int start,int count,int total) => _window=new(start,count,total);
    private const double FirstX=74, RightInset=26;
    private double PlotWidth => Math.Max(1,ActualWidth-FirstX-RightInset);
    private void MoveWindow(int start,int count)
    {
        start=Math.Clamp(start,0,_window.Total-count);
        if(start!=_window.Start || count!=_window.Count) RangeChanged?.Invoke(start,start+count);
    }
    private void Zoom(double x,int delta)
    {
        if(_window.Count==0 || _press!=null) return;
        _wheelRemainder+=delta;
        var steps=_wheelRemainder/Mouse.MouseWheelDeltaForOneLine;
        _wheelRemainder%=Mouse.MouseWheelDeltaForOneLine;
        var count=_window.Count;
        // Repeatedly resize around the same match and round the position just once.
        while(steps!=0)
        {
            var next=steps>0 ? Math.Max(1,count-Math.Max(1,(count+2)/4)) :
                Math.Min(_window.Total,count+Math.Max(1,(count+1)/3));
            if(next==count) break;
            count=next;
            steps-=Math.Sign(steps);
        }
        var fraction=Math.Clamp((x-FirstX)/PlotWidth,0,1);
        MoveWindow(_window.Start+(int)Math.Round((_window.Count-count)*fraction,MidpointRounding.AwayFromZero),count);
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if(_window.Count==0) return;
        Zoom(e.GetPosition(this).X,e.Delta);
        e.Handled=true;
    }
    private void BeginPan(Point position)
    {
        _press=(position,_window,HitPoint(position));
        _tip.IsOpen=false;
    }
    private void TrackPan(Point position)
    {
        if(_press is not { } press) return;
        var dx=press.At.X-position.X;
        if(!_panning)
        {
            if(Math.Abs(dx)<SystemParameters.MinimumHorizontalDragDistance) return;
            _panning=true;
            ResetHover();
        }
        var offset=(int)Math.Round(dx*Math.Max(1,press.Window.Count-1)/PlotWidth);
        MoveWindow(press.Window.Start+offset,press.Window.Count);
    }
    private void EndPan(Point position)
    {
        if(_press is not { } press) return;
        TrackPan(position);
        var click=!_panning && Math.Abs(position.Y-press.At.Y)<SystemParameters.MinimumVerticalDragDistance;
        CancelGesture();
        if(click) Invoke(press.Hit);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if(_press==null) return;
        EndPan(e.GetPosition(this));
        e.Handled=true;
    }
    internal void CancelGesture()
    {
        _press=null;
        if(IsMouseCaptured) ReleaseMouseCapture();
        if(!_panning) return;
        _panning=false;
        ResetHover();
        PanEnded?.Invoke();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelGesture();
    }
}
