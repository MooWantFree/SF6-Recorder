using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sf6Prototype;

/// <summary>One match. Settled points show the post-match score; unsettled ones the recorded pre-match score.</summary>
public record ChartPoint(string ReplayId, string Time, double Value, bool Connect, bool Settled, string Kind, string Caption)
{
    // Index in the ranked history, including matches without a visible LP/MR.
    internal int MatchIndex { get; init; }
}

public sealed partial class ScoreChart : FrameworkElement
{
    public event EventHandler<ChartPoint>? PointInvoked;
    private IReadOnlyList<ChartPoint> _points = [];
    private string? _selectedReplay;
    private readonly List<Point> _locations = [];
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Mouse, StaysOpen = true };
    private int _hover = -1;
    public IReadOnlyList<ChartPoint> Points { get => _points; set { _points = value; _locations.Clear(); _selectedReplay = null; ResetHover(); } }
    public string? SelectedReplay { get => _selectedReplay; set { _selectedReplay = value; InvalidateVisual(); } }
    public string Unit { get; set; } = "LP";
    public string EmptyText { get; set; } = "";
    public bool Compact {get;set;}
    internal OverlayStyle? OverlayStyle { get; set; }
    private (AnimationClock Radius, AnimationClock Opacity)? _highlight;

    private static AnimationClock HighlightClock(double from, double to) =>
        new DoubleAnimation(from, to, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever }.CreateClock();

    private void StopHighlight()
    {
        if (_highlight is not { } clocks) return;
        clocks.Radius.Controller?.Remove();
        clocks.Opacity.Controller?.Remove();
        _highlight = null;
    }

    private void DrawLatestHighlight(DrawingContext dc, Point center, Brush color)
    {
        // Animate just the ring in WPF's retained drawing, keeping the plot and labels static.
        var clocks = _highlight ??= (HighlightClock(7, 20), HighlightClock(0.85, 0));
        dc.PushOpacity(0, clocks.Opacity);
        dc.DrawEllipse(null, new Pen(color, 2), center, null, 7, clocks.Radius, 7, clocks.Radius);
        dc.Pop();
    }
    public ScoreChart()
    {
        Focusable = true; FocusVisualStyle = null;
        MouseLeave += (_, _) => ResetHover();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { CancelGesture(); StopHighlight(); ResetHover(); }
            else InvalidateVisual();
        };
        _tip.Opened += (_, _) => UiCapture.SaveLater(_tip, "ui-score-tooltip.png");
    }
    private void ResetHover() { _hover = -1; _tip.IsOpen = false; Cursor = _panning ? Cursors.SizeWE : Cursors.Arrow; InvalidateVisual(); }
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    private Brush Res(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;
    private int HitPoint(Point cursor)
    {
        var found = -1; var distance = 14d * 14;
        int lo=0,hi=_locations.Count;
        while(lo<hi)
        {
            var mid=(lo+hi)/2;
            if(_locations[mid].X<cursor.X-14) lo=mid+1;
            else hi=mid;
        }
        for(var i=lo;i<_locations.Count && _locations[i].X<=cursor.X+14;i++)
        {
            var d=(_locations[i]-cursor).LengthSquared;
            if(d<distance) { distance=d;found=i; }
        }
        return found;
    }
    private void Invoke(int index)
    {
        if (index < 0 || index >= _points.Count) return;
        SelectedReplay = _points[index].ReplayId; PointInvoked?.Invoke(this, _points[index]);
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var position=e.GetPosition(this);
        if(_window.Count>0 && CaptureMouse())
        {
            BeginPan(position);
            e.Handled=true;
            return;
        }
        var index = HitPoint(position);
        if (index >= 0) { Invoke(index); e.Handled = true; }
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_points.Count == 0) return;
        var index = _points.ToList().FindIndex(p => p.ReplayId == SelectedReplay);
        if (e.Key is Key.Left or Key.Right)
        {
            index = index < 0 ? _points.Count - 1 : Math.Clamp(index + (e.Key == Key.Right ? 1 : -1), 0, _points.Count - 1);
            Invoke(index); e.Handled = true;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(_press!=null) { TrackPan(e.GetPosition(this)); return; }
        var found = HitPoint(e.GetPosition(this));
        Cursor = found >= 0 ? Cursors.Hand : Cursors.Arrow;
        if (found == _hover) return;
        _hover = found; _tip.IsOpen = false;
        if (found >= 0)
        {
            var p = _points[found];
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = p.Time, FontSize = 11, Foreground = Res("Ink3") });
            content.Children.Add(new TextBlock { Text = $"{p.Value:N0} {Unit}", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new(0, 4, 0, 3) });
            content.Children.Add(new TextBlock { Text = p.Caption, FontSize = 12, Foreground = Res(p.Kind switch { "win" => "Win", "loss" => "Loss", _ => "Ink2" }) });
            _tip.Content = content; _tip.PlacementTarget = this; _tip.IsOpen = true;
        }
        InvalidateVisual();
    }
    private static (double Low, double High, double Step) VerticalScale(double min, double max, bool showAxis)
    {
        if (max - min < 20) { var mid = (max + min) / 2; min = mid - 10; max = mid + 10; }
        if (!showAxis) return (min, max, 1);
        var rough = (max - min) / 4; var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough))); var n = rough / magnitude;
        var step = Math.Max(1, (n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5 ? 2.5 : n <= 5 ? 5 : 10) * magnitude);
        var low = Math.Floor(min / step) * step; var high = Math.Ceiling(max / step) * step;
        return (low, high == low ? low + step : high, step);
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc); _locations.Clear();
        var width = ActualWidth; var height = ActualHeight;
        var sparkline = OverlayStyle != null;
        var fits = sparkline ? width >= 60 && height >= 30 : width >= 150 && height >= 100;
        var highlightLatest = IsVisible && OverlayStyle?.HighlightNewMatch == true && _points.Count > 0 &&
            SystemParameters.ClientAreaAnimation && fits;
        if (!highlightLatest) StopHighlight();
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        if (!fits) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string text, Brush color) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, color, dpi);
        if (_points.Count == 0)
        {
            var empty = new FormattedText(EmptyText, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("UiFont"),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal), 13, Res("Ink3"), dpi);
            dc.DrawText(empty, new Point((width - empty.Width) / 2, (height - empty.Height) / 2)); return;
        }
        var (low, high, step) = VerticalScale(_points.Min(p => p.Value), _points.Max(p => p.Value), !sparkline);
        const double markerInset = 7;
        var left = sparkline ? 0d : 60; var top = sparkline ? markerInset : Compact ? 18d : 28;
        var right = width - (sparkline ? 0 : 12); var bottom = height - (sparkline ? markerInset : Compact ? 26 : 48);
        var grid = new Pen(Res("LineSubtle"), 1); var ink3 = Res("Ink3");
        for (var v = low; !sparkline && v <= high + step / 2; v += step)
        {
            var y = Math.Round(bottom - (bottom - top) * (v - low) / (high - low)) + .5;
            dc.DrawLine(grid, new(left, y), new(right, y));
            var label = Text(v.ToString("N0"), ink3); dc.DrawText(label, new Point(left - 10 - label.Width, y - label.Height / 2));
        }
        double X(int i) => _window.Count>1 ? FirstX+PlotWidth*(_points[i].MatchIndex-_window.Start)/(_window.Count-1) :
            _points.Count == 1 ? (left + right) / 2 : left + 14 + (right - left - 28) * i / (_points.Count - 1);
        for (var i = 0; i < _points.Count; i++) _locations.Add(new(X(i), bottom - (bottom - top) * (_points[i].Value - low) / (high - low)));
        var trace=ScoreTrace.Build(_points,_locations,bottom);
        var style = OverlayStyle;
        var lineColor = style == null ? Res("Accent") : Res("Overlay" + style.LineColor);
        var dense=_window.Count*5>PlotWidth;
        var line = new Pen(lineColor,dense ? 1.4 : 2) { LineJoin = PenLineJoin.Round, StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round };
        if (style != null) dc.PushOpacity(0.12);
        dc.DrawGeometry(style == null ? Res("ChartFill") : lineColor,null,trace);
        if (style != null) dc.Pop();
        dc.DrawGeometry(null,line,trace);
        var halo = Res("ChartHalo"); var ring = new Pen(Res("Accent"), 1.5);
        var win = Res(style == null ? "Win" : "Overlay" + style.WinColor);
        var loss = Res(style == null ? "Loss" : "Overlay" + style.LossColor);
        var neutral = Res("Neutral");
        var radius = _points.Count > 60 ? 1.75 : 2.5;
        for (var i = 0; i < _points.Count; i++)
        {
            var p = _points[i]; var at = _locations[i]; var selected = p.ReplayId == _selectedReplay;
            var active=i==_hover || selected;
            if(dense && !active) continue;
            var color = style != null || active ? p.Kind switch { "win" => win, "loss" => loss, _ => neutral } : lineColor;
            if (style == null && active) dc.DrawEllipse(halo, null, at, 11, 11);
            if (style == null && selected) dc.DrawEllipse(null, ring, at, 7, 7);
            var pointRadius=p.Settled ? (active ? 4.5 : radius) : (active ? 5 : 4);
            var brush = p.Settled ? color : Res("Surface");
            var outline = new Pen(color,p.Settled ? 1 : 1.5);
            if (style != null && p.Kind == "loss")
            {
                dc.PushTransform(new RotateTransform(45,at.X,at.Y));
                dc.DrawRectangle(brush,outline,new Rect(at.X-pointRadius,at.Y-pointRadius,2*pointRadius,2*pointRadius));
                dc.Pop();
            }
            else dc.DrawEllipse(brush,outline,at,pointRadius,pointRadius);
            if (highlightLatest && i == _points.Count - 1) DrawLatestHighlight(dc, at, color);
        }
        var extremes=style?.ShowExtremes == false ? [] : DateRanges.Extrema(_points.Select(p=>p.Value).ToArray());
        for(var n=0;n<extremes.Count;n++)
        {
            var i=extremes[n];var point=_locations[i];var label=Text(_points[i].Value.ToString("N0"),Res("AccentText"));
            label.SetFontWeight(FontWeights.SemiBold);
            var x=Math.Clamp(point.X-label.Width/2,left,right-label.Width);
            var y=Compact ? n==0 ? point.Y+5 : point.Y-label.Height-5 : n==0 ? point.Y-label.Height-9 : point.Y+9;
            dc.DrawRoundedRectangle(Res("Surface"),null,new Rect(x-3,y-1,label.Width+6,label.Height+2),3,3);
            dc.DrawText(label,new Point(x,y));
        }
        if (sparkline) return;
        string? lastDate = null; var lastX = double.NegativeInfinity;
        var showTime = Compact || _points[0].Time[..10]==_points[^1].Time[..10];
        var years=!showTime && _points[0].Time[..4]!=_points[^1].Time[..4];
        var months=years &&
            DateTime.TryParseExact(_points[0].Time,"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var from) &&
            DateTime.TryParseExact(_points[^1].Time,"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var to) &&
            (to-from).TotalDays>180;
        for (var i = 0; i < _points.Count; i++)
        {
            if(_locations[i].X-lastX<(years ? (months ? 64 : 84) : 48)) continue;
            var time=_points[i].Time;
            var date = showTime ? time.Substring(11,5) : years ? time[..(months ? 7 : 10)].Replace('-', '/') : time.Substring(5,5).Replace('-', '/');
            if(date==lastDate) continue;
            var label = Text(date, ink3); dc.DrawText(label, new Point(Math.Clamp(_locations[i].X - label.Width / 2, left, right - label.Width), height - 16));
            lastDate = date; lastX = _locations[i].X;
        }
    }
}
