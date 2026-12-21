using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Sf6Prototype;

public partial class ScoresView
{
    private sealed record PinDrag(ItemsControl Host,Border Marker,FrameworkElement Source,CharacterCard Card,Point Origin)
    {
        public bool Moving { get; set; }
        public int? Target { get; set; }
    }
    private PinDrag? _pinDrag;

    private void EnablePinDrag(ItemsControl host,Border marker)
    {
        host.PreviewMouseLeftButtonDown+=(_,e)=>
        {
            var drag=StartPinDrag(host,marker,e.GetPosition(host));
            if(drag==null || !host.CaptureMouse()) return;
            _pinDrag=drag;
            e.Handled=true;
        };
        host.PreviewMouseMove+=(_,e)=>
        {
            if(_pinDrag is not { } drag || drag.Host!=host) return;
            TrackPinDrag(drag,e.GetPosition(host));
            e.Handled=true;
        };
        host.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if(_pinDrag is not { } drag || drag.Host!=host) return;
            EndPinDrag(drag,e.GetPosition(host));
            e.Handled=true;
        };
        host.LostMouseCapture+=(_,_)=> { if(_pinDrag?.Host==host && !host.IsMouseCaptured) CancelPinDrag(); };
        host.IsVisibleChanged+=(_,_)=> { if(_pinDrag?.Host==host && !host.IsVisible) CancelPinDrag(); };
    }

    // Defer selection until release, so moving a card never switches the chart.
    private PinDrag? StartPinDrag(ItemsControl host,Border marker,Point at)
    {
        if(_pins.Count<2 || VisualTreeHelper.HitTest(host,at)?.VisualHit is not Visual hit ||
           ItemsControl.ContainerFromElement(host,hit) is not FrameworkElement {DataContext:CharacterCard {IsPinned:true} card} source)
            return null;
        for(DependencyObject? node=hit;node!=null && node!=source;node=VisualTreeHelper.GetParent(node))
            if(node is Button {Tag:"Pin"}) return null;
        return new(host,marker,source,card,at);
    }
    private void EndPinDrag(PinDrag drag,Point at)
    {
        TrackPinDrag(drag,at);
        CancelPinDrag();
        if(drag.Moving)
        {
            if(drag.Target is int target) MovePin(drag.Card.Id,target);
        }
        else if(drag.Host==CharacterTiles) ChooseCharacter(drag.Card);
        else
        {
            CharacterList.SelectedItem=drag.Card;
            drag.Source.Focus();
        }
    }

    private void TrackPinDrag(PinDrag drag,Point at)
    {
        if(!drag.Moving)
        {
            var distance=at-drag.Origin;
            if(Math.Abs(distance.X)<SystemParameters.MinimumHorizontalDragDistance &&
               Math.Abs(distance.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            drag.Moving=true;
            drag.Source.Opacity=.5;
            drag.Host.Cursor=Cursors.SizeAll;
        }
        drag.Target=null;
        drag.Marker.Visibility=Visibility.Collapsed;
        if(VisualTreeHelper.HitTest(drag.Host,at)?.VisualHit is not { } hit ||
           ItemsControl.ContainerFromElement(drag.Host,hit) is not FrameworkElement { DataContext:CharacterCard {IsPinned:true} target } tile ||
           target.Id==drag.Card.Id) return;

        drag.Target=target.Id;
        var after=_pins.IndexOf(target.Id)>_pins.IndexOf(drag.Card.Id);
        var edge=tile.TranslatePoint(new Point(after ? tile.ActualWidth : 0,0),(UIElement)drag.Marker.Parent);
        var gap=drag.Host==CharacterList ? (after ? 4 : -6) : -1;
        drag.Marker.RenderTransform=new TranslateTransform(edge.X+gap,edge.Y+4);
        drag.Marker.Height=Math.Max(0,tile.ActualHeight-8);
        drag.Marker.Visibility=Visibility.Visible;
    }

    private void CancelPinDrag()
    {
        if(_pinDrag is not { } drag) return;
        _pinDrag=null;
        drag.Source.ClearValue(OpacityProperty);
        drag.Marker.Visibility=Visibility.Collapsed;
        drag.Host.ClearValue(CursorProperty);
        if(drag.Host.IsMouseCaptured) drag.Host.ReleaseMouseCapture();
    }

    private void MovePin(int source,int target)
    {
        var next=new List<int>(_pins);
        var index=next.IndexOf(target);
        if(index<0 || target==source || !next.Remove(source)) return;
        next.Insert(index,source);
        SavePins(next);
    }
}
