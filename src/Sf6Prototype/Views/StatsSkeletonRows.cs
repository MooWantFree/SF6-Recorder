using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sf6Prototype;

public enum StatsRowKind { Fighters, Rivals, Legend, Metrics, Time, Points }

// A single drawing per list keeps the placeholder cost independent of the number of controls in a real row.
public sealed class StatsSkeletonRows : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(StatsRowKind),
        typeof(StatsSkeletonRows), new FrameworkPropertyMetadata(StatsRowKind.Metrics, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(nameof(Count), typeof(int),
        typeof(StatsSkeletonRows), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    public StatsRowKind Kind { get => (StatsRowKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }

    public StatsSkeletonRows()
    {
        IsVisibleChanged += (_, _) => BeginAnimation(OpacityProperty, IsVisible && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(1, .56, TimeSpan.FromSeconds(.95))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }
            : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var step = Kind switch
        {
            StatsRowKind.Fighters => 63, StatsRowKind.Rivals => 47, StatsRowKind.Legend => ActualHeight / Math.Max(7, Count),
            StatsRowKind.Time => 46, StatsRowKind.Points => 45, _ => 36
        };
        if (width < 1 || step < 1) return;
        var rows = Count > 0 ? Count : (int)(ActualHeight / step);
        var offset = Count > 0 ? (ActualHeight - rows * step) / 2 : 0;
        var block = (Brush)FindResource("Line");
        var track = (Brush)FindResource("SegmentTrack");
        var divider = (Brush)FindResource("LineSubtle");
        void Bar(double x, double y, double w, double h = 10, Brush? fill = null)
        {
            if (w <= 0) return;
            dc.DrawRoundedRectangle(fill ?? block, null, new Rect(x, y - h / 2, w, h), 4, 4);
        }
        ReadOnlySpan<int> lengths = [80, 54, 68, 92, 62, 76, 50];
        for (int i = 0; i < rows; i++)
        {
            var y = offset + (i + .5) * step;
            var name = lengths[i % lengths.Length];
            switch (Kind)
            {
                case StatsRowKind.Fighters:
                    Bar(0, y, 40, 40, track);
                    var fighterCenter = 40 + (width - 40) * .2;
                    var rateCenter = 40 + (width - 40) * .7;
                    Bar(fighterCenter - name / 2d, y - 9, name, 12);
                    Bar(fighterCenter - 19, y + 11, 38, 8, track);
                    Bar(rateCenter - 26, y - 9, 52, 12);
                    Bar(rateCenter - 48, y + 11, 96, 8, track);
                    break;
                case StatsRowKind.Rivals:
                    Bar(0, y, 32, 32, track);
                    Bar(40, y, name);
                    Bar(210 - 15, y, 30);
                    Bar(260, y, width - 472, 24, track);
                    Bar(width - 150 - 25, y, 50);
                    Bar(width - 48 - 25, y, 50);
                    break;
                case StatsRowKind.Legend:
                    dc.DrawEllipse(block, null, new Point(5, y), 5, 5);
                    Bar(19, y, name);
                    Bar(width - 50, y, 50);
                    break;
                case StatsRowKind.Time:
                    Bar(0, y - 6, name);
                    Bar(width - 80, y - 6, 80);
                    Bar(0, y + 10, width, 4, track);
                    break;
                case StatsRowKind.Points:
                    Bar(0, y, 28, 28, track);
                    Bar(38, y, name);
                    Bar(width - 54, y, 54);
                    break;
                default:
                    Bar(0, y, name);
                    Bar(width - 48, y, 48);
                    break;
            }
            if (i + 1 < rows) dc.DrawRectangle(divider, null, new Rect(0, Math.Floor(y + step / 2), width, 1));
        }
    }
}
