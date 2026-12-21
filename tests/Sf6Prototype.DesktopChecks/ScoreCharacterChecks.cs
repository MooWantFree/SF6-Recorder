using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Sf6Prototype;

internal static class ScoreCharacterChecks
{
    public static int Run()
    {
        var count=0;
        void Check(bool ok,string message) { if(!ok) throw new Exception(message); count++; }
        var root=Path.Combine(Environment.CurrentDirectory,".local","checks",Guid.NewGuid().ToString("N"));
        const string owner="1234567890",other="2222222222";
        var store=new BattleStore(Path.Combine(root,"roster.sqlite"));
        Battle Match(int id)=>new() { OwnerId=owner,ReplayId=$"R{id}",Category="rank",CharacterId=id,
            Character=$"Fighter {id}",PlayedAt=1750000000+id,Lp=10000,LeagueRank=20,MyRounds=2,OpponentRounds=0 };
        store.SavePage(Enumerable.Range(1,32).Select(Match).Append(Match(33) with {Category="custom"})
            .Append(Match(1) with {OwnerId=other}).Append(Match(2) with {OwnerId=other}));
        var profiles=new ProfileCache(root);
        var archive=new Archive(store,profiles);archive.Load(owner);
        var view=new ScoresView();
        view.Bind(archive);view.Reload();
        var requests=0;view.DataRequested+=()=>requests++;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string method,params object[] args)=>typeof(ScoresView).GetMethod(method,flags)!.Invoke(view,args);
        T Find<T>(string name)=>(T)view.FindName(name);
        var list=Find<ListBox>("CharacterList");
        var tiles=Find<ItemsControl>("CharacterTiles");
        var picker=Find<ContentControl>("CharacterPicker");
        void Layout(double width)
        {
            view.Measure(new Size(width,620));view.Arrange(new Rect(0,0,width,620));view.UpdateLayout();
        }
        void Grid()
        {
            Call("PopulateCharacterGrid");
            picker.Measure(new Size(700,510));picker.Arrange(new Rect(picker.DesiredSize));picker.UpdateLayout();
        }
        int[] Ids(ItemsControl host)=>host.Items.Cast<CharacterCard>().Select(c=>c.Id).ToArray();
        Layout(992);Grid();
        Check(Ids(list).SequenceEqual([32,31,30]) && view.Range.CharacterId==32,"The strip starts with the most recent ranked fighters");
        Check(tiles.Items.Count==32 && tiles.ActualHeight<=440 && !Ids(tiles).Contains(33),"All 32 ranked characters fit in the avatar grid");
        var tile=(ContentPresenter)tiles.ItemContainerGenerator.ContainerFromIndex(31);
        var pick=(Button)tiles.ItemTemplate.FindName("PickCharacter",tile);
        pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(732);
        Check(Ids(list).SequenceEqual([32,1]) && view.Range.CharacterId==1 && requests==1,"Choosing a distant avatar keeps it visible at minimum width with one request");
        var state=view.CaptureState();
        void Pin(int id)
        {
            var card=tiles.Items.Cast<CharacterCard>().Single(c=>c.Id==id);
            Call("PinCharacter_Click",new Button {DataContext=card},new RoutedEventArgs());
        }
        for(var i=1;i<=10;i++) Pin(i);
        Layout(992);Grid();
        Check(Ids(list).SequenceEqual([10,9,1]) && Ids(tiles).Take(10).SequenceEqual(Enumerable.Range(1,10).Reverse()),
            "New pins lead and overflow retains the viewed fighter");
        void Drag(ItemsControl host,int from,int to,string markerName)
        {
            Point Center(int i)
            {
                var el=(FrameworkElement)host.ItemContainerGenerator.ContainerFromIndex(i);
                return el.TranslatePoint(new Point(el.ActualWidth/2,el.ActualHeight/2),host);
            }
            var marker=Find<Border>(markerName);
            var drag=Call("StartPinDrag",host,marker,Center(from)) ?? throw new Exception("Cannot start drag on "+markerName);
            typeof(ScoresView).GetField("_pinDrag",flags)!.SetValue(view,drag);
            Call("TrackPinDrag",drag,Center(to));
            Check(marker.Visibility==Visibility.Visible,"Reordering shows a placement marker on "+markerName);
            Call("EndPinDrag",drag,Center(to));
            Check(marker.Visibility==Visibility.Collapsed,"Ending the drag removes the marker");
        }
        Drag(list,1,0,"StripMarker");Layout(992);Grid();
        Check(Ids(list).SequenceEqual([9,10,1]),"Dragging in the strip moves the second pin to the front");
        Drag(tiles,0,8,"GridMarker");Layout(992);Grid();
        Check(Ids(tiles).Take(10).SequenceEqual([10,8,7,6,5,4,3,2,9,1]),"Grid dragging across rows preserves other pin positions");
        Pin(8);Grid();
        Check(Ids(tiles).Take(10).SequenceEqual([10,7,6,5,4,3,2,9,1,32]),"Removing a pin returns the fighter to chronological order");
        Check(requests==1 && view.CaptureState()==state,"Pin changes preserve the chart without data requests");
        var cold=new ScoresView();
        var restored=new Archive(store,new ProfileCache(root));restored.Load(owner);cold.Bind(restored);cold.Reload();
        Check(Ids((ListBox)cold.FindName("CharacterList")).SequenceEqual([10,7,6]),"A new view loads the saved pin order");
        archive.Load(other);view.ResetSelection();view.Reload();
        Check(Ids(list).SequenceEqual([2,1]) && list.Items.Cast<CharacterCard>().All(c=>!c.IsPinned),"Pins are local to each viewed player");
        return count;
    }
}
