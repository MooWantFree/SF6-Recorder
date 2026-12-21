using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Sf6Prototype;

public partial class ScoresView
{
    private List<CharacterCard> _characters=[];
    private List<int> _pins=[];
    private string? _pinOwner;
    private int _slotCount=3;
    public event Action<string>? Notice;

    private void LoadCharacters(Archive archive,int? selected)
    {
        CancelPinDrag();
        if(_pinOwner!=archive.Owner)
        {
            CharacterPopup.IsOpen=false;
            _pinOwner=archive.Owner;
            _pins=archive.Profiles.TrendPins(archive.Owner);
        }
        _characters=archive.All.Where(b=>b.Category=="rank").GroupBy(b=>b.CharacterId)
            .Select(g=>Card(archive,g.ToList())).ToList();
        CharacterHeader.Visibility=_characters.Count>0 ? Visibility.Visible : Visibility.Collapsed;
        SortCharacters(selected);
    }

    private void SortCharacters(int? selected)
    {
        _characters=_characters.Select(c=>c with { IsPinned=_pins.Contains(c.Id) })
            .OrderBy(c=>c.IsPinned ? _pins.IndexOf(c.Id) : int.MaxValue)
            .ThenByDescending(c=>c.LastPlayed).ThenBy(c=>c.Id).ToList();
        CharacterTotal.Text=_characters.Count.ToString(Localization.Culture);
        ShowCharacterStrip(selected);
        if(CharacterPopup.IsOpen) PopulateCharacterGrid();
    }

    private void CharacterSlots_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        var count=Math.Max(1,(int)(e.NewSize.Width/265));
        if(count==_slotCount) return;
        _slotCount=count;
        ShowCharacterStrip(Range.CharacterId);
    }

    private void ShowCharacterStrip(int? id)
    {
        var selected=_characters.FirstOrDefault(c=>c.Id==id) ?? _characters.FirstOrDefault();
        var visible=_characters.Take(_slotCount).ToList();
        // Keep an off-screen selection in the last slot without changing its saved order.
        if(selected!=null && !visible.Contains(selected)) visible[^1]=selected;
        var ready=_ready;
        _ready=false;
        CharacterList.MaxWidth=visible.Count*304;
        if(!CharacterList.Items.Cast<CharacterCard>().SequenceEqual(visible)) CharacterList.ItemsSource=visible;
        CharacterList.SelectedItem=selected;
        _ready=ready;
    }

    private void PinCharacter_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {DataContext:CharacterCard card}) return;
        var next=new List<int>(_pins);
        if(!next.Remove(card.Id)) next.Insert(0,card.Id);
        SavePins(next);
    }
    private void SavePins(List<int> next)
    {
        if(_archive is not { } archive || _pinOwner!=archive.Owner || !new PlayerIdentity(archive.Owner,"").IsValid) return;
        try { archive.Profiles.SaveTrendPins(archive.Owner,next); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Write("scores","save_trend_pins",ex);
            CharacterPopup.IsOpen=false;
            Notice?.Invoke(Strings.CharacterPinSaveFailed);
            return;
        }
        _pins=next;
        SortCharacters(Range.CharacterId);
    }

    private void PopulateCharacterGrid()
    {
        var id=Range.CharacterId;
        CharacterTiles.ItemsSource=_characters.Select(c=>c with { IsCurrent=c.Id==id }).ToList();
        CharacterTiles.Width=Math.Min(8,_characters.Count)*80;
        CharacterPopup.HorizontalOffset=CharacterHeader.ActualWidth-CharacterTiles.Width-28;
    }
    private void AllCharacters_Checked(object sender,RoutedEventArgs e)
    {
        PopulateCharacterGrid();
        CharacterPopup.IsOpen=true;
    }
    private void CharacterPopup_Opened(object? sender,EventArgs e)
    {
        CharacterTiles.UpdateLayout();
        var index=_characters.FindIndex(c=>c.Id==Range.CharacterId);
        if(index>=0 && CharacterTiles.ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter item)
        {
            item.ApplyTemplate();
            (CharacterTiles.ItemTemplate.FindName("PickCharacter",item) as Button)?.Focus();
        }
    }
    private void CharacterPopup_Closed(object? sender,EventArgs e)
    {
        CancelPinDrag();
        AllCharacters.IsChecked=false;
    }
    private void CharacterPopup_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape) return;
        CharacterPopup.IsOpen=false;
        AllCharacters.Focus();
        e.Handled=true;
    }
    private void PickCharacter_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {DataContext:CharacterCard card}) return;
        ChooseCharacter(card);
    }
    private void ChooseCharacter(CharacterCard card)
    {
        CharacterPopup.IsOpen=false;
        if(card.Id!=Range.CharacterId) SwitchCharacter(card);
        AllCharacters.Focus();
    }
}
