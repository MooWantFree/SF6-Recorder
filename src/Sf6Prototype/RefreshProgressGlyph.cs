using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sf6Prototype;

public sealed class RefreshProgressGlyph : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty=DependencyProperty.Register(nameof(Value),typeof(double),typeof(RefreshProgressGlyph),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SweepOffsetProperty=DependencyProperty.Register(nameof(SweepOffset),typeof(double),typeof(RefreshProgressGlyph),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty CheckProperty=DependencyProperty.Register(nameof(Check),typeof(double),typeof(RefreshProgressGlyph),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Value {get=>(double)GetValue(ValueProperty);private set=>SetValue(ValueProperty,value);}
    public double SweepOffset => (double)GetValue(SweepOffsetProperty);
    private const double SweepLimit=.8;
    private double Check => (double)GetValue(CheckProperty);
    public bool Indeterminate { get; private set; }
    private double? _target;
    public RefreshProgressGlyph() {Width=28;Height=28;IsHitTestVisible=false;Unloaded+=(_,_)=>Reset();}
    public void Update(double? value)
    {
        if(_target==value && (value!=null || Indeterminate))return;
        _target=value;
        var unknown=value==null;
        if(Indeterminate!=unknown)
        {
            Indeterminate=unknown;
            BeginAnimation(SweepOffsetProperty,null);
            if(unknown && SystemParameters.ClientAreaAnimation)
                BeginAnimation(SweepOffsetProperty,new DoubleAnimation(-SweepLimit,SweepLimit,TimeSpan.FromSeconds(1.8)) {RepeatBehavior=RepeatBehavior.Forever});
        }
        if(value is { } progress)
        {
            var next=Math.Clamp(progress,0,1);var current=Value;BeginAnimation(ValueProperty,null);Value=next;
            if(SystemParameters.ClientAreaAnimation && Math.Abs(next-current)>.001)
                BeginAnimation(ValueProperty,new DoubleAnimation(current,next,TimeSpan.FromMilliseconds(next==1 ? 280 : 380))
                    {EasingFunction=new SineEase {EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop});
            if(next==1)
            {
                if(SystemParameters.ClientAreaAnimation)
                    BeginAnimation(CheckProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(180))
                        {BeginTime=TimeSpan.FromMilliseconds(280),EasingFunction=new SineEase {EasingMode=EasingMode.EaseOut}});
                else SetValue(CheckProperty,1d);
            }
        }
        InvalidateVisual();
    }
    public void Reset()
    {
        BeginAnimation(SweepOffsetProperty,null);BeginAnimation(ValueProperty,null);BeginAnimation(CheckProperty,null);
        ClearValue(CheckProperty);Value=0;Indeterminate=false;_target=null;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);if(ActualWidth<8 || ActualHeight<8) return;
        Brush Brush(string key)=>(Brush)FindResource(key);
        var center=new Point(ActualWidth/2,ActualHeight/2);var radius=Math.Min(ActualWidth,ActualHeight)/2-2;
        dc.DrawEllipse(null,new Pen(Brush("Line"),2),center,radius,radius);
        // Two turns per cycle. Both ends keep moving clockwise as the arc grows and contracts.
        var phase=(SweepOffset/SweepLimit+1)*Math.PI;
        var fraction=Indeterminate ? .12+.21*(1-Math.Cos(phase)) : Math.Clamp(Value,0,1);
        var start=Indeterminate ? phase*360/Math.PI-33*Math.Sin(phase)-90 : -90;
        var pen=new Pen(Brush("Accent"),2.2) {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        Point At(double degrees) => new(center.X+radius*Math.Cos(degrees*Math.PI/180),center.Y+radius*Math.Sin(degrees*Math.PI/180));
        if(fraction>=.9999) dc.DrawEllipse(null,pen,center,radius,radius);
        else if(fraction>0)
        {
            var arc=new StreamGeometry();using(var context=arc.Open()) {context.BeginFigure(At(start),false,false);context.ArcTo(At(start+360*fraction),new Size(radius,radius),0,fraction>.5,SweepDirection.Clockwise,true,false);}
            dc.DrawGeometry(null,pen,arc);
        }
        if(!Indeterminate && Check<1)
        {
            dc.PushOpacity(1-Check);
            var text=new FormattedText(((int)Math.Floor(Value*100)).ToString(CultureInfo.InvariantCulture),CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),9,Brush("AccentText"),VisualTreeHelper.GetDpi(this).PixelsPerDip);
            text.SetFontWeight(FontWeights.SemiBold);dc.DrawText(text,new Point(center.X-text.Width/2,center.Y-text.Height/2));
            dc.Pop();
        }
        if(Check>0)
        {
            var left=center+new Vector(-5,0);var joint=center+new Vector(-1.5,3.5);var right=center+new Vector(5,-3.5);
            dc.PushOpacity(Check);
            dc.DrawLine(pen,left,left+(joint-left)*Math.Min(1,Check*3));
            if(Check>1d/3) dc.DrawLine(pen,joint,joint+(right-joint)*((Check*3-1)/2));
            dc.Pop();
        }
    }
}
