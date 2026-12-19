using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Sf6Prototype;

public partial class MatchupReference : UserControl
{
    private sealed record MonthChoice(DateOnly Month, string Label, bool Available, string? Selected);
    private sealed record TierChoice(int Tier, string Name, ImageSource? Badge, Brush Color, string? Selected);
    private DateOnly _latest;
    private int _year;
    public DateOnly? Month { get; private set; }
    public int? Tier { get; private set; }
    public event Action<bool>? Changed;

    public MatchupReference()
    {
        InitializeComponent();
        MonthButton.Checked += (_, _) =>
        {
            _latest = OfficialMatchups.LatestMonth(DateTimeOffset.UtcNow);
            _year = (Month ?? _latest).Year;
            ShowMonths();
        };
        TierButton.Checked += (_, _) =>
        {
            AutoTier.Tag = Selected(Tier == null);
            Tiers.ItemsSource = Enumerable.Range(1,8).Select(i => new TierChoice(i, CharacterRank.TierName(i),
                RankAssets.TierImage(i), TierColor(i), Selected(Tier == i))).ToArray();
        };
    }

    private static string? Selected(bool selected) => selected ? "True" : null;
    private Brush TierColor(int tier) => (Brush)FindResource("Rank" + CharacterRank.TierName(tier));

    internal void Update(DateOnly? displayedMonth, int? tier, bool loading, bool failed)
    {
        var date = Month ?? displayedMonth ?? OfficialMatchups.LatestMonth(DateTimeOffset.UtcNow);
        MonthLabel.Text = date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        MonthLabel.Foreground = (Brush)FindResource(Month.HasValue ? "AccentText" : "Ink");
        TierLabel.Text = tier is int id ? CharacterRank.TierName(id) : Strings.StatsSelectTier;
        TierLabel.Foreground = tier.HasValue ? TierColor(tier.Value) : (Brush)FindResource("Ink2");
        AutomationProperties.SetName(MonthButton, $"{Strings.StatsReferenceMonth}  {MonthLabel.Text}");
        AutomationProperties.SetName(TierButton, $"{Strings.StatsReferenceTier}  {TierLabel.Text}");
        Reset.Visibility = Month != null || Tier != null ? Visibility.Visible : Visibility.Collapsed;
        Loading.Visibility = loading && tier != null ? Visibility.Visible : Visibility.Collapsed;
        Retry.Visibility = failed && tier != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMonths()
    {
        AutoMonth.Tag = Selected(Month == null);
        Earlier.IsEnabled = _year > OfficialMatchups.FirstMonth.Year;
        Later.IsEnabled = _year < _latest.Year;
        YearLabel.Text = _year.ToString(CultureInfo.InvariantCulture);
        Months.ItemsSource = Enumerable.Range(1,12).Select(i =>
        {
            var date = new DateOnly(_year, i, 1);
            return new MonthChoice(date, Localization.Culture.DateTimeFormat.GetAbbreviatedMonthName(i),
                date >= OfficialMatchups.FirstMonth && date <= _latest, Selected(date == Month));
        }).ToArray();
    }

    private void Year_Click(object sender, RoutedEventArgs e)
    {
        _year = Math.Clamp(_year + (sender == Earlier ? -1 : 1), OfficialMatchups.FirstMonth.Year, _latest.Year);
        ShowMonths();
    }

    private void Month_Click(object sender, RoutedEventArgs e)
    {
        var option = ((Button)sender).DataContext as MonthChoice;
        if (option is { Available:false }) return;
        MonthButton.IsChecked = false;
        MonthButton.Focus();
        Select(option?.Month, Tier);
    }

    private void Tier_Click(object sender, RoutedEventArgs e)
    {
        var option = ((Button)sender).DataContext as TierChoice;
        TierButton.IsChecked = false;
        TierButton.Focus();
        Select(Month, option?.Tier);
    }

    public void Select(DateOnly? month, int? tier)
    {
        if (tier is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(tier));
        if (month is { } date && (date.Day != 1 || date < OfficialMatchups.FirstMonth || date > OfficialMatchups.LatestMonth(DateTimeOffset.UtcNow)))
            throw new ArgumentOutOfRangeException(nameof(month));
        Month = month;
        Tier = tier;
        Changed?.Invoke(false);
    }
    private void Reset_Click(object sender, RoutedEventArgs e) => Select(null, null);
    private void Retry_Click(object sender, RoutedEventArgs e) => Changed?.Invoke(true);

    internal async Task CapturePickersAsync()
    {
        foreach (var toggle in new[] { MonthButton, TierButton })
        {
            toggle.IsChecked = true;
            await Task.Delay(300);
            toggle.IsChecked = false;
        }
    }

    private void PickerOpened(object sender, EventArgs e)
    {
        var popup = (Popup)sender;
        var panel = (FrameworkElement)popup.Child;
        panel.UpdateLayout();
        popup.HorizontalOffset = ((FrameworkElement)popup.PlacementTarget).ActualWidth - panel.ActualWidth - panel.Margin.Left;
        (popup == MonthPopup ? AutoMonth : AutoTier).Focus();
        if (App.Capture && VisualTreeHelper.GetParent(panel) is FrameworkElement surface)
            UiCapture.SaveLater(surface, popup == MonthPopup ? "ui-reference-month.png" : "ui-reference-tier.png");
    }

    private void PickerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        var toggle = MonthPopup.IsOpen ? MonthButton : TierButton;
        toggle.IsChecked = false;
        toggle.Focus();
        e.Handled = true;
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) MonthButton.IsChecked = TierButton.IsChecked = false;
    }
}
