using System.Windows;
using System.Windows.Controls;

namespace Sf6Prototype;

// Headers, rows and loading placeholders share the same columns, regardless of the length of a rank or name.
public sealed class FighterTableGrid : Grid
{
    public FighterTableGrid()
    {
        ColumnDefinitions.Add(new() { Width = new GridLength(40) });
        ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
    }
}

public sealed class RivalTableGrid : Grid
{
    public RivalTableGrid()
    {
        ColumnDefinitions.Add(new() { Width = new GridLength(32) });
        ColumnDefinitions.Add(new() { Width = new GridLength(136) });
        ColumnDefinitions.Add(new() { Width = new GridLength(84) });
        ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(108) });
        ColumnDefinitions.Add(new() { Width = new GridLength(96) });
    }
}
