using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace Sf6Prototype;

// Each match owns one equal-width cell, including matches with no rating for this metric.
// Boundaries are half-open so a single match has a draggable width too.
public sealed class ScoreOverview : FrameworkElement
{
    private const double Grip=11, MergeWidth=29, FineStep=6;
    private enum Part { Start, End, Window, Outside }
    private sealed record Drag(Part Part,Point Origin,int Start,int End)
    {
        public double LastX { get; set; }=Origin.X;
        public double Delta { get; set; }
        public bool Selecting { get; set; }
    }
    private Drag? _drag;
    private IReadOnlyList<ChartPoint?> _points=[];
    private StreamGeometry? _line;
    private int _start,_end;
    private double ScaleFor(double width) => Math.Max(1,width-2*Grip)/Math.Max(1,_points.Count);
    private double Scale => ScaleFor(ActualWidth);
    private double X(double index) => Grip+Scale*index;
    private static readonly DependencyPropertyKey IsMergedPropertyKey=DependencyProperty.RegisterReadOnly(
        nameof(IsMerged),typeof(bool),typeof(ScoreOverview),new PropertyMetadata(false));
    public static readonly DependencyProperty IsMergedProperty=IsMergedPropertyKey.DependencyProperty;
    public bool IsMerged => (bool)GetValue(IsMergedProperty);
    private void UpdateThumb(double width)
    {
        var merged=_end>_start && (_end-_start)*ScaleFor(width)<MergeWidth;
        if(merged!=IsMerged) SetValue(IsMergedPropertyKey,merged);
    }
    private double Center => X((_start+_end)/2d);
    public event Action<int,int>? RangeChanged;
    internal event Action<Point?,double>? DragFeedback;
    public ScoreOverview()
    {
        Focusable=true;
        FocusVisualStyle=null;
        IsKeyboardFocusedChanged+=(_,_)=>InvalidateVisual();
        IsVisibleChanged+=(_,_)=> { if(!IsVisible && IsMouseCaptured) ReleaseMouseCapture(); };
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    internal void SetPoints(IReadOnlyList<ChartPoint?> points)
    {
        if(IsMouseCaptured) ReleaseMouseCapture();
        ClearDrag();
        _points=points;
        _line=null;
        InvalidateVisual();
    }
    internal void SetSelection(int start,int end)
    {
        _start=start;
        _end=end;
        UpdateThumb(ActualWidth);
        InvalidateVisual();
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        // SizeChanged is deferred until after the first render of the new size.
        if(finalSize!=RenderSize) _line=null;
        UpdateThumb(finalSize.Width);
        return finalSize;
    }
    private StreamGeometry Trace()
    {
        var values=_points.OfType<ChartPoint>().Select(p=>p.Value).ToArray();
        if(values.Length==0) return new StreamGeometry();
        var min=values.Min();var max=values.Max();
        var locations=new Point[_points.Count];
        for(var i=0;i<_points.Count;i++)
        {
            if(_points[i] is not { } p) continue;
            var y=max==min ? ActualHeight/2 : 6+(ActualHeight-12)*(max-p.Value)/(max-min);
            locations[i]=new(X(i+.5),y);
        }
        return ScoreTrace.Build(_points,locations,null);
    }
    protected override void OnRender(DrawingContext dc)
    {
        var h=ActualHeight;
        if(_points.Count==0 || ActualWidth<Grip*2+1 || h<14) return;
        Brush Brush(string key)=>(Brush)FindResource(key);
        var accent=Brush("Accent");
        var line=new Pen(accent,1.3) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round };
        var bounds=new Rect(RenderSize);
        dc.DrawRoundedRectangle(Brush("SurfaceMuted"),null,bounds,5,5);
        dc.PushOpacity(.43);
        dc.DrawGeometry(null,line,_line??=Trace());
        dc.Pop();
        if(_start>=_end) return;
        if(IsMerged)
        {
            var center=Center;
            var thumb=new Rect(center-Grip,0,Grip*2,h);
            if(IsKeyboardFocused)
                dc.DrawRoundedRectangle(Brush("ChartHalo"),null,Rect.Inflate(thumb,3,3),7,7);
            dc.DrawRoundedRectangle(accent,null,thumb,5,5);
            var dots=Brush("OnAccent");
            for(var row=-1;row<=1;row++)
                for(var col=-1;col<=1;col+=2)
                    dc.DrawEllipse(dots,null,new Point(center+col*2.5,h/2+row*5),1.1,1.1);
            return;
        }
        var left=X(_start);var right=X(_end);
        var selected=new Rect(left,0,right-left,h);
        dc.DrawRectangle(Brush("ChartHalo"),null,selected);
        dc.PushClip(new RectangleGeometry(selected));
        dc.DrawGeometry(null,line,_line);
        dc.Pop();
        var edge=new Pen(accent,IsKeyboardFocused ? 2 : 1);
        dc.DrawLine(edge,new(left,.5),new(right,.5));
        dc.DrawLine(edge,new(left,h-.5),new(right,h-.5));
        var mark=new Pen(Brush("OnAccent"),1);
        foreach(var x in new[]{left-Grip,right})
        {
            dc.DrawRoundedRectangle(accent,null,new Rect(x,0,Grip,h),3,3);
            for(var offset=4;offset<=7;offset+=3)
                dc.DrawLine(mark,new(x+offset,h/2-6),new(x+offset,h/2+6));
        }
    }
    private Part Hit(double x)
    {
        if(_start==_end) return Part.Outside;
        if(IsMerged) return Math.Abs(x-Center)<=Grip+2 ? Part.Window : Part.Outside;
        var left=X(_start);var right=X(_end);
        if(x>=left && x<=right) return Part.Window;
        if(x>=left-Grip-2 && x<left) return Part.Start;
        if(x<=right+Grip+2 && x>right) return Part.End;
        return Part.Outside;
    }
    internal bool CanPanAt(Point at) => Hit(at.X)==Part.Window;
    private void BeginDrag(Point at)
    {
        _drag=new(Hit(at.X),at,_start,_end);
        if(_drag.Part==Part.Window) Track(at,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        else DragFeedback?.Invoke(null,0);
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(_points.Count==0) return;
        Focus();
        if(!CaptureMouse()) return;
        BeginDrag(e.GetPosition(this));
        e.Handled=true;
    }
    private void SelectRange(int start,int end)
    {
        if(start!=_start || end!=_end) RangeChanged?.Invoke(start,end);
    }
    private double Change(Part part,int start,int end,double delta)
    {
        // Discard overshoot at an edge so reversing at a slower speed responds immediately.
        delta=part switch
        {
            Part.Start=>Math.Clamp(delta,-start,end-start-1),
            Part.End=>Math.Clamp(delta,start+1-end,_points.Count-end),
            _=>Math.Clamp(delta,-start,_points.Count-end)
        };
        var move=(int)Math.Round(delta);
        switch(part)
        {
            case Part.Start: start+=move;break;
            case Part.End: end+=move;break;
            case Part.Window: start+=move;end+=move;break;
        }
        SelectRange(start,end);
        return delta;
    }
    private void Track(Point at,bool fine)
    {
        if(_drag is not { } drag) return;
        // Allow a little vertical jitter, then increase the distance per match
        // smoothly. Even very dense histories reach single-match precision.
        var lift=Math.Clamp((drag.Origin.Y-at.Y-6)/80,0,3);
        var unit=Math.Max(FineStep,Scale);
        var step=(fine ? Math.Max(FineStep,Scale*2) : Scale)+unit*lift*lift;
        // Keep the original gesture even if resizing folds the grips into a thumb.
        if(drag.Part==Part.Window)
            DragFeedback?.Invoke(at,Math.Sqrt((step-Scale)/(10*unit)));
        // Changing height or Shift only affects new horizontal movement.
        drag.Delta+=(at.X-drag.LastX)/step;
        drag.LastX=at.X;
        if(drag.Part==Part.Outside)
        {
            if(!drag.Selecting && Math.Abs(at.X-drag.Origin.X)<SystemParameters.MinimumHorizontalDragDistance) return;
            drag.Selecting=true;
            var origin=(drag.Origin.X-Grip)/Scale;
            int Index(double at)=>Math.Clamp((int)Math.Floor(at),0,_points.Count-1);
            var first=Index(origin);var last=Index(origin+drag.Delta);
            SelectRange(Math.Min(first,last),Math.Max(first,last)+1);
        }
        else drag.Delta=Change(drag.Part,drag.Start,drag.End,drag.Delta);
    }
    private void EndDrag(Point at,bool fine)
    {
        Track(at,fine);
        if(_drag is {Part:Part.Outside,Selecting:false} click)
        {
            var count=Math.Max(1,click.End-click.Start);
            var start=Math.Clamp((int)Math.Round((click.Origin.X-Grip)/Scale-count/2d),0,_points.Count-count);
            SelectRange(start,start+count);
        }
        ClearDrag();
    }
    private void ClearDrag()
    {
        _drag=null;
        DragFeedback?.Invoke(null,0);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at=e.GetPosition(this);
        Track(at,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        Cursor=(_drag?.Part ?? Hit(at.X)) switch
        {
            Part.Window=>Cursors.SizeAll,Part.Outside=>Cursors.Cross,_=>Cursors.SizeWE
        };
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if(_drag==null) return;
        EndDrag(e.GetPosition(this),Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        ReleaseMouseCapture();
        e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        ClearDrag();
        base.OnLostMouseCapture(e);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(_start>=_end || e.Key is not (Key.Left or Key.Right)) return;
        var part=Keyboard.Modifiers switch { ModifierKeys.Shift=>Part.Start,ModifierKeys.Control=>Part.End,_=>Part.Window };
        Change(part,_start,_end,e.Key==Key.Right ? 1 : -1);
        e.Handled=true;
    }
}
