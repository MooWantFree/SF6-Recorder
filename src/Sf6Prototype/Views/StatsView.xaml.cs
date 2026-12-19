using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Sf6Prototype;

public partial class StatsView : UserControl
{
    private Archive _archive = null!;
    private PlayStats? _stats;
    private SeasonMatchups? _filtered;
    private bool _bindingFilters;
    private bool _busy;
    private string? _owner;
    private (int Act, MatchupMode Mode)? _pendingFilter;
    private Button _sortBy = null!;
    private bool _descending = true;
    private int? _fighter;
    private OfficialMatchups? _official;
    private bool _officialLoading;
    private bool _officialFailed;
    public event Action<DateOnly?,bool>? OfficialRequested;
    public event Action<Uri>? OfficialPageRequested;
    private sealed record Choice<T>(T Id, string Label);
    public event Func<int,MatchupMode,Task<SeasonMatchups?>>? MatchupsRequested;
    public event Func<Task>? CurrentStatsRequested;
    public event Action? ScopeChanged;
    public event Action? RetryRequested;
    public SeasonMatchups? FilteredMatchups => Sections.SelectedIndex == 0 ? _filtered : null;
    public DateTimeOffset? FetchedAt => FilteredMatchups?.FetchedAt ?? _stats?.FetchedAt;
    public void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        var section = Sections.SelectedIndex;
        var available = _stats != null;
        var loading = !available ? _busy : section == 0 && _pendingFilter != null;
        var ready = available && !loading;
        Empty.Visibility = Show(!available && !_busy);
        Body.Visibility = Show(available || loading);
        if (loading && section == 1)
            StatsLoading.Content = new { Drive = new TrendSection(Strings.StatsDrive), Super = new TrendSection(Strings.StatsSuper) };
        StatsLoading.Visibility = Show(loading);
        FilterLoading.Visibility = Show(section == 0 && !available);
        SeasonPicker.Visibility = ModePicker.Visibility = Show(section == 0 && available);
        SeasonPicker.IsEnabled = ModePicker.IsEnabled = !_busy && _pendingFilter == null;
        Scope.Visibility = Show(section != 0);
        Scope.Text = section == 1 ? Strings.StatsRecent : Strings.StatsCareer;
        Summary.Visibility = Show(ready && section != 1);
        Matchups.Visibility = Show(ready && section == 0);
        Trends.Visibility = Show(ready && section == 1);
        Columns.Visibility = Show(ready && section == 2);
        AutomationProperties.SetItemStatus(Sections, loading ? Strings.Loading : "");
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();

    public StatsView()
    {
        InitializeComponent();
        TableLayout.AlignHeader(FighterHeaderHost, Fighters);
        TableLayout.AlignHeader(RivalHeaderHost, RivalScroll);
        SeasonPicker.DropDownOpened += SeasonPickerOpened;
        Reference.Changed += retry => UpdateReference(retry, resetScroll:false);
        Reference.OfficialLink.Click += (_, _) => OfficialPageRequested?.Invoke(BucklerClient.MatchupPage(Localization.Culture.Name));
    }

    private void SeasonPickerOpened(object? sender, EventArgs e)
    {
        // WPF can scroll the first option partly offscreen when it focuses the current ACT.
        Dispatcher.BeginInvoke(() =>
        {
            if (SeasonPicker.IsDropDownOpen && SeasonPicker.SelectedIndex <= 1 &&
                SeasonPicker.Template.FindName("PART_Popup", SeasonPicker) is Popup { Child: { } child })
                TableLayout.FindViewer(child)?.ScrollToTop();
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    internal async Task CaptureSectionsAsync()
    {
        if (!App.Capture) return;
        if (_stats == null) SetBusy(true);
        if (SeasonPicker.IsVisible && SeasonPicker.Template.FindName("PART_Popup", SeasonPicker) is Popup popup)
        {
            SeasonPicker.IsDropDownOpen = true;
            await Task.Delay(250);
            if (VisualTreeHelper.GetParent(popup.Child) is FrameworkElement surface)
                UiCapture.SaveLater(surface, "ui-stats-seasons.png");
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SeasonPicker.IsDropDownOpen = false;
        }
        if (_stats != null && Reference.IsVisible)
        {
            await Reference.CapturePickersAsync();
            Reference.Select(_official?.Month, ReferenceTier == 8 ? 7 : 8);
            UiCapture.SaveLater(this, "ui-stats-manual.png");
            await Task.Delay(250);
            Reference.Select(null, null);
        }
        var previous = _stats?.AvailableSeasons.FirstOrDefault(id => id != _stats.Act &&
            _archive.Profiles.Matchups(_stats.Owner, id) != null, -1) ?? -1;
        if (previous >= 0 && _stats != null)
        {
            SeasonPicker.SelectedValue = previous;
            ByRate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiCapture.SaveLater(this, "ui-stats-season.png");
            await Task.Delay(250);
            SeasonPicker.SelectedValue = _stats.Act;
            ByMatches.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        foreach (var index in _stats == null ? new[] { 0, 1, 2 } : new[] { 1, 2 })
        {
            Sections.SelectedIndex = index;
            UiCapture.SaveLater(this, _stats == null ? $"ui-skeleton-{index}.png" : $"ui-stats-{index}.png");
            // Let the queued ContextIdle capture run before selecting the next section.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);
        }
        Sections.SelectedIndex = 0;
        if (_stats == null) SetBusy(false);
    }

    public void Reload(Archive archive)
    {
        _archive = archive;
        var stats = archive.Profiles.Stats(archive.Owner);
        if (_owner != archive.Owner)
        {
            _owner = archive.Owner;
            _pendingFilter = null;
            _stats = null;
            _fighter = null;
            _filtered = null;
            _sortBy = ByMatches;
            _descending = true;
            Sections.SelectedIndex = 0;
        }
        _stats = stats;
        if (stats == null || (_filtered != null && !stats.MatchupSeasons.Contains(_filtered.Act))) _filtered = null;
        UpdateVisibility();
        if (stats != null)
        {
            _bindingFilters = true;
            try
            {
                SeasonPicker.ItemsSource = stats.MatchupSeasons.Select(id => new Choice<int>(id,
                    id == SeasonMatchups.AllSeasons ? Strings.StatsAllSeasons :
                    Localization.Format(id == stats.Act ? Strings.CurrentSeason : Strings.SeasonNumber, id))).ToArray();
                ModePicker.ItemsSource = new Choice<MatchupMode>[] {
                    new(MatchupMode.All, Strings.StatsModes), new(MatchupMode.Ranked, Strings.RankedMatch),
                    new(MatchupMode.Casual, Strings.CasualMatch), new(MatchupMode.CustomRoom, Strings.CustomRoom),
                    new(MatchupMode.BattleHub, Strings.BattleHub) };
                RestoreFilters();
            }
            finally { _bindingFilters = false; }
        }
        DisplaySection();
    }

    private void RestoreFilters()
    {
        SeasonPicker.SelectedValue = _pendingFilter?.Act ?? _filtered?.Act ?? _stats?.Act;
        ModePicker.SelectedValue = _pendingFilter?.Mode ?? _filtered?.Mode ?? MatchupMode.All;
    }

    private async void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bindingFilters || _stats == null || SeasonPicker.SelectedValue is not int act ||
            ModePicker.SelectedValue is not MatchupMode mode ||
            (act == (_filtered?.Act ?? _stats.Act) && mode == (_filtered?.Mode ?? MatchupMode.All))) return;
        await SelectMatchupsAsync(act, mode);
    }

    // Check only the visible selection. The cache stays readable until its replacement succeeds.
    public Task RefreshStaleAsync()
    {
        if (App.Capture || _busy || _pendingFilter != null || _stats is not { } stats) return Task.CompletedTask;
        var selection = FilteredMatchups;
        if (!_archive.Store.MatchupsNeedRefresh(selection ?? stats.Current, stats.Act)) return Task.CompletedTask;
        return selection == null ? CurrentStatsRequested?.Invoke() ?? Task.CompletedTask :
            SelectMatchupsAsync(selection.Act, selection.Mode, refresh:true);
    }

    public async Task SelectMatchupsAsync(int act, MatchupMode mode, bool refresh = false)
    {
        if (_pendingFilter != null || _stats is not { } stats || !stats.MatchupSeasons.Contains(act)) return;
        var fromCache = !refresh;
        try
        {
            if (act == stats.Act && mode == MatchupMode.All) _filtered = null;
            else
            {
                var data = refresh ? null : _archive.Profiles.Matchups(stats.Owner, act, mode);
                if (data == null && MatchupsRequested != null && !App.Capture)
                {
                    fromCache = false;
                    // An explicit refresh keeps the current result readable. Only a new filter needs placeholders.
                    if (!refresh)
                    {
                        _pendingFilter = (act, mode);
                        UpdateVisibility();
                    }
                    data = await MatchupsRequested(act, mode);
                }
                if (data == null || data.Owner != _stats?.Owner || data.Act != act || data.Mode != mode || _stats.Act != stats.Act) return;
                _filtered = data;
            }
            DisplaySection();
            ScopeChanged?.Invoke();
        }
        finally
        {
            _pendingFilter = null;
            UpdateVisibility();
            // A failed or cancelled request keeps the previous selection and its data together.
            _bindingFilters = true;
            try { RestoreFilters(); }
            finally { _bindingFilters = false; }
        }
        if (fromCache) await RefreshStaleAsync();
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static GridLength Star(double fraction) => new(Math.Clamp(fraction, 0, 1), GridUnitType.Star);
    private sealed record Metric(string Name, string Value, double? Fraction = null, ImageSource? Image = null, string? Detail = null)
    {
        public Visibility Portrait => Show(Image != null);
        public Visibility Bar => Show(Fraction.HasValue);
        public GridLength Filled => Star(Fraction ?? 0);
        public GridLength Remaining => Star(1 - (Fraction ?? 0));
    }
    private sealed record Group(string Title, params Metric[] Rows);
    private sealed record TrendColumn(GaugeRing Chart, params TrendGroup[] Groups);
    private record TrendSection(string Title)
    {
        // Keep the complete CFN heading while giving the repeated sample period less visual weight.
        private int PeriodStart => Title.IndexOfAny(['：', '(']);
        public string Subject => PeriodStart < 0 ? Title : Title[..PeriodStart];
        public string Period => PeriodStart < 0 ? "" : Title[PeriodStart..];
    }
    private sealed record TrendGroup(string Title, Metric[] Rows, Metric[]? Opponent = null) : TrendSection(Title)
    {
        public Visibility Compare => Show(Opponent != null);
        public bool SideBySide { get; init; }
        public IEnumerable<Metric[]> Lines => Rows.Select((row, i) => Opponent == null ? new[] { row } : [row, Opponent[i]]);
    }
    private sealed record GaugeRing(string Title, Slice[] Slices, Slice? Peak) : TrendSection(Title)
    {
        public Visibility EmptyOutline => Show(Slices.All(s => s.Shape == null));
    }
    private sealed record Slice(string Name, string Value, Brush Color, Geometry? Shape)
    {
        public string Detail => $"{Name}  {Value}";
    }
    private sealed record Fighter(CharacterRecord Data, string Name, ImageSource? Image, CharacterRank? Rank, Brush Color, OfficialRate? Official)
    {
        public Visibility Portrait => Show(Data.Id != PlayStats.All);
        public Visibility Aggregate => Show(Data.Id == PlayStats.All);
        public string RankLabel => Data.Id == PlayStats.All ? "" : Rank?.RankName ?? ScoreDisplay.NewChallenger;
        public string RankScores => Rank == null ? "" :
            (Rank.Lp >= 0 ? $"  {Rank.LpText} LP" : "") + (Rank.Mr > 0 ? $"  ·  {Rank.MrText} MR" : "");
        public string Matches => Data.Matches.ToString("N0");
        // Subtract the displayed rates so the difference agrees with both columns.
        private decimal? WinPercent => Data.Matches > 0 ? decimal.Round(100m * Data.Wins / Data.Matches, 2) : null;
        public string Rate => WinPercent is decimal rate ? $"{rate:F2}%" : "—";
        public string OfficialText => Official == null ? "—" : $"{Official.BasisPoints / 100m:F2}%" + (Official.SmallSample ? "*" : "");
        public string? OfficialHint => Official?.SmallSample == true ? Strings.StatsSmallSample : null;
        public decimal? Difference => WinPercent - Official?.BasisPoints / 100m;
        public int DifferenceSign => Math.Sign(Difference ?? 0);
        public string DifferenceText => Difference is decimal points ? $"{points:+0.00;-0.00;0.00}%" : "—";
        public string Record => Localization.Format(Strings.MatchCount, Matches);
        public string AccessibleName => $"{Name}  {Record}  {Rate}  {RankLabel}{RankScores}";
        public GridLength Filled => Star(Data.Rate ?? 0);
        public GridLength Remaining => Star(1 - (Data.Rate ?? 0));
    }

    private static string Percent(double? value) => value is double v ? $"{v * 100:F2}%" : "—";
    private Fighter Row(CharacterRecord record, CharacterRank? rank = null, OfficialRate? official = null)
    {
        var all = record.Id == PlayStats.All;
        var name = all ? Strings.AllCharacters : _archive.Profiles.Names.Display(record.Id, record.Name);
        var color = record.Rate switch { > 0.5 => "Win", < 0.5 => "Loss", _ => "Ink2" };
        return new(record, name, all ? null : _archive.Image(record.Id, record.Name), rank, (Brush)FindResource(color), official);
    }

    private async void SectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        UpdateVisibility();
        DisplaySection();
        if (_stats != null) ScopeChanged?.Invoke();
        if (Sections.SelectedIndex == 0) await RefreshStaleAsync();
    }
    private CharacterRank? CurrentRank(int fighter) =>
        fighter != PlayStats.All && _stats != null && (_filtered == null || (_filtered.Act == _stats.Act && _filtered.Mode is MatchupMode.All or MatchupMode.Ranked))
            ? _stats.Ranks.FirstOrDefault(rank => rank.CharacterId == fighter && rank.Ranked) : null;

    private void DisplaySection()
    {
        if (_stats is not { } stats) return;
        if (Sections.SelectedIndex == 1) { ShowTrends(stats); return; }
        if (Sections.SelectedIndex == 2) { ShowLifetime(stats); return; }
        var matches = _filtered ?? stats.Current;
        Summary.ItemsSource = new Metric[] {
            new(Strings.StatsGames, matches.Overall.Matches.ToString("N0")),
            new(Strings.StatsRate, Percent(matches.Overall.Rate)),
            new(Strings.StatsUsed, matches.Characters.Length.ToString("N0")) };
        var rows = matches.Characters.Select(r => Row(r, CurrentRank(r.Id))).ToList();
        var preferred = rows.FirstOrDefault();
        rows.Insert(0, Row(matches.Overall));
        // WPF can retain a value-equal selection while labels or rival results change.
        Fighters.SelectedItem = null;
        Fighters.ItemsSource = rows;
        Fighters.SelectedItem = rows.FirstOrDefault(r => r.Data.Id == _fighter) ?? preferred ?? rows[0];
    }
    private void FighterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Fighters.SelectedItem is not Fighter fighter) return;
        _fighter = fighter.Data.Id;
        RivalTitle.Text = Localization.Format(Strings.StatsVs, fighter.Name);
        UpdateReference(retry:false, resetScroll:true);
    }
    private int? ReferenceTier => _fighter is int id && id != PlayStats.All
        ? Reference.Tier ?? CurrentRank(id)?.MatchupTier() : null;

    private void UpdateReference(bool retry, bool resetScroll)
    {
        if (ReferenceTier != null) OfficialRequested?.Invoke(Reference.Month, retry);
        ShowRivals(resetScroll);
    }
    public void SetOfficial(OfficialMatchups? chart, bool loading, bool failed = false)
    {
        if (_official == chart && _officialLoading == loading && _officialFailed == failed) return;
        _official = chart;
        _officialLoading = loading;
        _officialFailed = failed;
        if (Sections.SelectedIndex == 0) ShowRivals(resetScroll:false);
    }
    private void SortClicked(object sender, RoutedEventArgs e)
    {
        _descending = sender != _sortBy || !_descending;
        _sortBy = (Button)sender;
        ShowRivals();
    }
    private void ShowRivals(bool resetScroll = true)
    {
        if (_stats == null || _fighter == null) return;
        var tier = ReferenceTier;
        var chart = Reference.Month == null || Reference.Month == _official?.Month ? _official : null;
        Reference.Visibility = Show(_fighter != PlayStats.All);
        Reference.Update(tier == null ? null : chart?.Month, tier, _officialLoading, _officialFailed);
        ByOfficial.ToolTip = tier == null ? Strings.StatsOfficialScope : Strings.StatsOfficialHint;
        foreach (var header in new[] { ByMatches, ByRate, ByOfficial, ByDifference })
        {
            header.Tag = header != _sortBy ? null : _descending ? "↓" : "↑";
            AutomationProperties.SetItemStatus(header, header != _sortBy ? "" :
                _descending ? Strings.StatsDescending : Strings.StatsAscending);
        }
        var rows = (_filtered?.Rivals ?? _stats.Rivals).GetValueOrDefault(_fighter.Value) ?? [];
        var fighters = rows.Select(r => Row(r, official: tier is int group ? chart?.Find(group, _fighter.Value, r.Id) : null));
        double? Key(Fighter row) => _sortBy == ByDifference ? (double?)row.Difference :
            _sortBy == ByOfficial ? row.Official?.BasisPoints : _sortBy == ByRate ? row.Data.Rate : row.Data.Matches;
        var sorted = fighters.OrderBy(row => Key(row) == null);
        Rivals.ItemsSource = (_descending ? sorted.ThenByDescending(Key) : sorted.ThenBy(Key)).ToArray();
        NoRivals.Visibility = Show(Rivals.Items.Count == 0);
        if (resetScroll) RivalScroll.ScrollToTop();
    }

    private void TrendsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep both legends and the eight rows below the Drive chart visible together.
        var height = e.NewSize.Height - (sender == StatsLoading ? Trends.Margin.Top : 0);
        var extra = Math.Clamp(height - 580, 0, 160);
        var resources = ((FrameworkElement)sender).Resources;
        resources["GaugeDiameter"] = 164 + extra * .4;
        var padding = 2 + Math.Floor(extra / 32);
        if (sender == StatsLoading)
        {
            // Reserve the height of seven legend rows, even when the gauge itself is shorter.
            resources["LegendHeight"] = 7 * (19 + padding * 2) + 2;
            return;
        }
        resources["LegendPadding"] = new Thickness(9, padding, 9, padding);
        resources["TrendPadding"] = new Thickness(0, padding, 0, padding);
        resources["GroupSpacing"] = new Thickness(0, 9 + Math.Floor(extra / 24), 0, 0);
    }

    // CFN draws 30-unit strokes at radius 130 on a 300 × 300 canvas, clockwise from noon.
    private static Geometry? GaugeArc(double start, double fraction)
    {
        if (fraction <= 0) return null;
        if (fraction >= 1) return new EllipseGeometry(new Point(150, 150), 130, 130);
        static Point Rim(double turn) => new(150 + 130 * Math.Sin(Math.Tau * turn), 150 - 130 * Math.Cos(Math.Tau * turn));
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            ctx.BeginFigure(Rim(start), false, false);
            ctx.ArcTo(Rim(start + fraction), new Size(130, 130), 0, fraction > .5, SweepDirection.Clockwise, true, false);
        }
        path.Freeze();
        return path;
    }

    private GaugeRing Distribution(PlayStats stats, string title, params (string Name, string Key, string Color)[] parts)
    {
        var rates = parts.Select(p => stats.Metrics.TryGetValue("gauge_rate_" + p.Key, out var value) && value is >= 0 and <= 1
            ? (double?)value : null).ToArray();
        // CFN rounds each share independently. Close rounding gaps without inflating incomplete data.
        var total = rates.Sum() ?? 0;
        var scale = total >= .999 ? total : 1;
        var start = 0d;
        var slices = new Slice[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var fraction = (rates[i] ?? 0) / scale;
            slices[i] = new(parts[i].Name, Percent(rates[i]), (Brush)FindResource(parts[i].Color), GaugeArc(start, fraction));
            start += fraction;
        }
        var peak = total > 0 ? slices[Array.IndexOf(rates, rates.Max())] : null;
        return new(title, slices, peak);
    }

    private void ShowTrends(PlayStats stats)
    {
        Metric Average(string name, string key, bool seconds = false)
        {
            if (!stats.Metrics.TryGetValue(key, out var value)) return new(name, "—");
            // CFN selects the plural unit above 0.1 for both counts and seconds.
            var unit = seconds ? (value > .1 ? Strings.StatsSeconds : Strings.StatsSecond)
                               : (value > .1 ? Strings.StatsTimes : Strings.StatsTime);
            return new(name, Localization.Format(unit, value));
        }
        Trends.ItemsSource = new TrendColumn[] {
            new(Distribution(stats, Strings.StatsDrive,
                (Strings.StatsParry,"drive_guard","GaugePink"), (Strings.StatsImpact,"drive_impact","GaugeRose"),
                (Strings.StatsOverdrive,"drive_arts","GaugeBerry"), (Strings.StatsRush,"drive_rush_from_parry","GaugeBlue"),
                (Strings.StatsCancel,"drive_rush_from_cancel","GaugeSky"), (Strings.StatsReversal,"drive_reversal","GaugeGreen"),
                (Strings.StatsDamage,"drive_other","GaugeGray")),
             new(Strings.StatsReversalHeader, [Average(Strings.StatsUses,"drive_reversal")]),
             new(Strings.StatsParryHeader, [
                Average(Strings.StatsParrySuccess,"drive_parry"), Average(Strings.StatsThrowParry,"throw_drive_parry"),
                Average(Strings.StatsThrownParry,"received_throw_drive_parry"), Average(Strings.StatsPerfect,"just_parry")]),
             new(Strings.StatsImpactHeader, [
                Average(Strings.StatsImpactCount,"drive_impact"), Average(Strings.StatsCounter,"punish_counter"),
                Average(Strings.StatsImpactReturn,"drive_impact_to_drive_impact")], [
                Average(Strings.StatsReceived,"received_drive_impact"), Average(Strings.StatsCountered,"received_punish_counter"),
                Average(Strings.StatsImpactTaken,"received_drive_impact_to_drive_impact")])),
            new(Distribution(stats, Strings.StatsSuper, (Strings.StatsSuperLv1,"sa_lv1","GaugePink"), (Strings.StatsSuperLv2,"sa_lv2","GaugeRose"),
                (Strings.StatsSuperLv3,"sa_lv3","GaugeBerry"), (Strings.StatsCriticalArt,"ca","GaugeBlue")),
             new(Strings.StatsStuns, [Average(Strings.StatsStun,"stun"), Average(Strings.StatsStunned,"received_stun")]),
             new(Strings.StatsThrows, [Average(Strings.StatsThrowCount,"throw_count"), Average(Strings.StatsThrown,"received_throw_count"),
                Average(Strings.StatsTech,"throw_tech")]),
             new(Strings.StatsWall, [Average(Strings.StatsCorner,"corner_time",true), Average(Strings.StatsCornered,"cornered_time",true)])
                { SideBySide = true })
        };
    }

    private static string Duration(long seconds) => seconds >= 3600
        ? Localization.Format(Strings.StatsDuration, seconds / 3600, seconds / 60 % 60)
        : Localization.Format(Strings.StatsShortTime, seconds / 60, seconds % 60);
    private void ShowLifetime(PlayStats stats)
    {
        Metric Total(string name, string key) => new(name, stats.Metrics.TryGetValue(key, out var v) ? v.ToString("N0") : "—");
        var times = new[] { "", Strings.StatsTour, Strings.RankedMatch, Strings.CasualMatch, Strings.CustomRoom,
            Strings.BattleHub, Strings.StatsOffline, Strings.StatsArcade, Strings.StatsTraining, Strings.StatsExtreme, Strings.StatsAvatar };
        var seconds = stats.Seconds.Values.Sum(s => (long)s);
        var modes = new[] { "rank_match_play_count", "casual_match_play_count", "custom_room_match_play_count", "battle_hub_match_play_count" };
        var matches = modes.All(stats.Metrics.ContainsKey) ? modes.Sum(key => stats.Metrics[key]).ToString("N0") : "—";
        Summary.ItemsSource = new Metric[] {
            new(Strings.StatsLifetimeGames, matches), new(Strings.StatsPlayTime, stats.Seconds.Count == 0 ? "—" : Duration(seconds)),
            Total(Strings.StatsPoints, "total_all_character_play_point"), new(Strings.StatsCheers, stats.Likes?.ToString("N0") ?? "—") };
        var points = stats.Points.Select(p => new Metric(_archive.Profiles.Names.Display(p.Id,p.Name), p.Total.ToString("N0"),
            Image:_archive.Image(p.Id,p.Name), Detail:$"{Strings.StatsGround}  {p.Ground:N0}\n{Strings.BattleHub}  {p.Hub:N0}\n{Strings.StatsTour}  {p.Tour:N0}"));
        Columns.ItemsSource = new Group[][] {
            [new(Strings.StatsPlayTime, stats.Seconds.Where(p => p.Key > 0 && p.Key < times.Length && p.Value > 0)
                .OrderByDescending(p => p.Value).Select(p => new Metric(times[p.Key], Duration(p.Value), (double)p.Value / seconds)).ToArray())],
            [new(Strings.StatsPoints, points.ToArray())],
            [new(Strings.StatsLifetimeGames, modes.Select((key,i) => Total(BattleCategory.All[i].Name, key)).ToArray()),
             new(Strings.StatsCheers, new Metric(Strings.StatsPlayerLikes, stats.PlayerLikes?.ToString("N0") ?? "—"),
                new Metric(Strings.StatsBattleLikes, stats.BattleLikes?.ToString("N0") ?? "—")),
             new(Strings.StatsAchievements, Total(Strings.StatsChallenges,"target_clear_count"),
                new Metric(Strings.StatsAiRank, string.IsNullOrWhiteSpace(stats.AiRank) ? "—" : stats.AiRank),
                Total(Strings.StatsAiWins,"rival_ai_achieved_challenge_count"))]
        };
    }
}
