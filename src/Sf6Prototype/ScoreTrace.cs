using System.Windows;
using System.Windows.Media;

namespace Sf6Prototype;

internal static class ScoreTrace
{
    // Simplify each connected run separately. Keep the actual first, last,
    // minimum and maximum in chronological order in each screen column.
    internal static StreamGeometry Build(IReadOnlyList<ChartPoint?> points,IReadOnlyList<Point> locations,double? baseline)
    {
        var path=new StreamGeometry();
        using(var g=path.Open())
        {
            for(int start=0,end;start<points.Count;start=end)
            {
                end=start+1;
                if(points[start]==null) continue;
                while(end<points.Count && points[end]?.Connect==true) end++;
                var first=locations[start];
                g.BeginFigure(first,baseline!=null,false);
                if(end==start+1)
                {
                    g.LineTo(new(first.X+.1,first.Y),true,false);
                    continue;
                }
                for(int i=start,next;i<end;i=next)
                {
                    var low=i;var high=i;
                    var limit=Math.Floor(locations[i].X)+1;
                    for(next=i+1;next<end && locations[next].X<limit;next++)
                    {
                        if(locations[next].Y<locations[low].Y) low=next;
                        if(locations[next].Y>locations[high].Y) high=next;
                    }
                    if(i!=start) g.LineTo(locations[i],true,false);
                    if(low>high) (low,high)=(high,low);
                    if(low>i && low<next-1) g.LineTo(locations[low],true,false);
                    if(high>i && high<next-1) g.LineTo(locations[high],true,false);
                    if(next-1>i) g.LineTo(locations[next-1],true,false);
                }
                if(baseline is { } bottom)
                {
                    // Close the fill without stroking the edges down to zero.
                    g.LineTo(new(locations[end-1].X,bottom),false,false);
                    g.LineTo(new(first.X,bottom),false,false);
                }
            }
        }
        path.Freeze();
        return path;
    }
}
