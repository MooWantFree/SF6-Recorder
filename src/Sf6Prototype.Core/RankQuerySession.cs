using System.Net.Http;

namespace Sf6Prototype;

public interface IRankSource
{
    Task<string> FetchPlayAsync(string owner, CancellationToken token);
    Task<string> FetchSeasonRanksAsync(string owner, int season, bool peakMr, CancellationToken token);
}

public readonly record struct RankQuery(int Season, bool PeakMr = false)
{
    public bool HighestLp => Season == -1 && !PeakMr;
    public void Validate()
    {
        if (Season < -1 || PeakMr && Season <= 0) throw new ArgumentException(Strings.InvalidSeasonFilter);
    }
}

public sealed record RankQueryResult(IReadOnlyList<CharacterRank> Characters, DateTimeOffset FetchedAt);

public sealed class RankQuerySession(IRankSource source, string owner, RankHistoryCache? cache = null, BattleStore? battles = null)
{
    private readonly Dictionary<RankQuery, RankQueryResult> _results = [];
    public OpponentProfile? Profile { get; private set; }
    private bool IsStale(DateTimeOffset at) =>
        DailyProfileRefresh.IsDue(at,DateTimeOffset.UtcNow,TimeZoneInfo.Local) ||
        battles?.HasNewBattles(owner,at,MatchupMode.Ranked) == true;

    public async Task<OpponentProfile> LoadProfileAsync(CancellationToken token, bool refresh = false)
    {
        token.ThrowIfCancellationRequested();
        if (Profile != null && !refresh) return Profile;
        var saved = refresh ? null : cache?.Profile(owner);
        if (saved == null || IsStale(saved.FetchedAt))
        {
            try
            {
                var profile = RankProfiles.ParseProfile(await source.FetchPlayAsync(owner, token), owner);
                token.ThrowIfCancellationRequested();
                saved = new(profile, DateTimeOffset.UtcNow);
                cache?.Save(saved);
            }
            catch (Exception ex) when (saved != null && !token.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException)
            { /* Keep previously viewed seasons available offline. */ }
        }
        token.ThrowIfCancellationRequested();
        _results.Clear();
        Profile = saved.Profile;
        _results[new(Profile.CurrentSeason)] = new(Profile.Characters, saved.FetchedAt);
        return Profile;
    }
    public async Task<RankQueryResult> GetAsync(RankQuery query, CancellationToken token, bool refresh = false)
    {
        query.Validate(); token.ThrowIfCancellationRequested();
        // Refreshing the profile has already fetched the current LP table.
        if ((!refresh || (!query.PeakMr && query.Season == Profile?.CurrentSeason)) &&
            _results.TryGetValue(query, out var cached)) return cached;
        var saved = refresh ? null : cache?.Result(owner,query);
        if (saved != null)
        {
            // A snapshot taken during an active ACT must be fetched once more after rollover.
            var final = !query.HighestLp && query.Season < saved.CurrentSeason;
            if (final || (Profile?.CurrentSeason == saved.CurrentSeason && !IsStale(saved.Result.FetchedAt)))
                return _results[query] = saved.Result;
        }
        IReadOnlyList<CharacterRank> rows;
        try
        {
            rows = RankProfiles.ParseSeason(await source.FetchSeasonRanksAsync(owner, query.Season, query.PeakMr, token));
        }
        catch (Exception ex) when (saved != null && !token.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException)
        { return saved.Result; }
        token.ThrowIfCancellationRequested();
        // The website's highest-LP view is not a lifetime peak-MR record.
        if (query.HighestLp) rows = rows.Select(r => r with { Mr = null, MasterLeague = null, MasterRatingRanking = null }).ToList();
        var result = new RankQueryResult(rows, DateTimeOffset.UtcNow);
        if (Profile != null) cache?.Save(new RankHistoryCache.SavedQuery(owner,query,Profile.CurrentSeason,result));
        _results[query] = result;
        return result;
    }
    public void Clear() { _results.Clear(); Profile = null; }
}
