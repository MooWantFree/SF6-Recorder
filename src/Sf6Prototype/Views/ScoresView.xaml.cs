using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Sf6Prototype;

public partial class ScoresView : UserControl
{
    private Archive? _archive;
    private bool _ready, _loading;
    private bool _useRankDefault = true;
    private Dictionary<string, Battle> _battles = [];
    public event Action<MatchListRow?>? SelectionChanged;
    public event Action? DataRequested;
    public MatchListRow? Selected { get; private set; }
    private List<ScorePoint> _ordered=[];
    private List<ChartPoint?> _series=[];
    private int _count=20, _start, _end;
    private string? _endReplay;
    public ScoreRange Range => new((CharacterList.SelectedItem as CharacterCard)?.Id,_count,
        Until:_endReplay!=null && _end>0 ? _ordered[_end-1].PlayedAt+1 : null);
    public ScoresViewState CaptureState() => new(Range.CharacterId,ScoreMetric.SelectedIndex==1,_count,Selected?.Battle.ReplayId)
        { UseRankDefault = _useRankDefault, EndReplay=_endReplay };
    public void SetLoading(bool loading) { _loading=loading; UpdateLoading(); }
    private void UpdateLoading()
    {
        LoadingState.Visibility=_loading ? Visibility.Visible : Visibility.Collapsed;
        Chart.Opacity=_loading ? 0.4 : 1;
        Chart.Visibility=_loading && Chart.Points.Count==0 ? Visibility.Hidden : Visibility.Visible;
    }
    public ScoresView()
    {
        InitializeComponent();
        Overview.RangeChanged+=Overview_Changed;
        Overview.SpeedChanged+=ShowDragSpeed;
        Overview.LostMouseCapture+=(_,_)=> SelectionChanged?.Invoke(Selected);
        Chart.RangeChanged+=Overview_Changed;
        Chart.PanEnded+=()=>SelectionChanged?.Invoke(Selected);
    }
    private void ShowDragSpeed(double? speed)
    {
        SpeedHint.Visibility=speed.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if(speed is not double rate) return;
        SpeedHint.Text=rate>=1 ? Strings.OverviewLiftHint :
            Localization.Format(Strings.OverviewFineSpeed,rate.ToString(rate<.01 ? "P1" : "P0",Localization.Culture));
    }
    public void Bind(Archive archive) => _archive = archive;
    public void RefreshLanguage() => Reload(CaptureState());
    public void ResetSelection()
    {
        _ready = false; Selected = null; CharacterList.SelectedIndex = -1;
        _useRankDefault = true;
        ScoreMetric.SelectedIndex=0;
        _count=20; _endReplay=null;
    }
    public void Reload(ScoresViewState? restore=null)
    {
        if (_archive is not { } a) return;
        _ready = false;
        var state=restore ?? CaptureState();
        if(restore!=null) Selected=null;
        var cards = a.All.Where(b => b.Category == "rank").GroupBy(b => b.CharacterId).OrderByDescending(g => g.Count()).Select(g => Card(a, g.ToList())).ToList();
        CharacterList.ItemsSource = cards;
        CharacterList.SelectedItem = cards.FirstOrDefault(c => c.Id == state.CharacterId) ?? cards.FirstOrDefault();
        var card = CharacterList.SelectedItem as CharacterCard;
        _useRankDefault = state.UseRankDefault || card?.Id != state.CharacterId;
        if (_useRankDefault) SelectRankMetric();
        else ScoreMetric.SelectedIndex = state.ShowMr ? 1 : 0;
        _count=state.Count;
        _endReplay=card?.Id==state.CharacterId ? state.EndReplay : null;
        _ready = true; Rebuild(state.SelectedReplay);
        if(restore!=null && CharacterList.SelectedItem!=null) CharacterList.ScrollIntoView(CharacterList.SelectedItem);
    }
    private static CharacterCard Card(Archive a, List<Battle> games)
    {
        var last = games.MaxBy(b => (b.PlayedAt, b.ReplayId))!;
        var point = a.Points.GetValueOrDefault(last.ReplayId);
        var lp = point?.LpAfter ?? last.Lp;
        var rating = last.Mr > 0 && (point?.MrAfter ?? last.Mr) is { } mr ? $"{mr:N0} MR" : ScoreDisplay.WithUnit(lp,"LP");
        var rank = new CharacterRank(last.CharacterId, last.Character, lp, last.Mr, last.LeagueRank, last.MasterLeague,last.MasterRatingRanking);
        if (a.Current is { } current && (current.FetchedAt.ToUnixTimeSeconds() >= last.PlayedAt || !rank.Ranked))
            rank = current.Characters.FirstOrDefault(c => c.CharacterId == last.CharacterId && c.Ranked) ?? rank;
        var wins = games.Count(b => b.Outcome == "胜"); var decided = games.Count(b => b.Outcome is "胜" or "负" or "平");
        var detail = string.Join(" · ", new[] { Localization.Format(Strings.MatchCount, games.Count), decided == 0 ? null : Localization.Format(Strings.WinRateRounded, 100d * wins / decided) }.OfType<string>());
        return new(last.CharacterId, a.Profiles.Names.Display(last.CharacterId,last.Character), a.Image(last.CharacterId, last.Character), rating, detail, rank);
    }
    private static DateTime Day(ScorePoint p) => DateTimeOffset.FromUnixTimeSeconds(p.PlayedAt).ToOffset(TimeSpan.FromHours(8)).Date;
    private void Rebuild(string? selectedReplay=null)
    {
        if (!_ready || _archive is not { } a) return;
        Chart.CancelGesture();
        var card = CharacterList.SelectedItem as CharacterCard;
        var showMr = ScoreMetric.SelectedIndex == 1;
        _battles = card == null ? [] : a.All.Where(b => b.Category == "rank" && b.CharacterId == card.Id).ToDictionary(b => b.ReplayId);
        _ordered=_battles.Keys.Select(id=>a.Points[id]).OrderBy(p=>p.PlayedAt).ThenBy(p=>p.ReplayId).ToList();
        _series=new(_ordered.Count);
        var previousSettled = false;
        foreach (var p in _ordered)
        {
            var b = _battles[p.ReplayId];
            var settled = (showMr ? p.MrAfter : p.LpAfter) != null;
            double? value = showMr ? p.MrAfter ?? (p.Mr > 0 ? p.Mr : null) : p.LpAfter ?? p.Lp;
            if (value == null || value<0) { _series.Add(null); previousSettled = false; continue; }
            var delta = showMr ? p.MrDelta : p.LpDelta;
            var change = delta == null ? Strings.SettlementUnknown : $"{delta:+0;−0;0}";
            var estimate = delta!=null && p.Estimated ? "\n"+ScoreDisplay.EstimateExplanation : "";
            _series.Add(new(p.ReplayId, p.Time[..16], value.Value, settled && previousSettled, settled, Kinds.Of(b.Outcome), $"{Localization.Outcome(b.Outcome)} {b.Score}  ·  {change}  ·  {b.Opponent}{estimate}")
                { MatchIndex=_series.Count });
            // A profile can settle this point without proving continuity to the next one.
            previousSettled = settled && !p.Estimated;
        }
        Overview.SetPoints(_series);
        OverviewPanel.Visibility=_ordered.Count>1 ? Visibility.Visible : Visibility.Collapsed;
        if(_ordered.Count>1)
        {
            OldestDate.Text=Day(_ordered[0]).ToString("d",Localization.Culture);
            NewestDate.Text=Day(_ordered[^1]).ToString("d",Localization.Culture);
        }
        Chart.Unit = showMr ? "MR" : "LP";
        Chart.EmptyText = card == null ? Strings.NoRankedRecords : showMr ? Strings.NoMrForMatches : Strings.NoScores;

        _end=_endReplay==null ? _ordered.Count : _ordered.FindIndex(p=>p.ReplayId==_endReplay)+1;
        if(_end==0) { _endReplay=null; _end=_ordered.Count; }
        _start=_count==0 ? 0 : Math.Max(0,_end-_count);
        DisplayWindow(selectedReplay);
    }
    private void DisplayWindow(string? selectedReplay=null)
    {
        var showMr=ScoreMetric.SelectedIndex==1;
        var n=_end-_start;
        var recent=_ordered.GetRange(_start,n);
        var chart=new List<ChartPoint>(n);
        for(var i=_start;i<_end;i++) if(_series[i] is { } point) chart.Add(point);
        if(chart.Count>0 && chart[0].Connect) chart[0]=chart[0] with {Connect=false};
        Overview.SetSelection(_start,_end);
        MatchPosition.Text=n==0 ? Localization.Format(Strings.MatchCount,0) :
            Localization.Format(Strings.ScorePosition,_start+1,_end,_ordered.Count,n);
        var last = recent.LastOrDefault();
        var current=showMr ? last?.MrAfter ?? (last?.Mr > 0 ? last.Mr : null) : last?.LpAfter ?? last?.Lp;
        CurrentScore.Text = ScoreDisplay.Value(current);
        CurrentScore.ToolTip = last?.Estimated==true && (showMr ? last.MrDelta : last.LpDelta)!=null ? ScoreDisplay.EstimateExplanation : null;
        CurrentScore.FontSize=current<0 ? 18 : 26;
        ScoreUnit.Text = current<0 ? "" : showMr ? "MR" : "LP";
        var difference = DateRanges.ScoreDifference(recent, showMr);
        ScoreChange.Text = difference?.ToString("+0;−0;0") ?? "—";
        ScoreChange.Foreground = (Brush)FindResource(difference > 0 ? "Win" : difference < 0 ? "Loss" : "Ink");
        var wins=0;var decided=0;
        foreach(var point in recent)
        {
            var result=_battles[point.ReplayId].Outcome;
            if(result=="胜") wins++;
            if(result is "胜" or "负" or "平") decided++;
        }
        ScoreWinRate.Text = decided == 0 ? "—" : $"{100d * wins / decided:F1}%";

        var keep = selectedReplay ?? Selected?.Battle.ReplayId;
        Chart.SetWindow(_start,n,_ordered.Count);
        Chart.Points = chart;
        Select(chart.FirstOrDefault(p => p.ReplayId == keep) ?? chart.LastOrDefault());
        UpdateLoading();
    }
    private void Select(ChartPoint? point)
    {
        Chart.SelectedReplay = point?.ReplayId;
        Selected = point != null && _battles.TryGetValue(point.ReplayId, out var b) ? _archive!.Row(b) : null;
        // Avoid rebuilding the opponent history for every pixel of a drag.
        if(!Overview.IsMouseCaptured && !Chart.IsPanning) SelectionChanged?.Invoke(Selected);
    }
    private void Chart_PointInvoked(object? sender, ChartPoint e) { Select(e); }
    private void SelectRankMetric() =>
        ScoreMetric.SelectedIndex = (CharacterList.SelectedItem as CharacterCard)?.Rank?.BadgeId is >= 36 ? 1 : 0;
    private void Character_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _ready = false;
        _useRankDefault = true;
        SelectRankMetric();
        _ready = true;
        Selected = null;
        _endReplay=null;
        Rebuild();
        DataRequested?.Invoke();
    }
    private void Metric_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _useRankDefault = false;
        Rebuild();
        DataRequested?.Invoke();
    }
    private void Overview_Changed(int start,int end)
    {
        _start=start; _end=end;
        _count=end-start==_ordered.Count ? 0 : end-start;
        _endReplay=end==_ordered.Count ? null : _ordered[end-1].ReplayId;
        DisplayWindow();
    }
}
