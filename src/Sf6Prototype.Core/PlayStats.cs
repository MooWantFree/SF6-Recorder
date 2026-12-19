using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sf6Prototype;

public sealed record CharacterRecord(int Id, string Name, int Matches, int Wins)
{
    [JsonIgnore] public double? Rate => Matches > 0 ? (double)Wins / Matches : null;
}

public sealed record CharacterPoints(int Id, string Name, int Ground, int Hub, int Tour)
{
    [JsonIgnore] public long Total => (long)Ground + Hub + Tour;
}

// Buckler's profile filter IDs differ from the replay battle type IDs.
public enum MatchupMode { All = 1, Ranked = 2, Casual = 3, CustomRoom = 4, BattleHub = 5 }

public sealed record SeasonMatchups(string Owner, int Act, DateTimeOffset FetchedAt,
    CharacterRecord Overall, CharacterRecord[] Characters, Dictionary<int,CharacterRecord[]> Rivals)
{
    // CFN's matchup filter uses -1 for career totals. ACT 0 is a separate season.
    public const int AllSeasons = -1;

    // Existing season snapshots were always fetched with the all-modes filter.
    public MatchupMode Mode { get; init; } = MatchupMode.All;

    public static SeasonMatchups Parse(string json, string owner, int act, DateTimeOffset fetchedAt)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var response = doc.RootElement.GetProperty("response");
            return Read(response, owner, act, fetchedAt, useSummaries: false);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw new InvalidDataException(Strings.SeasonDataUnavailable, ex); }
    }

    internal static SeasonMatchups Read(JsonElement source, string owner, int act, DateTimeOffset fetchedAt, bool useSummaries)
    {
        static CharacterRecord Record(JsonElement row, string prefix)
        {
            var id = row.GetProperty(prefix + "character_id").GetInt32();
            var games = row.GetProperty("battle_count").GetInt32();
            var wins = row.GetProperty("win_count").GetInt32();
            if (id <= 0 || wins < 0 || wins > games) throw new InvalidDataException(Strings.SeasonDataUnavailable);
            return new(id, MatchParser.Text(row, prefix + "character_name"), games, wins);
        }
        var rates = useSummaries
            ? source.GetProperty("character_win_rates").EnumerateArray().Select(r => Record(r, "")).ToList()
            : new List<CharacterRecord>();
        var rivals = new Dictionary<int,CharacterRecord[]>();
        if (source.TryGetProperty("character_win_rates_by_rival_character", out var matrix))
        {
            foreach (var row in matrix.EnumerateArray())
            {
                int id = row.GetProperty("character_id").GetInt32();
                var records = row.GetProperty("rival_character_win_rates").EnumerateArray()
                    .Select(r => Record(r, "rival_")).ToArray();
                var played = records.Where(r => r.Id != PlayStats.All && r.Matches > 0)
                    .OrderByDescending(r => r.Matches).ToArray();
                if (played.Length > 0) rivals[id] = played;
                // The historical matrix includes one "all rivals" cell per fighter.
                // It already counts every match in that row, including the all-fighters row.
                if (!useSummaries)
                {
                    var total = records.FirstOrDefault(r => r.Id == PlayStats.All);
                    rates.Add(new(id, MatchParser.Text(row, "character_name"),
                        total?.Matches ?? played.Sum(r => r.Matches), total?.Wins ?? played.Sum(r => r.Wins)));
                }
            }
        }
        else if (!useSummaries) throw new InvalidDataException(Strings.SeasonDataUnavailable);
        var characters = rates.Where(r => r.Id != PlayStats.All && r.Matches > 0).OrderByDescending(r => r.Matches).ToArray();
        var overall = rates.FirstOrDefault(r => r.Id == PlayStats.All) ??
            new CharacterRecord(PlayStats.All, "", characters.Sum(r => r.Matches), characters.Sum(r => r.Wins));
        return new(owner, act, fetchedAt, overall, characters, rivals);
    }
}

// Buckler's default play response mixes current ACT records, recent averages and
// lifetime totals. Keep each scope separate from the local replay archive.
public sealed record PlayStats(string Owner, DateTimeOffset FetchedAt, int Act,
    CharacterRecord Overall, CharacterRecord[] Characters, Dictionary<int,CharacterRecord[]> Rivals,
    CharacterRank[] Ranks, CharacterPoints[] Points, Dictionary<int,int> Seconds,
    Dictionary<string,double> Metrics, int? Likes, int? PlayerLikes, int? BattleLikes, string AiRank)
{
    public const int All = 253;
    public int[]? Seasons { get; init; }
    // Older snapshots predate the season list. Buckler numbers ACTs from zero.
    [JsonIgnore] public IEnumerable<int> AvailableSeasons => Seasons is { Length: > 0 }
        ? Seasons : Enumerable.Range(0, Act + 1).Reverse();
    [JsonIgnore] public IEnumerable<int> MatchupSeasons => AvailableSeasons.Prepend(SeasonMatchups.AllSeasons);
    [JsonIgnore] public SeasonMatchups Current => new(Owner, Act, FetchedAt, Overall, Characters, Rivals);

    public static PlayStats Parse(string json, string owner, DateTimeOffset fetchedAt)
    {
        var profile = RankProfiles.ParseProfile(json, owner);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("props", out var props)) root = props;
        var play = root.GetProperty("pageProps").GetProperty("play");
        static IEnumerable<JsonElement> Rows(JsonElement parent, string key) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var rows) &&
            rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray() : [];
        var matches = SeasonMatchups.Read(play, owner, profile.CurrentSeason, fetchedAt, useSummaries: true);
        var points = Rows(play, "character_play_point_infos").Select(row =>
        {
            var p = row.GetProperty("play_point");
            return new CharacterPoints(row.GetProperty("character_id").GetInt32(), MatchParser.Text(row, "character_name"),
                MatchParser.Int(p, "fighting_ground") ?? 0, MatchParser.Int(p, "battle_hub") ?? 0, MatchParser.Int(p, "world_tour") ?? 0);
        }).Where(p => p.Id != All && p.Total > 0).OrderByDescending(p => p.Total).ToArray();
        play.TryGetProperty("base_info", out var info);
        int? Like(string key) => info.ValueKind == JsonValueKind.Object ? MatchParser.Int(info, key) : null;
        var seconds = Rows(info, "content_play_time_list").Where(r => MatchParser.Int(r,"play_time") >= 0)
            .ToDictionary(r => r.GetProperty("content_type").GetInt32(), r => r.GetProperty("play_time").GetInt32());
        var metrics = new Dictionary<string,double>();
        var aiRank = "";
        if (play.TryGetProperty("battle_stats", out var stats) && stats.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in stats.EnumerateObject())
                if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetDouble(out var value) && double.IsFinite(value))
                    metrics[field.Name] = value;
            aiRank = MatchParser.Text(stats,"rival_ai_highest_league_rank_txt");
        }
        return new(owner, fetchedAt, profile.CurrentSeason, matches.Overall, matches.Characters, matches.Rivals,
            profile.Characters.Where(c => c.Ranked).ToArray(), points, seconds, metrics,
            Like("enjoy_total_point"), Like("enjoy_user_point"), Like("enjoy_fight_point"), aiRank)
            { Seasons = profile.Seasons.ToArray() };
    }
}
